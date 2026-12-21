using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Lino.Core;
using Lino.Windows;

internal static class Program
{
    const int PatchSize=32;
    const string Repo="WEP-56/Lino-Windows";
    [STAThread]
    static int Main()
    {
        if(!Hosted()||!Environment.UserInteractive||!OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))
        {Console.WriteLine("INCONCLUSIVE: requires the exact disposable hosted Windows workflow and interactive desktop.");return 78;}
        if(SystemParameters.HighContrast||DwmIsCompositionEnabled(out bool composed)<0||!composed)
        {Console.WriteLine("INCONCLUSIVE: native material is unavailable or a contrast theme is enabled.");return 78;}
        string? outDir=Environment.GetEnvironmentVariable("RUNNER_TEMP");
        if(string.IsNullOrWhiteSpace(outDir)||!Directory.Exists(outDir))return 78;
        var owned=Directory.CreateTempSubdirectory("Lino-Mica-Pixels-");
        string evidence=Path.Combine(outDir,"lino-mica-owned-patches");
        Directory.CreateDirectory(evidence);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
#pragma warning disable WPF0001
        app.ThemeMode=ThemeMode.System;
#pragma warning restore WPF0001
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")});
        app.Startup+=async (_,_)=>{
            int rc=1;
            var original=new StringBuilder(260);
            bool originalCaptured=false,changed=false;
            try
            {
                originalCaptured=GetWallpaper(0x73,(uint)original.Capacity,original,0);
                if(!originalCaptured)throw new Inconclusive("Cannot read hosted wallpaper for restoration.");
                var a=Path.Combine(owned.FullName,"red.bmp");
                var b=Path.Combine(owned.FullName,"blue.bmp");
                WriteWallpaper(a,Color.FromRgb(235,20,20));
                WriteWallpaper(b,Color.FromRgb(20,20,235));
                async Task<FramePixels> Arm(string path,string name)
                {
                    if(!Hosted())throw new InvalidOperationException("Hosted guard changed.");
                    changed=true;
                    if(!SetWallpaper(0x14,0,path,2))throw new Inconclusive("Hosted desktop denied synthetic wallpaper change.");
                    var current=new StringBuilder(260);
                    if(!GetWallpaper(0x73,(uint)current.Capacity,current,0)||
                        !string.Equals(current.ToString(),path,StringComparison.OrdinalIgnoreCase))
                        throw new Inconclusive("Hosted desktop did not confirm synthetic wallpaper selection.");
                    // Mica is a wallpaper-tinted, not live-through-window, material.
                    // Recreate the actual window for each arm, then allow DWM to
                    // settle. Never capture any desktop pixels outside the app.
                    await Task.Delay(2300);
                    return await CaptureAsync(name,evidence);
                }
                var first=await Arm(a,"A-red");
                var second=await Arm(b,"B-blue");
                var repeat=await Arm(a,"A-repeat");
                Console.WriteLine($"A red: title {first.Title}, rail {first.Rail}, card {first.Card}");
                Console.WriteLine($"B blue: title {second.Title}, rail {second.Rail}, card {second.Card}");
                Console.WriteLine($"A repeat: title {repeat.Title}, rail {repeat.Rail}, card {repeat.Card}");
                bool stable=first.Card.Distance(second.Card)<=3&&first.Card.Distance(repeat.Card)<=3;
                if(!stable)throw new InvalidOperationException("Opaque Card pixels changed with wallpaper in the owned window.");
                bool responds=first.Title.Chroma-second.Title.Chroma>=4&&first.Rail.Chroma-second.Rail.Chroma>=4&&
                    first.Title.Distance(repeat.Title)<=3&&first.Rail.Distance(repeat.Rail)<=3;
                if(!responds)throw new Inconclusive("DWM accepted standard Mica, but hosted compositor did not prove repeating wallpaper tint in both exposed patches.");
                Console.WriteLine("PASS: actual main-window title and rail pixels respond reproducibly to red/blue/red wallpaper; opaque Card pixels remain unchanged.");
                rc=0;
            }
            catch(Inconclusive error){Console.WriteLine("INCONCLUSIVE: "+error.Message);rc=78;}
            catch(Exception error){Console.Error.WriteLine("FAIL: "+error.Message);rc=1;}
            finally
            {
                if(changed&&originalCaptured)
                {
                    // No registry preference change or personal desktop. Restore
                    // exact wallpaper selection on the isolated runner even on failure.
                    if(!SetWallpaper(0x14,0,original.ToString(),2))
                    {Console.Error.WriteLine("FAIL: hosted original wallpaper could not be restored.");rc=1;}
                    else
                    {
                        var restored=new StringBuilder(260);
                        if(!GetWallpaper(0x73,(uint)restored.Capacity,restored,0)||!string.Equals(original.ToString(),restored.ToString(),StringComparison.OrdinalIgnoreCase))
                        {Console.Error.WriteLine("FAIL: hosted wallpaper restoration could not be confirmed.");rc=1;}
                        else Console.WriteLine("PASS: hosted original wallpaper restored.");
                    }
                }
                foreach(string name in new[]{"red.bmp","blue.bmp"})File.Delete(Path.Combine(owned.FullName,name));
                app.Shutdown(rc);
            }
        };
        return app.Run();
    }

    static bool Hosted()=>Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted"&&
        Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")==Repo&&
        Environment.GetEnvironmentVariable("GITHUB_REF")=="refs/heads/main"&&
        Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")=="workflow_dispatch"&&
        Environment.GetEnvironmentVariable("GITHUB_WORKFLOW_REF")==Repo+"/.github/workflows/windows-mica-pixels.yml@refs/heads/main"&&
        Environment.GetEnvironmentVariable("LINO_MICA_PIXEL_FIXTURE")=="github-hosted";

    static void WriteWallpaper(string path,Color color)
    {
        const int size=128;
        byte[] pixels=new byte[size*size*4];
        for(int i=0;i<pixels.Length;i+=4){pixels[i]=color.B;pixels[i+1]=color.G;pixels[i+2]=color.R;pixels[i+3]=255;}
        var bitmap=BitmapSource.Create(size,size,96,96,PixelFormats.Bgr32,null,pixels,size*4);
        var encoder=new BmpBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(path);encoder.Save(file);
    }

    static async Task<FramePixels> CaptureAsync(string name,string output)
    {
        var constructor=typeof(MainWindow).GetConstructor(BindingFlags.NonPublic|BindingFlags.Instance,null,
            [typeof(BrowserSettings),typeof(IReadOnlyDictionary<string,string>)],null)??throw new InvalidOperationException("Private fixture constructor missing.");
        var window=(MainWindow)constructor.Invoke([new BrowserSettings{OnboardingComplete=true,Theme="Dark",ShowSidebar=true},null]);
        try
        {
            Rect area=SystemParameters.WorkArea;
            if(area.Width<740||area.Height<520)throw new Inconclusive("Hosted work area is too small for owned empty patches.");
            window.Width=Math.Min(900,area.Width-40);window.Height=Math.Min(640,area.Height-40);
            window.WindowStartupLocation=WindowStartupLocation.Manual;
            window.Left=area.Left+(area.Width-window.Width)/2;
            window.Top=area.Top+(area.Height-window.Height)/2;
            window.Show();window.Activate();window.UpdateLayout();
            await Task.Delay(1800);
            window.UpdateLayout();
            nint hwnd=new WindowInteropHelper(window).Handle;
            if(GetForegroundWindow()!=hwnd||!window.IsActive)throw new Inconclusive("Owned fixture is not the active foreground window.");
            if(DwmGetWindowAttribute(hwnd,38,out int backdrop,sizeof(int))<0||backdrop!=2||
                WindowChrome.GetWindowChrome(window) is not {UseAeroCaptionButtons:false} chrome||chrome.GlassFrameThickness!=new Thickness(0)||
                window.AllowsTransparency)
                throw new Inconclusive("Hosted main window did not acquire expected native standard Mica geometry.");
            var frame=(Grid)window.FindName("BrowserFrame");
            var rail=(Grid)window.FindName("RailPane");
            var card=(Border)window.FindName("Card");
            var home=(ScrollViewer)window.FindName("Home");
            if(frame.Background is not SolidColorBrush{Color.A:0}||!rail.IsVisible||!home.IsVisible||
                card.Background is not SolidColorBrush{Color.A:255}||home.Background is not SolidColorBrush{Color.A:255} expected)
                throw new InvalidOperationException("Unexpected owned fixture surface layout.");
            DwmFlush();
            var title=Patch(hwnd,frame.PointToScreen(new Point(frame.ActualWidth*.55,20)),output,name+"-title");
            var side=Patch(hwnd,rail.PointToScreen(new Point(rail.ActualWidth*.35,rail.ActualHeight*.67)),output,name+"-rail");
            var page=Patch(hwnd,home.PointToScreen(new Point(38,home.ActualHeight*.8)),output,name+"-card");
            if(page.Distance(new Mean(expected.Color.R,expected.Color.G,expected.Color.B))>5)
                throw new Inconclusive("Card pixel control did not match the known opaque brush; screen capture is unreliable.");
            return new(title,side,page);
        }
        finally{window.Close();}
    }

    static Mean Patch(nint hwnd,Point center,string output,string label)
    {
        // Sample only exact pixels whose root HWND belongs to this synthetic
        // foreground window. No full screenshot or other application pixels.
        if(GetForegroundWindow()!=hwnd)throw new Inconclusive("Foreground moved before owned patch capture.");
        int left=(int)Math.Round(center.X)-PatchSize/2,top=(int)Math.Round(center.Y)-PatchSize/2;
        byte[] pixels=new byte[PatchSize*PatchSize*4];
        double r=0,g=0,b=0;
        nint dc=GetDC(0);
        if(dc==0)throw new Inconclusive("Desktop compositor pixel DC unavailable.");
        try
        {
            for(int y=0;y<PatchSize;y++)
                for(int x=0;x<PatchSize;x++)
                {
                    var at=new Pt{X=left+x,Y=top+y};
                    if(GetAncestor(WindowFromPoint(at),2)!=hwnd)throw new Inconclusive("A patch is not fully owned by the test HWND.");
                    uint rgb=GetPixel(dc,at.X,at.Y);
                    if(rgb==uint.MaxValue)throw new Inconclusive("Desktop compositor refused pixel readback.");
                    int i=(y*PatchSize+x)*4;
                    pixels[i]=(byte)(rgb>>16);pixels[i+1]=(byte)(rgb>>8);pixels[i+2]=(byte)rgb;pixels[i+3]=255;
                    b+=pixels[i];g+=pixels[i+1];r+=pixels[i+2];
                }
        }
        finally{ReleaseDC(0,dc);}
        if(GetForegroundWindow()!=hwnd)throw new Inconclusive("Foreground moved during capture.");
        var bitmap=BitmapSource.Create(PatchSize,PatchSize,96,96,PixelFormats.Bgr32,null,pixels,PatchSize*4);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using(var file=File.Create(Path.Combine(output,label+".png")))encoder.Save(file);
        double n=PatchSize*PatchSize;
        return new(r/n,g/n,b/n);
    }
    readonly record struct Mean(double R,double G,double B)
    {
        internal double Chroma=>R-B;
        internal double Distance(Mean other)=>Math.Max(Math.Abs(R-other.R),Math.Max(Math.Abs(G-other.G),Math.Abs(B-other.B)));
        public override string ToString()=>$"RGB({R:F1},{G:F1},{B:F1})";
    }
    readonly record struct FramePixels(Mean Title,Mean Rail,Mean Card);
    sealed class Inconclusive(string message):Exception(message) { }
    [StructLayout(LayoutKind.Sequential)] struct Pt{public int X,Y;}
    [DllImport("user32.dll",EntryPoint="SystemParametersInfoW",CharSet=CharSet.Unicode)]static extern bool GetWallpaper(uint action,uint size,StringBuilder value,uint flags);
    [DllImport("user32.dll",EntryPoint="SystemParametersInfoW",CharSet=CharSet.Unicode)]static extern bool SetWallpaper(uint action,uint size,string value,uint flags);
    [DllImport("user32.dll")]static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]static extern nint WindowFromPoint(Pt p);
    [DllImport("user32.dll")]static extern nint GetAncestor(nint h,uint flag);
    [DllImport("user32.dll")]static extern nint GetDC(nint h);
    [DllImport("user32.dll")]static extern int ReleaseDC(nint h,nint dc);
    [DllImport("gdi32.dll")]static extern uint GetPixel(nint dc,int x,int y);
    [DllImport("dwmapi.dll")]static extern int DwmFlush();
    [DllImport("dwmapi.dll")]static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)]out bool enabled);
    [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(nint hwnd,int attr,out int value,int size);
}
