using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Lino.Core;
using Lino.Core.Privacy;
using Lino.Windows.Privacy;

// Independent actual settings-window test: native confirmation and application
// quit are exercised on a disposable store, never on a real browser profile.
internal static class SettingsProof
{
    internal static int Run()
    {
        CultureInfo.CurrentUICulture=CultureInfo.GetCultureInfo("en-US");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
#pragma warning disable WPF0001
        app.ThemeMode=ThemeMode.System;
#pragma warning restore WPF0001
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{
            Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")});
        var owner=new Window{Title="Owned settings fixture",Width=600,Height=420};
        using var store=new BrowserStore(":memory:");
        var first=new SpaceState{Name="Owned ordinary Space"};
        var second=new SpaceState{Name="Owned separate Space"};
        var state=store.LoadSession();state.Spaces=[first,second];state.SelectedSpaceId=first.Id;
        store.SaveSession(state);
        bool committed=false;
        owner.Loaded+=(_,_)=>{
            var deadline=DateTime.UtcNow.AddSeconds(24);
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(80)};
            Window? dialog=null;
            Button? save=null;
            int phase=0;
            Exception? failure=null;
            timer.Tick+=(_,_)=>{
                try
                {
                    if(DateTime.UtcNow>deadline)throw new InvalidOperationException("Owned settings confirmation timed out.");
                    dialog??=app.Windows.OfType<Window>().SingleOrDefault(w=>w.Owner==owner&&w.IsVisible);
                    if(dialog==null)return;
                    if(phase==0)
                    {
                        var toggle=VisualTree(dialog).OfType<CheckBox>().Single(x=>AutomationProperties.GetName(x)=="Restrict non-proxied WebRTC UDP");
                        Require(toggle.IsChecked==false&&toggle.IsEnabled,"WebRTC toggle was not visible, available, and default-off.");
                        Require(!BrowserWebRtcPolicy.IsEnabled(first.Preferences),"Ordinary Space unexpectedly enabled before opt-in.");
                        save=VisualTree(dialog).OfType<Button>().Single(x=>x.IsDefault);
                        var peer=new CheckBoxAutomationPeer(toggle);
                        ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();
                        Require(toggle.IsChecked==true,"Actual setting toggle did not opt in.");
                        phase=1;
                        owner.Dispatcher.BeginInvoke(new Action(()=>new ButtonAutomationPeer(save).GetPattern(PatternInterface.Invoke).AsInvoke()));
                    }
                    else if(phase==1||phase==3)
                    {
                        var hwnd=new WindowInteropHelper(dialog).Handle;
                        var confirm=OwnedConfirmation(hwnd);
                        if(confirm==0)return;
                        Require((SendMessage(confirm,0x400,0,0).ToInt64()&0xffff)==7,"Save and quit confirmation did not default to No.");
                        if(phase==1)
                        {
                            phase=2;
                            Require(PostMessage(confirm,0x111,7,0),"Could not decline owned confirmation.");
                        }
                        else
                        {
                            phase=4;
                            Require(PostMessage(confirm,0x111,6,0),"Could not accept owned confirmation.");
                        }
                    }
                    else if(phase==2&&IsWindowEnabled(new WindowInteropHelper(dialog).Handle))
                    {
                        Require(!BrowserWebRtcPolicy.IsEnabled(first.Preferences)&&!BrowserWebRtcPolicy.IsEnabled(store.LoadSession().Spaces[0].Preferences),"Declining changed saved settings.");
                        phase=3;
                        owner.Dispatcher.BeginInvoke(new Action(()=>new ButtonAutomationPeer(save!).GetPattern(PatternInterface.Invoke).AsInvoke()));
                    }
                }
                catch(Exception error)
                {
                    failure=error;timer.Stop();
                    if(dialog!=null)
                    {
                        var confirm=OwnedConfirmation(new WindowInteropHelper(dialog).Handle);
                        if(confirm!=0)PostMessage(confirm,0x111,7,0);
                        dialog.Dispatcher.BeginInvoke(new Action(dialog.Close));
                    }
                    else app.Shutdown(1);
                }
            };
            try
            {
                Require(BrowserWebRtcPolicy.ProductEnabled,"Product gate remains closed.");
                timer.Start();
                bool saved=SpacePrivacyDialog.Edit(owner,first,[],[first,second],_=>true,_=>false);
                timer.Stop();
                if(failure!=null)throw failure;
                Require(saved&&phase==4&&BrowserWebRtcPolicy.IsEnabled(first.Preferences)&&!BrowserWebRtcPolicy.IsEnabled(second.Preferences),"Opt-in was not restricted to the selected Space.");
                store.SaveSession(state);
                var persisted=store.LoadSession();
                Require(BrowserWebRtcPolicy.IsEnabled(persisted.Spaces[0].Preferences)&&!BrowserWebRtcPolicy.IsEnabled(persisted.Spaces[1].Preferences),"Selected preference was not durably saved.");
                committed=true;
                // Do not call Shutdown here. Production Save and Quit queues
                // it after Edit returns; a missing quit must fail the fixture.
                var watchdog=new DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
                watchdog.Tick+=(_,_)=>{watchdog.Stop();Console.Error.WriteLine("FAIL: actual settings did not quit.");app.Shutdown(1);};
                watchdog.Start();
            }
            catch(Exception error)
            {
                timer.Stop();Console.Error.WriteLine("FAIL: "+error.Message);app.Shutdown(1);
            }
        };
        app.Exit+=(_,args)=>{
            if(!committed){args.ApplicationExitCode=1;return;}
            if(args.ApplicationExitCode==0)Console.WriteLine("PASS actual Space settings default-off, native default-No decline makes no change, explicit opt-in persists only selected Space and production quits.");
        };
        return app.Run(owner);
    }

    static void AsInvoke(this object? item)=>((IInvokeProvider)item!).Invoke();
    static void Require(bool valid,string message){if(!valid)throw new InvalidOperationException(message);}
    static IEnumerable<DependencyObject> VisualTree(DependencyObject root)
    {
        yield return root;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in VisualTree(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static nint OwnedConfirmation(nint owner)
    {
        var hwnd=GetWindow(owner,6);
        if(hwnd==0||hwnd==owner||GetWindow(hwnd,4)!=owner)return 0;
        GetWindowThreadProcessId(hwnd,out uint pid);
        return pid==Environment.ProcessId&&GetDlgItem(hwnd,6)!=0&&GetDlgItem(hwnd,7)!=0?hwnd:0;
    }
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd,uint relation);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] static extern nint GetDlgItem(nint hwnd,int id);
    [DllImport("user32.dll",EntryPoint="SendMessageW")] static extern nint SendMessage(nint hwnd,uint message,nint w,nint l);
    [DllImport("user32.dll",EntryPoint="PostMessageW")] static extern bool PostMessage(nint hwnd,uint message,nint w,nint l);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint hwnd);
}
