using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Core;
using Lino.Windows.Privacy;
using Microsoft.Win32;

namespace Lino.Windows;

public partial class MainWindow
{
    // Normal browser only. The captured Space is the one explicitly displayed
    // in Passwords settings; never retarget this dialog to a different Space.
    internal void OpenLocalPasswordVault(Window owner,SpaceState target,Func<Window,string?>? fixturePicker=null,Func<Window,string?>? fixtureExportPicker=null)
    {
        if(ExcludesPublicIntegrations || !ready || !session.Spaces.Contains(target) || Space.Id!=target.Id)return;
        profile.Flush(); // Make the exact Space durable before its FK-protected vault can change.
        bool Current()=>ready && !ExcludesPublicIntegrations && profile.IsCurrentForManagedStartup &&
            session.Spaces.Contains(target) && Space.Id==target.Id && !profile.IsSpaceRendererBlocked(target.Id);
        if(!Current())return;
        var vault=new LocalPasswordVault(store,target.Id);
        PasswordVaultDialog.Show(owner,vault,target.Name,Current,fixturePicker,fixtureExportPicker,Fill);

        Task<bool> Fill(Window dialog,VaultListing entry,Func<bool> confirm)
        {
            if(!Current() || !dialog.IsActive || Active is not { } tab || entry.Space!=target.Id)return Task.FromResult(false);
            return Surface.FillLocalVaultAsync(target.Id.ToString(),tab.Id.ToString(),entry.Origin,entry.Username,
                ()=>Current() && dialog.IsActive && ReferenceEquals(Active,tab),confirm,()=>vault.Reveal(entry));
        }
    }
}

internal static class PasswordVaultDialog
{
    static string L(string en,string zh)=>MainWindow.L(en,zh);
    sealed record Choice(VaultListing Entry,string Caption)
    {
        public override string ToString()=>"(credential selection)";
    }

