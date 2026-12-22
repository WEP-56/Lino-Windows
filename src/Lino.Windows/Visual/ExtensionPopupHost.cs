using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lino.Windows.Extensions;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Windows.Visual;

// The panel is a second controller in the selected tab's viewport. It has
// no Window, independent activation, or lifetime beyond the page action.
internal static class ExtensionPopupHost
{
    // WPF Panel.ZIndex does not order sibling native WebView2 HWNDs.
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    internal static async Task<bool> ShowVerifiedAsync(Window owner, Grid host, FrameworkElement? anchor, WebView2 page, CoreWebView2 target,
        InstalledControlledExtension package,string marker,string source,long after,Func<bool> current,
        CancellationToken lifetime, Action<string> stage, string? commandName, Action<string> openTab,
        string? requestedPath=null,bool sidePanel=false,Action<Action?>? registerClose=null)
    {
        string id=package.ExpectedExtensionId,path=requestedPath??ControlledExtensionShim.ActionViewPath(package);
        if (!current() || id.Length != 32 || id.Any(c => c < 'a' || c > 'p') ||
            !package.UsesActionReceipt || string.IsNullOrWhiteSpace(path) || target.Profile.IsInPrivateModeEnabled)
        { stage("popup.target-invalid"); return false; }
        string address=ControlledExtensionPages.Address(id,path);
        string nonce = Guid.NewGuid().ToString("N");
        var view = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8), MaxWidth = 400, MaxHeight = 570, IsEnabled = false
        };
        // A shortcut only needs a verified extension context. Never take focus
        // from the web page or display an interactive popup for this path.
        if (commandName != null) view.Visibility = Visibility.Hidden;
        double contentHeight = view.MaxHeight;
        void Resize(object? sender, SizeChangedEventArgs? e)
        {
            double right = 8;
            if (anchor is { IsVisible: true })
            {
                var edge = host.PointFromScreen(anchor.PointToScreen(new Point(anchor.ActualWidth, 0))).X;
                right = Math.Clamp(host.ActualWidth - edge, 8, Math.Max(8, host.ActualWidth - view.MaxWidth - 8));
            }
            view.Margin = new Thickness(8, 8, right, 8);
            view.Width = Math.Max(0, host.ActualWidth - 16);
            view.Height = Math.Min(contentHeight, Math.Max(0, host.ActualHeight - 16));
        }
        if(!sidePanel)Resize(null, null);
        var closed = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool generic=package.PackageId!=ControlledExtensionStore.PackageId;
        CoreWebView2? popupCore=null;
        bool Ended() => closed.Task.IsCompleted || lifetime.IsCancellationRequested;
        void SendAdmission(bool allowed)
        {
            if(!generic || popupCore==null)return;
            try { popupCore.PostWebMessageAsJson(JsonSerializer.Serialize(new {nonce,kind=allowed?"lino-host-admitted":"lino-host-revoked"})); }
            catch(Exception ex) when(ex is COMException or InvalidOperationException) { }
        }
        void ClosePopup(string? url=null)
        {
            if(!closed.TrySetResult(url))return;
            if(owner.Dispatcher.CheckAccess())SendAdmission(false);
            else if(!owner.Dispatcher.HasShutdownStarted)owner.Dispatcher.BeginInvoke(new Action(()=>SendAdmission(false)));
        }
        void Dismiss(object? sender, EventArgs e) => ClosePopup();
        void Outside(object sender, MouseButtonEventArgs e)
        {
            if (!view.IsMouseOver) Dismiss(sender, e);
        }
        void Escape(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Dismiss(sender, e);
        }
        void RequestTab(string url,bool nativeUserInitiated=false)
        {
            if (view.IsEnabled && !Ended() && current() &&
                (ControlledExtensionPages.IsTabTarget(url,package) ||
                 nativeUserInitiated && ControlledExtensionPages.OwnedDocumentAddress(url,package)!=null))
                ClosePopup(url);
        }
        using var cancellation = lifetime.Register(() => ClosePopup());
        int verifiedTab = -1;
        var command = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var proof = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ExtensionSidePanelHost? panelHost=null;
        if(!sidePanel)host.SizeChanged += Resize;
        owner.Deactivated += Dismiss;
        if(!sidePanel)owner.PreviewMouseDown += Outside;
        owner.PreviewKeyDown += Escape;
        page.IsVisibleChanged += VisibilityChanged;
        void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) { if (!page.IsVisible) ClosePopup(); }
        if(!sidePanel)page.GotFocus += Dismiss;
        target.SourceChanged += Dismiss;
        target.NavigationStarting += Dismiss;
        try
        {
            stage("popup.show");
            if(sidePanel)
            {
                panelHost=new ExtensionSidePanelHost(host,view,package,()=>ClosePopup());

                stage("sidepanel.show");
            }
            else host.Children.Add(view);
            registerClose?.Invoke(()=>ClosePopup());
            var options = target.Environment.CreateCoreWebView2ControllerOptions();
            options.ProfileName = target.Profile.ProfileName;
            options.IsInPrivateModeEnabled = false;
            await view.EnsureCoreWebView2Async(target.Environment, options)
                .WaitAsync(TimeSpan.FromSeconds(5), lifetime);
            if (Ended() || !current()) { stage("popup.closed-or-target-changed"); return false; }
            var core = view.CoreWebView2; popupCore=core;
            if (!StringComparer.OrdinalIgnoreCase.Equals(core.Environment.UserDataFolder,target.Environment.UserDataFolder) ||
                !StringComparer.OrdinalIgnoreCase.Equals(core.Profile.ProfilePath,target.Profile.ProfilePath) ||
                core.Profile.ProfileName != target.Profile.ProfileName || core.Profile.IsInPrivateModeEnabled || core.BrowserProcessId!=target.BrowserProcessId)
                { stage("popup.profile-mismatch"); return false; }
            stage("popup.profile-verified");
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsWebMessageEnabled = true;
            core.Settings.AreHostObjectsAllowed = false;
            core.WindowCloseRequested += (_, _) => ClosePopup();
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (e.IsUserInitiated && core.Source == address) RequestTab(e.Uri,nativeUserInitiated:true);
            };
            core.NavigationStarting += (_, e) =>
            {
                if (!current() || e.Uri != address) { e.Cancel = true; stage("popup.navigation-rejected"); }
            };
            core.NavigationCompleted += (_,e) => { if (!e.IsSuccess) { stage("popup.navigation-failed"); proof.TrySetResult(false); } else stage("popup.navigation-complete"); };
            core.WebMessageReceived += (_, e) =>
            {
                if (Ended() || !current() || e.Source != address) { stage("popup.message-rejected"); return; }
                try
                {
                    using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                    var message = doc.RootElement;
                    if (message.GetProperty("nonce").GetString() != nonce) return;
                    string? kind = message.GetProperty("kind").GetString();
                    if (kind == "lino-command-result" && commandName != null && verifiedTab >= 0)
                    {
                        stage(message.TryGetProperty("stale", out var stale) && stale.GetBoolean() ? "command.stale-worker" :
                            message.GetProperty("ok").GetBoolean() ? "command.completed" : "command.rejected");
                        command.TrySetResult(message.GetProperty("ok").GetBoolean());
                        return;
                    }
                    if (kind == "lino-dismiss-popup" && view.IsEnabled)
                    {
                        stage("popup.dismiss-requested");
                        ClosePopup();
                        return;
                    }
                    if (!sidePanel && kind == "lino-popup-size" && message.GetProperty("height").TryGetInt32(out var height))
                    {
                        contentHeight = Math.Clamp(height, 260, view.MaxHeight);
                        if(!sidePanel)Resize(null, null);
                    }
                    if (kind == "lino-open-tab" && message.GetProperty("url").GetString() is { } url)
                        RequestTab(url);
                    if (kind == "lino-extension-proof" &&
                        message.GetProperty("url").GetString() == source &&
                        message.GetProperty("id").TryGetInt32(out int nativeId) && nativeId >= 0 &&
                        message.GetProperty("stamp").TryGetInt64(out long stamp) &&
                        stamp >= after && stamp <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                        { verifiedTab = nativeId; stage("popup.proof-received"); proof.TrySetResult(true); }
                }
                catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
            };
            await core.AddScriptToExecuteOnDocumentCreatedAsync(ControlledExtensionShim.PopupScript(marker,source,after,nonce,package,path))
                .WaitAsync(TimeSpan.FromSeconds(3), lifetime);
            if (Ended() || !current()) { stage("popup.closed-or-target-changed"); return false; }
            stage("popup.navigate");
            core.Navigate(address);
            var finished = await Task.WhenAny(proof.Task, closed.Task, Task.Delay(TimeSpan.FromSeconds(4),lifetime));
            if (finished != proof.Task || !await proof.Task || Ended() || !current()) { stage("popup.proof-incomplete"); return false; }
            if (commandName != null)
            {
                SendAdmission(true);
                stage("command.dispatch");
                await core.ExecuteScriptAsync(ControlledExtensionShim.DispatchCommand(commandName, nonce))
                    .WaitAsync(TimeSpan.FromSeconds(2), lifetime);
                var result = await Task.WhenAny(command.Task, closed.Task, Task.Delay(TimeSpan.FromSeconds(5), lifetime));
                bool sent = result == command.Task && await command.Task;
                stage(sent ? "command.accepted" : result == closed.Task ? "command.dismissed" :
                    result == command.Task ? "command.failed" : "command.timeout");
                return sent;
            }
            const uint noMoveSizeOrActivate = 0x0002 | 0x0001 | 0x0010;
            if (!sidePanel && !SetWindowPos(view.Handle, IntPtr.Zero, 0, 0, 0, 0, noMoveSizeOrActivate)) return false;
            if(sidePanel)stage("sidepanel.verified");
            stage("popup.verified");
            view.IsEnabled = true;
            SendAdmission(true);
            view.Focus();
            if (await closed.Task is { } url && current()) openTab(url);
            return true;
        }
        finally
        {
            SendAdmission(false); popupCore=null;
            host.SizeChanged -= Resize;
            owner.Deactivated -= Dismiss;
            owner.PreviewMouseDown -= Outside;
            owner.PreviewKeyDown -= Escape;
            page.IsVisibleChanged -= VisibilityChanged;
            page.GotFocus -= Dismiss;
            // Cancellation is also used for hot disable; the original page can
            // still be alive, so never skip native unsubscription on that basis.
            try { target.SourceChanged -= Dismiss; }
            catch(Exception e) when(e is COMException or InvalidOperationException) { }
            try { target.NavigationStarting -= Dismiss; }
            catch(Exception e) when(e is COMException or InvalidOperationException) { }
            // Let native input and WebMessageReceived callbacks unwind before
            // destroying the focused child controller.
            if (!owner.Dispatcher.HasShutdownStarted&&!owner.Dispatcher.HasShutdownFinished)
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            if (view.IsKeyboardFocusWithin && current()) page.Focus();
            registerClose?.Invoke(null);
            if(sidePanel)
            {
                panelHost?.Dispose();
                stage("sidepanel.disposed");
            }
            else host.Children.Remove(view);
            view.Dispose();
            stage("popup.disposed");
        }
    }
}
