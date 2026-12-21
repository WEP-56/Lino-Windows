using System.Net;
using System.Net.Http;
using System.Text;
using Lino.Core.Privacy;

internal static class RemoteSubscriptionChecks
{
    internal static async Task<int> RunAsync()
    {
        int checks=0;
        void Need(bool value,string reason)
        {
            if(!value) throw new InvalidOperationException(reason);
            checks++;
        }
        foreach(string invalid in new[]
        {
            "http://example.com/a","https://127.0.0.1/a","https://[::1]/a","https://2130706433/a",
            "https://example.com:444/a","https://localhost/a","https://something.local/a",
            "https://username:secret@example.com/a","https://example.com/a#fragment",
            "https://example.com\\@evil.test/a","https://example.com./a","https://%65xample.com/a",
            "https://example.com/a b"
        })
        {
            bool rejected=false;
            try {_=RemoteProxySubscription.ValidateUrl(invalid);}
            catch(FormatException) {rejected=true;}
            Need(rejected,"Unsafe/non-HTTPS subscription authority was admitted.");
        }
        Need(RemoteProxySubscription.ValidateUrl("https://example.com:443/path?token=synthetic").Port==443,
            "A normal HTTPS subscription URL with a query was rejected.");
        foreach(string ip in new[]
        {
            "0.1.2.3","10.0.0.1","100.64.0.1","127.0.0.1","169.254.1.1","172.31.255.255",
            "192.0.0.1","192.0.2.1","192.88.99.1","192.168.0.1","198.19.1.1","198.51.100.1",
            "203.0.113.1","224.1.2.3","255.255.255.255","::1","::ffff:127.0.0.1"
        })
            Need(!RemoteProxySubscription.IsPublicIPv4(IPAddress.Parse(ip)),"Local, reserved, or IPv6 address passed direct dial policy.");
        Need(RemoteProxySubscription.IsPublicIPv4(IPAddress.Parse("8.8.8.8")) &&
            RemoteProxySubscription.IsPublicIPv4(IPAddress.Parse("1.1.1.1")),"Public IPv4 address validation failed.");
        using(var cancel=new CancellationTokenSource())
        {
            cancel.Cancel();
            bool cancelled=false;
            try {await RemoteProxySubscription.PreviewAsync("https://example.com/?token=synthetic",[],cancel.Token);}
            catch(OperationCanceledException) {cancelled=true;}
            Need(cancelled,"Pre-cancelled remote fetch started or returned data.");
        }

        var existing=SavedProxyProfiles.Create("Existing","http://old-proxy.invalid:80",[]);
        string raw="http://old-proxy.invalid:80\n"+
            "socks5://new-owned.invalid:1080#https%3A%2F%2Fsource.invalid%2F%3Ftoken%3Dsynthetic-label-secret\n"+
            "http://private-user:synthetic-password@skip.invalid:80\n"+
            "vless://synthetic-advanced-credential@skip.invalid:443";
        using(var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(raw,Encoding.UTF8)})
        {
            var preview=await RemoteProxySubscription.ReadPreviewAsync(response,[existing],CancellationToken.None);
            Need(preview.Profiles.Count==1 && preview.Profiles[0].Endpoint=="socks5://new-owned.invalid:1080" &&
                preview.Profiles[0].Name==preview.Profiles[0].Endpoint && preview.Duplicates==1 && preview.Unsupported==2,
                "Response did not produce exactly the supported unique draft node.");
            Need(preview.Profiles.All(p=>!p.ToString().Contains("synthetic",StringComparison.Ordinal)) &&
                !SavedProxyProfiles.ExportText(preview.Profiles,includeNames:true).Contains("token",StringComparison.Ordinal),
                "Credential-bearing entries or an untrusted provider fragment leaked into preview/export.");
        }
        using(var response=new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content=new StringContent(Convert.ToBase64String(Encoding.UTF8.GetBytes("https://new-owned.invalid:443#Base64")))
        })
        {
            var preview=await RemoteProxySubscription.ReadPreviewAsync(response,[],CancellationToken.None);
            Need(preview.Profiles.Count==1 && preview.Profiles[0].Name==preview.Profiles[0].Endpoint,"A bounded Base64 snapshot did not decode/omit its provider label.");
        }
        foreach(HttpStatusCode code in new[]{HttpStatusCode.MovedPermanently,HttpStatusCode.TemporaryRedirect,
            HttpStatusCode.ProxyAuthenticationRequired,HttpStatusCode.PartialContent,HttpStatusCode.InternalServerError})
        {
            using var response=new HttpResponseMessage(code){Content=new StringContent(raw)};
            await RejectAsync(response,"Non-OK response was parsed as a proxy catalog.");
        }
        using(var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(raw)})
        {
            response.Content.Headers.ContentEncoding.Add("gzip");
            await RejectAsync(response,"Compressed response escaped byte bound.");
        }
        using(var response=new HttpResponseMessage(HttpStatusCode.OK)
        {Content=new ByteArrayContent(new byte[SavedProxySubscriptionContent.MaxInputBytes+1])})
            await RejectAsync(response,"Oversized declared response escaped byte bound.");
        using(var response=new HttpResponseMessage(HttpStatusCode.OK)
        {Content=new StreamContent(new NonSeekable(new byte[SavedProxySubscriptionContent.MaxInputBytes+1]))})
        {
            Need(response.Content.Headers.ContentLength is null,"Unknown-size body fixture was not actually unknown-size.");
            await RejectAsync(response,"Oversized streamed response escaped byte bound.");
        }
        using(var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(raw)})
        {
            response.Content.Headers.ContentLength=1;
            await RejectAsync(response,"Content-Length mismatch was accepted.");
        }
        Console.WriteLine($"PASS remote subscription {checks} assertions: direct HTTPS policy, bounded sanitized preview, refusal and cancellation; no URL or network request");
        return checks;

        async Task RejectAsync(HttpResponseMessage response,string reason)
        {
            bool rejected=false;
            try {await RemoteProxySubscription.ReadPreviewAsync(response,[],CancellationToken.None);}
            catch(FormatException){rejected=true;}
            Need(rejected,reason);
        }
    }

    internal static async Task RunHostedAsync()
    {
        string? commit=Environment.GetEnvironmentVariable("GITHUB_SHA");
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="WEP-56/Lino-Windows" ||
            Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/main" ||
            commit is not {Length:40} || commit.Any(c=>!Uri.IsHexDigit(c)))
            throw new InvalidOperationException("Real subscription retrieval requires the project's disposable main runner.");
        // Public test-only fixture at the exact tested commit, with reserved
        // .invalid endpoints and deliberately synthetic unsupported credentials.
        string url="https://raw.githubusercontent.com/WEP-56/Lino-Windows/"+commit+
            "/tests/Lino.Privacy.Checks/remote-subscription-fixture.txt";
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var existing=SavedProxyProfiles.Create("Existing synthetic route","https://owned-subscription-fixture.invalid:443",[]);
        var preview=await RemoteProxySubscription.PreviewAsync(url,[existing],timeout.Token);
        if(preview.Profiles.Count!=1 || preview.Profiles[0].Endpoint!="socks5://owned-subscription-fixture.invalid:1080" ||
            preview.Profiles[0].Name!=preview.Profiles[0].Endpoint || preview.Duplicates!=1 || preview.Unsupported!=2)
            throw new InvalidOperationException("Pinned public subscription did not yield the exact sanitized new draft.");
        Console.WriteLine("PASS hosted product HTTPS subscription fetch: real DNS, pinned public IPv4 direct dial, TLS/HTTP, duplicate/credential rejection, sanitized draft");
    }

    private sealed class NonSeekable(byte[] bytes):MemoryStream(bytes)
    {
        public override bool CanSeek=>false;
        public override long Length=>throw new NotSupportedException();
    }
}
