using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Lino.Performance.WindowsSmoke")]

namespace Lino.Windows.Engine;

/// <summary>The displayed value sums resident working sets of WebView2 processes
/// for the Space's environment. It is not uniquely attributable to a tab.</summary>
internal sealed record TabPerformanceSnapshot(BitmapSource? Preview, bool Sleeping, long? SpaceWorkingSetBytes);

public sealed partial class TabSurface
{
    private sealed class PerformanceState
    {
        public long? HiddenSince;
        public long NextCapture, NextSleepCheck;
        public bool Capturing, Suspending, Slept, ReadingRendererMemory;
        public BitmapSource? Preview;
        public long PreviewAt;
    }

    private readonly Dictionary<Page, PerformanceState> performance = [];
    private DispatcherTimer? performancePoll;
    internal Func<int>? BackgroundSleepMinutes { get; set; }
    internal Func<bool>? HoverPreviewsEnabled { get; set; }
    internal Func<bool>? CanCapturePerformancePreview { get; set; }
    internal Func<string, string, bool>? PerformanceAllowedForTab { get; set; }

    // Exact native page and explicit policy only. Never create or revive a
    // renderer just because its logical tab is in a sidebar.
    private bool PerformanceAllowed(Page p) =>
        !disposed && !managedOnly && !p.PrivateMode && !p.Closed && !p.NativeInvalid &&
        IsSpaceRendererBlocked?.Invoke(p.SpaceId)!=true &&
        PerformanceAllowedForTab?.Invoke(p.SpaceId,p.TabId)==true;

    private PerformanceState Performance(Page p)
    {
        if (!performance.TryGetValue(p,out var state))
            performance.Add(p,state=new PerformanceState());
        return state;
    }

    private bool PerformancePaused(Page p)
    {
        if (!performance.TryGetValue(p,out var state)) return false;
        if (state.Suspending) return true;
        if (!state.Slept) return false;
        try
        {
            if (p.Core?.IsSuspended==true) return true;
            // Chromium may have resumed itself. Don't suppress media polling
            // on an awake page or immediately sleep it again.
            state.Slept=false;
            state.HiddenSince=p==selected?null:Environment.TickCount64;
            return false;
        }
        catch(Exception e) when(IsPerformanceFailure(e)) { return true; }
    }

    private void SetPerformanceVisibility(Page p,bool visible)
    {
        if (!performance.TryGetValue(p,out var s))
        {
            if (!PerformanceAllowed(p)) return;
            s=Performance(p);
        }
        s.HiddenSince=visible ? null : Environment.TickCount64;
        s.NextSleepCheck=0;
        if (visible) ResumePerformancePage(p,s);
    }

    private void ResumePerformancePage(Page p,PerformanceState s)
    {
        if (!s.Slept && !s.Suspending) return;
        try
        {
            if (p.Core is { } core && core.IsSuspended)
                core.Resume();
            s.Slept=false;
        }
        catch (Exception ex) when (IsPerformanceFailure(ex)) { /* No retry or reload. */ }
    }

    private static bool IsPerformanceFailure(Exception e) =>
        e is COMException or InvalidOperationException or NotImplementedException or NotSupportedException;

    private void ForgetPerformancePreview(Page p)
    {
        if (!performance.TryGetValue(p,out var s)) return;
        s.Preview=null;s.PreviewAt=0;s.NextCapture=0;
        if (s.HiddenSince.HasValue) s.HiddenSince=Environment.TickCount64;
    }

    private void StartPerformancePolling()
    {
        if (disposed || managedOnly || BackgroundSleepMinutes is null || HoverPreviewsEnabled is null) return;
        performancePoll ??= new DispatcherTimer(TimeSpan.FromSeconds(2),
            DispatcherPriority.Background, PollPerformance, Dispatcher);
        performancePoll.Start();
    }

    private void PollPerformance(object? sender,EventArgs args)
    {
        if (disposed) return;
        long now=Environment.TickCount64;
        bool previews=HoverPreviewsEnabled?.Invoke()==true;
        foreach (var (page,state) in performance)
        {
            if (!previews || !PerformanceAllowed(page))
            {
                state.Preview=null;state.PreviewAt=0;
            }
        }
        if (previews && CanCapturePerformancePreview?.Invoke()!=false && selected is {} current && PerformanceAllowed(current))
            _=CapturePerformancePreviewAsync(current,now);
        int minutes=BackgroundSleepMinutes?.Invoke() ?? 0;
        if (minutes is <1 or >120) return;
        foreach (var p in pages.Values)
        {
            if (p==selected || !PerformanceAllowed(p)) continue;
            var s=Performance(p);
            s.HiddenSince??=now;
            if (now-s.HiddenSince.Value < TimeSpan.FromMinutes(minutes).TotalMilliseconds ||
                now<s.NextSleepCheck || s.Capturing || PerformancePaused(p)) continue;
            if (!CanSuspendPerformancePage(p)) continue;
            // Only one new expensive operation per tick; stale documents and
            // hung native calls cannot create a queue for the same page.
            _=SuspendPerformancePageAsync(p,s);
            break;
        }
    }

