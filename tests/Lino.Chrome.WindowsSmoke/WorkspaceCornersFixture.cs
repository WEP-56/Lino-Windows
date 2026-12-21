using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lino.Core;
using Lino.Windows;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Chrome.WindowsSmoke;

static partial class Program
{
    private static async Task RunWorkspaceCorners(MainWindow window)
    {
        Check(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted" && Environment.UserInteractive,
            "native pixel and input test requires disposable hosted Windows desktop");
        using var fixture=new ContentFullscreenFixture();
        var surface=Find<TabSurface>(window,"Surface");
        var card=Find<Border>(window,"Card");
        var seam=Find<Border>(window,"PageSeam");
        var content=Find<Grid>(window,"ContentGrid");
        var find=Find<Border>(window,"FindBar");
        var findText=Find<TextBox>(window,"FindText");
        var caption=Find<FrameworkElement>(window,"WindowCaption");
        var owner=new WindowInteropHelper(window).Handle;
        var source=HwndSource.FromHwnd(owner)!;
        var methods=BindingFlags.Instance|BindingFlags.NonPublic;
        var open=typeof(MainWindow).GetMethod("OpenExternalAddress",methods)!;
        var select=typeof(MainWindow).GetMethod("SelectTab",methods)!;
        var state=new Dictionary<string,TabPageState>();
        surface.PageChanged+=p=>state[p.TabId]=p;
        bool Ready(string title)=>state.Values.Any(p=>p.Title==title&&!p.IsLoading&&p.Error==null);
        WebView2? Visible()=>((Grid)surface.Content).Children.OfType<WebView2>().FirstOrDefault(v=>v.IsVisible&&v.Handle!=0&&v.CoreWebView2!=null);
        async Task Region(bool rounded,bool squareTop,string phase)
        {
            try
            {
                await Until(()=>Visible() is {} view && CorrectRegion(view.Handle,rounded,squareTop),phase,attempts:150);
            }
            catch
            {
                if(Visible() is { } view)
                    DiagnoseCornerRegion(view,surface);
                throw;
            }
            Check(card.CornerRadius==new CornerRadius(rounded?8:0) && seam.CornerRadius==card.CornerRadius &&
                (rounded?content.Clip is RectangleGeometry{RadiusX:8,RadiusY:8}:content.Clip==null),
                "matching WPF Home/Find/error content mask and native corner radius: "+phase);
        }

        if(SystemParameters.HighContrast)
        {
            Check(card.CornerRadius==new CornerRadius(0)&&seam.Visibility==Visibility.Collapsed,
                "high contrast keeps square workspace and suppresses cosmetic shadow");
            return;
        }
        Check(card.CornerRadius==new CornerRadius(8) && content.Clip is RectangleGeometry{RadiusX:8,RadiusY:8},
            "opaque Home and parent frame use the shared 8-DIP radius");
        window.Activate();
        open.Invoke(window,[fixture.Origin+"/workspace-corners"]);
        await Until(()=>Ready("Workspace corners ready")&&Visible()!=null,"native WebView2 page loaded",attempts:450);
        var first=Visible()!;
        string firstTab=state.Values.Single(p=>p.Title=="Workspace corners ready").TabId;
        await Region(true,false,"all four native corners clipped");
        Check(seam.Effect!=null&&!seam.IsHitTestVisible&&card.Effect==null,"original shadow remains independent of the HWND");
        await Until(()=>CornerForeground()==owner,"owned fixture is foreground");
        await Task.Delay(300);
        CaptureOwnedCorner(owner,first.Handle);
        Check(CornerHit(first.Handle,false),"native hit testing excludes clipped corner and hits page interior");

        typeof(MainWindow).GetMethod("OpenFind",methods)!.Invoke(window,null);
        await Until(()=>find.IsVisible,"Find bar shown");
        await Region(true,true,"Find bar to WebView junction is square; bottom outer corners remain round");
        Check(CornerHit(first.Handle,true),"native hit test includes newly square top junction");
        KeyDown(findText,source,Key.Escape);
        await Until(()=>!find.IsVisible,"Find bar hidden");
        await Region(true,false,"top corners restored after Find closes");

        var before=WindowBounds(first.Handle);
        window.Width=Math.Max(window.MinWidth,window.Width-100);
        await Until(()=>WindowBounds(first.Handle).Right-WindowBounds(first.Handle).Left!=before.Right-before.Left,
            "native HWND width changed");
        await Region(true,false,"region resized to exact new native extent");

        KeyDown(window,source,Key.F11);
        await Until(()=>!caption.IsVisible,"user frame fullscreen");
        await Region(false,false,"frame fullscreen removes native region");
        KeyDown(window,source,Key.F11);
        await Until(()=>caption.IsVisible,"user fullscreen restored");
        await Region(true,false,"frame exits fullscreen and restores rounding");

        window.Activate();
        await Until(()=>CornerForeground()==owner,"owned fixture regained foreground");
        OwnedClick(owner,first.Handle,first.PointToScreen(new Point(70,70)));
        await Until(()=>first.CoreWebView2.ContainsFullScreenElement&&!caption.IsVisible,"real native media-style content fullscreen",attempts:150);
        await Region(false,false,"document fullscreen removes region");
        KeyDown(window,source,Key.F11);
        await Until(()=>!first.CoreWebView2.ContainsFullScreenElement&&caption.IsVisible,"document fullscreen exited");
        await Region(true,false,"document fullscreen restored rounded region");

        open.Invoke(window,[fixture.Origin+"/workspace-corners-next"]);
        await Until(()=>Ready("Workspace corners next")&&Visible()!=null&&Visible()!=first,"second native tab shown",attempts:450);
        await Region(true,false,"new tab has own rounded HWND region");
        Check(!first.IsVisible,"departed tab hidden");
        var session=(BrowserSession)typeof(MainWindow).GetField("session",methods)!.GetValue(window)!;
        var original=session.Spaces.SelectMany(s=>s.Tabs).Single(t=>t.Id==Guid.Parse(firstTab));
        select.Invoke(window,[original]);
        await Until(()=>Visible()==first,"original HWND restored after tab switch");
        await Region(true,false,"cached tab restores correct native clipping");
        Console.WriteLine("PASS native workspace 8-DIP corner region, owned compositor pixels and hit testing, independent shadow, Find junction, resize, frame/document fullscreen and both tab identities.");
    }

