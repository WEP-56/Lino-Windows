using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows.Privacy;
using Lino.Windows.Extensions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Windows.Engine;

/// <summary>One live, parented Chromium controller per opened tab. Inactive pages retain their own back stack and renderer.</summary>
public sealed partial class TabSurface : ContentControl, IDisposable
{
    // Freeze this choice for the process: concurrently open windows using a
    // shared WebView2 profile must use matching environment options.
    static readonly CoreWebView2ScrollbarStyle scrollbarStyle = SystemParameters.HighContrast
        ? CoreWebView2ScrollbarStyle.Default : CoreWebView2ScrollbarStyle.FluentOverlay;

    readonly Grid host = new();
    readonly Dictionary<string, Page> pages = new(StringComparer.Ordinal);
    readonly Dictionary<string, Task<CoreWebView2Environment>> environments = new(StringComparer.Ordinal);
    // Profile extension mode remains fixed until browser restart.
    readonly Dictionary<string, SpaceExtensionMode> extensionModes = new(StringComparer.Ordinal);
    enum SpaceExtensionMode { Disabled, WebRtcGuard, ControlledUser, RemoveUser }
    // A removed registration is absent from the store, but peers may still
    // have the extension-capable environment opened for explicit cleanup.
    // Keep its options consistent in every window until process exit.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte> cleanupEnvironments =
        new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<Task>> pendingNativeWork = new(StringComparer.Ordinal);
    Page? selected;
    bool disposed, managedOnly, managedStopping;
    ManagedTemporaryProxySession? managedSession;
    Guid? managedPersistentSpace;

    sealed class Page(string spaceId, string tabId, bool privateMode)
    {
        public readonly string SpaceId = spaceId, TabId = tabId;
        public readonly bool PrivateMode = privateMode;
        public readonly WebView2 View = new();
        public readonly CancellationTokenSource Lifetime = new();
        public Task? Initialization;
        public string Url = "about:blank", Title = "";
        public readonly FindQueryState Find = new();
        public readonly SemaphoreSlim FindGate = new(1,1);
        public string? Error, PendingUrl;
        public IReadOnlyDictionary<string,string> ControlledExtensionIds = new Dictionary<string,string>();
        public string? OptionsPackageId;
        public ulong Navigation;
        public ulong? MediaBlockedNavigation;
        public bool Loading, CanBack, CanForward, Closed, NativeInvalid, Wired, IsPopup;
        public EventHandler<CoreWebView2WebResourceRequestedEventArgs>? ResourceHandler;
        public readonly FaviconReadState Favicon = new();
        public bool ContentExitRequested, ManagedAttachStarted;
        public CoreWebView2? Core => Closed || NativeInvalid || !Wired ? null : View.CoreWebView2;
    }

    public event Action<TabPageState>? PageChanged;
    public event Action<string,string>? NewTabRequested;
    public event Action<string>? PopupCloseRequested;
    public event Action<string,bool>? FullScreenChanged;
    public event Action<string,byte[]>? FaviconChanged;
    public event Action<string,bool,bool>? AudioChanged;
    public event Action<BrowserDownload>? DownloadChanged;
    public Func<string,Key,ModifierKeys,bool>? HandleShortcut { get; set; }

    // WebView2 forwards accelerator PreviewKeyDown/KeyDown through the WPF tree
    // synchronously. The host window must let our own guest handler claim them.
    public bool IsGuestShortcutSource(object? source) => source is WebView2 view && host.Children.Contains(view);

    public bool FocusSelectedPage() => selected is { Core: not null, View.IsVisible: true } page &&
        ((IKeyboardInputSink)page.View).TabInto(new TraversalRequest(FocusNavigationDirection.First));
    public Func<string,Task<string?>>? CreatePopupTabAsync { get; set; }
    public Func<string,string?>? ProxyForSpace { get; set; }
    internal Func<string,string?>? FixedProxyExceptionsForSpace { get; set; }
    internal Action<string,Task>? NativeSpaceWorkStarted { get; set; }
    internal Func<string,bool>? IsSpaceRendererBlocked { get; set; }
    public Func<string,string?>? LanguageForSpace { get; set; }
    public Func<string,string?>? TimeDisplayZoneForSpace { get; set; }
    public Func<string,string,string,bool>? BlockRequest { get; set; }
    public Func<string,string,string,ResourceKind,bool>? TypedBlockRequest { get; set; }
    public Func<string,CoreWebView2TrackingPreventionLevel?>? TrackingLevel { get; set; }
    public Func<string,bool>? PasswordAutosaveForSpace { get; set; }
    public Func<string,bool>? GeneralAutofillForSpace { get; set; }
    public Func<string,bool>? IsEphemeralSpace { get; set; }
    public ControlledExtensionStore? ControlledExtensions { get; set; }
    public Func<string,bool>? UserExtensionsEnabledForSpace { get; set; }
    public Func<string,IReadOnlyCollection<string>>? UserExtensionPackagesForSpace { get; set; }
    private IReadOnlyCollection<string> ExtensionPackageIdsForSpace(string spaceId) =>
        UserExtensionPackagesForSpace?.Invoke(spaceId) ??
        (UserExtensionsEnabledForSpace?.Invoke(spaceId)==true ? [ControlledExtensionStore.PackageId] : []);
    public string? DefaultDownloadDirectory { get; init; }
    string profileRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LinoBrowser", "WebView2");
    public string ProfileRoot { get => profileRoot; init => ConfigureProfileRoot(value); }

