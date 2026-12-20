namespace Lino.Windows.Engine;

public sealed record TabPageState(
    string TabId, string SpaceId, string Url, string Title,
    bool CanGoBack, bool CanGoForward, bool IsLoading, string? Error);

public sealed record BrowserDownload(string Id, string TabId, string SpaceId, string Path, string Url,
    string State, long BytesReceived, long? TotalBytes);

public enum DownloadAction { Pause, Resume, Cancel }
public readonly record struct DownloadControls(bool CanPause, bool CanResume, bool CanCancel);