    internal static void Show(Window owner,LocalPasswordVault vault,string spaceName,Func<bool> current,Func<Window,string?>? fixturePicker,Func<Window,string?>? fixtureExportPicker,Func<Window,VaultListing,Func<bool>,Task<bool>>? fillPage=null)
    {
        // The test host supplies only a synthetic file-picker result. It must
        // not bypass the real import preview, confirmation, or storage path.
        if((fixturePicker!=null || fixtureExportPicker!=null) && (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"))
            throw new InvalidOperationException("Fixture picker requires a hosted test.");
        var dialog=new Window {
            Owner=owner, Title=L("Local password vault","本地密码保管库"), ShowInTaskbar=false,
            Width=Math.Min(640,SystemParameters.WorkArea.Width),Height=Math.Min(540,SystemParameters.WorkArea.Height),
            MinWidth=390,MinHeight=320,WindowStartupLocation=WindowStartupLocation.CenterOwner
        };
        ToolWindowAppearance.Apply(dialog);
        AutomationProperties.SetAutomationId(dialog,"LocalPasswordVault");
        var body=new DockPanel {Margin=new Thickness(20)};
        var header=new StackPanel {Margin=new Thickness(0,0,0,12)};
        header.Children.Add(ToolWindow.Label(L("Local password vault","本地密码保管库"),22,true));
        header.Children.Add(ToolWindow.Label(spaceName,14,true));
        var description=ToolWindow.Label(L("Stored only for this Space and encrypted for your current Windows account. Vault entries are separate from browser-saved passwords; no automatic filling. CSV export is manual and unencrypted.",
            "仅属于当前空间，由当前 Windows 帐户加密保护。保管库记录独立于浏览器保存的密码，不会自动填充。CSV 导出仅手动执行，且为明文。"),12,muted:true);
        description.TextWrapping=TextWrapping.Wrap;header.Children.Add(description);
        DockPanel.SetDock(header,Dock.Top);body.Children.Add(header);
        var footer=new StackPanel {Margin=new Thickness(0,12,0,0)};
        var notice=ToolWindow.Label("",12,muted:true);
        notice.TextWrapping=TextWrapping.Wrap;footer.Children.Add(notice);
        var buttons=new WrapPanel {HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        footer.Children.Add(buttons);
        DockPanel.SetDock(footer,Dock.Bottom);body.Children.Add(footer);
        var list=new ListBox {DisplayMemberPath=nameof(Choice.Caption),HorizontalContentAlignment=HorizontalAlignment.Stretch};
        AutomationProperties.SetAutomationId(list,"VaultEntries");
        AutomationProperties.SetName(list,L("Local vault credentials","本地保管库凭据"));
        body.Children.Add(list);
        Button add=null!, edit=null!, import=null!, export=null!, reveal=null!, delete=null!, fill=null!;
        bool filling=false;
        add=ToolWindow.Button(L("Add…","添加…"),()=>EditRecord(false));
        edit=ToolWindow.CompactAction("✎",L("Edit…","编辑…"),()=>EditRecord(true));
        import=ToolWindow.Button(L("Import CSV…","导入 CSV…"),Import);
        export=ToolWindow.Button(L("Export Space CSV…","导出空间 CSV…"),Export);
        reveal=ToolWindow.Button(L("Reveal password…","显示密码…"),Reveal);
        delete=ToolWindow.CompactAction("−",L("Delete…","删除…"),Delete);
        fill=ToolWindow.Button(L("Fill current page…","填充当前网页…"),()=>_ = Fill());
        AutomationProperties.SetAutomationId(fill,"VaultFillCurrentPage");
        var close=ToolWindow.Button(L("Close","关闭"),()=>dialog.DialogResult=false);close.IsCancel=true;
        AutomationProperties.SetAutomationId(add,"VaultAdd");
        AutomationProperties.SetAutomationId(edit,"VaultEdit");
        AutomationProperties.SetAutomationId(import,"VaultImportCsv");
        AutomationProperties.SetAutomationId(export,"VaultExportCsv");
        AutomationProperties.SetAutomationId(reveal,"VaultReveal");
        AutomationProperties.SetAutomationId(delete,"VaultDelete");
        AutomationProperties.SetAutomationId(close,"VaultClose");
        foreach(var button in new[]{add,edit,import,export,reveal,fill,delete,close})
        {
            button.Margin=new Thickness(4,2,0,2);
            buttons.Children.Add(button);
        }
        list.SelectionChanged+=(_,_)=>Selection();
        dialog.Content=body;
        Refresh();
        dialog.ShowDialog();

        void Selection()
        {
            bool enabled=current() && !filling && list.SelectedItem is Choice;
            fill.IsEnabled=enabled && fillPage!=null;
            edit.IsEnabled=reveal.IsEnabled=delete.IsEnabled=enabled;
            export.IsEnabled=current() && list.Items.Count>0;
        }

        void Refresh()
        {
            try
            {
                if(!current())throw new InvalidOperationException();
                var entries=vault.List();
                list.ItemsSource=entries.Select(item=>new Choice(item,item.Origin+"    "+DisplayUsername(item.Username))).ToArray();
                notice.Text=entries.Count==0?L("No vault credentials.","尚无保管库凭据。"):
                    L($"{entries.Count} protected entries",$"{entries.Count} 条受保护的记录");
                add.IsEnabled=import.IsEnabled=true;
            }
            catch(Exception error) when(IsVaultError(error))
            {
                list.ItemsSource=null;
                add.IsEnabled=import.IsEnabled=false;
                notice.Text=L("This Space or its protected vault is unavailable. No changes were made.",
                    "当前空间或其加密保管库不可用，未修改任何数据。");
            }
            Selection();
        }

        void EditRecord(bool selected)
        {
            if(!current())return;
            var picked=list.SelectedItem as Choice;
            if(selected && picked==null)return;
            try
            {
                var draft=vault.BeginRecordEdit(selected?picked!.Entry.Id:null,selected?picked!.Entry:null);
                if(VaultRecordEditor.Show(dialog,vault,draft,current))Refresh();
            }
            catch(Exception error) when(IsVaultError(error))
            {notice.Text=L("The selected credential editor is unavailable.","所选凭据编辑器不可用。");}
        }
        void Import()
        {
            if(!current())return;
            var picker=new OpenFileDialog {
                Title=L("Choose a local browser password CSV","选择本地浏览器密码 CSV"),
                Filter=L("CSV files (*.csv)|*.csv","CSV 文件 (*.csv)|*.csv"),
                CheckFileExists=true,Multiselect=false
            };
            string? chosen = fixturePicker!=null ? fixturePicker(dialog) : picker.ShowDialog(dialog)==true ? picker.FileName : null;
            if(chosen==null)return;
            try
            {
                if(!current())return;
                // The shared CSV validator admits only ordinary local fixed-drive
                // paths and rejects redirects before the selected file is read.
                var plan=vault.PrepareImport(chosen);
                int count=plan.SealedEntries.Length;
                if(count==0)
                {
                    notice.Text=L("No new credentials. Duplicates were skipped.","没有新凭据，已跳过重复项。");return;
                }
                string question=L($"Import {count} new credential(s) into this Space? {plan.Skipped} duplicate(s) will be skipped. The original plaintext CSV will not be deleted.",
                    $"将 {count} 条新凭据导入当前空间？将跳过 {plan.Skipped} 条重复项。原始明文 CSV 文件不会被删除。");
                if(MessageBox.Show(dialog,question,dialog.Title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes ||
                   !current())return;
                vault.ApplyImport(plan);Refresh();
            }
            catch(Exception error) when(IsVaultError(error))
            {
                notice.Text=L("Import failed. Select a valid UTF-8 password CSV from a local drive; no entries were partially imported.",
                    "导入失败，请选择本地磁盘上的有效 UTF-8 密码 CSV；不会部分导入。");
            }
        }

        void Export()
        {
            if(!current())return;
            try
            {
                var exportPlan=vault.PrepareExport();
                int entries=exportPlan.PreviousMetadata.Length;
                if(entries==0)return;
                var picker=new SaveFileDialog {
                    Title=L("Export this Space to a new password CSV","将当前空间导出到新的密码 CSV"),
                    FileName="lino-passwords.csv",DefaultExt=".csv",AddExtension=true,CheckPathExists=true,
                    OverwritePrompt=false,Filter=L("CSV files (*.csv)|*.csv","CSV 文件 (*.csv)|*.csv")
                };
                string? chosen=fixtureExportPicker!=null ? fixtureExportPicker(dialog) :
                    picker.ShowDialog(dialog)==true ? picker.FileName : null;
                if(chosen==null || !current())return;
                string warning=L($"Export {entries} credential(s) from this Space to an UNENCRYPTED CSV? Anyone who can read the file can see the passwords. Choose a private local folder, not a shared or synced directory. An interrupted export may leave a plaintext .tmp file there. Use password-manager import; do not open in a spreadsheet.",
                    $"将当前空间的 {entries} 条凭据导出为未加密的明文 CSV？任何能读取文件的人都能看到密码。请选择私有本地文件夹，不要放在共享或同步目录。中断可能在该目录留下明文 .tmp 文件。请使用密码管理器导入，不要用电子表格打开。");
                if(MessageBox.Show(dialog,warning,dialog.Title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes ||
                    !current())return;
                int count=vault.ExportPlainCsv(chosen,exportPlan);
                notice.Text=L($"Exported {count} credentials to the chosen unencrypted CSV. Keep it private.",
                    $"已将 {count} 条凭据导出到所选明文 CSV，请妥善保管。");
            }
            catch(IncompleteVaultExportException)
            {
                notice.Text=L("Export failed; an incomplete .lino-vault-export-*.tmp file may contain plaintext passwords in the chosen folder. Review and remove it.",
                    "导出失败；所选文件夹中可能残留包含明文密码的 .lino-vault-export-*.tmp 文件，请检查并删除。");
            }
            catch(Exception error) when(IsVaultError(error))
            {
                notice.Text=L("Export failed. Existing files are never overwritten. Choose a new CSV in an ordinary local folder; export size is limited to 2 MiB.",
                    "导出失败，不会覆盖已有文件。请选择普通本地文件夹中的新 CSV 文件；导出大小上限为 2 MiB。");
            }
        }
        async Task Fill()
        {
            if(filling || !current() || !dialog.IsActive || fillPage==null || list.SelectedItem is not Choice picked)return;
            filling=true;Selection();
            bool confirmed=false;
            try
            {
                bool ok=await fillPage(dialog,picked.Entry,()=>{
                    confirmed=MessageBox.Show(dialog,L(
                        $"Fill this credential ({DisplayUsername(picked.Entry.Username)}) into the current page at {picked.Entry.Origin}? The website receives the password and may process it. Lino will not submit the form.",
                        $"将此凭据（{DisplayUsername(picked.Entry.Username)}）填充到当前网页 {picked.Entry.Origin}？网站将收到密码并可能处理它。Lino 不会提交表单。"),
                        dialog.Title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
                    return confirmed;
                });
                notice.Text=ok?L("Credential filled. Review the page before submitting.","凭据已填充。提交前请检查网页。"):
                    confirmed?L("Could not complete the fill; check the current page.","未能完成填充，请检查当前网页。"):
                    L("No credential filled. A matching HTTPS login form and approval are required.","未填充凭据。需要匹配的 HTTPS 登录表单和确认。");
            }
            catch(Exception error) when(IsVaultError(error))
            {notice.Text=L("Could not complete the fill; check the current page.","未能完成填充，请检查当前网页。");}
            finally {filling=false;Selection();}
        }

        void Reveal()
        {
            if(!current() || list.SelectedItem is not Choice picked)return;
            if(MessageBox.Show(dialog,L("Display the selected password on screen? Make sure no one else can see your screen.",
                "在屏幕上显示所选密码？请确认无人可以看到您的屏幕。"),dialog.Title,MessageBoxButton.YesNo,
                MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes || !current())return;
            try
            {
                string secret=vault.Reveal(picked.Entry);
                ShowSecret(dialog,secret);
            }
            catch(Exception error) when(IsVaultError(error))
            {
                notice.Text=L("Windows could not open the selected protected password.","Windows 无法解密所选密码。");
            }
        }

        void Delete()
        {
            if(!current() || list.SelectedItem is not Choice picked)return;
            if(MessageBox.Show(dialog,L("Permanently delete this local vault entry? Browser-saved passwords are unaffected.",
                "永久删除此本地保管库记录？不会影响浏览器保存的密码。"),dialog.Title,MessageBoxButton.YesNo,
                MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes || !current())return;
            try {vault.Remove(picked.Entry);Refresh();}
            catch(Exception error) when(IsVaultError(error))
            {notice.Text=L("The selected entry could not be removed.","无法删除所选记录。");}
        }
    }

    static void ShowSecret(Window owner,string secret)
    {
        var dialog=new Window {Owner=owner,Title=L("Password","密码"),ShowInTaskbar=false,
            Width=Math.Min(440,SystemParameters.WorkArea.Width),Height=Math.Min(260,SystemParameters.WorkArea.Height),
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize};
        ToolWindowAppearance.Apply(dialog);
        AutomationProperties.SetAutomationId(dialog,"VaultRevealDialog");
        var stack=new DockPanel {Margin=new Thickness(20)};
        var hint=ToolWindow.Label(L("Password is visible while this window is open.","此窗口打开期间密码可见。"),12,muted:true);
        hint.TextWrapping=TextWrapping.Wrap;
        DockPanel.SetDock(hint,Dock.Top);stack.Children.Add(hint);
        var close=ToolWindow.Button(L("Close","关闭"),()=>dialog.Close());
        close.IsCancel=true;close.HorizontalAlignment=HorizontalAlignment.Right;
        DockPanel.SetDock(close,Dock.Bottom);stack.Children.Add(close);
        var value=ToolWindow.Label(secret,15);
        AutomationProperties.SetAutomationId(value,"VaultRevealedPassword");
        value.TextWrapping=TextWrapping.Wrap;
        stack.Children.Add(new ScrollViewer {Content=value,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        dialog.Content=stack;
        // Never place the password into the system clipboard or a persistent
        // edit buffer. Closing hides it; immutable managed strings may survive
        // in process memory until GC (same-user process isolation is not claimed).
        bool closing=false;
        dialog.Closing+=(_,_)=>{closing=true;value.Text="";};
        dialog.Deactivated+=(_,_)=>{if(!closing && dialog.IsVisible)dialog.Close();};
        dialog.ShowDialog();
    }

    static string DisplayUsername(string value)
    {
        if(value.Length==0)return L("(no username)","（无用户名）");
        // Keep the list readable and prevent control/bidi spoofing in its label.
        string clean=new(value.Select(c=>char.IsControl(c) || c is '\u061C' or '\u200E' or '\u200F' or
            >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069'?' ':c).Take(160).ToArray());
        return clean+(value.Length>160?"…":"");
    }

    internal static bool IsVaultError(Exception error)=>error is IOException or InvalidDataException or UnauthorizedAccessException or
        FormatException or System.Text.DecoderFallbackException or System.Security.Cryptography.CryptographicException or
        System.Text.Json.JsonException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or
        ArgumentException or InvalidCastException;
}
