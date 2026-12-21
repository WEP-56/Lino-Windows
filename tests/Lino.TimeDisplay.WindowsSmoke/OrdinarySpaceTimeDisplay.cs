using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows.Controls;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Wpf;

internal static partial class Program
{
    private static async Task CheckOrdinarySpacesAsync(Grid host, CancellationToken token)
    {
        Console.WriteLine("Phase: verify persisted ordinary Space settings through production TabSurface.");
        var root = Directory.CreateTempSubdirectory("Lino-OrdinaryTimeDisplay-");
        var db = Path.Combine(root.FullName, "Synthetic.sqlite");
        var a = new SpaceState { Name = "Synthetic Tokyo", Preferences = new() { [BrowserTimeDisplay.Preference] = Tokyo, [BrowserLanguage.Preference]=BrowserLanguage.MatchTimeDisplay } };
        var b = new SpaceState { Name = "Synthetic New York", Preferences = new() { [BrowserTimeDisplay.Preference] = NewYork, [BrowserLanguage.Preference]=BrowserLanguage.MatchTimeDisplay } };
        var normal = new SpaceState { Name = "Synthetic default" };
        var defaultMatch = new SpaceState { Name="Synthetic match system",Preferences=new() { [BrowserLanguage.Preference]=BrowserLanguage.MatchTimeDisplay } };
        var invalid = new SpaceState { Name = "Synthetic invalid", Preferences = new() { [BrowserTimeDisplay.Preference] = InvalidZone } };
        Sample[] otherExpected =
        [
            new("Asia/Shanghai", -480, -480),
            new("Asia/Singapore", -480, -480),
            new("UTC", 0, 0),
            new("Europe/London", 0, -60),
            new("America/Los_Angeles", 480, 420)
        ];
        var otherSpaces = otherExpected.Select(expect => new SpaceState
        {
            Name = "Synthetic " + expect.Zone,
            Preferences = new() { [BrowserTimeDisplay.Preference] = expect.Zone, [BrowserLanguage.Preference]=BrowserLanguage.MatchTimeDisplay }
        }).ToArray();
        Require(BrowserTimeDisplay.Choices.Select(option => option.Tag).ToHashSet(StringComparer.Ordinal)
            .SetEquals(otherExpected.Select(expect => expect.Zone).Concat([Tokyo, NewYork])),
            "Every offered product zone must have explicit expected offsets in the native fixture.");
        using (var write = new BrowserStore(db))
        {
            var seed = write.LoadSession();
            seed.Spaces = [a, b, normal, defaultMatch, invalid, ..otherSpaces];
            seed.SelectedSpaceId = a.Id;
            write.SaveSession(seed);
        }
        using var read = new BrowserStore(db);
        var prefs = read.LoadSession().Spaces.ToDictionary(s => s.Id.ToString(), s => s.Preferences);
        Require(prefs[a.Id.ToString()][BrowserTimeDisplay.Preference] == Tokyo &&
            prefs[b.Id.ToString()][BrowserTimeDisplay.Preference] == NewYork &&
            !prefs[normal.Id.ToString()].ContainsKey(BrowserTimeDisplay.Preference), "Time-display preferences did not reopen independently.");

        Require(BrowserLanguage.Selection(prefs[a.Id.ToString()])==BrowserLanguage.MatchTimeDisplay &&
            BrowserLanguage.Resolve(prefs[a.Id.ToString()])=="ja" && BrowserLanguage.Resolve(prefs[b.Id.ToString()])=="en-US" &&
            BrowserLanguage.Resolve(prefs[defaultMatch.Id.ToString()]) is null &&
            BrowserLanguage.Resolve(new Dictionary<string,string>{{"[dummy]","ignored"},{BrowserTimeDisplay.Preference,Tokyo},{BrowserLanguage.Preference,"fr"}})=="fr",
            "Saved language mode or manual override resolution failed.");
        using var origin = new TcpListener(IPAddress.Loopback, 0);
        origin.Server.ExclusiveAddressUse = true;
        origin.Start();
        int port = ((IPEndPoint)origin.LocalEndpoint).Port;
        string blocked = "/blocked-" + Guid.NewGuid().ToString("N");
        int blockedHits = 0;
        var primaryLanguages=new ConcurrentDictionary<string,string>(StringComparer.Ordinal);
        string? baselineLanguage=null;
        using var serverStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var serving = ServeAsync(serverStop.Token);
        using var surface = new TabSurface
        {
            ProfileRoot = Path.Combine(root.FullName, "Profiles"),
            TimeDisplayZoneForSpace = id => prefs[id].GetValueOrDefault(BrowserTimeDisplay.Preference),
            LanguageForSpace=id=>BrowserLanguage.Resolve(prefs[id])
        };
        host.Children.Add(surface);
        string? invalidError = null;
        var invalidTab = Guid.NewGuid().ToString();
        surface.PageChanged += state => { if (state.TabId == invalidTab) invalidError = state.Error; };
        try
        {
            var baseline = await OpenAsync(normal);
            Require(await OpenAsync(defaultMatch)==baseline,"Match mode without a manual zone changed system time.");
            var tokyo = await OpenAsync(a);
            Require(tokyo == new Sample(Tokyo, -540, -540), "Production Tokyo Space first-script values differed.");
            Require(await OpenAsync(b) == new Sample(NewYork, 300, 240), "Production New York Space first-script values differed.");
            foreach (var (space, expected) in otherSpaces.Zip(otherExpected))
            {
                Require(prefs[space.Id.ToString()].GetValueOrDefault(BrowserTimeDisplay.Preference) == expected.Zone,
                    "Synthetic time-display preference did not survive reopen.");
                Require(await OpenAsync(space) == expected, $"Production first-script winter/summer values differed for {expected.Zone}.");
                Console.WriteLine($"PASS ordinary first-script winter/summer offsets: {expected.Zone}.");
            }
            Require(await surface.ShowAsync(invalid.Id.ToString(), invalidTab, Url(blocked)).WaitAsync(token) &&
                invalidError?.Contains("selected website time zone", StringComparison.Ordinal) == true,
                "Production did not report invalid startup time display before navigation.");
            surface.CloseTab(invalidTab);
            Require(await OpenAsync(a) == tokyo, "Production Tokyo Space changed after visiting the other synthetic Spaces.");
            Require(await OpenAsync(normal) == baseline, "Production default Space inherited a custom display value.");
            Require(Volatile.Read(ref blockedHits) == 0, "Invalid production time zone opened its pending URL.");
            Console.WriteLine("PASS ordinary Spaces: settings persisted, exact first script and actual Accept-Language on owned origin, default unaffected, invalid navigation blocked.");
        }
        finally
        {
            host.Children.Remove(surface);
            serverStop.Cancel();
            try { await serving; }
            catch (OperationCanceledException) when (serverStop.IsCancellationRequested) { }
        }

        string Url(string path) => $"http://127.0.0.1:{port}{path}";

        async Task<Sample> OpenAsync(SpaceState space)
        {
            string nonce = "/sample-" + Guid.NewGuid().ToString("N");
            string tab = Guid.NewGuid().ToString(), url = Url(nonce);
            Require(await surface.ShowAsync(space.Id.ToString(), tab, url).WaitAsync(token), "Ordinary renderer admission failed.");
            var view = ((Panel)surface.Content).Children.OfType<WebView2>().Single();
            var core = view.CoreWebView2 ?? throw new FixtureFailure("Ordinary synthetic controller was not created.");
            using var perPage = CancellationTokenSource.CreateLinkedTokenSource(token);
            perPage.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                while (true)
                {
                    if (core.Source == url)
                    {
                        using var data = JsonDocument.Parse(await core.ExecuteScriptAsync("globalThis.linoTimeDisplay")
                            .WaitAsync(perPage.Token));
                        var value = data.RootElement;
                        if (value.ValueKind == JsonValueKind.Object && value.GetProperty("nonce").GetString() == nonce)
                        {
                            Require(primaryLanguages.TryGetValue(nonce,out string? actualLanguage) && !string.IsNullOrWhiteSpace(actualLanguage),
                                "Owned navigation did not report the Accept-Language header.");
                            string? expected = prefs[space.Id.ToString()].GetValueOrDefault(BrowserTimeDisplay.Preference) switch
                            {
                                "Asia/Shanghai" => "zh-CN",
                                "Asia/Tokyo" => "ja",
                                "Asia/Singapore" => "en-US",
                                "Europe/London" => "en-GB",
                                "America/New_York" or "America/Los_Angeles" => "en-US",
                                _ => baselineLanguage
                            };
                            if(space==normal && baselineLanguage is null) baselineLanguage=actualLanguage;
                            else Require(string.Equals(actualLanguage,expected,StringComparison.OrdinalIgnoreCase),
                                $"Actual primary Accept-Language '{actualLanguage}' differed from '{expected}' for owned {space.Name}.");
                            return new(value.GetProperty("zone").GetString()!,
                                value.GetProperty("winter").GetInt32(), value.GetProperty("summer").GetInt32());
                        }
                    }
                    await Task.Delay(50, perPage.Token);
                }
            }
            finally { surface.CloseTab(tab); }
        }