    public void ConfigureProfileRoot(string directory)
    {
        if (pages.Count != 0 || environments.Count != 0)
            throw new InvalidOperationException("A live browser surface cannot change its profile root.");
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("An absolute profile folder is required.", nameof(directory));
        profileRoot = Path.GetFullPath(directory);
    }

    internal void RequireManagedTemporarySession()
    {
        VerifyAccess();
        if (disposed || managedOnly || pages.Count!=0 || environments.Count!=0)
            throw new InvalidOperationException("An unused surface is required for a managed Temporary Space.");
        managedOnly=true;
    }

    internal bool TryLatchManagedPersistentSpace(Guid spaceId)
    {
        VerifyAccess();
        if (spaceId==Guid.Empty || disposed || managedOnly || pages.Count!=0 || environments.Count!=0 ||
            pendingNativeWork.Values.Any(tasks=>tasks.Any(task=>!task.IsCompleted))) return false;
        managedPersistentSpace=spaceId;
        managedOnly=true;
        return true;
    }

    internal void InstallManagedPersistentSession(ManagedTemporaryProxySession scope,Guid spaceId,
        ManagedWebViewProfileTarget? fixture=null)
    {
        VerifyAccess();
        bool exact=fixture is null ? scope.OwnsReservedPersistentSpace(spaceId) :
            fixture.FixtureSpaceId==spaceId && scope.OwnsPersistentFixtureTarget(fixture);
        if (disposed || !managedOnly || managedStopping || managedSession!=null ||
            managedPersistentSpace!=spaceId || !exact || !scope.CanNavigate())
            throw new InvalidOperationException("The exact managed persistent Space is not ready.");
        managedSession=scope;
    }

    internal void InstallManagedTemporarySession(ManagedTemporaryProxySession scope)
    {
        VerifyAccess();
        if (disposed || !managedOnly || managedPersistentSpace!=null || managedStopping || managedSession!=null || !scope.CanNavigate())
            throw new InvalidOperationException("The managed Temporary Space is not ready.");
        managedSession=scope;
    }

    // Check native attachment, not HTTP success. InitializeAsync sets Wired
    // only after this exact managed session has attached and verified the core.
    internal bool HasAttachedManagedPersistentTab(Guid spaceId,Guid tabId,ManagedTemporaryProxySession scope)
    {
        VerifyAccess();
        return !disposed && !managedStopping && managedPersistentSpace==spaceId &&
            ReferenceEquals(managedSession,scope) &&
            selected is { ManagedAttachStarted:true, PrivateMode:false, Core:{ BrowserProcessId:>0 } core } page &&
            page.SpaceId==spaceId.ToString() && page.TabId==tabId.ToString() &&
            !core.Profile.IsInPrivateModeEnabled && scope.CanNavigate();
    }

    internal void StopManagedAdmission()
    {
        VerifyAccess();
        if (!managedOnly) return;
        managedStopping=true;
        managedSession?.StopAdmission();
    }

    public TabSurface()
    {
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Content = host;
    }

    // False means setup was not admitted; native setup failures still use PageChanged.
    public async Task<bool> ShowAsync(string spaceId, string tabId, string? url)
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(spaceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(tabId);
        if ((managedPersistentSpace is { } managed && (!Guid.TryParse(spaceId,out var requested) || requested!=managed)) ||
            IsSpaceRendererBlocked?.Invoke(spaceId)==true ||
            managedOnly && (managedStopping || managedSession?.CanNavigate()!=true)) return false;
        if (pages.TryGetValue(tabId, out var page) && page.SpaceId != spaceId)
            throw new InvalidOperationException("A tab cannot share a renderer across Spaces.");
        if (page == null)
        {
            page = new Page(spaceId, tabId, IsEphemeralSpace?.Invoke(spaceId) == true) { PendingUrl = url };
            BindExtensionDocument(page,url);
            ApplyWebsiteLayout(page);
            pages.Add(tabId, page);
            host.Children.Add(page.View);
        }
        if (selected != page)
        {
            if (selected is { } prior)
            {
                _ = ExitContentFullscreenAsync(prior.TabId);
                StopFind(prior);
                SetVisibility(prior, false);
            }
            selected = page;
            SetVisibility(page, true);
        }
        page.Initialization ??= InitializeAsync(page);
        await page.Initialization;
        StartMediaPolling();
        StartPerformancePolling();
        if (selected == page && !page.Closed) Emit(page);
        return true;
    }

