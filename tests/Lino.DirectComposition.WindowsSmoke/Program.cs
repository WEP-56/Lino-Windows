using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lino.ProxyAuth.WindowsSmoke;
using Microsoft.Web.WebView2.Core;

namespace Lino.DirectComposition.WindowsSmoke;

internal static class Program
{
    [STAThread]
    static int Main()
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" || !Environment.UserInteractive)
            return 78;
        FixtureIsolation.RequireCleanOverrides();
        using var fixture=new Fixture();
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var frame=new Border{Margin=new Thickness(30),Background=Brushes.Cyan,Focusable=true};
        var window=new Window{Title="Owned native DirectComposition feasibility probe",Content=frame,
            Width=650,Height=500,WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=Brushes.Cyan};
        window.Loaded+=async (_,_)=>{
            int result=1;
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(200));
                if(Environment.GetEnvironmentVariable("LINO_DCOMP_MODE")=="wpf-capture")
                    await CheckWpfCapture(window,frame,fixture,deadline.Token);
                else await Check(window,frame,fixture,deadline.Token);
                result=0;
            }
            catch(Exception e){Console.Error.WriteLine(e);}
            finally{window.Close();app.Shutdown(result);}
        };
        return app.Run(window);
    }

    static async Task Check(Window window,Border frame,Fixture fixture,CancellationToken token)
    {
        var owner=new WindowInteropHelper(window).Handle;
        // Positive readback control only: an ordinary WPF rounded red Border over
        // the same cyan WPF background. Remove it before creating the browser
        // visual. This establishes whether the owned desktop pixel sampler can
        // actually see blended edge pixels on this runner.
        frame.Child=new Border{Background=Brushes.Red,CornerRadius=new CornerRadius(8),SnapsToDevicePixels=false,UseLayoutRounding=false};
        window.Activate();
        await Until(()=>GetForegroundWindow()==owner,token);
        frame.UpdateLayout();
        await Task.Delay(250,token);
        var positive=await Patch("wpf-aa-positive-control",frame,owner,token);
        Require(positive.CoreColor(220,30,30)&&positive.OutsideColor(30,220,220)&&positive.Partial>=3,
            "positive WPF AA control produced real blended pixels; screen sampler can distinguish aliased from antialiased edge");
        frame.Child=null;frame.UpdateLayout();
        var profile=Directory.CreateTempSubdirectory("Lino-DComp-Probe-").FullName;
        var env=await CoreWebView2Environment.CreateAsync(null,profile).WaitAsync(token);
        var controller=await env.CreateCoreWebView2CompositionControllerAsync(owner).WaitAsync(token);
        nint state=0,raw=0;
        object? visual=null;
        string? mode=Environment.GetEnvironmentVariable("LINO_DCOMP_MODE");
        bool layer=mode=="winrt-layer",winrt=layer||mode=="winrt";
        Console.WriteLine($"Backend: {(layer?"Windows.UI.Composition LayerVisual geometric clip":winrt?"Windows.UI.Composition geometric clip":"DirectComposition rectangle clip")}");
        bool soft=false,squareTop=false;
        double radius=8;
        var core=controller.CoreWebView2;
        try
        {
            Marshal.ThrowExceptionForHR(winrt?CreateWinRtCompositionTarget(owner,layer,out state,out raw):CreateCompositionTarget(owner,out state,out raw));
            visual=Marshal.GetObjectForIUnknown(raw);
            Marshal.Release(raw);raw=0;
            controller.RootVisualTarget=visual;
            controller.DefaultBackgroundColor=System.Drawing.Color.Red;
            controller.IsVisible=true;
            System.Drawing.Rectangle Bounds()
            {
                var origin=frame.PointToScreen(new Point());
                var local=new Pt{X=(int)Math.Round(origin.X),Y=(int)Math.Round(origin.Y)};
                Require(ScreenToClient(owner,ref local),"native viewport coordinate conversion");
                var dpi=VisualTreeHelper.GetDpi(frame);
                return new(local.X,local.Y,(int)Math.Round(frame.ActualWidth*dpi.DpiScaleX),(int)Math.Round(frame.ActualHeight*dpi.DpiScaleY));
            }
            void Layout()
            {
                var b=Bounds();
                controller.Bounds=b;
                float r=(float)(radius*VisualTreeHelper.GetDpi(frame).DpiScaleX);
                Marshal.ThrowExceptionForHR(winrt?UpdateWinRtCompositionTarget(state,b.Left,b.Top,b.Width,b.Height,r,soft,squareTop):
                    UpdateCompositionTarget(state,b.Left,b.Top,b.Width,b.Height,r,soft,squareTop));
                controller.NotifyParentWindowPositionChanged();
            }
            frame.SizeChanged+=(_,_)=>Layout();
            window.LocationChanged+=(_,_)=>Layout();

            System.Drawing.Point Relative(MouseEventArgs e)
            {
                var p=e.GetPosition(frame);var dpi=VisualTreeHelper.GetDpi(frame);
                return new((int)Math.Round(p.X*dpi.DpiScaleX),(int)Math.Round(p.Y*dpi.DpiScaleY));
            }
            frame.MouseMove+=(_,e)=>controller.SendMouseInput(CoreWebView2MouseEventKind.Move,
                e.LeftButton==MouseButtonState.Pressed?CoreWebView2MouseEventVirtualKeys.LeftButton:CoreWebView2MouseEventVirtualKeys.None,0,Relative(e));
            frame.MouseLeftButtonDown+=(_,e)=>{
                controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
                controller.SendMouseInput(CoreWebView2MouseEventKind.LeftButtonDown,CoreWebView2MouseEventVirtualKeys.LeftButton,0,Relative(e));
                e.Handled=true;
            };
            frame.MouseLeftButtonUp+=(_,e)=>{
                controller.SendMouseInput(CoreWebView2MouseEventKind.LeftButtonUp,CoreWebView2MouseEventVirtualKeys.None,0,Relative(e));
                e.Handled=true;
            };

            Layout();
            core.Navigate(fixture.Base+"page");
            await Until(()=>core.DocumentTitle=="Composition ready",token);
            window.Activate();
            await Until(()=>GetForegroundWindow()==owner,token);
            await Task.Delay(350,token);
            var hard=await Patch("hard-red-cyan",frame,owner,token);
            Require(hard.CoreColor(220,30,30)&&hard.OutsideColor(30,220,220),"hard clip exposes actual cyan WPF under red native browser");
            soft=true;Layout();await Task.Delay(300,token);
            var blended=await Patch("soft-red-cyan",frame,owner,token);
            Console.WriteLine($"Red/cyan partial-color edge pixels: HARD={hard.Partial}, SOFT={blended.Partial}.");
            Require(blended.CoreColor(220,30,30)&&blended.OutsideColor(30,220,220)&&
                blended.Partial>=3 && (winrt||blended.Partial>hard.Partial+2),"native SOFT geometric clip genuinely antialiases edge instead of binary pixels");

            frame.Background=Brushes.Black;window.Background=Brushes.Black;
            await core.ExecuteScriptAsync("document.documentElement.style.background='white'").WaitAsync(token);
            await Task.Delay(300,token);
            var gray=await Patch("soft-white-black",frame,owner,token,gray:true);
            Require(gray.GrayCore && gray.GrayOutside && gray.Partial>=3,"same native SOFT edge blends independently over black beneath white webpage");
            Console.WriteLine($"White/black partial-color edge pixels: {gray.Partial}.");
            squareTop=true;Layout();await Task.Delay(200,token);
            var junction=await Patch("square-find-junction",frame,owner,token,gray:true);
            Require(junction.GrayCore&&!junction.GrayOutside&&junction.Partial==0,"top square junction no rounded edge under a Find bar");
            squareTop=false;radius=0;Layout();await Task.Delay(200,token);
            var square=await Patch("square-full-frame",frame,owner,token,gray:true);
            Require(square.GrayCore&&!square.GrayOutside&&square.Partial==0,"radius zero removes corner clipping");
            radius=8;Layout();await Task.Delay(200,token);
            var restored=await Patch("soft-restored",frame,owner,token,gray:true);
            Require(restored.GrayOutside&&restored.Partial>=3,"rounded visual restored");
            window.Width-=100;await Task.Delay(250,token);
            var resized=await Patch("soft-resized",frame,owner,token,gray:true);
            Require(resized.GrayOutside&&resized.Partial>=3,"native geometric clip follows physical resize");

            // A real mouse click hits the WPF client area; the host sends its
            // native CompositionController input without synthetic JS events.
            Click(owner,frame.PointToScreen(new Point(70,70)));
            await Until(()=>core.DocumentTitle=="Composition clicked",token);
            Console.WriteLine("PASS trusted native mouse click delivered through direct composition controller.");
            await UntilAsync(async()=>await core.ExecuteScriptAsync("document.querySelector('video').readyState>=2 && document.querySelector('video').currentTime>0").WaitAsync(token)=="true",token);
            var frames=await core.ExecuteScriptAsync("document.querySelector('video').getVideoPlaybackQuality().totalVideoFrames").WaitAsync(token);
            Require(int.TryParse(frames,out int count)&&count>0,"real native video frames decoded/played");
            Console.WriteLine($"PASS owned native WebM playing, decoded frames={count}.");

            Click(owner,frame.PointToScreen(new Point(70,120)));
            await UntilAsync(async()=>await core.ExecuteScriptAsync("document.pictureInPictureElement===document.querySelector('video')").WaitAsync(token)=="true",token);
            Console.WriteLine("PASS native picture-in-picture entered via trusted input.");
            await core.ExecuteScriptAsync("document.exitPictureInPicture()").WaitAsync(token);
            await UntilAsync(async()=>await core.ExecuteScriptAsync("document.pictureInPictureElement===null").WaitAsync(token)=="true",token);
            window.Activate();await Until(()=>GetForegroundWindow()==owner,token);

            Click(owner,frame.PointToScreen(new Point(70,170)));
            await Until(()=>controller.CoreWebView2.ContainsFullScreenElement,token);
            radius=0;Layout();await Task.Delay(250,token);
            await core.ExecuteScriptAsync("document.exitFullscreen()").WaitAsync(token);
            await Until(()=>!controller.CoreWebView2.ContainsFullScreenElement,token);
            radius=8;Layout();
            Console.WriteLine("PASS real content fullscreen entry/exit and clip state.");

            Click(owner,frame.PointToScreen(new Point(70,220)));
            TypeOwned(owner,'Z');
            await UntilAsync(async()=>await core.ExecuteScriptAsync("document.querySelector('input').value").WaitAsync(token)=="\"Z\"",token);
            Console.WriteLine("PASS actual native keyboard input reaches focused composition webpage.");
            Console.WriteLine("DirectComposition feasibility only. Existing Lino HWND/Space/drag/Agent integration and real-device DRM remain unverified.");
        }
        finally
        {
            controller.RootVisualTarget=null;
            controller.Close();
            if(raw!=0)Marshal.Release(raw);
            if(visual is not null&&Marshal.IsComObject(visual))Marshal.FinalReleaseComObject(visual);
            if(state!=0){if(winrt)DestroyWinRtCompositionTarget(state);else DestroyCompositionTarget(state);}
        }
    }

    // Deliberately a separate feasibility branch, never the shipping renderer.
    // Microsoft's WPF composition control captures the browser into a WPF
    // Image and thus has documented DRM/FPS tradeoffs even if the clip passes.
    static async Task CheckWpfCapture(Window window,Border frame,Fixture fixture,CancellationToken token)
    {
        Console.WriteLine("Official WPF WebView2CompositionControl capture backend: independent visual proof only; DRM and FPS compatibility not claimed.");
        var owner=new WindowInteropHelper(window).Handle;
        var profile=Directory.CreateTempSubdirectory("Lino-WpfCapture-Probe-").FullName;
        var env=await CoreWebView2Environment.CreateAsync(null,profile).WaitAsync(token);
        using var view=new Microsoft.Web.WebView2.Wpf.WebView2CompositionControl
        {
            UseLayoutRounding=false,SnapsToDevicePixels=false
        };
        frame.Child=view;
        double radius=8;
        void Clip()
        {
            if(view.ActualWidth>0&&view.ActualHeight>0)
                view.Clip=new RectangleGeometry(new Rect(0,0,view.ActualWidth,view.ActualHeight),radius,radius);
        }
        view.SizeChanged+=(_,_)=>Clip();
        frame.UpdateLayout();Clip();
        await view.EnsureCoreWebView2Async(env).WaitAsync(token);
        var core=view.CoreWebView2;
        core.Navigate(fixture.Base+"page");
        await Until(()=>core.DocumentTitle=="Composition ready",token);
        window.Activate();await Until(()=>GetForegroundWindow()==owner,token);
        await Task.Delay(600,token);
        var red=await Patch("wpf-capture-red-cyan",frame,owner,token);
        Require(red.CoreColor(220,30,30)&&red.OutsideColor(30,220,220)&&red.Partial>=3,
            "official capture control truly antialiases rendered native page against contrasting WPF background");
        frame.Background=Brushes.Black;window.Background=Brushes.Black;
        await core.ExecuteScriptAsync("document.documentElement.style.background='white'").WaitAsync(token);
        await Task.Delay(500,token);
        var gray=await Patch("wpf-capture-white-black",frame,owner,token,gray:true);
        Require(gray.GrayCore&&gray.GrayOutside&&gray.Partial>=3,
            "official capture-control antialias remains over second contrasting background");
        window.Width-=100;await Task.Delay(300,token);
        var resized=await Patch("wpf-capture-resized",frame,owner,token,gray:true);
        Require(resized.GrayCore&&resized.GrayOutside&&resized.Partial>=3,"capture-control geometry after resize");
        // True native input into the control, not DOM-dispatched events.
        Click(owner,frame.PointToScreen(new Point(70,70)));
        await Until(()=>core.DocumentTitle=="Composition clicked",token);
        await UntilAsync(async()=>await core.ExecuteScriptAsync("document.querySelector('video').readyState>=2 && document.querySelector('video').currentTime>0").WaitAsync(token)=="true",token);
        var decoded=await core.ExecuteScriptAsync("document.querySelector('video').getVideoPlaybackQuality().totalVideoFrames").WaitAsync(token);
        Require(int.TryParse(decoded,out var count)&&count>0,"owned unprotected WebM decoded");
        // Verify actual image pixels, not merely a decoder counter. Pause one
        // owned non-DRM frame and compare distinct color samples from its
        // same-origin canvas with the physically composited WPF image.
        using(var samples=System.Text.Json.JsonDocument.Parse(await core.ExecuteScriptAsync("""
            (()=>{const v=document.querySelector('video');v.pause();
            const c=document.createElement('canvas');c.width=v.videoWidth;c.height=v.videoHeight;
            const ctx=c.getContext('2d');ctx.drawImage(v,0,0);const b=v.getBoundingClientRect();
            const out=[];for(const y of [.25,.5,.75])for(const x of [.25,.5,.75]){
              const d=ctx.getImageData(Math.floor(x*c.width),Math.floor(y*c.height),1,1).data;
              out.push({x:b.left+x*b.width,y:b.top+y*b.height,r:d[0],g:d[1],b:d[2]});
            }return out})()
            """).WaitAsync(token)))
        {
            await Task.Delay(350,token);DwmFlush();
            nint dc=GetDC(0);Require(dc!=0,"visible video sample DC");int matched=0;
            try
            {
                foreach(var sample in samples.RootElement.EnumerateArray())
                {
                    int r=sample.GetProperty("r").GetInt32(),g=sample.GetProperty("g").GetInt32(),b=sample.GetProperty("b").GetInt32();
                    // Use colorful/non-extreme values to distinguish a black
                    // captured placeholder or the plain white background.
                    if(Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b))<35)continue;
                    var screen=frame.PointToScreen(new Point(sample.GetProperty("x").GetDouble(),sample.GetProperty("y").GetDouble()));
                    var at=new Pt{X=(int)Math.Round(screen.X),Y=(int)Math.Round(screen.Y)};
                    Require(GetForegroundWindow()==owner&&GetAncestor(WindowFromPoint(at),2)==owner,"only exact owned visible video pixel sampled");
                    uint observed=GetPixel(dc,at.X,at.Y);Require(observed!=uint.MaxValue,"visible video pixel available");
                    if(Math.Abs((byte)observed-r)<65&&Math.Abs((byte)(observed>>8)-g)<65&&Math.Abs((byte)(observed>>16)-b)<65)matched++;
                }
            }
            finally{ReleaseDC(0,dc);}
            Require(matched>=2,"the real captured non-DRM video image contains expected decoded colors, not a blank placeholder");
            Console.WriteLine($"PASS captured video compositor color samples matching paused non-DRM frame={matched}.");
        }
        await core.ExecuteScriptAsync("document.querySelector('video').play()").WaitAsync(token);
        Console.WriteLine($"PASS WPF capture visual AA, two contrast pairs, resize, native click, ordinary decoded video frames={count}. This does not prove presented frame-rate or protected-media playback.");
        Click(owner,frame.PointToScreen(new Point(70,120)));
        await UntilAsync(async()=>await core.ExecuteScriptAsync("document.pictureInPictureElement===document.querySelector('video')").WaitAsync(token)=="true",token);
        await core.ExecuteScriptAsync("document.exitPictureInPicture()").WaitAsync(token);
        await UntilAsync(async()=>await core.ExecuteScriptAsync("document.pictureInPictureElement===null").WaitAsync(token)=="true",token);
        Console.WriteLine("PASS WPF capture ordinary video PiP entry and exit.");
        window.Activate();await Until(()=>GetForegroundWindow()==owner,token);
        Click(owner,frame.PointToScreen(new Point(70,170)));
        await Until(()=>core.ContainsFullScreenElement,token);
        radius=0;Clip();
        await core.ExecuteScriptAsync("document.exitFullscreen()").WaitAsync(token);
        await Until(()=>!core.ContainsFullScreenElement,token);
        radius=8;Clip();
        Console.WriteLine("PASS WPF capture document fullscreen entry/exit.");
        Click(owner,frame.PointToScreen(new Point(70,220)));
        TypeOwned(owner,'Z');
        await UntilAsync(async()=>await core.ExecuteScriptAsync("document.querySelector('input').value").WaitAsync(token)=="\"Z\"",token);
        Console.WriteLine("PASS WPF capture native keyboard input.");
    }

    sealed record Pixels(byte[] Data,int Size,int Partial)
    {
        (byte R,byte G,byte B) At(int x,int y){int i=(y*Size+x)*4;return(Data[i+2],Data[i+1],Data[i]);}
        public bool CoreColor(int r,int g,int b){var p=At(Size-2,Size-2);return p.R>=r&&p.G<=g&&p.B<=b;}
        public bool OutsideColor(int r,int g,int b){var p=At(0,0);return p.R<=r&&p.G>=g&&p.B>=b;}
        public bool GrayCore{get{var p=At(Size-2,Size-2);return p.R>230&&p.G>230&&p.B>230;}}
        public bool GrayOutside{get{var p=At(0,0);return p.R<25&&p.G<25&&p.B<25;}}
    }

    static async Task<Pixels> Patch(string label,Border frame,nint owner,CancellationToken token,bool gray=false)
    {
        await Until(()=>GetForegroundWindow()==owner,token);
        var origin=frame.PointToScreen(new Point());
        int size=Math.Max(24,(int)Math.Round(24*VisualTreeHelper.GetDpi(frame).DpiScaleX));
        var pixels=new byte[size*size*4];int partial=0;
        DwmFlush();
        nint dc=GetDC(0);
        Require(dc!=0,"desktop pixel readback available");
        try
        {
            for(int y=0;y<size;y++)for(int x=0;x<size;x++)
            {
                var p=new Pt{X=(int)Math.Round(origin.X)+x,Y=(int)Math.Round(origin.Y)+y};
                Require(GetForegroundWindow()==owner&&GetAncestor(WindowFromPoint(p),2)==owner,"only exact owned foreground patch captured");
                uint value=GetPixel(dc,p.X,p.Y);
                Require(value!=uint.MaxValue,"native desktop pixel available");
                int i=(y*size+x)*4;
                byte r=(byte)value,g=(byte)(value>>8),b=(byte)(value>>16);
                pixels[i]=b;pixels[i+1]=g;pixels[i+2]=r;pixels[i+3]=255;
                if(gray?r is >25 and <230 && Math.Abs(r-g)<10&&Math.Abs(r-b)<10:
                    r is >25 and <230 && g is >25 and <230 && b is >25 and <230 && Math.Abs(g-b)<10)
                    partial++;
            }
        }
        finally{ReleaseDC(0,dc);}
        var output=Environment.GetEnvironmentVariable("LINO_DCOMP_ARTIFACTS");
        if(!string.IsNullOrWhiteSpace(output))
        {
            Directory.CreateDirectory(output);
            var bitmap=BitmapSource.Create(size,size,96,96,PixelFormats.Bgr32,null,pixels,size*4);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create(Path.Combine(output,label+".png"));png.Save(stream);
        }
        Console.WriteLine($"Patch {label} actual {size}x{size}: partial={partial}, first RGB={pixels[2]}/{pixels[1]}/{pixels[0]}, last RGB={pixels[^2]}/{pixels[^3]}/{pixels[^4]}.");
        var colors=new Dictionary<(byte R,byte G,byte B),int>();
        for(int y=0;y<size;y++)
        {
            var row=new StringBuilder(size);
            for(int x=0;x<size;x++)
            {
                int i=(y*size+x)*4;var key=(pixels[i+2],pixels[i+1],pixels[i]);
                colors[key]=colors.GetValueOrDefault(key)+1;
                row.Append(gray?(key.Item1<25?'.':key.Item1>230?'#':'+'):(key.Item1<25?'.':key.Item1>230?'#':'+'));
            }
            if(y<Math.Min(size,14))Console.WriteLine(row);
        }
        Console.WriteLine("RGB inventory: "+string.Join(" ",colors.OrderByDescending(k=>k.Value).Take(24).Select(k=>$"{k.Key}:{k.Value}")));
        return new(pixels,size,partial);
    }

    static async Task Until(Func<bool> f,CancellationToken token){while(!f())await Task.Delay(60,token);}
    static async Task UntilAsync(Func<Task<bool>> f,CancellationToken token){while(!await f())await Task.Delay(60,token);}
    static void Require(bool ok,string detail){if(!ok)throw new InvalidOperationException(detail);}
    static void Click(nint owner,Point screen)
    {
        var p=new Pt{X=(int)Math.Round(screen.X),Y=(int)Math.Round(screen.Y)};
        bool Target()=>GetForegroundWindow()==owner&&GetAncestor(WindowFromPoint(p),2)==owner;
        Require(Target()&&(GetAsyncKeyState(1)&0x8000)==0&&SetCursorPos(p.X,p.Y)&&GetCursorPos(out var actual)&&actual.X==p.X&&actual.Y==p.Y&&Target(),"only exact owned native input");
        uint count=SendInput(2,[Mouse(2),Mouse(4)],Marshal.SizeOf<NativeInput>());
        if(count==1&&Target())SendInput(1,[Mouse(4)],Marshal.SizeOf<NativeInput>());
        Require(count==2,"real mouse click delivered");
    }
    static NativeInput Mouse(uint flags)=>new(){Kind=0,Data=new(){Mouse=new(){Flags=flags}}};
    static void TypeOwned(nint owner,char c)
    {
        Require(GetForegroundWindow()==owner,"only exact owned foreground keyboard input");
        uint sent=SendInput(2,[new NativeInput{Kind=1,Data=new(){Key=new(){Scan=c,Flags=4}}},
            new NativeInput{Kind=1,Data=new(){Key=new(){Scan=c,Flags=6}}}],Marshal.SizeOf<NativeInput>());
        Require(sent==2,"native Unicode keystroke delivered");
    }

    [StructLayout(LayoutKind.Sequential)]struct Pt{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]struct NativeInput{public uint Kind;public InputUnion Data;}
    [StructLayout(LayoutKind.Explicit)]struct InputUnion{[FieldOffset(0)]public MouseData Mouse;[FieldOffset(0)]public KeyboardData Key;}
    [StructLayout(LayoutKind.Sequential)]struct MouseData{public int X,Y;public uint MouseDataValue,Flags,Time;public UIntPtr Extra;}
    [StructLayout(LayoutKind.Sequential)]struct KeyboardData{public ushort Vk,Scan;public uint Flags,Time;public UIntPtr Extra;}
    [DllImport("LinoDCompProbe.dll")]static extern int CreateCompositionTarget(nint hwnd,out nint state,out nint browserVisual);
    [DllImport("LinoDCompProbe.dll")]static extern int UpdateCompositionTarget(nint state,float left,float top,float width,float height,float radius,[MarshalAs(UnmanagedType.Bool)]bool soft,[MarshalAs(UnmanagedType.Bool)]bool squareTop);
    [DllImport("LinoDCompProbe.dll")]static extern void DestroyCompositionTarget(nint state);
    [DllImport("LinoDCompProbe.dll")]static extern int CreateWinRtCompositionTarget(nint hwnd,[MarshalAs(UnmanagedType.Bool)]bool flattened,out nint state,out nint browserVisual);
    [DllImport("LinoDCompProbe.dll")]static extern int UpdateWinRtCompositionTarget(nint state,float left,float top,float width,float height,float radius,[MarshalAs(UnmanagedType.Bool)]bool soft,[MarshalAs(UnmanagedType.Bool)]bool squareTop);
    [DllImport("LinoDCompProbe.dll")]static extern void DestroyWinRtCompositionTarget(nint state);
    [DllImport("user32.dll")]static extern bool ScreenToClient(nint h,ref Pt p);
    [DllImport("user32.dll")]static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]static extern nint WindowFromPoint(Pt p);
    [DllImport("user32.dll")]static extern nint GetAncestor(nint h,uint mode);
    [DllImport("user32.dll")]static extern nint GetDC(nint h);
    [DllImport("user32.dll")]static extern int ReleaseDC(nint h,nint dc);
    [DllImport("gdi32.dll")]static extern uint GetPixel(nint dc,int x,int y);
    [DllImport("dwmapi.dll")]static extern int DwmFlush();
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")]static extern bool GetCursorPos(out Pt p);
    [DllImport("user32.dll")]static extern uint SendInput(uint c,NativeInput[] inputs,int size);

    sealed class Fixture:IDisposable
    {
        readonly TcpListener listener=new(IPAddress.Loopback,0);
        readonly CancellationTokenSource cancel=new();
        readonly byte[] video;
        public string Base{get;}
        public Fixture()
        {
            using var source=typeof(Fixture).Assembly.GetManifestResourceStream("Probe.Video")!;
            using var memory=new MemoryStream();source.CopyTo(memory);video=memory.ToArray();
            listener.Start();Base=$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";_=Serve();
        }
        async Task Serve()
        {
            try
            {
                while(!cancel.IsCancellationRequested)
                {
                    var client=await listener.AcceptTcpClientAsync(cancel.Token);_=Respond(client);
                }
            }catch(OperationCanceledException){}catch(SocketException){}catch(ObjectDisposedException){}
        }
        async Task Respond(TcpClient client)
        {
            using(client)
            try
            {
                var token=cancel.Token;using var stream=client.GetStream();using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
                var line=await reader.ReadLineAsync(token);if(line is null)return;
                string path=line.Split(' ')[1];
                while(!string.IsNullOrEmpty(await reader.ReadLineAsync(token))){}
                byte[] body=path=="/clip.webm"?video:Encoding.UTF8.GetBytes("""
                    <!doctype html><meta charset="utf-8"><title>Composition ready</title>
                    <style>html{background:red}body{margin:0}button,input{position:absolute;left:20px;width:100px;height:40px}
                    #play{top:50px}#pip{top:100px}#full{top:150px}input{top:200px}video{position:absolute;left:220px;top:60px;width:180px}
                    </style><button id=play>Play video</button><button id=pip>PiP</button><button id=full>Fullscreen</button><input aria-label="Input">
                    <video src="/clip.webm" muted loop playsinline preload=auto></video>
                    <script>
                    const video=document.querySelector('video');
                    document.getElementById('play').addEventListener('click',e=>{if(e.isTrusted){document.title='Composition clicked';video.play()}});
                    document.getElementById('pip').addEventListener('click',e=>{if(e.isTrusted)video.requestPictureInPicture()});
                    document.getElementById('full').addEventListener('click',e=>{if(e.isTrusted)document.documentElement.requestFullscreen()});
                    </script>
                    """);
                string type=path=="/clip.webm"?"video/webm":"text/html; charset=utf-8";
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"),token);
                await stream.WriteAsync(body,token);
            }catch(IOException){}catch(OperationCanceledException){}
        }
        public void Dispose(){cancel.Cancel();listener.Stop();cancel.Dispose();}
    }
}
