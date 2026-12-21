using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Lino.Core.Privacy;
using Lino.Windows.Extensions;
using static Lino.Windows.ToolWindow;

namespace Lino.Windows;

internal static partial class LibraryWindows
{
    private static void RenderControlledExtensions(ToolWindow w,StackPanel panel,MainWindow owner)
    {
        panel.Children.Clear();
        void Hint(string text)
        {
            var label=Label(text,12,muted:true);label.TextWrapping=TextWrapping.Wrap;
            label.Margin=new Thickness(0,4,0,12);panel.Children.Add(label);
        }
        void Heading(string title)
        {
            var label=Label(title,16,true);label.Margin=new Thickness(0,12,0,8);
            AutomationProperties.SetHeadingLevel(label,AutomationHeadingLevel.Level2);panel.Children.Add(label);
        }
        var heading=new StackPanel();
        heading.Children.Add(Label(L("Install a local extension","安装本地扩展"),14,true));
        var sub=Label(L("Manifest V3 ZIP or unpacked directory","Manifest V3 ZIP 或解压目录"),12,muted:true);
        sub.TextWrapping=TextWrapping.Wrap;heading.Children.Add(sub);
        if(owner.ExtensionStore is not { } store){Hint(L("Extensions are unavailable in this window.","此窗口不支持扩展。"));return;}
        var importButtons=new StackPanel{Orientation=Orientation.Horizontal};
        var zip=new Button{Content=L("Import ZIP…","导入 ZIP…"),MinHeight=32,Margin=new Thickness(0,0,5,0)};
        var folder=new Button{Content=L("Load folder…","加载目录…"),MinHeight=32};
        AutomationProperties.SetName(zip,L("Import extension ZIP","导入扩展 ZIP"));
        AutomationProperties.SetName(folder,L("Load unpacked extension directory","加载已解压扩展目录"));
        importButtons.Children.Add(zip);importButtons.Children.Add(folder);
        panel.Children.Add(SettingsCard(heading,importButtons,"Globe"));
        Hint(L("Only install extensions you trust. Local packages are not automatically authenticated, updated or enabled. A Chrome API may not work in WebView2.",
            "仅安装信任的扩展。本地安装包不会自动认证、更新或启用；WebView2 可能不支持某些 Chrome API。"));
        async Task Import(string source)
        {
            importButtons.IsEnabled=false;
            try
            {
                var preview=await store.PreviewInstallAsync(source);
                if(!w.IsVisible)return;
                if(!ConfirmExtensionImport(w,preview))return;
                await store.InstallAsync(source,preview.SourceFingerprint);
            }
            catch(Exception ex) when(MainWindow.ExtensionFailure(ex))
            {
                if(w.IsVisible)MessageBox.Show(w,L("Import failed. Check the manifest, source directory or ZIP; an existing package is never overwritten.","导入失败，请检查 Manifest、目录或 ZIP；不会覆盖已安装扩展。"),
                    L("Extensions","扩展"),MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            finally
            {
                if(w.IsVisible)RenderControlledExtensions(w,panel,owner);
            }
        }
        zip.Click+=async(_,_)=>{
            var chooser=new OpenFileDialog{Filter=L("Chrome extension ZIP (*.zip)|*.zip","Chrome 扩展 ZIP (*.zip)|*.zip"),CheckFileExists=true,Multiselect=false,Title=L("Choose extension ZIP","选择扩展 ZIP")};
            if(chooser.ShowDialog(w)==true)await Import(chooser.FileName);
        };
        folder.Click+=async(_,_)=>{
            var chooser=new OpenFolderDialog{Multiselect=false,Title=L("Choose unpacked extension directory","选择已解压扩展目录")};
            if(chooser.ShowDialog(w)==true)await Import(chooser.FolderName);
        };

        IReadOnlyList<InstalledControlledExtension> packages;
        try{packages=store.GetInstalledExtensions();}
        catch(Exception ex) when(MainWindow.ExtensionFailure(ex))
        {Hint(L("Package verification failed; no unverified extension is shown.","安装包校验失败，不显示未验证的扩展。"));return;}
        Heading(L("Installed extensions","已安装扩展"));
        if(packages.Count==0)Hint(L("No extensions installed.","尚未安装扩展。"));
        var all=packages.ToArray();
        foreach(var package in all)
        {
            var name=string.IsNullOrWhiteSpace(package.Name)?package.PackageId:package.Name;
            var details=new StackPanel();
            var titleRow=new StackPanel{Orientation=Orientation.Horizontal};
            if(MainWindow.ExtensionIcon(package) is { } bitmap)titleRow.Children.Add(new Image{Source=bitmap,Width=20,Height=20,Margin=new Thickness(0,0,8,0)});
            titleRow.Children.Add(Label(name,15,true));
            details.Children.Add(titleRow);
            details.Children.Add(Label($"{package.Version} · Manifest V{package.ManifestVersion}",12,muted:true));
            details.Children.Add(Label(package.ExpectedExtensionId,11,muted:true));

            var pin=new CheckBox{Content=L("Pin to toolbar","固定到工具栏"),IsChecked=owner.IsExtensionPinned(package.PackageId)};
            pin.Click+=(_,_)=>owner.SetExtensionPinned(package.PackageId,pin.IsChecked==true);
            var actions=new StackPanel{Orientation=Orientation.Vertical};
            actions.Children.Add(pin);
            if(owner.CanOpenExtensionOptions(package))
                actions.Children.Add(Button(L("Options","选项"),()=>{w.Close();owner.OpenExtensionOptions(package);}));
            var remove=Button(L("Uninstall…","卸载…"),()=>{});
            remove.IsEnabled=owner.CanRemoveExtension(package.PackageId);
            remove.Click+=async(_,_)=>{
                if(!owner.CanRemoveExtension(package.PackageId))return;
                if(MessageBox.Show(w,L($"Remove {name} from this browser? This deletes the managed package. The original ZIP or folder is not changed.",
                    $"从浏览器卸载 {name}？会删除托管副本，不会更改原始 ZIP 或目录。"),
                    L("Confirm removal","确认卸载"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                remove.IsEnabled=false;
                try{await store.UninstallAsync(package.PackageId);owner.ForgetExtensionPresentation(package.PackageId);}
                catch(Exception ex) when(MainWindow.ExtensionFailure(ex))
                {if(w.IsVisible)MessageBox.Show(w,L("Uninstall blocked. Disable it in every Space, restart and open those Spaces to remove the native profile bindings, then restart before uninstalling.",
                    "卸载受阻。请在所有空间禁用，重启并打开这些空间以清理原生配置，再重启卸载。"),L("Extensions","扩展"),MessageBoxButton.OK,MessageBoxImage.Warning);}
                if(w.IsVisible)RenderControlledExtensions(w,panel,owner);
            };
            actions.Children.Add(remove);
            panel.Children.Add(SettingsCard(details,actions));
            var section=new StackPanel{Margin=new Thickness(10,0,0,12)};
            var permissionText=Label(L("Permissions","权限")+": "+DescribePermissions(package.Permissions.Concat(package.HostPermissions).Concat(package.AdapterPermissions)),12,muted:true);
            permissionText.TextWrapping=TextWrapping.Wrap;
            section.Children.Add(permissionText);
            if(package.Commands.Count>0)
            {
                section.Children.Add(Label(L("Extension shortcuts","扩展快捷键"),13,true));
                foreach(var (defaultChord,command) in package.Commands)
                {
                    var current=owner.CurrentExtensionShortcut(package,command,defaultChord);
                    var row=new StackPanel{Orientation=Orientation.Vertical};
                    row.Children.Add(Label(command,13,true));
                    string status=!package.UsesActionReceipt?L("Not supported by the extension runtime","扩展运行时暂不支持"):
                        current==null?L("Disabled","已禁用"):ShortcutTable.Display(current)+
                            (owner.ExtensionShortcutConflict(current,all)?L("  (conflict; not dispatched)","  （冲突，不会分发）"):"");
                    row.Children.Add(Label(status,12,muted:true));
                    var keys=new StackPanel{Orientation=Orientation.Horizontal};
                    var edit=Button(L("Change…","修改…"),()=>{
                        var chord=CaptureExtensionShortcut(w,owner,package,command,current,all);
                        if(chord==null)return;
                        owner.SetExtensionShortcut(package,command,defaultChord,chord);
                        RenderControlledExtensions(w,panel,owner);
                    });
                    var disable=Button(L("Disable","禁用"),()=>{
                        owner.SetExtensionShortcut(package,command,defaultChord,null);
                        RenderControlledExtensions(w,panel,owner);
                    });
                    var reset=Button(L("Reset","还原"),()=>{
                        owner.SetExtensionShortcut(package,command,defaultChord,null,reset:true);
                        RenderControlledExtensions(w,panel,owner);
                    });
                    keys.Children.Add(edit);keys.Children.Add(disable);keys.Children.Add(reset);
                    keys.IsEnabled=package.UsesActionReceipt;
                    section.Children.Add(SettingsCard(row,keys));
                }
            }

            foreach(var space in owner.SpaceSettingsTargets.ToArray())
            {
                bool wanted=BrowserControlledExtensions.IsEnabled(space.Preferences,package.PackageId);
                bool blocked=BrowserWebRtcPolicy.IsEnabled(space.Preferences);
                var text=new StackPanel();text.Children.Add(Label(space.Name,13,true));
                if(blocked)text.Children.Add(Label(L("WebRTC protection is enabled","已开启 WebRTC 保护"),12,muted:true));
                if(wanted!=owner.IsExtensionActiveSinceStartup(space.Id,package.PackageId))
                    text.Children.Add(Label(L("Restart required","等待重启"),12,muted:true));
                var toggle=new CheckBox{IsChecked=wanted,IsEnabled=owner.CanChangeControlledExtension(space)&&(wanted||!blocked)};
                SwitchStyle(toggle);
                AutomationProperties.SetName(toggle,L($"{name} in {space.Name}",$"{space.Name} 空间的 {name}"));
                toggle.Click+=(_,_)=>{
                    bool enabled=toggle.IsChecked==true;
                    string prompt=enabled?L($"Enable {name} only in {space.Name} after restart? The extension may use its listed permissions.",
                        $"重启后仅在 {space.Name} 启用 {name}？扩展可使用所列权限。"):
                        L($"Disable and remove {name} from {space.Name} after restart? Its extension-local data will be removed. Website sign-ins and bookmarks stay unchanged.",
                        $"重启后在 {space.Name} 禁用并移除 {name}？其中的扩展数据将被移除，网站登录和书签不变。");
                    if(MessageBox.Show(w,prompt,L("Confirm extension change","确认扩展变更"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                    {
                        try{if(!owner.TrySetControlledExtension(space,package.PackageId,enabled))throw new InvalidOperationException();}
                        catch(Exception ex) when(MainWindow.ExtensionFailure(ex))
                        {MessageBox.Show(w,L("Could not save the change; check the Space and package.","无法保存，请检查空间和安装包。"),L("Extensions","扩展"),MessageBoxButton.OK,MessageBoxImage.Warning);}
                    }
                    RenderControlledExtensions(w,panel,owner);
                };
                section.Children.Add(SettingsCard(text,toggle,"Sidebar"));
            }
            panel.Children.Add(section);
        }
        Hint(L("Apply enable/disable changes by closing every Lino window and reopening. Private, temporary and managed windows stay isolated. To restore WebRTC protection, disable extensions, restart, open the Space for cleanup, then restart before enabling protection.",
            "关闭所有 Lino 窗口后重新打开以应用启停变更。隐私、临时及托管窗口保持隔离。恢复 WebRTC 保护前请禁用扩展，重启并打开空间以清理，再重启后开启保护。"));
        Hint(L("Automatic updates and extension stores are not provided. To manually replace an extension, disable it and finish cleanup before uninstalling it, then import the new version.",
            "当前不提供自动更新或扩展商店。手动更换扩展版本时，禁用并完成清理后卸载，再导入新版本。"));
    }

    private static string? CaptureExtensionShortcut(Window owner,MainWindow browser,InstalledControlledExtension package,
        string command,string? existing,IReadOnlyList<InstalledControlledExtension> packages)
    {
        var w=new Window{Owner=owner,Title=L("Change extension shortcut","修改扩展快捷键"),Width=430,
            SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        ToolWindowAppearance.Apply(w);
        var content=new StackPanel{Margin=new Thickness(20)};w.Content=content;
        content.Children.Add(Label(command,16,true));
        var hint=Label(L("Press a supported shortcut. Esc cancels.","按下支持的快捷键，Esc 取消。"),12,muted:true);
        hint.TextWrapping=TextWrapping.Wrap;content.Children.Add(hint);
        var value=Label(existing==null?L("Disabled","已禁用"):ShortcutTable.Display(existing),16);content.Children.Add(Box(value));
        var status=Label("",12,muted:true);status.TextWrapping=TextWrapping.Wrap;content.Children.Add(status);
        string? result=null;
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=Button(L("Cancel","取消"),()=>w.DialogResult=false);
        var save=Button(L("Save","保存"),()=>w.DialogResult=true);save.IsEnabled=false;
        actions.Children.Add(cancel);actions.Children.Add(save);content.Children.Add(actions);
        w.PreviewKeyDown+=(_,e)=>{
            var key=e.Key==Key.System?e.SystemKey:e.Key;
            if(key==Key.Escape){e.Handled=true;w.DialogResult=false;return;}
            if(key==Key.Tab&&Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)return;
            if(key==Key.Enter&&Keyboard.Modifiers==ModifierKeys.None)return;
            if(key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)return;
            e.Handled=true;
            var chord=ShortcutBindings.Encode(key,Keyboard.Modifiers);
            if(chord==null||!browser.CanAssignExtensionShortcut(package,command,chord,packages))
            {result=null;save.IsEnabled=false;status.Text=L("Reserved, conflicting or unsupported shortcut.","快捷键已保留、冲突或不受支持。");return;}
            result=chord;value.Text=ShortcutTable.Display(chord);save.IsEnabled=true;status.Text=L("Press Save to apply.","点击保存后生效。");
        };
        return w.ShowDialog()==true?result:null;
    }

    private static string DescribePermissions(IEnumerable<string> values)
    {
        var entries=values.Distinct(StringComparer.Ordinal).ToArray();
        return entries.Length==0?L("None declared","未声明"):string.Join(", ",entries);
    }

    private static bool ConfirmExtensionImport(Window owner,ExtensionInstallPreview preview)
    {
        var w=new Window{Owner=owner,Title=L("Confirm extension installation","确认扩展安装"),
            Width=Math.Min(570,SystemParameters.WorkArea.Width),Height=Math.Min(590,SystemParameters.WorkArea.Height),
            MinWidth=420,MinHeight=360,ResizeMode=ResizeMode.CanResize,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        ToolWindowAppearance.Apply(w);
        var layout=new DockPanel{LastChildFill=true};
        var header=Label(L("Review permissions","检查权限"),22,true);
        header.Margin=new Thickness(0,0,0,12);DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);
        var content=new StackPanel();
        var name=Label($"{preview.Name}  ·  {preview.Version}",16,true);name.TextWrapping=TextWrapping.Wrap;content.Children.Add(name);
        var id=Label(L("Extension ID: ","扩展 ID：")+ (string.IsNullOrEmpty(preview.ExpectedExtensionId)?L("managed local ID","托管本地 ID"):preview.ExpectedExtensionId),12,muted:true);
        id.TextWrapping=TextWrapping.Wrap;content.Children.Add(id);
        content.Children.Add(Label(L("Requested permissions","请求权限"),14,true));
        foreach(var value in preview.Permissions.Concat(preview.AdapterPermissions).Distinct(StringComparer.Ordinal).DefaultIfEmpty(L("None declared","未声明")))AddValue(value);
        content.Children.Add(Label(L("Requested host access","请求站点访问权限"),14,true));
        foreach(var value in preview.HostPermissions.DefaultIfEmpty(L("None declared","未声明")))AddValue(value);
        var warning=Label(L("Permissions may let this extension read or change pages, browser data or make network requests. Install only if you trust its publisher. This does not verify publisher identity for arbitrary local packages.","这些权限可能允许扩展读取或修改网页、浏览器数据，或发送网络请求。仅安装您信任的发布者所提供的扩展。普通本地安装包不会校验发布者身份。"),13,muted:true);
        warning.TextWrapping=TextWrapping.Wrap;warning.Margin=new Thickness(0,10,0,10);content.Children.Add(warning);

        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=Button(L("Cancel","取消"),()=>w.DialogResult=false);cancel.IsCancel=true;
        var install=Button(L("Install","安装"),()=>w.DialogResult=true);Accent(install);install.Margin=new Thickness(8,0,0,0);
        buttons.Children.Add(cancel);buttons.Children.Add(install);
        buttons.Margin=new Thickness(0,12,0,0);DockPanel.SetDock(buttons,Dock.Bottom);layout.Children.Add(buttons);
        layout.Children.Add(Scroller(content));w.Content=DialogContent(layout);return w.ShowDialog()==true;
        void AddValue(string entry)
        {
            var value=Label(entry,12);value.TextWrapping=TextWrapping.Wrap;
            value.Margin=new Thickness(8,1,0,3);content.Children.Add(value);
        }
    }
}