    async Task InitializeAsync(Page page)
    {
        try
        {
            CoreWebView2 core;
            if (managedOnly)
            {
                if (page.PrivateMode!=(managedPersistentSpace is null) || managedSession is not { } scope)
                    throw new InvalidOperationException("The exact managed profile mode is unavailable.");
                await WaitUntilLoadedAsync(page.View,page.Lifetime.Token);
                if (page.Closed || managedStopping) return;
                page.ManagedAttachStarted=true;
                // The session owns raw setup even when ReleaseTab removes the
                // tab immediately. Window-wide shutdown leaves disposal to it.
                core=await scope.AttachAsync(page.View,CancellationToken.None);
            }
            else
            {
                var env = await GetEnvironmentAsync(page.SpaceId).WaitAsync(page.Lifetime.Token);
                if (page.Closed) return;
                var options = env.CreateCoreWebView2ControllerOptions();
                options.IsInPrivateModeEnabled = page.PrivateMode;
                var ensure = page.View.EnsureCoreWebView2Async(env, options);
                TrackNativeWork(page.SpaceId, ensure);
                await ensure.WaitAsync(page.Lifetime.Token);
                if (page.Closed) return;
                core=page.View.CoreWebView2;
            }
            if (page.Closed) return;
            // Controller options express the requested profile, not a proof of
            // the profile that was opened. Never wire or navigate a mismatch.
            if (core.Profile.IsInPrivateModeEnabled != page.PrivateMode)
            {
                if (managedOnly) StopManagedAdmission();
                else page.View.Dispose();
                throw new InvalidOperationException("WebView2 opened an unexpected profile mode. Lino cannot start an isolated tab.");
            }
            if (!managedOnly && !page.PrivateMode && TimeDisplayZoneForSpace?.Invoke(page.SpaceId) is { } zone)
            {
                var apply = ApplyPreparedTimeZoneAsync(core,page.SpaceId,zone,page.Lifetime.Token,()=>{
                    if(page.Closed||page.NativeInvalid)return;
                    page.NativeInvalid=true;page.Loading=false;
                    page.Error="Lino could not verify the selected time zone in a child frame. Choose Follow system or reopen the Space.";
                    try{page.View.Dispose();}catch(COMException){}
                    Emit(page);
                });
                TrackNativeWork(page.SpaceId, apply);
                await apply;
                if (page.Closed || IsSpaceRendererBlocked?.Invoke(page.SpaceId)==true) return;
            }
            var mode=extensionModes.GetValueOrDefault(page.SpaceId);
            IReadOnlyDictionary<string,bool>? approvedProtectedInventory=null;
            if (!managedOnly && !page.PrivateMode &&
                (mode is SpaceExtensionMode.ControlledUser or SpaceExtensionMode.RemoveUser ||
                 mode==SpaceExtensionMode.WebRtcGuard&&ControlledExtensions!=null))
            {
                var store=ControlledExtensions ??
                    throw new InvalidOperationException("The selected extension package store is unavailable.");
                // Verify the ordinary-profile inventory before wiring events,
                // navigating to a user URL, or exposing the extension action.
                try
                {
                    IReadOnlyCollection<string> enabled=mode!=SpaceExtensionMode.RemoveUser
                        ? ExtensionPackageIdsForSpace(page.SpaceId) : [];
                    if(mode==SpaceExtensionMode.WebRtcGuard)
                    {
                        var reconcile=store.ReconcileProtectedProfileAsync(core.Profile,enabled,CancellationToken.None);
                        TrackNativeWork(page.SpaceId,reconcile);
                        var verified=await reconcile.WaitAsync(page.Lifetime.Token);
                        page.ControlledExtensionIds=verified.Enabled;
                        approvedProtectedInventory=verified.Inventory;
                    }
                    else
                    {
                        var reconcile=store.ReconcileProfileAsync(core.Profile,enabled,CancellationToken.None);
                        TrackNativeWork(page.SpaceId,reconcile);
                        page.ControlledExtensionIds=await reconcile.WaitAsync(page.Lifetime.Token);
                    }
                    if (page.Closed || IsSpaceRendererBlocked?.Invoke(page.SpaceId)==true) return;
                    if (!page.ControlledExtensionIds.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(enabled))
                        throw new InvalidOperationException("The selected extensions were not verified.");
                }
                catch when (!page.Closed)
                {
                    if(mode==SpaceExtensionMode.WebRtcGuard)WebRtcPolicyVerificationFailed?.Invoke(page.SpaceId);
                    else page.View.Dispose();
                    throw;
                }
            }
            if (!page.PrivateMode && (managedOnly
                ? RestrictNonProxiedWebRtcForSpace?.Invoke(page.SpaceId)==true
                : extensionModes.GetValueOrDefault(page.SpaceId)==SpaceExtensionMode.WebRtcGuard))
            {
                if(managedOnly)throw new InvalidOperationException("The selected WebRTC restriction is only available in ordinary Spaces.");
                var guard=WebRtcProfileExtension.VerifyAsync(core,host,ProfileRoot,
                    work=>TrackNativeWork(page.SpaceId,work),page.Lifetime.Token,approvedProtectedInventory);
                TrackNativeWork(page.SpaceId,guard);
                try { await guard.WaitAsync(page.Lifetime.Token); }
                catch when(!page.Closed)
                {
                    // A failed policy proof revokes every renderer in the same
                    // Space, not only the newly initializing tab.
                    WebRtcPolicyVerificationFailed?.Invoke(page.SpaceId);
                    throw;
                }
                if(page.Closed || IsSpaceRendererBlocked?.Invoke(page.SpaceId)==true)return;
            }
            if (DenyLocalFontAccessForSpace?.Invoke(page.SpaceId)==true)
            {
                var guard=LocalFontPermissionGuard.InstallAsync(core);
                TrackNativeWork(page.SpaceId,guard);
                await guard.WaitAsync(page.Lifetime.Token);
                if (page.Closed || IsSpaceRendererBlocked?.Invoke(page.SpaceId)==true) return;
            }
            if (DefaultDownloadDirectory != null) core.Profile.DefaultDownloadFolderPath = DefaultDownloadDirectory;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            var mediaActions = RegisterMediaActionsAsync(core);
            TrackNativeWork(page.SpaceId, mediaActions);
            await mediaActions.WaitAsync(page.Lifetime.Token);
            if (page.Closed || IsSpaceRendererBlocked?.Invoke(page.SpaceId)==true) return;
            await EnsureScriptletRegistrationAsync(page,core).WaitAsync(page.Lifetime.Token);
            if (page.Closed || page.NativeInvalid || IsSpaceRendererBlocked?.Invoke(page.SpaceId)==true) return;
            ApplyAutofillSettings(page,core);
            ApplyTrackingLevel(page,core);
            if (!managedOnly && !page.PrivateMode &&
                (mode is SpaceExtensionMode.ControlledUser or SpaceExtensionMode.WebRtcGuard))
            {
                await InstallExtensionContextGuardAsync(page,core);
                if(page.Closed || page.NativeInvalid)return;
            }
            Wire(page, core);
            SetVisibility(page, selected == page);
            await LayoutWebsiteBeforeNavigationAsync(page);
            if(page.Closed || page.NativeInvalid || IsSpaceRendererBlocked?.Invoke(page.SpaceId)==true)return;
            page.Wired = true;
            SetVisibility(page, selected == page);
            if (page.PendingUrl is { } url) Navigate(page, url);
            page.PendingUrl = null;
        }
        catch (OperationCanceledException) when (page.Closed) { }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or FormatException or DllNotFoundException or WebView2RuntimeNotFoundException or NotImplementedException or System.Text.Json.JsonException)
        {
            if (page.Closed) return;
            page.NativeInvalid = true;
            page.Loading = false;
            page.Error = ex is WebView2RuntimeNotFoundException
                ? "Microsoft Edge WebView2 Runtime is not installed. Install the Evergreen Runtime and retry."
                : $"Cannot start this tab: {ex.Message}";
            Emit(page);
        }
    }

    internal static async Task WaitUntilLoadedAsync(WebView2 view,CancellationToken token)
    {
        if (view.IsLoaded) return;
        var loaded=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLoaded(object sender,RoutedEventArgs args)=>loaded.TrySetResult();
        view.Loaded+=OnLoaded;
        try { await loaded.Task.WaitAsync(token); }
        finally { view.Loaded-=OnLoaded; }
    }

    SpaceExtensionMode ResolveExtensionMode(string spaceId)
    {
        if (managedOnly || IsEphemeralSpace?.Invoke(spaceId)==true)
            return SpaceExtensionMode.Disabled;
        bool protect=RestrictNonProxiedWebRtcForSpace?.Invoke(spaceId)==true;
        var requestedPackages=ExtensionPackageIdsForSpace(spaceId); bool user=requestedPackages.Count>0;
        string folder=NormalizedPath(SpaceProfileFolder(spaceId));
        bool pendingCleanup=ControlledExtensions?.HasProfileBinding(folder)==true;
        bool cleanupOpen=cleanupEnvironments.ContainsKey(folder);
        if(protect && (user||pendingCleanup) &&
            (ControlledExtensions is not { } guardedStore||!guardedStore.CanProtectWebRtc(folder,requestedPackages)))
            throw new InvalidOperationException("WebRTC protection conflicts with an extension that can change browser policy. Disable and explicitly remove incompatible copies, then restart Lino.");
        // Once a normal Space has opened a user-extension-capable native
        // environment, retain that capability across every window until exit.
        // Disabling the last extension changes inventory, not COM options.
        var requested = protect ? SpaceExtensionMode.WebRtcGuard :
            user || pendingCleanup || cleanupOpen ? SpaceExtensionMode.ControlledUser : SpaceExtensionMode.Disabled;
        if (extensionModes.TryGetValue(spaceId,out var prior) && prior!=requested)
            throw new InvalidOperationException("Extension settings changed. Restart Lino before opening this Space.");
        if(requested==SpaceExtensionMode.ControlledUser)
        {
            if(ControlledExtensions is not { } store || requestedPackages.Any(id=>store.GetInstalledExtension(id)==null))
                throw new InvalidOperationException("The selected extension must be installed and verified before this Space can open.");
            WebRtcProfileExtension.RequireCompatibleConfiguration(userExtensions:true);
            cleanupEnvironments.TryAdd(folder,0);
        }
        extensionModes[spaceId]=requested;
        return requested;
    }

    async Task<CoreWebView2Environment> GetEnvironmentAsync(string spaceId)
    {
        if (managedOnly) throw new InvalidOperationException("A managed Temporary Space cannot use the ordinary browser environment.");
        var extensionMode=ResolveExtensionMode(spaceId);
        if (!environments.TryGetValue(spaceId, out var create))
        {
            var rawProxy = ProxyForSpace?.Invoke(spaceId);
            WebViewIsolation.RequireCompatibleConfiguration(rawProxy != null);
            if(extensionMode==SpaceExtensionMode.WebRtcGuard)
                WebRtcProfileExtension.RequireCompatibleConfiguration();
            // A native default only; site scrollbar CSS still applies.
            var options = new CoreWebView2EnvironmentOptions
            {
                ExclusiveUserDataFolderAccess = false,
                ScrollBarStyle = scrollbarStyle,
                AreBrowserExtensionsEnabled=extensionMode!=SpaceExtensionMode.Disabled
            };
            if (LanguageForSpace?.Invoke(spaceId) is { } language)
                options.Language = language;
            var exceptions=FixedProxyExceptionsForSpace?.Invoke(spaceId);
            if(rawProxy is not null)
                options.AdditionalBrowserArguments=FixedProxyExceptions.BrowserArguments(rawProxy,exceptions);
            else if(exceptions is not null)
                throw new FormatException("Direct exceptions require their original fixed proxy.");
            create = CreatePreparedAsync(rawProxy,exceptions,options);
            environments.Add(spaceId, create);
        }
        try { return await create; }
        catch { if (environments.GetValueOrDefault(spaceId) == create) environments.Remove(spaceId); throw; }

        async Task<CoreWebView2Environment> CreatePreparedAsync(string? route,string? exceptions,CoreWebView2EnvironmentOptions options)
        {
            await PrepareProxyTimeZoneAsync(spaceId,route,exceptions,options);
            return await CreateIsolated(SpaceProfileFolder(spaceId),options);
        }
        async Task<CoreWebView2Environment> CreateIsolated(string folder, CoreWebView2EnvironmentOptions options)
        {
            var createNative = CoreWebView2Environment.CreateAsync(null, folder, options);
            TrackNativeWork(spaceId, createNative);
            var environment = await createNative;
            if (!string.Equals(NormalizedPath(environment.UserDataFolder), NormalizedPath(folder), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("WebView2 opened a different profile path. Lino cannot start an isolated tab.");
            return environment;
        }

    }

    string SpaceProfileFolder(string spaceId)
    {
        // Never use untrusted display names to form a filesystem path.
        var key = Guid.TryParse(spaceId, out var id) ? id.ToString("N") : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(spaceId)));
        return Path.Combine(ProfileRoot,key);
    }

    static string NormalizedPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    internal bool PreventsPeerRetirement(string spaceId)
    {
        VerifyAccess();
        return HasPendingNativeWork(spaceId) || environments.ContainsKey(spaceId) ||
            pages.Values.Any(page=>page.SpaceId==spaceId);
    }

    internal bool HasLiveDownload
    {
        get { VerifyAccess(); return liveDownloads.Count!=0; }
    }

    // Caller holds the profile lease and has checked for work in its peer windows.
    internal BrowserProcessExitWatch? WatchSpaceRendererRetirement(string spaceId, string tabId,
        IReadOnlyDictionary<string,string> ownedUrls)
    {
        VerifyAccess();
        if (disposed || IsSpaceRendererBlocked?.Invoke(spaceId)!=true ||
            HasPendingNativeWork(spaceId) || HasLiveDownload ||
            selected is not { Core: { } core } active || active.SpaceId!=spaceId || active.TabId!=tabId ||
            !environments.TryGetValue(spaceId,out var create) || !create.IsCompletedSuccessfully) return null;

        var environment=core.Environment;
        var pid=core.BrowserProcessId;
        var expected=NormalizedPath(SpaceProfileFolder(spaceId));
        if (pid==0 || !string.Equals(expected,NormalizedPath(create.Result.UserDataFolder),StringComparison.OrdinalIgnoreCase))
            return null;
        var candidates=pages.Values.Where(page=>page.SpaceId==spaceId).ToArray();
        if (candidates.Length!=ownedUrls.Count) return null;
        foreach (var page in candidates)
        {
            if (!ownedUrls.TryGetValue(page.TabId,out var url) ||
                page is not { Core: { } renderer, Loading:false, Error:null, PendingUrl:null, IsPopup:false, PrivateMode:false } ||
                renderer.BrowserProcessId!=pid || renderer.Source!=url || renderer.ContainsFullScreenElement ||
                renderer.IsDocumentPlayingAudio || media.GetValueOrDefault(page)?.Playing==true ||
                !string.Equals(expected,NormalizedPath(renderer.Environment.UserDataFolder),StringComparison.OrdinalIgnoreCase))
                return null;
        }

        var watch=new BrowserProcessExitWatch(environment,pid);
        environments.Remove(spaceId);
        return watch;
    }

    // Page-close cancellation only stops our managed wait. Native completion is
    // independent, so these entries outlive the page and the environment cache.
    internal bool HasPendingNativeWork(string spaceId)
    {
        VerifyAccess();
        return (pendingNativeWork.TryGetValue(spaceId, out var work) && work.Any(task => !task.IsCompleted)) ||
            (environments.TryGetValue(spaceId, out var creation) && !creation.IsCompleted) ||
            pages.Values.Any(page => page.SpaceId == spaceId && page.Initialization is { IsCompleted:false });
    }

    private void TrackNativeWork(string spaceId, Task task)
    {
        NativeSpaceWorkStarted?.Invoke(spaceId,task);
        if (task.IsCompleted) return;
        if (!pendingNativeWork.TryGetValue(spaceId, out var work))
            pendingNativeWork.Add(spaceId, work = []);
        work.Add(task);
        _ = ForgetWhenCompleteAsync();

        async Task ForgetWhenCompleteAsync()
        {
            try { await task; }
            catch (Exception) { /* The original task remains responsible for reporting its failure. */ }
            finally
            {
                work.Remove(task);
                if (work.Count == 0) pendingNativeWork.Remove(spaceId);
            }
        }
    }

    void ApplyTrackingLevel(Page page, CoreWebView2 core)
    {
        if (TrackingLevel?.Invoke(page.SpaceId) is { } level && core.Profile.PreferredTrackingPreventionLevel != level)
            core.Profile.PreferredTrackingPreventionLevel = level;
    }

    void ApplyAutofillSettings(Page page, CoreWebView2 core)
    {
        core.Profile.IsPasswordAutosaveEnabled = !page.PrivateMode && PasswordAutosaveForSpace?.Invoke(page.SpaceId) == true;
        core.Profile.IsGeneralAutofillEnabled = !page.PrivateMode && GeneralAutofillForSpace?.Invoke(page.SpaceId) != false;
    }

    void Wire(Page page, CoreWebView2 core)
    {
        core.NavigationStarting += (_, e) =>
        {
            if (!ScriptletAdmissionCurrent(page)) { e.Cancel=true; return; }
            if (!(IsWebAddress(e.Uri) || CanNavigateOptions(page, e.Uri)) || IsSpaceRendererBlocked?.Invoke(page.SpaceId)==true ||
                managedOnly && (managedStopping || managedSession?.AdmitNavigation(page.View,e.Uri)!=true))
            { e.Cancel = true; return; }
            ApplyAutofillSettings(page,core);
            ApplyTrackingLevel(page,core);
            page.Error = null;
            page.Navigation = e.NavigationId;
            ForgetPerformancePreview(page);
            ForgetMedia(page);
            page.Loading = true;
            page.Find.Reset();
            if (page.Favicon.Reset()) FaviconChanged?.Invoke(page.TabId,[]);
            Emit(page);
        };
        core.DOMContentLoaded += (_,e) => _ = ApplyCosmeticFilter(page,core,e.NavigationId);
        core.NavigationCompleted += (_, e) =>
        {
            if (page.Closed || e.NavigationId != page.Navigation) return;
            page.Loading = false;
            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                page.Error = e.WebErrorStatus.ToString();
            ReadState(page, core);
        };
        core.SourceChanged += (_,_) =>
        {
            if (page.Closed || page.NativeInvalid) return;
            if (page.Url!=core.Source) ForgetPerformancePreview(page);
            ReadState(page,core);
        };
        void ReportAudio(object? sender, object args)
        {
            if (page.Closed) return;
            bool playing = core.IsDocumentPlayingAudio;
            AudioChanged?.Invoke(page.TabId,playing,core.IsMuted);
            if (playing)
                _ = Dispatcher.BeginInvoke(new Action(() => _ = UpdateMediaAsync(page)));
        }
        core.IsDocumentPlayingAudioChanged += ReportAudio;
        core.IsMutedChanged += ReportAudio;
        core.FaviconChanged += (_,_) => LoadFavicon(page,core);
        core.DocumentTitleChanged += (_,_) => ReadState(page,core);
        core.HistoryChanged += (_,_) => ReadState(page,core);
        core.NewWindowRequested += (_, e) => Popup(page,e);
        core.WindowCloseRequested += (_,_) =>
        {
            if (page.IsPopup) _ = Dispatcher.BeginInvoke(new Action(() => { if (!page.Closed) PopupCloseRequested?.Invoke(page.TabId); }));
        };
        core.ContainsFullScreenElementChanged += (_,_) =>
        {
            if (page.Closed || page.NativeInvalid) return;
            var fullscreen = core.ContainsFullScreenElement;
            RefreshWebsiteFullscreenLayout(page,core);
            if (!fullscreen) page.ContentExitRequested = false;
            if (selected == page) FullScreenChanged?.Invoke(page.TabId,fullscreen);
        };
        core.LaunchingExternalUriScheme += (_,e) => e.Cancel = true;
        core.ProcessFailed += (_,e) =>
        {
            if (page.Closed) return;
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                page.NativeInvalid = true;
                environments.Remove(page.SpaceId);
            }
            else if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited) return;
            page.Loading = false;
            ForgetMedia(page);
            page.Error = $"WebView2: {e.ProcessFailedKind}. Reload to retry.";
            ForgetPerformancePreview(page);
            Emit(page);
        };
        page.View.KeyDown += (_,e) =>
        {
            if (!e.Handled && selected == page && HandleShortcut != null)
                e.Handled = HandleShortcut(page.TabId, e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
        };
        page.ResourceHandler = (_,e) =>
        {
            if (page.Closed || e.ResourceContext == CoreWebView2WebResourceContext.Document) return;
            var url = e.Request.Uri;
            var kind = e.ResourceContext switch
            {
                CoreWebView2WebResourceContext.Script => ResourceKind.Script,
                CoreWebView2WebResourceContext.Image => ResourceKind.Image,
                CoreWebView2WebResourceContext.Stylesheet => ResourceKind.Style,
                CoreWebView2WebResourceContext.Media => ResourceKind.Media,
                CoreWebView2WebResourceContext.Font => ResourceKind.Font,
                CoreWebView2WebResourceContext.XmlHttpRequest or CoreWebView2WebResourceContext.Fetch => ResourceKind.Fetch,
                CoreWebView2WebResourceContext.Ping => ResourceKind.Ping,
                _ => ResourceKind.Unknown
            };
            var top = core.Source;
            var blocked = TypedBlockRequest?.Invoke(page.SpaceId, top, url, kind)
                ?? BlockRequest?.Invoke(page.SpaceId, top, url)
                ?? Privacy(page.SpaceId).ShouldBlock(top, url, kind);
            if (blocked) e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "Content-Length: 0\r\nCache-Control: no-store");
        };
        ApplyResourceFilter(page, core);
        core.DownloadStarting += (_,e) => ObserveDownload(page, e.DownloadOperation);
        try
        {
            var find = core.Find;
            void Update(object? sender, object args)
            {
                PublishFind(page,find);
            }
            find.MatchCountChanged += Update;
            find.ActiveMatchIndexChanged += Update;
        }
        catch (NotImplementedException) { /* Older runtimes can still browse. */ }
    }

    async void LoadFavicon(Page page, CoreWebView2 core)
    {
        if (page.Closed || page.NativeInvalid || FaviconChanged == null) return;
        long ticket = 0;
        byte[]? icon = null;
        try
        {
            // This token is never used to make a request or as a cache key across tabs.
            string uri = core.FaviconUri ?? "";
            if (!page.Favicon.TryBegin(uri, out ticket)) return;
            if (uri.Length == 0) icon = [];
            else
            {
                const int maxBytes = 128 * 1024;
                using var src = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
                if (page.Closed || page.NativeInvalid || !page.Favicon.IsCurrent(ticket)) return;
                if (!StringComparer.Ordinal.Equals(uri, core.FaviconUri ?? ""))
                {
                    page.Favicon.Abandon(ticket);
                    return;
                }
                if (src != null)
                {
                    using var output = new MemoryStream();
                    var buffer = new byte[4096];
                    int n;
                    while ((n = src.Read(buffer,0,buffer.Length)) != 0 && output.Length + n <= maxBytes)
                        output.Write(buffer,0,n);
                    if (n == 0 && output.Length > 0) icon = output.ToArray();
                }
            }
        }
        catch (Exception ex) when (ex is COMException or IOException or InvalidOperationException or NotImplementedException) { }
        if (page.Closed || page.NativeInvalid) return;
        if (page.Favicon.Finish(ticket,icon,out bool refresh))
            FaviconChanged?.Invoke(page.TabId,icon ?? []);
        if (refresh && page.Favicon.IsLatest(ticket)) LoadFavicon(page,core);
    }

    static void ApplyResourceFilter(Page page, CoreWebView2 core)
    {
        // NewWindow replaces the native web contents. Register on the assigned target as
        // well as ordinary tabs so subresources in a user-opened window use the same rules.
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested -= page.ResourceHandler;
        core.WebResourceRequested += page.ResourceHandler;
    }

    void SetVisibility(Page page, bool visible)
    {
        if (visible) SetPerformanceVisibility(page,true);
        page.View.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) SetPerformanceVisibility(page,false);
        // Reclaim background caches while keeping JS, audio and the original back stack live.
        try { if (page.Core is { } core) core.MemoryUsageTargetLevel = visible ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low; }
        catch (NotImplementedException) { }
        if (visible) RefreshAwakeScriptlets(page);
    }

    static bool IsWebAddress(string? url) =>
        string.Equals(url, "about:blank", StringComparison.OrdinalIgnoreCase) ||
        (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme is "http" or "https") && !string.IsNullOrEmpty(uri.Host));

    void ReadState(Page page, CoreWebView2 core)
    {
        if (page.Closed || page.NativeInvalid) return;
        page.Url = core.Source;
        page.Title = core.DocumentTitle;
        page.CanBack = core.CanGoBack;
        page.CanForward = core.CanGoForward;
        Emit(page);
    }

    void Emit(Page p) => PageChanged?.Invoke(new(p.TabId,p.SpaceId,p.Url,p.Title,p.CanBack,p.CanForward,p.Loading,p.Error));

    public void ClearSelection()
    {
        if (selected is { } prior)
        {
            _ = ExitContentFullscreenAsync(prior.TabId);
            StopFind(prior);
            SetVisibility(prior, false);
        }
        selected = null;
    }

    public void CloseTab(string tabId)
    {
        if (!pages.Remove(tabId,out var page)) return;
        page.Closed = true;
        performance.Remove(page);
        scriptletRegistrations.Remove(page);
        if (managedOnly) DisposePageView(page);
        MediaTabClosed?.Invoke(page.TabId);
        ForgetMedia(page);
        page.Lifetime.Cancel();
        page.Lifetime.Dispose();
        if (selected == page) selected = null;
        host.Children.Remove(page.View);
        if (!managedOnly) DisposePageView(page);
        if (pages.Count==0) { mediaPoll?.Stop(); performancePoll?.Stop(); }
    }

    private void DisposePageView(Page page)
    {
        if (page.ManagedAttachStarted && managedSession is { } scope)
        {
            // Retirement disposes its owned views after the raw attach settles.
            if (managedStopping || scope.ReleaseTab(page.View)) return;
        }
        page.View.Dispose();
    }

    public void Dispose()
    {
        StopManagedAdmission();
        disposed = true;
        mediaPoll?.Stop();
        performancePoll?.Stop();
        foreach (var id in pages.Keys.ToArray()) CloseTab(id);
        foreach (var id in liveDownloads.Keys.ToArray()) ReleaseDownload(id);
        environments.Clear();
        extensionModes.Clear();
    }
}