    private bool CanSuspendPerformancePage(Page p)
    {
        if (!PerformanceAllowed(p) || p==selected || p.View.Visibility!=Visibility.Collapsed ||
            p.Loading || p.Error!=null || p.PendingUrl!=null || p.IsPopup || p.ContentExitRequested ||
            p.Initialization is not { IsCompletedSuccessfully:true } ||
            liveDownloads.Count!=0 || media.ContainsKey(p) || mediaQueries.Contains(p) ||
            p.MediaBlockedNavigation==p.Navigation || !Uri.TryCreate(p.Url,UriKind.Absolute,out var uri) ||
            uri.Scheme is not ("http" or "https")) return false;
        try
        {
            return p.Core is { } core && !core.IsSuspended && !core.IsDocumentPlayingAudio &&
                !core.ContainsFullScreenElement;
        }
        catch (Exception ex) when (IsPerformanceFailure(ex)) { return false; }
    }

    private async Task SuspendPerformancePageAsync(Page p,PerformanceState s)
    {
        if (p.Core is not { } core) return;
        s.Suspending=true;
        s.NextSleepCheck=Environment.TickCount64+30_000;
        ulong nav=p.Navigation; string address=p.Url;
        try
        {
            // A muted video may not raise the audio event. Reject any HTML
            // media/embedded browsing context, even paused ones. Never inspect
            // the content of cross-origin frames or suspend an unknown document.
            var probe=core.ExecuteScriptAsync("document.readyState === 'complete' && " +
                "!document.querySelector('video,audio,iframe,frame,object,embed')");
            TrackNativeWork(p.SpaceId,probe);
            var safe=await probe.WaitAsync(p.Lifetime.Token);
            int minutes=BackgroundSleepMinutes?.Invoke() ?? 0;
            if (safe!="true" || p.Navigation!=nav || p.Url!=address ||
                !s.HiddenSince.HasValue || minutes is <1 or >120 ||
                Environment.TickCount64-s.HiddenSince.Value < TimeSpan.FromMinutes(minutes).TotalMilliseconds ||
                !CanSuspendPerformancePage(p)) return;
            var suspend=core.TrySuspendAsync();
            TrackNativeWork(p.SpaceId,suspend);
            bool didSuspend=await suspend.WaitAsync(p.Lifetime.Token);
            if (p.Closed || !ReferenceEquals(p.Core,core)) return;
            s.Slept=didSuspend && core.IsSuspended;
            // Selection or policy may have changed while Chromium was
            // suspending. Resume only this exact controller, never another.
            if (s.Slept && (p==selected || p.View.Visibility!=Visibility.Collapsed ||
                !PerformanceAllowed(p) || p.Navigation!=nav || p.Url!=address || liveDownloads.Count!=0 || core.IsDocumentPlayingAudio ||
                (BackgroundSleepMinutes?.Invoke() ?? 0)<1))
                ResumePerformancePage(p,s);
        }
        catch (OperationCanceledException) when (p.Closed || disposed) { }
        catch (Exception e) when (IsPerformanceFailure(e)) { }
        finally { s.Suspending=false; }
    }

