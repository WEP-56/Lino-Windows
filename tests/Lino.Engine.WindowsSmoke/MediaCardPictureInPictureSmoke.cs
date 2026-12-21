using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Lino.Core;
using Lino.ProxyAuth.WindowsSmoke;
using Lino.Windows;
using Lino.Windows.Engine;

namespace Lino.Engine.WindowsSmoke;

// Separate opt-in test: actual product HWND and card; never a user's profile.
internal static class MediaCardPictureInPictureSmoke
{
    internal const string Switch="--media-card-pip";
    internal static int Run()
    {
        try
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
                !Environment.UserInteractive)
                throw new InvalidOperationException("Requires the disposable GitHub-hosted Windows desktop.");
            FixtureIsolation.RequireCleanOverrides();
            AppContext.SetSwitch("Switch.System.Windows.Appearance.DisableFluentThemeWindowBackdrop",true);
            var directory=Directory.CreateTempSubdirectory("Lino-card-PiP-");
            var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
#pragma warning disable WPF0001
            app.ThemeMode=ThemeMode.System;
#pragma warning restore WPF0001
            app.Resources.MergedDictionaries.Add(new ResourceDictionary {
                Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")
            });
            app.Startup+=async (_,_)=>{
                int result=1;
                using var profile=new BrowserProfile(":memory:",new BrowserSettings {
                    AgentEnabled=false, OnboardingComplete=true, AutoPictureInPicture=true, Theme="Light"
                });
                using var site=new Fixture();
                var owner=new MainWindow(profile);
                try {
                    await Check(owner,site,directory.FullName).WaitAsync(TimeSpan.FromSeconds(65));
                    result=0;
                }
                catch(Exception error) { Console.Error.WriteLine(error); }
                finally {owner.Close(); app.Shutdown(result);}
            };
            try { return app.Run(); }
            finally
            {
                try { directory.Delete(recursive:true); }
                catch(IOException) { Console.WriteLine("Temporary fixture profile is retiring."); }
                catch(UnauthorizedAccessException) { Console.WriteLine("Temporary fixture profile is retiring."); }
            }
        }
        catch(Exception error) { Console.Error.WriteLine(error);return 1; }
    }

    static async Task Check(MainWindow owner,Fixture origin,string folder)
    {
        var surface=(TabSurface)owner.FindName("Surface");
        surface.ConfigureProfileRoot(folder);
        var dock=(ContentControl)owner.FindName("MediaDock");
        var media=new Dictionary<string,BrowserMediaState>();
        var latest=new Dictionary<string,TabPageState>();
        surface.PageChanged+=state=>latest[state.TabId]=state;
        surface.MediaChanged+=(id,state)=>{if(state is null)media.Remove(id);else media[id]=state;};
        owner.Show();
        owner.OpenExternalAddress(origin.Url+"pip");
        await Until(()=>media.Any(p=>p.Value.Playing && p.Value.HasVideo && p.Value.CanPictureInPicture),"active real video and PiP capability");
        string tab=media.Single(p=>p.Value.CanPictureInPicture).Key;
        await Until(()=>Find(dock,"MediaPictureInPicture") is {IsEnabled:true},"native card PiP button");
        Button opening=Find(dock,"MediaPictureInPicture")!;
        await NativeClick(owner,opening);
        await Until(()=>latest.TryGetValue(tab,out var p)&&p.Title=="fixture-native-pip-enter"&&media.GetValueOrDefault(tab)?.PictureInPicture==true,
            "real enterpictureinpicture and native element ownership");
        await Until(()=>Find(dock,"MediaPictureInPicture") is {IsEnabled:true} close &&
            !ReferenceEquals(close,opening),"card now exposes a fresh close-PiP button");
        await NativeClick(owner,Find(dock,"MediaPictureInPicture")!);
        await Until(()=>latest.TryGetValue(tab,out var p)&&p.Title=="fixture-native-pip-leave"&&media.GetValueOrDefault(tab)?.PictureInPicture==false,
            "real leavepictureinpicture and no native element");

        // Same URL reloaded: old control must not carry activation into the
        // new document. Exercise the obsolete WPF handler and verify no PiP.
        Button obsolete=Find(dock,"MediaPictureInPicture")!;
        string? oldToken=media[tab].DocumentToken;
        surface.Reload();
        await Until(()=>media.TryGetValue(tab,out var m)&&m.CanPictureInPicture&&m.DocumentToken!=oldToken&&m.Playing,
            "same-URL reload gets a fresh document");
        obsolete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(1000);
        if(media[tab].PictureInPicture || latest[tab].Title=="fixture-native-pip-enter")
            throw new Exception("An obsolete card opened PiP on a replacement document.");

        surface.Navigate(origin.Url+"pip?disabled");
        await Until(()=>latest.TryGetValue(tab,out var p)&&p.Url==origin.Url+"pip?disabled"&&
            p.Title=="fixture-pip-disabled"&&media.TryGetValue(tab,out var m)&&m.HasVideo&&!m.CanPictureInPicture&&
            Find(dock,"MediaPictureInPicture")==null,"site opt-out does not expose PiP button");
        Console.WriteLine("PASS real Lino media card keyboard click opened/closed native PiP; stale card and disabled site rejected.");
    }

    static Button? Find(DependencyObject root,string id)
    {
        if (root is Button button && AutomationProperties.GetAutomationId(button)==id)return button;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if (Find(VisualTreeHelper.GetChild(root,i),id) is { } found)return found;
        return null;
    }

    static async Task Until(Func<bool> condition,string name)
    {
        for(int i=0;i<120;i++)
        {
            if(condition()){Console.WriteLine("PASS "+name);return;}
            await Task.Delay(100);
        }
        throw new InvalidOperationException("Missing "+name);
    }

    static async Task NativeClick(Window owner,Button button)
    {
        var hwnd=new WindowInteropHelper(owner).Handle;
        owner.Activate();
        await Until(()=>owner.IsActive&&hwnd!=0&&GetForegroundWindow()==hwnd,"exact test HWND foreground");
        Keyboard.Focus(button);
        await Until(()=>button.IsLoaded&&button.IsVisible&&button.IsEnabled&&button.IsKeyboardFocused,"card button owns keyboard focus");
        if(GetForegroundWindow()!=hwnd || !button.IsKeyboardFocused)
            throw new InvalidOperationException("Owned card focus changed; no input sent.");
        Input[] keys=[new(){Kind=1,Data=new(){Keyboard=new(){Vk=0x20}}},
            new(){Kind=1,Data=new(){Keyboard=new(){Vk=0x20,Flags=2}}}];
        if(SendInput((uint)keys.Length,keys,Marshal.SizeOf<Input>())!=(uint)keys.Length)
            throw new InvalidOperationException("The hosted desktop rejected owned card keyboard input.");
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Input { public uint Kind;public Data Data; }
    [StructLayout(LayoutKind.Explicit)]
    struct Data {[FieldOffset(0)]public KeyInput Keyboard;[FieldOffset(0)]public MouseInput Mouse;}
    [StructLayout(LayoutKind.Sequential)]
    struct KeyInput {public ushort Vk,Scan;public uint Flags,Time;public UIntPtr Extra;}
    [StructLayout(LayoutKind.Sequential)]
    struct MouseInput {public int X,Y;public uint MouseData,Flags,Time;public UIntPtr Extra;}
    [DllImport("user32.dll")]static extern nint GetForegroundWindow();
    [DllImport("user32.dll",SetLastError=true)]static extern uint SendInput(uint count,Input[] inputs,int size);
}
