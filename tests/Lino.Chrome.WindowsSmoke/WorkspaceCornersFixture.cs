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
        async Task Square(string phase)
        {
            await Until(()=>Visible() is {} view && CorrectRegion(view.Handle) &&
                card.CornerRadius==new CornerRadius(0) && seam.CornerRadius==card.CornerRadius &&
                content.Clip==null,phase,attempts:150);
            Check(seam.Visibility==(caption.IsVisible&&!SystemParameters.HighContrast?Visibility.Visible:Visibility.Collapsed),
                "independent seam visibility follows fullscreen/high contrast: "+phase);
            Check(!seam.IsHitTestVisible&&card.Effect==null,"shadow remains outside native input and rendering: "+phase);
            Check(Visible() is {} v && v.GetType()==typeof(WebView2),"stock native WebView2 remains the renderer");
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
        await Square("all four native corners square and unclipped");
        Check(seam.Effect!=null&&!seam.IsHitTestVisible&&card.Effect==null,"original shadow remains independent of the HWND");
        await Until(()=>CornerForeground()==owner,"owned fixture is foreground");
        await Task.Delay(300);
        CaptureOwnedCorner(owner,first.Handle);
        Check(CornerHit(first.Handle),"native hit testing includes all four outer corners and interior");

        typeof(MainWindow).GetMethod("OpenFind",methods)!.Invoke(window,null);
        await Until(()=>find.IsVisible,"Find bar shown");
        await Square("Find junction and all outer corners stay square");
        Check(CornerHit(first.Handle),"native hit testing retains all four corners with Find");
        KeyDown(findText,source,Key.Escape);
        await Until(()=>!find.IsVisible,"Find bar hidden");
        await Square("Find closed, square viewport retained");

        var before=WindowBounds(first.Handle);
        window.Width=Math.Max(window.MinWidth,window.Width-100);
        await Until(()=>WindowBounds(first.Handle).Right-WindowBounds(first.Handle).Left!=before.Right-before.Left,
            "native HWND width changed");
        await Square("native viewport resized without adding a region");

        KeyDown(window,source,Key.F11);
        await Until(()=>!caption.IsVisible,"user frame fullscreen");
        await Square("frame fullscreen square, no region");
        KeyDown(window,source,Key.F11);
        await Until(()=>caption.IsVisible,"user fullscreen restored");
        await Square("frame fullscreen exits; square viewport retained");

        window.Activate();
        await Until(()=>CornerForeground()==owner,"owned fixture regained foreground");
        OwnedClick(owner,first.Handle,first.PointToScreen(new Point(70,70)));
        await Until(()=>first.CoreWebView2.ContainsFullScreenElement&&!caption.IsVisible,"real native media-style content fullscreen",attempts:150);
        await Square("document fullscreen square, no region");
        KeyDown(window,source,Key.F11);
        await Until(()=>!first.CoreWebView2.ContainsFullScreenElement&&caption.IsVisible,"document fullscreen exited");
        await Square("document fullscreen exits; square viewport retained");

        open.Invoke(window,[fixture.Origin+"/workspace-corners-next"]);
        await Until(()=>Ready("Workspace corners next")&&Visible()!=null&&Visible()!=first,"second native tab shown",attempts:450);
        await Square("new tab has no HWND region");
        Check(!first.IsVisible,"departed tab hidden");
        var session=(BrowserSession)typeof(MainWindow).GetField("session",methods)!.GetValue(window)!;
        var original=session.Spaces.SelectMany(s=>s.Tabs).Single(t=>t.Id==Guid.Parse(firstTab));
        select.Invoke(window,[original]);
        await Until(()=>Visible()==first,"original HWND restored after tab switch");
        await Square("cached tab remains square and unclipped");
        var close=typeof(MainWindow).GetMethod("CloseTab",methods)!;
        var next=session.Spaces.SelectMany(s=>s.Tabs).Single(t=>t.Id==Guid.Parse(state.Values.Single(p=>p.Title=="Workspace corners next").TabId));
        close.Invoke(window,[next]);close.Invoke(window,[original]);
        await Until(()=>Find<ScrollViewer>(window,"Home").IsVisible&&!surface.IsVisible &&
            card.CornerRadius==new CornerRadius(8)&&seam.CornerRadius==card.CornerRadius &&
            content.Clip is RectangleGeometry{RadiusX:8,RadiusY:8},"WPF-only Home returns to genuine rounded geometry");
        Check(seam.Effect!=null&&!seam.IsHitTestVisible&&card.Effect==null,"original shadow remains independent on Home");
        Console.WriteLine("PASS square native workspace without custom HRGN, owned compositor pixels and all-corner hit testing, independent shadow, Find junction, resize, frame/document fullscreen, both tab identities and return to rounded WPF-only Home.");
    }

    private static bool CorrectRegion(nint hwnd)
    {
        var b=WindowBounds(hwnd);
        if(b.Right-b.Left<30||b.Bottom-b.Top<30)return false;
        nint region=CornerCreateRectRgn(0,0,0,0);
        if(region==0)return false;
        try{return CornerGetWindowRgn(hwnd,region)==0;}
        finally{CornerDeleteObject(region);}
    }

    private static bool CornerHit(nint hwnd)
    {
        var b=WindowBounds(hwnd);
        bool Page(int x,int y)
        {
            nint hit=CornerWindowFromPoint(new CornerPoint{X=x,Y=y});
            return hit==hwnd||CornerIsChild(hwnd,hit);
        }
        return Page(b.Left,b.Top)&&Page(b.Right-1,b.Top)&&Page(b.Left,b.Bottom-1)&&Page(b.Right-1,b.Bottom-1)&&
            Page((b.Left+b.Right)/2,(b.Top+b.Bottom)/2);
    }
    private static void CaptureOwnedCorner(nint owner,nint hwnd)
    {
        var b=WindowBounds(hwnd);
        const int size=24;
        var pixels=new byte[size*size*4];
        Check(CornerForeground()==owner,"exact owned foreground before pixel sampling");
        nint dc=CornerGetDC(0);
        Check(dc!=0,"desktop pixel DC available");
        try
        {
            foreach(var (x,y) in new[]{(b.Left,b.Top),(b.Right-1,b.Top),(b.Left,b.Bottom-1),(b.Right-1,b.Bottom-1)})
            {
                var p=new CornerPoint{X=x,Y=y};
                if(CornerAncestor(CornerWindowFromPoint(p),2)!=owner)throw new InvalidOperationException("Refusing any pixel outside the owned fixture.");
                uint rgb=CornerGetPixel(dc,p.X,p.Y);
                Check(rgb!=uint.MaxValue&&(rgb&0xFF)>230&&((rgb>>8)&0xFF)<30&&((rgb>>16)&0xFF)>230,
                    "actual browser fills square native corner at "+x+","+y);
            }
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
        Check(Pink(0,0)&&Pink(12,12),"actual compositor pixels fill the square native corner with page color, no frame intrusion");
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
    [DllImport("user32.dll",EntryPoint="GetWindowRgn")] private static extern int CornerGetWindowRgn(nint h,nint r);
    [DllImport("gdi32.dll",EntryPoint="CreateRectRgn")] private static extern nint CornerCreateRectRgn(int l,int t,int r,int b);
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