    private static bool CorrectRegion(nint hwnd,bool rounded,bool squareTop)
    {
        var b=WindowBounds(hwnd);int w=b.Right-b.Left,h=b.Bottom-b.Top;
        if(w<30 || h<30)return false;
        nint region=CornerCreateRectRgn(0,0,0,0);
        if(region==0)return false;
        try
        {
            int type=CornerGetWindowRgn(hwnd,region);
            if(!rounded)return type==0;
            if(type!=3 || CornerGetRgnBox(region,out var bound)==0)return false;
            int radius=(int)Math.Round(8*CornerDpi(hwnd)/96d,MidpointRounding.AwayFromZero);
            bool Point(int x,int y)=>CornerPtInRegion(region,x,y);
            return bound.Left==0&&bound.Top==0&&bound.Right==w&&bound.Bottom==h&&
                Point(0,0)==squareTop&&Point(w-1,0)==squareTop&&
                !Point(0,h-1)&&!Point(w-1,h-1)&&Point(w/2,0)&&Point(0,h/2)&&Point(w-1,h/2)&&Point(w/2,h-1)&&
                Point(radius+1,radius+1)&&Point(w-radius-2,h-radius-2);
        }
        finally{CornerDeleteObject(region);}
    }

    private static void DiagnoseCornerRegion(WebView2 view,TabSurface surface)
    {
        var hwnd=view.Handle;
        var b=WindowBounds(hwnd);
        int w=b.Right-b.Left,h=b.Bottom-b.Top,dpi=(int)CornerDpi(hwnd);
        int r=(int)Math.Round(8*dpi/96d,MidpointRounding.AwayFromZero);
        CornerGetPid(hwnd,out uint ownerPid);
        var fields=BindingFlags.Instance|BindingFlags.NonPublic;
        Console.WriteLine($"DIAG view={view.GetType().FullName}, hwnd=0x{hwnd:X}, ownerPid={ownerPid}, fixturePid={Environment.ProcessId}, rect={b.Left},{b.Top}..{b.Right},{b.Bottom}, size={w}x{h}, dpi={dpi}, WPF actual={view.ActualWidth}x{view.ActualHeight}, radiusDP={surface.WorkspaceCornerRadius}, squareDP={surface.WorkspaceSquareTop}");
        foreach(string key in new[]{"radius","squareTop","contentFullscreen","scheduled","last","clippedHandle","lastRegionOutcome"})
            Console.WriteLine($"DIAG {key}={view.GetType().GetField(key,fields)?.GetValue(view)}");
        void Report(nint region,string label,int type)
        {
            int boxType=CornerGetRgnBox(region,out var box);
            string points=string.Join(",",new (int X,int Y)[]{(0,0),(w-1,0),(0,h-1),(w-1,h-1),(w/2,0),(0,h/2),(w-1,h/2),(w/2,h-1),(r+1,r+1),(w-r-2,h-r-2)}.Select(p=>$"({p.X},{p.Y})={CornerPtInRegion(region,p.X,p.Y)}"));
            Console.WriteLine($"DIAG {label}: type={type}, boxType={boxType}, bbox={box.Left},{box.Top}..{box.Right},{box.Bottom}; pts={points}");
        }
        nint actual=CornerCreateRectRgn(0,0,0,0);
        if(actual!=0){try{Report(actual,"actual host",CornerGetWindowRgn(hwnd,actual));}finally{CornerDeleteObject(actual);}}
        foreach(var delta in new[]{0,1})
        {
            nint expected=CornerCreateRoundRect(0,0,w+delta,h+delta,2*r,2*r);
            if(expected!=0){try{Report(expected,"GDI nominal extent plus "+delta,-1);}finally{CornerDeleteObject(expected);}}
        }
        // Enumerate direct children of the exact owned HwndHost only, not arbitrary windows.
        for(nint child=FixtureGetWindow(hwnd,5);child!=0;child=FixtureGetWindow(child,2))
        {
            var childBounds=WindowBounds(child);
            CornerGetPid(child,out uint childPid);
            nint rg=CornerCreateRectRgn(0,0,0,0);
            try
            {
                Console.WriteLine($"DIAG child=0x{child:X}, pid={childPid}, rect={childBounds.Left},{childBounds.Top}..{childBounds.Right},{childBounds.Bottom}, regionType={CornerGetWindowRgn(child,rg)}");
            }
            finally{CornerDeleteObject(rg);}
        }
    }

