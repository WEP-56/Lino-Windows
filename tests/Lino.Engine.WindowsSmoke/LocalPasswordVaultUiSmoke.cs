using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Lino.Core;
using Lino.Windows;
using Lino.Windows.Engine;
using Lino.Windows.Privacy;

namespace Lino.Engine.WindowsSmoke;

// Actual production WPF dialog, fixed synthetic file chooser result rather
// than automating the Windows file picker or reading a real user export.
internal static class LocalPasswordVaultUiSmoke
{
    internal static int Run()
    {
        if(!Environment.UserInteractive)throw new InvalidOperationException("Vault UI fixture requires hosted desktop.");
        AppContext.SetSwitch("Switch.System.Windows.Appearance.DisableFluentThemeWindowBackdrop",true);
        var folder=Directory.CreateTempSubdirectory("Lino-vault-ui-fixture-");
        string csv=Path.Combine(folder.FullName,"test.csv"),expected="synthetic-password-"+Guid.NewGuid().ToString("N");
        File.WriteAllText(csv,"url,username,password\nhttps://ui-fixture.invalid,only-fixture-user,"+expected);
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
#pragma warning disable WPF0001
        app.ThemeMode=ThemeMode.System;
#pragma warning restore WPF0001
        app.Resources.MergedDictionaries.Add(new ResourceDictionary {
            Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")
        });
        app.Startup+=async (_,_)=>{
            int rc=1;
            using var profile=new BrowserProfile(":memory:",new BrowserSettings {OnboardingComplete=true,AgentEnabled=false,Theme="Light"});
            var first=profile.Session.Spaces[0];
            var second=new SpaceState {Name="Isolated fixture Space"};
            profile.Session.Spaces.Add(second);profile.Flush();
            var owner=new MainWindow(profile);
            try
            {
                ((TabSurface)owner.FindName("Surface")).ConfigureProfileRoot(Path.Combine(folder.FullName,"web-fixture"));
                owner.Show();
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                await Check(owner,profile,first,second,csv,Path.Combine(folder.FullName,"export.csv"),expected).WaitAsync(TimeSpan.FromSeconds(35));
                rc=0;
            }
            catch(Exception error){Console.Error.WriteLine(error);}
            finally {owner.Close();app.Shutdown(rc);}
        };
        try { return app.Run(); }
        finally
        {
            try {folder.Delete(recursive:true);}
            catch(IOException){Console.WriteLine("Temporary fixture files are retiring.");}
            catch(UnauthorizedAccessException){Console.WriteLine("Temporary fixture files are retiring.");}
        }
    }

