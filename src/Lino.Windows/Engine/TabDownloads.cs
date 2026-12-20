using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

public sealed partial class TabSurface
{
    sealed record LiveDownload(CoreWebView2DownloadOperation Operation, Action Detach);
    readonly Dictionary<Guid,LiveDownload> liveDownloads = [];

    public DownloadControls GetDownloadControls(Guid id)
    {
        if (!liveDownloads.TryGetValue(id, out var entry)) return default;
        try
        {
            var op = entry.Operation;
            bool running = op.State == CoreWebView2DownloadState.InProgress;
            bool resumable = op.State == CoreWebView2DownloadState.Interrupted && op.CanResume;
            bool paused = op.State == CoreWebView2DownloadState.Interrupted && op.InterruptReason == CoreWebView2DownloadInterruptReason.UserPaused;
            return new(running, resumable, running || resumable || paused);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException) { return default; }
    }

    public DateTimeOffset? GetDownloadEstimate(Guid id)
    {
        if(!liveDownloads.TryGetValue(id,out var entry))return null;
        try{
            if(entry.Operation.State!=CoreWebView2DownloadState.InProgress)return null;
            return entry.Operation.EstimatedEndTime;
        }
        catch(Exception e) when(e is COMException or InvalidOperationException) { return null; }
    }

    public bool TryDownloadAction(Guid id, DownloadAction action)
    {
        if (!liveDownloads.TryGetValue(id,out var entry)) return false;
        var limits = GetDownloadControls(id);
        try
        {
            switch (action)
            {
                case DownloadAction.Pause when limits.CanPause: entry.Operation.Pause(); break;
                case DownloadAction.Resume when limits.CanResume: entry.Operation.Resume(); break;
                case DownloadAction.Cancel when limits.CanCancel: entry.Operation.Cancel(); break;
                default: return false;
            }
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException) { return false; }
    }

    void ReleaseDownload(Guid id)
    {
        if (!liveDownloads.Remove(id,out var entry)) return;
        try { entry.Detach(); }
        catch (Exception e) when (e is COMException or InvalidOperationException) { }
    }

    void ObserveDownload(Page page, CoreWebView2DownloadOperation op)
    {
        // Private browsing keeps the native downloads UI but never records a row in the host database.
        if (page.PrivateMode) return;
        var id = Guid.NewGuid();
        var tabId = page.TabId;
        var space = page.SpaceId;
        long last = 0;
        void Send(bool force)
        {
            var now = Environment.TickCount64;
            if (disposed || !force && now-last < 200) return;
            last = now;
            var state = op.State == CoreWebView2DownloadState.Interrupted ? op.InterruptReason switch {
                CoreWebView2DownloadInterruptReason.UserPaused => "Paused",
                CoreWebView2DownloadInterruptReason.UserCanceled => "Canceled",
                _ => op.CanResume?"Resumable":"Interrupted"
            } : op.State.ToString();
            DownloadChanged?.Invoke(new(id.ToString("N"),tabId,space,op.ResultFilePath,op.Uri,state,
                long.CreateSaturating(op.BytesReceived),op.TotalBytesToReceive is ulong n ? long.CreateSaturating(n) : null));
        }
        void Bytes(object? _,object e) => Send(false);
        void State(object? _,object e)
        {
            Send(true);
            if (op.State == CoreWebView2DownloadState.Completed ||
                (op.State == CoreWebView2DownloadState.Interrupted && !op.CanResume &&
                 op.InterruptReason != CoreWebView2DownloadInterruptReason.UserPaused))
                ReleaseDownload(id);
        }
        op.BytesReceivedChanged += Bytes;
        op.StateChanged += State;
        liveDownloads.Add(id,new(op,() => { op.BytesReceivedChanged -= Bytes; op.StateChanged -= State; }));
        Send(true);
    }
}
