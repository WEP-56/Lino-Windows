using System.Runtime.InteropServices;
using System.Windows;

namespace Lino.Windows.WindowSessionsSmoke;

// Test-only physical input. No click/keyboard press is sent until the
// exact fixture HWND owns foreground and all points hit owned roots.
internal static class NativeDragInput
{
    internal sealed class Unsupported(string reason):Exception(reason);
    internal static bool Hosted => OperatingSystem.IsWindows()&&Environment.UserInteractive&&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted";

    internal static bool Foreground(nint hwnd)=>Owned(hwnd)&&GetForegroundWindow()==hwnd;
    internal static Point CursorPoint => GetCursorPos(out var p) ? new Point(p.X,p.Y) : new Point(double.NaN,double.NaN);

    internal static void Hover(nint hwnd,Point point)
    {
        var exact=ScreenPoint.From(point);
        if(!Hosted||!Foreground(hwnd)||!OwnPoint(hwnd,exact))
            throw new Unsupported("fixture foreground or exact hover target unavailable");
        // Send native movement rather than relying on SetCursorPos to
        // synthesize a WPF hover event when no mouse button is pressed.
        int left=GetSystemMetrics(76),top=GetSystemMetrics(77),width=GetSystemMetrics(78),height=GetSystemMetrics(79);
        if(width<2||height<2||exact.X<left||exact.X>=left+width||exact.Y<top||exact.Y>=top+height)
            throw new Unsupported("hover target not inside virtual desktop");
        int x=(int)Math.Round((exact.X-left)*65535.0/(width-1));
        int y=(int)Math.Round((exact.Y-top)*65535.0/(height-1));
        Send(new Input{Kind=0,Data=new(){Mouse=new(){X=x,Y=y,Flags=0x0001|0x4000|0x8000}}});
        if(!GetCursorPos(out var actual)||Math.Abs(actual.X-exact.X)>1||Math.Abs(actual.Y-exact.Y)>1||
            !Foreground(hwnd)||!OwnPoint(hwnd,actual))
            throw new Unsupported("native hover movement did not reach exact fixture root");
    }

    internal static void Click(nint hwnd,Point point)
    {
        Hover(hwnd,point);
        if(!Foreground(hwnd)||(GetAsyncKeyState(1)&0x8000)!=0)
            throw new Unsupported("fixture foreground unavailable or left button already held");
        Send(Mouse(0x0002),Mouse(0x0004));
    }

    internal static void Tap(nint hwnd,ushort key)
    {
        if(!Hosted||!Foreground(hwnd))throw new Unsupported("fixture foreground unavailable for key");
        Send(Key(key,0),Key(key,2));
    }

    internal static Task Drag(nint source,nint target,Point from,Point startMove,Point to,bool escape=false)
    {
        var a=ScreenPoint.From(from);var b=ScreenPoint.From(startMove);var c=ScreenPoint.From(to);
        return Task.Run(async ()=>{
            if(!Hosted||!Foreground(source)||!OwnPoint(source,a)||!OwnPoint(source,b)||!OwnPoint(target,c))
                throw new Unsupported("fixture foreground or exact hit-test points unavailable");
            if((GetAsyncKeyState(1)&0x8000)!=0)throw new Unsupported("left mouse button already down");
            bool held=false;
            try
            {
                Move(source,a);
                if(!Foreground(source))throw new Unsupported("lost fixture foreground before mouse press");
                Send(Mouse(0x0002));held=true; // left down
                await Task.Delay(180);
                Move(source,b); // large enough to start OLE drag while still in source
                await Task.Delay(350);
                if(!Foreground(source)&&!Foreground(target))throw new Unsupported("lost all exact fixture foreground during drag");
                Move(target,c);
                await Task.Delay(350);
                if(!Foreground(source)&&!Foreground(target))throw new Unsupported("lost all exact fixture foreground before drop");
                if(escape)
                {
                    Send(Key(0x1b,0),Key(0x1b,2)); // Escape down/up, owned foreground only
                    await Task.Delay(200);
                }
                if(!OwnPoint(target,c))throw new Unsupported("drop target no longer belongs to fixture");
                Send(Mouse(0x0004));held=false; // left up
                await Task.Delay(180);
            }
            finally
            {
                if(held)
                {
                    // Release an input we ourselves pressed; first bring the
                    // pointer back to an exact fixture root if still present.
                    if(OwnPoint(source,a))SetCursorPos(a.X,a.Y);
                    else if(OwnPoint(target,c))SetCursorPos(c.X,c.Y);
                    SendInput(1,[Mouse(0x0004)],Marshal.SizeOf<Input>());
                }
            }
        });
    }

    private static void Move(nint hwnd,ScreenPoint point)
    {
        if(!OwnPoint(hwnd,point)||!SetCursorPos(point.X,point.Y)||!GetCursorPos(out var actual)||
            actual.X!=point.X||actual.Y!=point.Y||!OwnPoint(hwnd,actual))
            throw new Unsupported("could not move pointer to the exact owned target");
    }

    private static bool Owned(nint hwnd)
    {
        if(hwnd==0||!IsWindowVisible(hwnd))return false;
        GetWindowThreadProcessId(hwnd,out uint pid);
        return pid==(uint)Environment.ProcessId;
    }

    private static bool OwnPoint(nint hwnd,ScreenPoint point)
    {
        if(!Owned(hwnd))return false;
        var hit=WindowFromPoint(point);
        return hit!=0&&(hit==hwnd||GetAncestor(hit,2)==hwnd);
    }

    private static void Send(params Input[] inputs)
    {
        if(SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<Input>())!=(uint)inputs.Length)
            throw new Unsupported("Windows rejected fixture-owned native input");
    }
    private static Input Mouse(uint flags)=>new(){Kind=0,Data=new(){Mouse=new(){Flags=flags}}};
    private static Input Key(ushort vk,uint flags)=>new(){Kind=1,Data=new(){Keyboard=new(){Vk=vk,Flags=flags}}};
    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint(int x,int y)
    {
        public int X=x,Y=y;
        public static ScreenPoint From(Point p)=>new((int)Math.Round(p.X),(int)Math.Round(p.Y));
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Kind; public InputUnion Data; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyboardInput Keyboard; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X,Y; public uint MouseData,Flags,Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput { public ushort Vk,Scan; public uint Flags,Time; public UIntPtr Extra; }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(ScreenPoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll",SetLastError=true)] private static extern uint SendInput(uint count,Input[] inputs,int size);
}