    static async Task Check(MainWindow owner,BrowserProfile profile,SpaceState first,SpaceState second,string csv,string exportPath,string secret)
    {
        int pickerUses=0, exportPickerUses=0;
        string? PickExport(Window _)=>++exportPickerUses==1?null:exportPath;
        string? Pick(Window _)=>++pickerUses==1?null:csv;
        // A caller cannot open another Space's vault behind the current one.
        owner.OpenLocalPasswordVault(owner,second,Pick);
        Assert(pickerUses==0 && FindWindow(owner,"LocalPasswordVault")==null,"non-current Space denied");
        Task drive=FirstDialog();
        owner.OpenLocalPasswordVault(owner,first,Pick,PickExport);
        await drive;
        Assert(profile.Store.ReadVaultMetadata(first.Id).Count==1 && profile.Store.ReadVaultMetadata(second.Id).Count==0,
            "the actual vault dialog imported only into its own Space");

        var choose=typeof(MainWindow).GetMethod("SwitchSpace",BindingFlags.Instance|BindingFlags.NonPublic)
            ??throw new InvalidOperationException("Missing product Space selection.");
        choose.Invoke(owner,[second]);
        Task other=SecondDialog();
        owner.OpenLocalPasswordVault(owner,second,Pick);
        await other;

        async Task FirstDialog()
        {
            Window dialog=await WaitWindow(owner,"LocalPasswordVault");
            try
            {
                var list=Find<ListBox>(dialog,"VaultEntries");
                var import=Find<Button>(dialog,"VaultImportCsv");
                var add=Find<Button>(dialog,"VaultAdd");
                var edit=Find<Button>(dialog,"VaultEdit");
                var export=Find<Button>(dialog,"VaultExportCsv");
                var reveal=Find<Button>(dialog,"VaultReveal");
                var delete=Find<Button>(dialog,"VaultDelete");
                Assert(list.Items.Count==0 && !export.IsEnabled && !reveal.IsEnabled && !delete.IsEnabled,"empty real vault hides actions");
                Assert(add.IsEnabled && !edit.IsEnabled,"empty Space exposes Add but not Edit");
                await Editor(add,async (editor,website,user,password,save,cancel)=>{
                    website.Text="https://manual-ui.invalid";user.Text="manual";password.Password="not-saved";
                    Click(cancel);await Task.CompletedTask;
                });
                Assert(list.Items.Count==0 && profile.Store.ReadVaultMetadata(first.Id).Count==0,
                    "canceling actual add editor writes nothing");
                await Editor(add,async (editor,website,user,password,save,cancel)=>{
                    website.Text="https://manual-ui.invalid/login";user.Text="manual";password.Password="synthetic-manual";
                    Click(save);await Task.CompletedTask;
                });
                var vault=new LocalPasswordVault(profile.Store,first.Id);
                Guid manualId=vault.List().Single().Id;
                Assert(list.Items.Count==1 && vault.Reveal(vault.List().Single(row=>row.Id==manualId))=="synthetic-manual","actual add editor saves typed password");
                await Editor(add,async (editor,website,user,password,save,cancel)=>{
                    website.Text="https://manual-ui.invalid/path";user.Text="manual";password.Password="duplicate";
                    Click(save);
                    Assert(editor.IsVisible && password.Password=="" &&
                        !string.IsNullOrEmpty(Find<TextBlock>(editor,"VaultCredentialNotice").Text),
                        "duplicate add stays in editor, clears typed secret and reports failure");
                    Click(cancel);await Task.CompletedTask;
                });
                Assert(vault.List().Count==1 && vault.Reveal(vault.List().Single(row=>row.Id==manualId))=="synthetic-manual",
                    "duplicate add leaves old password intact");

                list.SelectedIndex=0;
                byte[] before=profile.Store.ReadVaultSecret(first.Id,vault.List().Single(row=>row.Id==manualId).Version)!;
                await Editor(edit,async (editor,website,user,password,save,cancel)=>{
                    Assert(website.Text=="https://manual-ui.invalid" && user.Text=="manual" && password.Password=="",
                        "actual edit loads metadata but never the password");
                    user.Text="not-saved";password.Password="not-saved";
                    await ConfirmClick(editor,save,yes:false);
                    Assert(editor.IsVisible && password.Password=="" && vault.Reveal(vault.List().Single(row=>row.Id==manualId))=="synthetic-manual",
                        "edit default No discards newly typed secret without replacement");
                    Click(cancel);
                });
                Assert(vault.List().Single().Username=="manual","cancel after declined edit leaves metadata");
                await Editor(edit,async (editor,website,user,password,save,cancel)=>{
                    Assert(password.Password=="","metadata-only edit begins with blank password box");
                    user.Text="renamed";
                    await ConfirmClick(editor,save,yes:true);
                });
                Assert(vault.List().Single().Username=="renamed" && vault.Reveal(vault.List().Single(row=>row.Id==manualId))=="synthetic-manual" &&
                    profile.Store.ReadVaultSecret(first.Id,vault.List().Single(row=>row.Id==manualId).Version)!.AsSpan().SequenceEqual(before),
                    "confirmed metadata-only edit keeps original ciphertext");
                list.SelectedIndex=0;
                await Editor(edit,async (editor,website,user,password,save,cancel)=>{
                    Assert(password.Password=="","password replacement never loads existing password");
                    password.Password="synthetic-new-password";
                    await ConfirmClick(editor,save,yes:true);
                });
                Assert(vault.Reveal(vault.List().Single(row=>row.Id==manualId))=="synthetic-new-password" && vault.List().Single().Id==manualId,
                    "confirmed replacement updates the same exact record");
                list.SelectedIndex=0;
                await ConfirmClick(dialog,delete,yes:true);
                Assert(list.Items.Count==0 && vault.List().Count==0,"manual record deletion isolates existing import fixture");

                Click(import); // synthetic file selection canceled
                Assert(list.Items.Count==0 && profile.Store.ReadVaultMetadata(first.Id).Count==0,"file picker cancel does not import");
                await ConfirmClick(dialog,import,yes:false);
                Assert(list.Items.Count==0 && profile.Store.ReadVaultMetadata(first.Id).Count==0,"import confirmation No does not import");
                await ConfirmClick(dialog,import,yes:true);
                Assert(list.Items.Count==1 && profile.Store.ReadVaultMetadata(first.Id).Count==1,"import confirmation Yes updates the real vault list");
                Assert(export.IsEnabled,"real Space export is available after import");
                Click(export);
                Assert(!File.Exists(exportPath),"canceling export file chooser writes nothing");
                await ConfirmClick(dialog,export,yes:false);
                Assert(!File.Exists(exportPath),"default-No plaintext export confirmation writes nothing");
                await ConfirmClick(dialog,export,yes:true);
                var exported=VaultCsv.Read(exportPath);
                Assert(exported.Count==1 && exported[0].Password==secret && exported[0].Origin=="https://ui-fixture.invalid",
                    "explicit plaintext export confirmation produces the exact synthetic Space CSV");
                list.SelectedIndex=0;
                Assert(reveal.IsEnabled && delete.IsEnabled,"a selected row permits explicit actions");

                await ConfirmClick(dialog,reveal,yes:false);
                Assert(FindWindow(dialog,"VaultRevealDialog")==null,"declining reveal keeps password window closed");
                Task inspect=InspectReveal(dialog,secret);
                await ConfirmClick(dialog,reveal,yes:true);
                await inspect;
                await ConfirmClick(dialog,delete,yes:false);
                Assert(list.Items.Count==1,"declining delete keeps existing record");
            }
            finally {if(dialog.IsVisible)dialog.Close();}

            async Task Editor(Button open,Func<Window,TextBox,TextBox,PasswordBox,Button,Button,Task> drive)
            {
                Task input=Inside();
                Click(open);
                await input;

                async Task Inside()
                {
                    var editor=await WaitWindow(dialog,"VaultCredentialEditor");
                    try
                    {
                        await drive(editor,Find<TextBox>(editor,"VaultCredentialOrigin"),
                            Find<TextBox>(editor,"VaultCredentialUsername"),Find<PasswordBox>(editor,"VaultCredentialPassword"),
                            Find<Button>(editor,"VaultCredentialSave"),Find<Button>(editor,"VaultCredentialCancel"));
                    }
                    finally {if(editor.IsVisible)editor.Close();}
                }
            }
        }

        async Task SecondDialog()
        {
            Window dialog=await WaitWindow(owner,"LocalPasswordVault");
            try
            {
                Assert(Find<ListBox>(dialog,"VaultEntries").Items.Count==0 &&
                    !Find<Button>(dialog,"VaultEdit").IsEnabled && !Find<Button>(dialog,"VaultExportCsv").IsEnabled && !Find<Button>(dialog,"VaultReveal").IsEnabled && !Find<Button>(dialog,"VaultDelete").IsEnabled,
                    "switching to a distinct Space exposes none of the imported credentials");
            }
            finally {if(dialog.IsVisible)dialog.Close();}
        }
    }

