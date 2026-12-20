using System.Diagnostics;
using System.Security.Principal;
using System.Threading;
using System.Windows;
namespace Lino.Windows;

public partial class App : Application
{
    private Mutex? gate;
    private LaunchActivation? activation;
    private BrowserProfile? profile;
    internal BrowserProfile Profile=>profile??=new BrowserProfile(MainWindowDatabase);
    private static string MainWindowDatabase=>System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LinoBrowser","browser.db");
    protected override void OnStartup(StartupEventArgs e)
    {
        using var identity=WindowsIdentity.GetCurrent();
        string suffix=identity.User?.Value+"."+Process.GetCurrentProcess().SessionId;
        string name="LinoBrowser.Windows.Activate."+suffix;
        string? url=e.Args.Length==1?LaunchActivation.HttpAddress(e.Args[0]):null;
        // The SQLite file belongs to the Windows user, not to a login session.
        // Activation stays within the current interactive session.
        gate=new Mutex(true,@"Global\LinoBrowser.Windows."+identity.User?.Value,out bool first);
        if(!first){
            gate.Dispose();gate=null;
            if(!LaunchActivation.Forward(name,url).GetAwaiter().GetResult())
                MessageBox.Show(Lino.Windows.MainWindow.L("Lino is already running, but the existing window could not be reached.","Lino 已在运行，但暂时无法连接现有窗口。"),"Lino",MessageBoxButton.OK,MessageBoxImage.Information);
            Shutdown();return;
        }
        base.OnStartup(e);
        DispatcherUnhandledException+=(_,args)=>{
            if(args.Exception is Lino.Core.BrowserStateConflictException && profile!=null){
                profile.ReportConflict();
                args.Handled=true;
            }
        };
        activation=new LaunchActivation(name,url=>Dispatcher.BeginInvoke(()=>OpenBrowser(url)));
        LinoTheme.Apply(Profile.Settings.Theme);
        OpenBrowser(url);
    }
    private void OpenBrowser(string? url)
    {
        if(Windows.OfType<MainWindow>().Any(w=>w.HasManagedPersistentLatch))return;
        var window=Windows.OfType<MainWindow>().FirstOrDefault(w=>!w.IsPrivateWindow&&w.IsActive)
                   ?? profile?.LastFocused
                   ?? Windows.OfType<MainWindow>().FirstOrDefault(w=>!w.IsPrivateWindow);
        if(window==null)window=NewBrowserWindow();
        if(window.WindowState==WindowState.Minimized)window.WindowState=WindowState.Normal;
        window.Activate();
        if(url!=null)window.OpenExternalAddress(url);
    }
    internal MainWindow NewBrowserWindow()
    {
        // Apply the saved mode before an HWND is created; frame-specific DWM runs later.
        LinoTheme.Apply(Profile.Settings.Theme);
        var window=new MainWindow(Profile);
        MainWindow??=window;
        window.Show();
        return window;
    }
    protected override void OnExit(ExitEventArgs e)
    {
        activation?.Dispose();
        profile?.Dispose();
        if(gate!=null){gate.ReleaseMutex();gate.Dispose();}
        base.OnExit(e);
    }
}