    private static bool CornerHit(nint hwnd,bool squareTop)
    {
        var b=WindowBounds(hwnd);
        bool Page(int x,int y)
        {
            nint hit=CornerWindowFromPoint(new CornerPoint{X=x,Y=y});
            return hit==hwnd||CornerIsChild(hwnd,hit);
        }
        return Page(b.Left,b.Top)==squareTop && !Page(b.Right-1,b.Bottom-1)&&
            Page((b.Left+b.Right)/2,(b.Top+b.Bottom)/2);
    }

    private static void CaptureOwnedCorner(nint owner,nint hwnd)
    {
        var b=WindowBounds(hwnd);
        int radius=(int)Math.Round(8*CornerDpi(hwnd)/96d,MidpointRounding.AwayFromZero);
        int size=Math.Max(24,radius*3);
        var pixels=new byte[size*size*4];
        Check(CornerForeground()==owner,"exact owned foreground before pixel sampling");
        nint dc=CornerGetDC(0);
        Check(dc!=0,"desktop pixel DC available");
        try
        {
            for(int y=0;y<size;y++)for(int x=0;x<size;x++)
            {
                var p=new CornerPoint{X=b.Left+x,Y=b.Top+y};
                if(CornerAncestor(CornerWindowFromPoint(p),2)!=owner)throw new InvalidOperationException("Refusing any pixel outside the owned fixture.");
                uint rgb=CornerGetPixel(dc,p.X,p.Y);
                if(rgb==uint.MaxValue)throw new InvalidOperationException("Desktop pixel read failed.");
                int i=(y*size+x)*4;
                pixels[i]=(byte)(rgb>>16);pixels[i+1]=(byte)(rgb>>8);pixels[i+2]=(byte)rgb;pixels[i+3]=255;
            }
        }
        finally{CornerReleaseDC(0,dc);}
        Check(CornerForeground()==owner,"exact owned foreground after pixel sampling");
        bool Pink(int x,int y){int i=(y*size+x)*4;return pixels[i]>230&&pixels[i+1]<30&&pixels[i+2]>230;}
        Check(!Pink(0,0)&&Pink(radius+2,radius+2),"actual compositor pixels expose frame at clipped corner and retain page interior");
        string? output=Environment.GetEnvironmentVariable("LINO_WORKSPACE_CORNER_ARTIFACT");
        if(!string.IsNullOrWhiteSpace(output))
        {
            Directory.CreateDirectory(output);
            var bitmap=BitmapSource.Create(size,size,96,96,PixelFormats.Bgr32,null,pixels,size*4);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=File.Create(Path.Combine(output,"workspace-corner-owned.png"));encoder.Save(file);
        }
    }

