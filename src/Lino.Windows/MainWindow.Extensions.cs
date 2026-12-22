using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.IO;
using Lino.Core;
using Lino.Windows.Extensions;

namespace Lino.Windows;

public partial class MainWindow
{
    private Button? extensionMenuButton;
    private readonly Dictionary<string,Button> extensionButtons = new(StringComparer.Ordinal);
    private IReadOnlyList<InstalledControlledExtension> extensionMetadata = [];
    private bool openingExtension;
    private long extensionMetadataGeneration;
    private Point extensionDragStart;

    private void BindExtensionAction()
    {
        if (Environment.GetEnvironmentVariable("LINO_EXTENSION_TRACE") == "1")
        {
            Surface.ControlledExtensionDiagnostic = TraceExtension;
            Closing += (_, _) => TraceExtension("owner.closing");
            Closed += (_, _) => TraceExtension("owner.closed");
        }
        Surface.ExtensionSidePanelContainer=ExtensionSidePanel;
        Closed+=(_,_)=>Surface.CloseExtensionPanel?.Invoke();
        Surface.OpenExtensionTab = url =>
        {
            if (url.StartsWith("chrome-extension://",StringComparison.Ordinal)) OpenExtensionOptions(url);
            else if (IsWebUrl(url)) OpenUrl(url);
        };
        extensionMenuButton = IconButton("Globe",L("Extensions","扩展"),ShowExtensionMenu);
        Toolbar.IsVisibleChanged += (_,_)=>UpdateExtensionAction();
        if (profile.ControlledExtensions is { } store && session.Spaces.Any(s=>profile.ExtensionPackageIdsAtStartup(s.Id).Count>0))
            _=LoadExtensionMetadataAsync(store);
    }