    static async Task InspectReveal(Window parent,string expected)
    {
        Window dialog=await WaitWindow(parent,"VaultRevealDialog");
        var value=Find<TextBlock>(dialog,"VaultRevealedPassword");
        try {Assert(value.Text==expected,"explicit confirmation displays only the synthetic selected password");}
        finally {dialog.Close();}
        Assert(value.Text=="","closing reveal clears the visible secret");
    }

    static async Task ConfirmClick(Window owner,Button button,bool yes)
    {
        Task answer=Answer(owner,yes);
        Click(button);
        await answer;
    }

    static void Click(Button button)
    {
        if(!button.IsEnabled || !button.IsVisible)throw new InvalidOperationException("Fixture button is not actionable.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static async Task<Window> WaitWindow(Window owner,string id)
    {
        for(int i=0;i<100;i++)
        {
            if(FindWindow(owner,id) is { } found)return found;
            await Task.Delay(50);
        }
        throw new InvalidOperationException("Expected owned vault window did not open.");
    }

    static Window? FindWindow(Window owner,string id)=>Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>
        w.Owner==owner && w.IsVisible && AutomationProperties.GetAutomationId(w)==id);

    static T Find<T>(DependencyObject root,string id) where T:FrameworkElement =>
        Search<T>(root,id)??throw new InvalidOperationException("Missing fixture control: "+id);
    static T? Search<T>(DependencyObject root,string id) where T:FrameworkElement
    {
        if(root is T item && AutomationProperties.GetAutomationId(item)==id)return item;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if(Search<T>(VisualTreeHelper.GetChild(root,i),id) is { } found)return found;
        return null;
    }

    static void Assert(bool okay,string label)
    {
        if(!okay)throw new InvalidOperationException("FAIL "+label);
        Console.WriteLine("PASS "+label);
    }

    // Answer only an exact, owned native MessageBox in this hosted test
    // process. No ambient mouse, keyboard, or other process window is touched.
    static async Task Answer(Window window,bool yes)
    {
        nint owner=new WindowInteropHelper(window).Handle;
        for(int i=0;i<100;i++)
        {
            nint prompt=OwnedPrompt(owner,window.Title);
            if(prompt!=0)
            {
                try
                {
                    if((SendMessage(prompt,0x400,0,0).ToInt64()&0xffff)!=7)
                        throw new InvalidOperationException("Vault confirmation did not default to No.");
                    int choice=yes?6:7;
                    if(OwnedPrompt(owner,window.Title)!=prompt || GetDlgItem(prompt,choice)==0 ||
                       !PostMessage(prompt,0x111,choice,0))
                        throw new InvalidOperationException("Could not answer exact vault confirmation.");
                    return;
                }
                catch
                {
                    if(OwnedPrompt(owner,window.Title)==prompt && GetDlgItem(prompt,7)!=0)PostMessage(prompt,0x111,7,0);
                    throw;
                }
            }
            await Task.Delay(50);
        }
        throw new InvalidOperationException("Expected owned vault confirmation did not open.");
    }

    static nint OwnedPrompt(nint owner,string title)
    {
        nint prompt=GetWindow(owner,6); // GW_ENABLEDPOPUP
        if(prompt==0 || prompt==owner || GetWindow(prompt,4)!=owner)return 0;
        GetWindowThreadProcessId(prompt,out uint pid);
        if(pid!=Environment.ProcessId)return 0;
        var name=new StringBuilder(128);
        GetWindowText(prompt,name,name.Capacity);
        var kind=new StringBuilder(32);
        GetClassName(prompt,kind,kind.Capacity);
        return name.ToString()==title && kind.ToString()=="#32770"?prompt:0;
    }
    [DllImport("user32.dll")]static extern nint GetWindow(nint window,uint command);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(nint window,out uint pid);
    [DllImport("user32.dll",EntryPoint="GetWindowTextW",CharSet=CharSet.Unicode)]static extern int GetWindowText(nint window,StringBuilder text,int size);
    [DllImport("user32.dll",EntryPoint="GetClassNameW",CharSet=CharSet.Unicode)]static extern int GetClassName(nint window,StringBuilder text,int size);
    [DllImport("user32.dll")]static extern nint GetDlgItem(nint window,int id);
    [DllImport("user32.dll",EntryPoint="SendMessageW")]static extern nint SendMessage(nint window,uint message,nint w,nint l);
    [DllImport("user32.dll",EntryPoint="PostMessageW")]static extern bool PostMessage(nint window,uint message,nint w,nint l);
}