    private static void OwnedClick(nint owner,nint view,Point screen)
    {
        var p=new CornerPoint{X=(int)Math.Round(screen.X),Y=(int)Math.Round(screen.Y)};
        bool Target()
        {
            nint hit=CornerWindowFromPoint(p);
            return CornerForeground()==owner && (hit==view||CornerIsChild(view,hit));
        }
        Check(Target()&&(CornerKeyState(1)&0x8000)==0&&CornerSetCursor(p.X,p.Y)&&CornerCursor(out var actual)&&
            actual.X==p.X&&actual.Y==p.Y&&Target(),"trusted click exact owned native page");
        uint sent=CornerSendInput(2,[new CornerInput{Kind=0,Mouse=new(){Flags=2}},new CornerInput{Kind=0,Mouse=new(){Flags=4}}],Marshal.SizeOf<CornerInput>());
        if(sent==1&&Target())CornerSendInput(1,[new CornerInput{Kind=0,Mouse=new(){Flags=4}}],Marshal.SizeOf<CornerInput>());
        Check(sent==2,"trusted native input delivered");
    }

    [StructLayout(LayoutKind.Sequential)] private struct CornerPoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)] private struct CornerInput{public uint Kind;public CornerMouseInput Mouse;}
    [StructLayout(LayoutKind.Sequential)] private struct CornerMouseInput{public int X,Y;public uint MouseData,Flags,Time;public UIntPtr Extra;}
    [DllImport("user32.dll",EntryPoint="GetWindowThreadProcessId")] private static extern uint CornerGetPid(nint h,out uint pid);
    [DllImport("gdi32.dll",EntryPoint="CreateRoundRectRgn")] private static extern nint CornerCreateRoundRect(int l,int t,int r,int b,int ew,int eh);
    [DllImport("user32.dll",EntryPoint="GetWindowRgn")] private static extern int CornerGetWindowRgn(nint h,nint r);
    [DllImport("user32.dll",EntryPoint="GetDpiForWindow")] private static extern uint CornerDpi(nint h);
    [DllImport("gdi32.dll",EntryPoint="CreateRectRgn")] private static extern nint CornerCreateRectRgn(int l,int t,int r,int b);
    [DllImport("gdi32.dll",EntryPoint="GetRgnBox")] private static extern int CornerGetRgnBox(nint region,out RectI r);
    [DllImport("gdi32.dll",EntryPoint="PtInRegion")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CornerPtInRegion(nint region,int x,int y);
    [DllImport("gdi32.dll",EntryPoint="DeleteObject")] private static extern bool CornerDeleteObject(nint obj);
    [DllImport("user32.dll",EntryPoint="WindowFromPoint")] private static extern nint CornerWindowFromPoint(CornerPoint p);
    [DllImport("user32.dll",EntryPoint="IsChild")] private static extern bool CornerIsChild(nint h,nint child);
    [DllImport("user32.dll",EntryPoint="GetAncestor")] private static extern nint CornerAncestor(nint h,uint mode);
    [DllImport("user32.dll",EntryPoint="GetForegroundWindow")] private static extern nint CornerForeground();
    [DllImport("user32.dll",EntryPoint="GetDC")] private static extern nint CornerGetDC(nint h);
    [DllImport("user32.dll",EntryPoint="ReleaseDC")] private static extern int CornerReleaseDC(nint h,nint dc);
    [DllImport("gdi32.dll",EntryPoint="GetPixel")] private static extern uint CornerGetPixel(nint dc,int x,int y);
    [DllImport("user32.dll",EntryPoint="SetCursorPos")] private static extern bool CornerSetCursor(int x,int y);
    [DllImport("user32.dll",EntryPoint="GetCursorPos")] private static extern bool CornerCursor(out CornerPoint p);
    [DllImport("user32.dll",EntryPoint="GetAsyncKeyState")] private static extern short CornerKeyState(int vk);
    [DllImport("user32.dll",EntryPoint="SendInput")] private static extern uint CornerSendInput(uint count,CornerInput[] inputs,int size);
}