    private static void TraceExtension(string stage)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(),"Lino-extension-"+Environment.ProcessId+".log"),
                $"{DateTimeOffset.Now:O} {stage}{Environment.NewLine}");
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
    }

    internal static bool ExtensionFailure(Exception e)=>e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or
        System.Text.Json.JsonException or ArgumentException or System.Security.SecurityException or NotSupportedException;

    internal Task RefreshExtensionPresentationAsync()=>profile.ControlledExtensions is {} store&&!ExcludesPublicIntegrations
        ? LoadExtensionMetadataAsync(store):Task.CompletedTask;

    private async Task LoadExtensionMetadataAsync(ControlledExtensionStore store)
    {
        long generation=++extensionMetadataGeneration;
        IReadOnlyList<InstalledControlledExtension> loaded=[];
        try { loaded=await Task.Run(store.GetInstalledExtensions); }
        catch(Exception e) when(ExtensionFailure(e)) { }
        if(generation!=extensionMetadataGeneration)return;
        // Replace captured button metadata when a package has changed.
        foreach(var (id,button) in extensionButtons.ToArray())
        {
            var previous=extensionMetadata.FirstOrDefault(x=>x.PackageId==id);
            var current=loaded.FirstOrDefault(x=>x.PackageId==id);
            if(previous!=null&&current!=null&&previous.Sha256==current.Sha256&&previous.AdaptedSha256==current.AdaptedSha256)continue;
            if(button.Parent is Panel panel)panel.Children.Remove(button);
            extensionButtons.Remove(id);
        }
        extensionMetadata=loaded;
        if(IsLoaded)UpdateExtensionAction();
    }

    private IReadOnlyList<InstalledControlledExtension> ActiveExtensionPackages() =>
        !ready || ExcludesPublicIntegrations || !CanWriteWindowSpace(Space.Id) || profile.IsManagedSpaceReserved(Space.Id)
            ? [] : extensionMetadata.Where(p=>profile.ExtensionPackageIdsAtStartup(Space.Id).Contains(p.PackageId)).ToArray();

    internal static BitmapImage? ExtensionIcon(InstalledControlledExtension package, int size=40)
    {
        if(string.IsNullOrEmpty(package.IconPath))return null;
        try
        {
            var root=Path.GetFullPath(package.AdaptedFolder)+Path.DirectorySeparatorChar;
            var path=Path.GetFullPath(Path.Combine(root,package.IconPath));
            var info=new FileInfo(path);
            if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase)||!info.Exists||info.Length>2*1024*1024||
                (info.Attributes&FileAttributes.ReparsePoint)!=0)return null;
            using var stream=File.OpenRead(path);
            var icon=new BitmapImage();icon.BeginInit();icon.CacheOption=BitmapCacheOption.OnLoad;
            icon.StreamSource=stream;icon.DecodePixelWidth=size;icon.EndInit();icon.Freeze();return icon;
        }
        catch(Exception e) when(ExtensionFailure(e)||e is FormatException) { return null; }
    }

    private static string ExtensionName(InstalledControlledExtension package) =>
        string.IsNullOrWhiteSpace(package.Name)?package.PackageId:package.Name;

    internal bool CanOpenExtensionOptions(InstalledControlledExtension package) =>
        package.OptionsPath is { Length:>0 } && ActiveExtensionPackages().Any(p=>p.PackageId==package.PackageId);

    private static string ExtensionOptionsUrl(InstalledControlledExtension p)=>
        ControlledExtensionPages.Address(p.ExpectedExtensionId,p.OptionsPath??"");

    internal void OpenExtensionOptions(InstalledControlledExtension package)
    {
        if(CanOpenExtensionOptions(package))OpenExtensionOptions(ExtensionOptionsUrl(package));
    }

    private void OpenExtensionOptions(string url)
    {
        if(!ready || ExcludesPublicIntegrations || !CanWriteWindowSpace(Space.Id) ||
            !Surface.CanOpenExtensionOptions(Space.Id.ToString(),url))return;
        var existing=VisibleTabs(Space).FirstOrDefault(t=>t.Url==url);
        if(existing!=null){SelectTab(existing);return;}
        var package=ActiveExtensionPackages().FirstOrDefault(p=>Uri.TryCreate(url,UriKind.Absolute,out var uri)&&uri.Host==p.ExpectedExtensionId);
        if(package==null)return;
        OpenTab(Space,new TabState {Url=url,Title=ExtensionName(package)+" "+L("settings","设置")});
    }

    private bool ExtensionActionAvailable(InstalledControlledExtension package) =>
        !ExcludesPublicIntegrations && Active is { } tab && shownTab==tab.Id &&
        ActiveExtensionPackages().Any(p=>p.PackageId==package.PackageId) &&
        Surface.CanOpenControlledExtension(Space.Id.ToString(),tab.Id.ToString(),package);

    private void ShowExtensionMenu()
    {
        if(extensionMenuButton==null || ExcludesPublicIntegrations)return;
        var menu=new ContextMenu{PlacementTarget=extensionMenuButton,Placement=PlacementMode.Bottom};
        foreach(var package in ActiveExtensionPackages())
        {
            var item=new MenuItem{Header=ExtensionName(package),IsEnabled=ExtensionActionAvailable(package)||CanOpenExtensionOptions(package)};
            if(ExtensionIcon(package,32) is { } icon)item.Icon=new Image{Source=icon,Width=16,Height=16};
            item.Click+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>ActivateExtension(package,extensionMenuButton)));
            menu.Items.Add(item);
            if(package.PopupPath.Length>0&&package.SidePanelPath is {Length:>0})
                AddMenu(menu,"    "+ExtensionName(package)+" "+L("side panel","侧边栏"),()=>OpenExtensionSidePanel(package,extensionMenuButton),ExtensionActionAvailable(package));
            if(CanOpenExtensionOptions(package))
                AddMenu(menu,"    "+ExtensionName(package)+" "+L("options","选项"),()=>OpenExtensionOptions(package));
        }
        if(menu.Items.Count>0)menu.Items.Add(new Separator());
        AddMenu(menu,L("Manage extensions…","管理扩展…"),OpenExtensionSettings);
        menu.IsOpen=true;
    }

    private void OpenExtensionSettings()
    {
        if(ExcludesPublicIntegrations)return;
        settings.SettingsSection="extensions";SaveLibraryPreferences(broadcast:false);OpenSettings();
    }

    private string ExtensionActionLabel(InstalledControlledExtension package)=>
        package.PopupPath.Length>0?L("Open extension popup","打开扩展弹窗"):
        package.SidePanelPath is {Length:>0}?L("Open extension side panel","打开扩展侧边栏"):
        package.HasAction?L("Run extension action","执行扩展操作"):
        L("No available action","无可用操作");

    private void ActivateExtension(InstalledControlledExtension package,FrameworkElement? anchor)
    {
        if(Surface.CloseExtensionPanel is {} close){close();return;}
        if(ExtensionActionAvailable(package))RunExtensionAction(package,null,anchor);
        else OpenExtensionOptions(package);
    }

    private void OpenExtensionSidePanel(InstalledControlledExtension package,FrameworkElement? anchor)
    {
        if(Surface.CloseExtensionPanel is {} close){close();return;}
        if(package.SidePanelPath is {Length:>0}&&ExtensionActionAvailable(package))
            RunExtensionAction(package,null,anchor,sidePanel:true);
    }

    private Button MakeExtensionButton(InstalledControlledExtension package)
    {
        Button? button=null;
        button=IconButton("Globe",ExtensionName(package),()=>ActivateExtension(package,button));
        if(ExtensionIcon(package) is { } icon)button.Content=new Image{Source=icon,Width=20,Height=20};
        button.PreviewMouseLeftButtonDown+=(_,e)=>{e.Handled=openingExtension&&Surface.CloseExtensionPanel==null;extensionDragStart=e.GetPosition(button);};
        button.PreviewMouseMove+=(_,e)=>{
            if(openingExtension||e.LeftButton!=MouseButtonState.Pressed)return;
            var pos=e.GetPosition(button);
            if(Math.Abs(pos.X-extensionDragStart.X)>SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(pos.Y-extensionDragStart.Y)>SystemParameters.MinimumVerticalDragDistance)
                DragDrop.DoDragDrop(button,new DataObject("LinoExtensionPin",package.PackageId),DragDropEffects.Move);
        };
        button.AllowDrop=true;
        button.DragOver+=(_,e)=>{e.Effects=e.Data.GetDataPresent("LinoExtensionPin")?DragDropEffects.Move:DragDropEffects.None;e.Handled=true;};
        button.Drop+=(_,e)=>{
            if(e.Data.GetData("LinoExtensionPin") is string source && source!=package.PackageId)
                ReorderExtensionPin(source,package.PackageId);
            e.Handled=true;
        };
        var menu=new ContextMenu();
        if(package.SidePanelPath is {Length:>0})
            AddMenu(menu,L("Open extension side panel","打开扩展侧边栏"),()=>OpenExtensionSidePanel(package,button));
        AddMenu(menu,L("Extension options","扩展选项"),()=>OpenExtensionOptions(package),package.OptionsPath is {Length:>0});
        AddMenu(menu,L("Unpin extension","取消固定"),()=>SetExtensionPinned(package.PackageId,false));
        button.ContextMenu=menu;
        return button;
    }

    private void UpdateExtensionAction()
    {
        if(extensionMenuButton==null)return;
        var packages=ActiveExtensionPackages();
        StackPanel? slot=ExcludesPublicIntegrations?null:DockedAddressVisible||Toolbar.IsVisible?ToolbarActions:RailHeaderRight;
        var pins=(settings.ExtensionPinnedPackages??[]).Distinct(StringComparer.Ordinal)
            .Select(id=>packages.FirstOrDefault(p=>p.PackageId==id)).OfType<InstalledControlledExtension>().ToArray();
        if(slot==null) pins=[];
        var visible=new HashSet<string>(pins.Select(p=>p.PackageId),StringComparer.Ordinal);
        foreach(var (id,button) in extensionButtons.ToArray())
        {
            if(!visible.Contains(id)){if(button.Parent is Panel old)old.Children.Remove(button);extensionButtons.Remove(id);}
        }
        for(int i=0;i<pins.Length;i++)
        {
            var package=pins[i];
            if(!extensionButtons.TryGetValue(package.PackageId,out var button))
                extensionButtons[package.PackageId]=button=MakeExtensionButton(package);
            button.ToolTip=ExtensionActionAvailable(package)?ExtensionName(package)+" · "+ExtensionActionLabel(package):CanOpenExtensionOptions(package)?
                ExtensionName(package)+" "+L("settings","设置"):ExtensionName(package)+" · "+L("No available action","无可用操作");
            PlaceExtensionControl(slot,button,i);
        }
        PlaceExtensionControl(slot,extensionMenuButton,pins.Length);
    }

    private static void PlaceExtensionControl(StackPanel? slot, Button button,int index)
    {
        if(button.Parent==slot && slot!=null && slot.Children.IndexOf(button)==index)return;
        if(button.Parent is Panel old)old.Children.Remove(button);
        if(slot!=null)slot.Children.Insert(Math.Min(index,slot.Children.Count),button);
    }

    private void ReorderExtensionPin(string from,string to)
    {
        if(ExcludesPublicIntegrations)return;
        var pins=settings.ExtensionPinnedPackages??=[];
        int i=pins.IndexOf(from),j=pins.IndexOf(to);
        if(i<0||j<0||i==j)return;
        pins.RemoveAt(i);pins.Insert(Math.Min(j,pins.Count),from);SaveSettings();
        UpdateExtensionAction();
    }

    internal bool IsExtensionPinned(string id)=>(settings.ExtensionPinnedPackages??[]).Contains(id,StringComparer.Ordinal);
    internal void SetExtensionPinned(string id,bool pinned)
    {
        if(ExcludesPublicIntegrations || !ready)return;
        var pins=settings.ExtensionPinnedPackages??=[];
        pins.RemoveAll(p=>p==id);
        if(pinned)pins.Add(id);
        SaveSettings();
        UpdateExtensionAction();
    }

    internal void ForgetExtensionPresentation(string id)
    {
        if(ExcludesPublicIntegrations||!ready)return;
        settings.ExtensionPinnedPackages?.RemoveAll(p=>p==id);
        if(settings.ExtensionShortcutOverrides is {} values)
            foreach(var key in values.Keys.Where(x=>x.StartsWith(id+":",StringComparison.Ordinal)).ToArray())
                values.Remove(key);
        SaveSettings();
        UpdateExtensionAction();
    }

    private sealed record ExtensionShortcut(InstalledControlledExtension Package,string Chord,string Command);
    private static string ExtensionShortcutKey(string packageId,string command)=>packageId+":"+command;
    internal string? CurrentExtensionShortcut(InstalledControlledExtension package,string command,string defaultChord)
    {
        var key=ExtensionShortcutKey(package.PackageId,command);
        return (settings.ExtensionShortcutOverrides??[]).TryGetValue(key,out var value)
            ? (value=="disabled"?null:value) : defaultChord;
    }

    private IEnumerable<ExtensionShortcut> ExtensionShortcuts(IEnumerable<InstalledControlledExtension> packages)=>
        packages.Where(p=>p.UsesActionReceipt).SelectMany(p=>p.Commands.Select(c=>
            new ExtensionShortcut(p,CurrentExtensionShortcut(p,c.Value,c.Key)??"",c.Value))).Where(c=>c.Chord.Length>0);

    private bool BrowserShortcutConflict(string chord)=>
        ShortcutTable.Commands.Any(c=>c.Default==chord||c.Aliases.Contains(chord)||
            ShortcutTable.Current(settings.ShortcutOverrides,c)==chord) ||
        !ShortcutTable.TryAssign(settings.ShortcutOverrides,new ShortcutCommand("__extension","","",""),chord,out _);

    internal bool ExtensionShortcutConflict(string chord,IEnumerable<InstalledControlledExtension> packages)=>
        BrowserShortcutConflict(chord)||ExtensionShortcuts(packages).Count(c=>c.Chord.Equals(chord,StringComparison.OrdinalIgnoreCase))>1;

    internal bool CanAssignExtensionShortcut(InstalledControlledExtension package,string command,string chord,IEnumerable<InstalledControlledExtension> packages)=>
        package.UsesActionReceipt && package.Commands.Values.Contains(command) &&
        !BrowserShortcutConflict(chord)&&!ExtensionShortcuts(packages).Any(x=>
            (x.Package.PackageId!=package.PackageId||x.Command!=command)&&x.Chord.Equals(chord,StringComparison.OrdinalIgnoreCase));

    internal void SetExtensionShortcut(InstalledControlledExtension package,string command,string defaultChord,string? chord,bool reset=false)
    {
        if(ExcludesPublicIntegrations||!ready||!package.UsesActionReceipt||!package.Commands.Values.Contains(command))return;
        var overrides=settings.ExtensionShortcutOverrides??=[];
        string key=ExtensionShortcutKey(package.PackageId,command);
        if(reset||chord==defaultChord)overrides.Remove(key);
        else overrides[key]=chord??"disabled";
        SaveSettings();
    }

    private Action? ExtensionShortcutAction(string chord)
    {
        var matches=ExtensionShortcuts(ActiveExtensionPackages()).Where(c=>c.Chord.Equals(chord,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(matches.Length!=1||BrowserShortcutConflict(chord)||!ExtensionActionAvailable(matches[0].Package))return null;
        var hit=matches[0];
        return ()=>RunExtensionAction(hit.Package,hit.Command=="_execute_action"?null:hit.Command,extensionButtons.GetValueOrDefault(hit.Package.PackageId)??extensionMenuButton);
    }

    private async void RunExtensionAction(InstalledControlledExtension candidate,string? command,FrameworkElement? anchor,bool sidePanel=false)
    {
        if(openingExtension||Active is not { } tab||!ExtensionActionAvailable(candidate)||Surface.ControlledExtensions is not { } store)return;
        openingExtension=true;
        try
        {
            var space=Space.Id;var target=Surface.ExtensionTarget;
            InstalledControlledExtension? package=null;
            try {package=await Task.Run(()=>store.GetInstalledExtension(candidate.PackageId));}
            catch(Exception e) when(ExtensionFailure(e)) { }
            if(!IsLoaded||!IsActive||Active!=tab||Space.Id!=space||target!=Surface.ExtensionTarget)return;
            Surface.ExtensionAnchor=anchor;
            if(package!=null&&package.Sha256==candidate.Sha256&&
                (sidePanel?await Surface.RunControlledSidePanelAsync(this,space.ToString(),tab.Id.ToString(),package):
                    await Surface.RunControlledActionAsync(this,space.ToString(),tab.Id.ToString(),package,command)))return;
            if(IsLoaded&&IsActive&&Active==tab&&Space.Id==space)
                MessageBox.Show(this,command!=null?L("Could not run this extension command.","无法执行扩展命令。"):
                    L("Could not verify the extension or active page.","无法验证扩展或当前网页。"),
                    ExtensionName(candidate),MessageBoxButton.OK,MessageBoxImage.Information);
        }
        finally {openingExtension=false;}
    }
}