    private async Task CapturePerformancePreviewAsync(Page p,long now)
    {
        if (!PerformanceAllowed(p) || HoverPreviewsEnabled?.Invoke()!=true ||
            CanCapturePerformancePreview?.Invoke()==false || p!=selected || !p.View.IsVisible || p.Loading || p.Error!=null ||
            p.View.ActualWidth<1 || p.View.ActualHeight<1 || p.View.ActualWidth>4096 || p.View.ActualHeight>4096 ||
            p.Core is not {} core || !Uri.TryCreate(p.Url,UriKind.Absolute,out var url) ||
            url.Scheme is not ("http" or "https")) return;
        var s=Performance(p);
        if (s.Capturing || s.Suspending || s.Slept || now<s.NextCapture) return;
        s.Capturing=true;
        s.NextCapture=now+15_000;
        ulong nav=p.Navigation;string address=p.Url;
        // The native operation owns the stream until it finishes, even after
        // the tab closes. Captures stay in memory and never leave the window.
        using var bytes=new MemoryStream();
        try
        {
            if (core.IsSuspended) return;
            var capture=core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,bytes);
            TrackNativeWork(p.SpaceId,capture);
            await capture;
            if (!PerformanceAllowed(p) || HoverPreviewsEnabled?.Invoke()!=true ||
                CanCapturePerformancePreview?.Invoke()==false || p!=selected || !p.View.IsVisible || p.Loading || p.Navigation!=nav ||
                p.Url!=address || bytes.Length is <8 or >16_777_216) return;
            bytes.Position=0;
            var bmp=new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption=BitmapCacheOption.OnLoad;
            if (p.View.ActualHeight>p.View.ActualWidth) bmp.DecodePixelHeight=180;
            else bmp.DecodePixelWidth=320;
            bmp.StreamSource=bytes;
            bmp.EndInit();
            bmp.Freeze();
            s.Preview=bmp;s.PreviewAt=Environment.TickCount64;
            // Bound retained images regardless of how many logical tabs exist.
            foreach (var oldest in performance.Values.Where(v=>v.Preview!=null)
                .OrderByDescending(v=>v.PreviewAt).Skip(24))
            { oldest.Preview=null;oldest.PreviewAt=0; }
        }
        catch (Exception ex) when (IsPerformanceFailure(ex) || ex is IOException or FormatException or ArgumentException) { }
        finally { s.Capturing=false; }
    }

    internal TabPerformanceSnapshot? ReadTabPerformance(string spaceId,string tabId)
    {
        VerifyAccess();
        if (!pages.TryGetValue(tabId,out var p) || p.SpaceId!=spaceId ||
            !PerformanceAllowed(p) || p.Core is not { } core) return null;
        var s=Performance(p);
        long? memory=null;
        bool sleeping=false;
        try
        {
            sleeping=s.Slept && core.IsSuspended;
            // These process IDs come from the actual WebView2 environment.
            // A process may be shared by more than one tab or window. Nowhere
            // do we claim this sum is a tab's private RAM.
            var env=core.Environment;
            var ids=env.GetProcessInfos().Select(r=>r.ProcessId).Distinct().ToArray();
            long total=0;
            if (ids.Length>0)
            {
                foreach(var pid in ids)
                {
                    total=checked(total+ReadWebViewWorkingSet(pid));
                }
                if (total>0 && env.GetProcessInfos().Select(r=>r.ProcessId).Distinct().ToHashSet().SetEquals(ids))
                    memory=total;
            }
        }
        catch(Exception e) when(IsPerformanceFailure(e) || e is ArgumentException or System.ComponentModel.Win32Exception or OverflowException)
        { /* The process may exit while measured; report unavailable instead. */ }
        return new(HoverPreviewsEnabled?.Invoke()==true?s.Preview:null,sleeping,memory);
    }

    private static long ReadWebViewWorkingSet(int pid)
    {
        using var process=Process.GetProcessById(pid);
        if (process.HasExited || !process.ProcessName.Equals("msedgewebview2",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("WebView2 process no longer available.");
        return process.WorkingSet64;
    }

    // Associate a main frame and child frames with renderer PIDs using the
    // environment's native process snapshot. The sum measures these processes,
    // not a per-tab share; two tabs can own the same PID.
    internal async Task<long?> ReadTabRendererWorkingSetAsync(string spaceId,string tabId)
    {
        VerifyAccess();
        if (!pages.TryGetValue(tabId,out var p) || p.SpaceId!=spaceId ||
            !PerformanceAllowed(p) || p.Loading || p.Core is not {} core) return null;
        var state=Performance(p);
        if (state.ReadingRendererMemory) return null;
        state.ReadingRendererMemory=true;
        ulong nav=p.Navigation;
        string url=p.Url;
        try
        {
            uint frameId=core.FrameId;
            if (frameId==0) return null;
            var env=core.Environment;
            var rows=await env.GetProcessExtendedInfosAsync();
            if (!PerformanceAllowed(p) || p.Loading || p.Navigation!=nav || p.Url!=url ||
                !ReferenceEquals(p.Core,core) || core.FrameId!=frameId) return null;
            bool OwnsFrame(CoreWebView2FrameInfo frame)
            {
                int depth=0;
                for (CoreWebView2FrameInfo? current=frame;current!=null&&depth++<64;current=current.ParentFrameInfo)
                    if (current.FrameId==frameId) return true;
                return false;
            }
            var ids=rows.Where(row=>row.ProcessInfo.Kind==CoreWebView2ProcessKind.Renderer &&
                    row.AssociatedFrameInfos.Any(OwnsFrame))
                .Select(row=>row.ProcessInfo.ProcessId).Distinct().ToArray();
            if (ids.Length==0) return null;
            long total=0;
            foreach (int pid in ids) total=checked(total+ReadWebViewWorkingSet(pid));
            var currentIds=env.GetProcessInfos().Where(row=>row.Kind==CoreWebView2ProcessKind.Renderer)
                .Select(row=>row.ProcessId).ToHashSet();
            return total>0 && ids.All(currentIds.Contains) ? total : null;
        }
        catch(Exception e) when(IsPerformanceFailure(e) || e is ArgumentException or System.ComponentModel.Win32Exception or OverflowException)
        { return null; }
        finally { state.ReadingRendererMemory=false; }
    }
}
