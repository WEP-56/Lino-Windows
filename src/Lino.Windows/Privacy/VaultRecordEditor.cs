using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Core;
using Lino.Windows.Privacy;

namespace Lino.Windows;

// Explicit local credential editor. It accepts newly entered passwords only;
// existing secret ciphertext is never opened to populate the editor.
internal static class VaultRecordEditor
{
    static string L(string en,string zh)=>MainWindow.L(en,zh);

    internal static bool Show(Window owner,LocalPasswordVault vault,VaultRecordDraft draft,Func<bool> current)
    {
        bool edit=draft.Original!=null;
        var dialog=new Window {
            Owner=owner,Title=edit?L("Edit vault credential","编辑保管库凭据"):L("Add vault credential","添加保管库凭据"),
            ShowInTaskbar=false,Width=Math.Min(500,SystemParameters.WorkArea.Width),
            SizeToContent=SizeToContent.Height,MaxHeight=SystemParameters.WorkArea.Height,MinWidth=360,
            ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner
        };
        ToolWindowAppearance.Apply(dialog);
        AutomationProperties.SetAutomationId(dialog,"VaultCredentialEditor");
        var panel=new DockPanel {Margin=new Thickness(20)};
        var footer=new StackPanel {Margin=new Thickness(0,12,0,0)};
        var notice=ToolWindow.Label("",12,muted:true);
        AutomationProperties.SetAutomationId(notice,"VaultCredentialNotice");
        notice.TextWrapping=TextWrapping.Wrap;footer.Children.Add(notice);
        var buttons=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        footer.Children.Add(buttons);
        DockPanel.SetDock(footer,Dock.Bottom);panel.Children.Add(footer);

        var fields=new StackPanel();
        fields.Children.Add(ToolWindow.Label(dialog.Title,20,true));
        fields.Children.Add(ToolWindow.Label(L("Website URL (HTTP or HTTPS)","网站网址（HTTP 或 HTTPS）"),13,true));
        var address=ToolWindow.Entry(L("Website URL","网站网址"),draft.Original?.Origin??"");
        address.MaxLength=2048;AutomationProperties.SetAutomationId(address,"VaultCredentialOrigin");
        fields.Children.Add(address);
        fields.Children.Add(ToolWindow.Label(L("Username","用户名"),13,true));
        var username=ToolWindow.Entry(L("Username","用户名"),draft.Original?.Username??"");
        username.MaxLength=4096;AutomationProperties.SetAutomationId(username,"VaultCredentialUsername");
        fields.Children.Add(username);
        string passwordLabel=edit?L("New password (optional)","新密码（可选）"):L("Password","密码");
        fields.Children.Add(ToolWindow.Label(passwordLabel,13,true));
        var password=new PasswordBox {MaxLength=4096};
        AutomationProperties.SetName(password,passwordLabel);
        AutomationProperties.SetAutomationId(password,"VaultCredentialPassword");
        fields.Children.Add(password);
        var hint=ToolWindow.Label(edit?
            L("Leave the password blank to keep the existing protected password. The old password is not loaded into this editor.",
                "密码留空将保留原有加密密码。此编辑器不会读取或显示旧密码。"):
            L("Password is required. This entry is stored only in this Space's local vault.",
                "密码必填。此凭据仅保存在当前空间的本地保管库。"),12,muted:true);
        hint.TextWrapping=TextWrapping.Wrap;fields.Children.Add(hint);
        panel.Children.Add(new ScrollViewer {Content=fields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});

        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);
        cancel.IsCancel=true;AutomationProperties.SetAutomationId(cancel,"VaultCredentialCancel");
        cancel.Margin=new Thickness(4,4,0,0);buttons.Children.Add(cancel);
        var save=ToolWindow.Button(edit?L("Save changes","保存修改"):L("Add credential","添加凭据"),Save);
        AutomationProperties.SetAutomationId(save,"VaultCredentialSave");
        save.Margin=new Thickness(4,4,0,0);ToolWindow.Accent(save);buttons.Children.Add(save);
        dialog.Content=panel;
        dialog.Closing+=(_,_)=>password.Clear();
        dialog.Loaded+=(_,_)=>address.Focus();
        return dialog.ShowDialog()==true;

        void Save()
        {
            if(!current()){password.Clear();notice.Text=L("This Space is no longer current.","当前空间已发生变化。");return;}
            if(edit && MessageBox.Show(dialog,L("Save changes to this exact selected credential? If you entered a new password, it will replace the old one; otherwise the old protected password is kept.",
                    "保存对所选凭据的修改？如果输入了新密码，将替换原密码；留空则保留原有加密密码。"),
                dialog.Title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)
            {password.Clear();return;}
            if(!current()){password.Clear();return;}
            try
            {
                // Access only the newly supplied PasswordBox value, after the
                // explicit save action (and replacement confirmation for edit).
                vault.SaveRecord(draft,address.Text,username.Text,password.Password);
                password.Clear();dialog.DialogResult=true;
            }
            catch(VaultDuplicateException)
            {
                notice.Text=L("An entry already exists for this website and username. Select that entry to edit instead.",
                    "此网站和用户名已有凭据。请选择原记录进行编辑。");
            }
            catch(FormatException)
            {
                notice.Text=L("Enter a valid HTTP(S) website, username and password.","请输入有效的 HTTP(S) 网站、用户名和密码。");
            }
            catch(BrowserStateConflictException)
            {
                notice.Text=L("The vault changed. Close this editor and reopen the entry before saving.",
                    "保管库已发生变化，请关闭编辑器并重新打开记录后再保存。");
            }
            catch(Exception error) when(PasswordVaultDialog.IsVaultError(error))
            {
                notice.Text=L("The credential could not be saved. No existing record was replaced.","无法保存凭据，未替换任何已有记录。");
            }
            finally {password.Clear();}
        }
    }
}
