using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Windows.Engine;

/// <summary>
/// WPF WebView2 is an HwndHost, so WPF geometries alone cannot clip its native
/// airspace. Clip the exact public host Handle, never Chromium child HWNDs.
/// The native input/renderer path, zoom and controller are not changed.
/// </summary>
internal sealed class RoundedWebView2 : WebView2
{
    private readonly record struct RegionKey(nint Window,int Width,int Height,int Radius,bool SquareTop);
    private RegionKey? last;
    private nint clippedHandle;
    private bool scheduled,contentFullscreen;
    private double radius;
    private bool squareTop;
    private string lastRegionOutcome="not refreshed";

    internal RoundedWebView2()
    {
        Loaded+=(_,_)=>{last=null;QueueRegion();};
        Unloaded+=(_,_)=>last=null;
        IsVisibleChanged+=(_,_)=>{if(IsVisible){last=null;QueueRegion();}};
        DpiChanged+=(_,_)=>QueueRegion();
        SizeChanged+=(_,_)=>QueueRegion();
    }

    internal void SetWorkspaceCorners(double newRadius,bool newSquareTop)
    {
        if(radius==newRadius && squareTop==newSquareTop)return;
        radius=newRadius;squareTop=newSquareTop;
        QueueRegion();
    }

    internal void SetContentFullscreen(bool value)
    {
        if(contentFullscreen==value)return;
        contentFullscreen=value;
        QueueRegion();
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        QueueRegion();
    }

    private void QueueRegion()
    {
        if(scheduled || !IsLoaded || !IsVisible || Dispatcher.HasShutdownStarted)return;
        // HwndHost has already arranged its HWND; read the actual bounds once
        // at Render priority. Cache the exact applied dimensions to avoid a
        // loop when SetWindowRgn itself sends native position messages.
        scheduled=true;
        _=Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(()=>{
            scheduled=false;
            if(IsLoaded && IsVisible)RefreshRegion();
        }));
    }

    private void RefreshRegion()
    {
        nint handle=Handle;
        if(handle==0){lastRegionOutcome="no handle";return;}
        if(GetWindowThreadProcessId(handle,out uint pid)==0 || pid!=(uint)Environment.ProcessId){lastRegionOutcome=$"foreign or invalid handle owner {pid}";return;}
        if(!GetWindowRect(handle,out var rect)){lastRegionOutcome="GetWindowRect failed";return;}
        int w=rect.Right-rect.Left,h=rect.Bottom-rect.Top;
        uint dpi=GetDpiForWindow(handle);
        if(w<=0 || h<=0 || dpi==0){lastRegionOutcome=$"invalid bounds or dpi {w}x{h}@{dpi}";return;}
        int r=contentFullscreen?0:Math.Clamp((int)Math.Round(radius*dpi/96,MidpointRounding.AwayFromZero),0,Math.Min(w,h)/2);
        var key=new RegionKey(handle,w,h,r,squareTop);
        if(last==key)return;
        last=key;
        if(r==0)
        {
            lastRegionOutcome="no rounding/clear";
            // Do not modify the default native host when no region was applied.
            if(clippedHandle==handle && SetWindowRgn(handle,0,true)!=0)clippedHandle=0;
            return;
        }
        // Native hosted evidence: the GDI round-rect effective right/bottom
        // are one pixel short of its nominal arguments. Pass +1 to cover the
        // actual w × h HWND, preserving both edge midpoints and clipped corners.
        // The top union below remains a normal exclusive RECT of width w.
        nint region=CreateRoundRectRgn(0,0,w+1,h+1,2*r,2*r);
        try
        {
            if(region!=0 && squareTop)
            {
                nint top=CreateRectRgn(0,0,w,r);
                try
                {
                    if(top==0 || CombineRgn(region,region,top,2)==0) // RGN_OR
                    {
                        if(clippedHandle==handle && SetWindowRgn(handle,0,true)!=0)clippedHandle=0;
                        return;
                    }
                }
                finally { if(top!=0)DeleteObject(top); }
            }
            if(region!=0 && SetWindowRgn(handle,region,true)!=0)
            {
                region=0; // successful SetWindowRgn transfers ownership to Windows
                clippedHandle=handle;
                lastRegionOutcome="SetWindowRgn success";
            }
            else
            {
                lastRegionOutcome=region==0?"CreateRoundRectRgn failed":$"SetWindowRgn failed ({Marshal.GetLastWin32Error()})";
                if(clippedHandle==handle && SetWindowRgn(handle,0,true)!=0)clippedHandle=0;
            }
        }
        finally { if(region!=0)DeleteObject(region); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint process);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd,out NativeRect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll",SetLastError=true)] private static extern int SetWindowRgn(nint hwnd,nint region,[MarshalAs(UnmanagedType.Bool)]bool redraw);
    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int left,int top,int right,int bottom,int ellipseWidth,int ellipseHeight);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(nint target,nint first,nint second,int mode);
    [DllImport("gdi32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint obj);
}
