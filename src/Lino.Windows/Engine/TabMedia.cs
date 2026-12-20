using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

public sealed record BrowserMediaState(string Title, bool Playing, bool HasVideo, double Volume, bool Muted, bool CanSeek = false);

public sealed partial class TabSurface
{
    readonly Dictionary<Page,BrowserMediaState> media = [];
    readonly HashSet<Page> mediaQueries = [];
    DispatcherTimer? mediaPoll;
    bool mediaPolling;
    int backgroundIndex;
    public event Action<string,BrowserMediaState?>? MediaChanged;
    public event Action<string>? MediaTabSelected;
    public event Action<string>? MediaTabClosed;

    // Read/operate on one ordinary HTML media element in the top-level document.
    // There is no page-to-host bridge, injected persistent object, direct decoder,
    // network access, crossorigin frame traversal, or agent-controlled source.
    const string PickMedia = """
        let m = null, best = -1;
        for (const e of Array.from(document.querySelectorAll('video,audio')).slice(0,64)) {
            if (e.ended || e.readyState < 1 || (e.paused && e.currentTime === 0 && !e.played?.length)) continue;
            const rank = (e.paused ? 0 : 2) + (e.videoWidth > 0 && e.videoHeight > 0 ? 1 : 0);
            if (rank > best) { m = e; best = rank; }
        }
        if (!m) return null;
        """;
    const string SeekWindow = """
        const seekWindow = () => {
            const duration = m.duration;
            const current = m.currentTime;
            if (m.mediaKeys || !Number.isFinite(duration) || duration <= 0 ||
                !Number.isFinite(current) || current < 0 || current > duration) return null;
            const ranges = m.seekable;
            if (!ranges) return null;
            for (let i = 0; i < Math.min(64, ranges.length); i++) {
                const start = Math.max(0, ranges.start(i));
                const end = Math.min(duration, ranges.end(i));
                if (end > start && current >= start && current <= end) return [current, start, end];
            }
            return null;
        };
        """;
    const string ProbeMedia = "return [!m.paused, m.videoWidth > 0 && m.videoHeight > 0, m.volume, m.muted, seekWindow() !== null];";
    const string SeekMedia = """
        const bounds = seekWindow();
        if (!bounds) return null;
        const [current, start, end] = bounds;
        const target = Math.max(start, Math.min(end, current + delta));
        if (target === current) return null;
        m.currentTime = target;
        return true;
        """;
    const string PreviewMedia = """
        if (m.readyState < 2 || !m.videoWidth || !m.videoHeight || m.mediaKeys) return null;
        const scale = Math.min(1, 384 / m.videoWidth, 216 / m.videoHeight);
        const canvas = document.createElement('canvas');
        canvas.width = Math.max(1, Math.round(m.videoWidth * scale));
        canvas.height = Math.max(1, Math.round(m.videoHeight * scale));
        try {
            canvas.getContext('2d').drawImage(m, 0, 0, canvas.width, canvas.height);
            return canvas.toDataURL('image/jpeg', .70);
        } catch (_) { return null; }
        """;

    void StartMediaPolling()
    {
        if (MediaChanged == null || disposed) return;
        mediaPoll ??= new DispatcherTimer(TimeSpan.FromSeconds(1),DispatcherPriority.Background,PollMedia,Dispatcher);
        if (!mediaPoll.IsEnabled) mediaPoll.Start();
        if (selected is { } page)
        {
            MediaTabSelected?.Invoke(page.TabId);
            _ = UpdateMediaAsync(page);
        }
    }

    async void PollMedia(object? sender,EventArgs e)
    {
        if (disposed || mediaPolling) return;
        mediaPolling = true;
        try
        {
            // Always check the active page; background sampling is round-robin and
            // limited to pages with a previously observed session.
            if (selected is { } page) await UpdateMediaAsync(page);
            var background = media.Keys.Where(p=>p != selected).ToArray();
            if (background.Length != 0)
            {
                if (backgroundIndex >= background.Length) backgroundIndex = 0;
                await UpdateMediaAsync(background[backgroundIndex++]);
            }
        }
        finally { mediaPolling = false; }
    }