        async Task ServeAsync(CancellationToken stop)
        {
            while (true)
            {
                using var client = await origin.AcceptTcpClientAsync(stop).ConfigureAwait(false);
                using var bounded = CancellationTokenSource.CreateLinkedTokenSource(stop);
                bounded.CancelAfter(TimeSpan.FromSeconds(3));
                using var stream = client.GetStream();
                try
                {
                    var request=await ReadRequestAsync(stream,bounded.Token).ConfigureAwait(false);
                    string? path=request?.Path;
                    if (path == blocked) Interlocked.Increment(ref blockedHits);
                    bool sample = path is { Length: 40 } && path.StartsWith("/sample-", StringComparison.Ordinal) &&
                        Guid.TryParseExact(path[8..], "N", out _);
                    if(sample && request is { } received)
                        primaryLanguages[path!]=received.PrimaryLanguage;
                    string body = sample ? $$"""
                        <!doctype html><script>
                        globalThis.linoTimeDisplay = Object.freeze({
                          nonce:"{{path}}", zone:Intl.DateTimeFormat().resolvedOptions().timeZone,
                          winter:new Date("2025-01-15T12:00:00Z").getTimezoneOffset(),
                          summer:new Date("2025-07-15T12:00:00Z").getTimezoneOffset()
                        });
                        </script><p>Synthetic time display</p>
                        """ : "";
                    string header = "HTTP/1.1 " + (sample ? "200 OK" : "404 Not Found") +
                        "\r\nContent-Type: text/html; charset=utf-8\r\nContent-Security-Policy: default-src 'none'; script-src 'unsafe-inline'" +
                        $"\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n";
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(header + body), bounded.Token).ConfigureAwait(false);
                }
                catch (IOException) { /* Browser may close speculative connections early. */ }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { /* Bounded speculative connection. */ }
            }
        }
    }

    private static async Task<(string Path,string PrimaryLanguage)?> ReadRequestAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[8192];
        int received = 0;
        while (received < header.Length)
        {
            int bytes = await stream.ReadAsync(header.AsMemory(received), token).ConfigureAwait(false);
            if (bytes == 0) return null;
            received += bytes;
            string text = Encoding.ASCII.GetString(header, 0, received);
            if (!text.Contains("\r\n\r\n", StringComparison.Ordinal)) continue;
            var request = text[..text.IndexOf("\r\n", StringComparison.Ordinal)].Split(' ');
            if(request is not ["GET",var path,"HTTP/1.1"]) return null;
            string primary="";
            foreach(var line in text.Split("\r\n",StringSplitOptions.None).Skip(1))
                if(line.StartsWith("Accept-Language:",StringComparison.OrdinalIgnoreCase))
                {
                    primary=line["Accept-Language:".Length..].Split(',',';')[0].Trim();
                    break;
                }
            return (path,primary);
        }
        return null;
    }
}
