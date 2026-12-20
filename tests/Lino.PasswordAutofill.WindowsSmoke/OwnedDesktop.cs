using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Lino.PasswordAutofill.WindowsSmoke;

// Test-only. Read and interact only with the exact fixture HWND and its
// owned, live WebView2 browser HWNDs; never search the desktop UIA tree.
internal static class OwnedDesktop
{
    internal static async Task<bool> VerifySentinelAsync(nint hwnd,int hostPid,CancellationToken token) =>
        await Task.Run(()=>{
            _=GetWindowThreadProcessId(hwnd,out uint pid);
            if(pid!=(uint)hostPid || hwnd==0) return false;
            var root=AutomationElement.FromHandle(hwnd);
            var sentinel=root?.FindFirst(TreeScope.Descendants,new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty,hostPid),
                new PropertyCondition(AutomationElement.AutomationIdProperty,"LinoPasswordFixtureSentinel")));
            return sentinel is not null && Invoke(sentinel);
        },token).WaitAsync(token);

    internal static async Task<bool> TrySaveAsync(nint hwnd,int browserPid,CancellationToken token) =>
        await Task.Run(()=>FindNative(hwnd,browserPid,"Save",savePrompt:true,invoke:true),token).WaitAsync(token);

    internal static async Task<bool> SavePromptVisibleAsync(nint hwnd,int browserPid,CancellationToken token) =>
        await Task.Run(()=>FindNative(hwnd,browserPid,"Save",savePrompt:true,invoke:false),token).WaitAsync(token);

    internal static async Task<bool> HasSuggestionAsync(nint hwnd,int browserPid,string exactUser,CancellationToken token) =>
        await Task.Run(()=>FindNative(hwnd,browserPid,exactUser,savePrompt:false,invoke:false),token).WaitAsync(token);

    internal static async Task<bool> TrySuggestionAsync(nint hwnd,int browserPid,string exactUser,CancellationToken token) =>
        await Task.Run(()=>FindNative(hwnd,browserPid,exactUser,savePrompt:false,invoke:true),token).WaitAsync(token);

    private static bool FindNative(nint hwnd,int browserPid,string exactName,bool savePrompt,bool invoke)
    {
        if(!IsForeground(hwnd)) return false;
        var roots=new List<nint>{hwnd};
        EnumWindows((candidate,parameter)=>{
            _=GetWindowThreadProcessId(candidate,out uint pid);
            if(pid==(uint)browserPid && IsWindowVisible(candidate) && GetAncestor(candidate,3)==hwnd)
                roots.Add(candidate);
            return true;
        },0);
        foreach(var handle in roots)
        {
            try
            {
                var root=AutomationElement.FromHandle(handle);
                if(root is null) continue;
                var named=new AndCondition(
                    new PropertyCondition(AutomationElement.ProcessIdProperty,browserPid),
                    new PropertyCondition(AutomationElement.NameProperty,exactName));
                foreach(AutomationElement match in root.FindAll(TreeScope.Descendants,named))
                {
                    var info=match.Current;
                    if(info.IsOffscreen || !info.IsEnabled || !IsForeground(hwnd)) continue;
                    if(savePrompt)
                    {
                        if(info.ControlType!=ControlType.Button || !HasSavePrompt(match,browserPid)) continue;
                    }
                    else if(info.ControlType!=ControlType.ListItem && info.ControlType!=ControlType.MenuItem &&
                        info.ControlType!=ControlType.Button) continue;
                    if(!invoke || Invoke(match)) return true;
                }
            }
            catch(ElementNotAvailableException) { } // Runtime can replace the owned transient flyout.
            catch(COMException) { }
        }
        return false;
    }

    private static bool HasSavePrompt(AutomationElement item,int browserPid)
    {
        // Only an owned native browser button under an exact password prompt,
        // not an arbitrary page button with the word "Save".
        AutomationElement? parent=TreeWalker.ControlViewWalker.GetParent(item);
        for(int level=0;level<4 && parent is not null;level++)
        {
            if(parent.Current.ProcessId!=browserPid) break;
            foreach(var title in new[]{"Save password","Save password?","Save your password","Save your password?"})
            {
                if(parent.Current.Name==title || parent.FindFirst(TreeScope.Descendants,new AndCondition(
                    new PropertyCondition(AutomationElement.ProcessIdProperty,browserPid),
                    new PropertyCondition(AutomationElement.NameProperty,title),
                    new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text))) is not null)
                    return true;
            }
            parent=TreeWalker.ControlViewWalker.GetParent(parent);
        }
        return false;
    }

    private static bool Invoke(AutomationElement element)
    {
        if(!element.TryGetCurrentPattern(InvokePattern.Pattern,out object pattern)) return false;
        ((InvokePattern)pattern).Invoke();
        return true;
    }

    internal static bool IsForeground(nint hwnd)=>hwnd!=0 && GetForegroundWindow()==hwnd;

    internal static void Type(nint hwnd,string word)
    {
        var inputs=new Input[word.Length*2];
        for(int i=0;i<word.Length;i++)
        {
            inputs[2*i]=Key(0,word[i],4);
            inputs[2*i+1]=Key(0,word[i],4|2);
        }
        Send(hwnd,inputs);
    }

    internal static void Tap(nint hwnd,ushort vk)=>Send(hwnd,[Key(vk,0,0),Key(vk,0,2)]);

    private static void Send(nint hwnd,Input[] inputs)
    {
        if(!IsForeground(hwnd)) throw new FixtureUnsupported("fixture foreground ownership unavailable");
        if(SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<Input>())!=(uint)inputs.Length)
            throw new FixtureUnsupported("hosted desktop rejected owned-fixture input");
    }

    private static Input Key(ushort vk,ushort scan,uint flags)=>new() {
        Kind=1,Data=new InputUnion {Keyboard=new KeyboardInput {Vk=vk,Scan=scan,Flags=flags}}
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input {public uint Kind;public InputUnion Data;}
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion {[FieldOffset(0)] public KeyboardInput Keyboard;[FieldOffset(0)] public MouseInput Mouse;}
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput {public ushort Vk,Scan;public uint Flags,Time;public UIntPtr Extra;}
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput {public int X,Y;public uint MouseData,Flags,Time;public UIntPtr Extra;}

    private delegate bool EnumWindowsCallback(nint hwnd,nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsCallback callback,nint parameter);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll",SetLastError=true)]
    private static extern uint SendInput(uint count,Input[] inputs,int size);
}

internal sealed class FixtureUnsupported(string message):Exception(message);