    async Task UpdateMediaAsync(Page page)
    {
        if (disposed || MediaChanged == null || !mediaQueries.Add(page)) return;
        try
        {
            using var status = await RunMediaAsync(page,SeekWindow+ProbeMedia,512);
            if (status?.RootElement is not { ValueKind:JsonValueKind.Array } root || root.GetArrayLength()!=5 ||
                root[0].ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                root[1].ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                root[2].ValueKind != JsonValueKind.Number || !root[2].TryGetDouble(out var volume) ||
                !double.IsFinite(volume) || root[3].ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                root[4].ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                ForgetMedia(page);
                return;
            }
            if (page.Core is not { } core) return;
            var state = new BrowserMediaState(page.Title,root[0].GetBoolean(),root[1].GetBoolean(),
                Math.Clamp(volume,0,1),root[3].GetBoolean() || core.IsMuted,root[4].GetBoolean());
            if (media.TryGetValue(page,out var old) && old == state) return;
            media[page]=state;
            MediaChanged?.Invoke(page.TabId,state);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException) { ForgetMedia(page); }
        finally { mediaQueries.Remove(page); }
    }

    void ForgetMedia(Page page)
    {
        if (media.Remove(page)) MediaChanged?.Invoke(page.TabId,null);
    }

    public Task ToggleMediaAsync(string tabId) => ChangeMediaAsync(tabId,
        "if (m.paused) { m.play().catch(() => {}); } else { m.pause(); } return true;");
    public Task PauseMediaAsync(string tabId) => ChangeMediaAsync(tabId,"m.pause(); return true;");
    public Task SkipMediaAsync(string tabId,bool forwards) =>
        pages.TryGetValue(tabId,out var page) && media.GetValueOrDefault(page)?.CanSeek == true
            ? ChangeMediaAsync(tabId,(forwards ? "const delta = 10;" : "const delta = -10;")+SeekWindow+SeekMedia)
            : Task.CompletedTask;
    public Task SetMediaVolumeAsync(string tabId,double volume) => double.IsFinite(volume)
        ? ChangeMediaAsync(tabId,"m.volume=" + JsonSerializer.Serialize(Math.Clamp(volume,0,1)) + "; return true;")
        : Task.CompletedTask;

    async Task ChangeMediaAsync(string tabId,string fixedCommand)
    {
        if (!pages.TryGetValue(tabId,out var page) || !media.ContainsKey(page)) return;
        using var result = await RunMediaAsync(page,fixedCommand,512);
        await UpdateMediaAsync(page);
    }

    public async Task<byte[]?> ReadMediaPreviewAsync(string tabId)
    {
        if (!pages.TryGetValue(tabId,out var p) || !media.TryGetValue(p,out var state) || !state.HasVideo) return null;
        const string header = "data:image/jpeg;base64,";
        using var raw = await RunMediaAsync(p,PreviewMedia,65_536);
        string? data = raw?.RootElement.ValueKind == JsonValueKind.String ? raw.RootElement.GetString() : null;
        if (data == null || !data.StartsWith(header,StringComparison.Ordinal)) return null;
        try
        {
            var pixels=Convert.FromBase64String(data[header.Length..]);
            return pixels is [0xff,0xd8,..] ? pixels : null;
        }
        catch (FormatException) { return null; }
    }

    static async Task<JsonDocument?> RunMediaAsync(Page page,string operation,int maxLength)
    {
        if (page.Core is not { } core || page.Loading || page.MediaBlockedNavigation==page.Navigation || !Uri.TryCreate(page.Url,UriKind.Absolute,out var uri) ||
            uri.Scheme is not ("https" or "http")) return null;
        ulong nav = page.Navigation;
        string url = page.Url;
        try
        {
            string value = await core.ExecuteScriptAsync("(() => { if (location.href !== " +
                JsonSerializer.Serialize(url) + ") return null; " + PickMedia + operation + " })()")
                .WaitAsync(TimeSpan.FromSeconds(2));
            if (page.Closed || page.NativeInvalid || page.Loading || page.Navigation!=nav || page.Url!=url ||
                value.Length>maxLength || value=="null") return null;
            return JsonDocument.Parse(value,new JsonDocumentOptions { MaxDepth=4 });
        }
        catch (TimeoutException)
        {
            // A hung document shouldn't accrue one outstanding script per timer tick.
            if (page.Navigation==nav) page.MediaBlockedNavigation=nav;
            return null;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or JsonException)
        {
            return null;
        }
    }
}
