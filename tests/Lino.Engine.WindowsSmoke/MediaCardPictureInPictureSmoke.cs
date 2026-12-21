using System.IO;
using System.Reflection;
using System.Text.Json;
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
                    await Check(owner,site,directory.FullName).WaitAsync(TimeSpan.FromSeconds(100));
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
        await Until(()=>latest.Values.Any(p=>p.Url==origin.Url+"pip"&&!p.IsLoading&&p.Error==null),
            "exact synthetic document native navigation completed",30);
        try
        {
            await Until(()=>media.Any(p=>p.Value.Playing && p.Value.HasVideo && p.Value.CanPictureInPicture),
                "active real video and PiP capability",20);
        }
        catch
        {
            foreach(var p in latest.Values)
                Console.WriteLine($"Fixture document loading={p.IsLoading}, error={p.Error}, title={p.Title}, url={p.Url}");
            foreach(var m in media.Values)
                Console.WriteLine($"Fixture media playing={m.Playing}, video={m.HasVideo}, pip={m.CanPictureInPicture}, token={m.DocumentToken!=null}");
            throw;
        }
        string tab=media.Single(p=>p.Value.CanPictureInPicture).Key;
        await CheckSettledProbeRecovery(surface);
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

    // Exercise the real product media execution path against the owned video.
    // The fixed synthetic read stalls its renderer beyond the normal 2s limit.
    // No user/media command is executed, and no production test hook is added.
    static async Task CheckSettledProbeRecovery(TabSurface surface)
    {
        var selected=typeof(TabSurface).GetField("selected",BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(surface)
            ??throw new InvalidOperationException("Missing fixture page.");
        var run=typeof(TabSurface).GetMethod("RunMediaAsync",BindingFlags.Instance|BindingFlags.NonPublic)
            ??throw new InvalidOperationException("Missing media probe.");
        Task<JsonDocument?> Probe(string command)=>(Task<JsonDocument?>)(run.Invoke(surface,[selected,command,128])
            ??throw new InvalidOperationException("Missing probe task."));
        using var timedOut=await Probe("const limit=performance.now()+4500;while(performance.now()<limit){};return true;");
        if(timedOut!=null)throw new InvalidOperationException("Expected the deliberately slow real probe to time out.");
        using var blocked=await Probe("return true;");
        if(blocked!=null)throw new InvalidOperationException("A new command was admitted while a timed-out native call was outstanding.");
        Console.WriteLine("PASS outstanding timed-out media read blocks another command.");
        bool recovered=false;
        for(int i=0;i<90;i++)
        {
            using var reply=await Probe("return true;");
            if(reply?.RootElement.ValueKind==JsonValueKind.True){recovered=true;break;}
            await Task.Delay(100);
        }
        if(!recovered)throw new InvalidOperationException("The current document never recovered after the native call settled.");
        Console.WriteLine("PASS exact current media document recovers when the previously blocked real call settles.");
    }

    static Button? Find(DependencyObject root,string id)
    {
        if (root is Button button && AutomationProperties.GetAutomationId(button)==id)return button;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if (Find(VisualTreeHelper.GetChild(root,i),id) is { } found)return found;
        return null;
    }

    static async Task Until(Func<bool> condition,string name,int seconds=12)
    {
        for(int i=0;i<seconds*10;i++)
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
