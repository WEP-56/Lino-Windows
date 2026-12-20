using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Lino.Windows;

/// <summary>A single-instance launch channel, not an automation API. Its only input is
/// foreground, or one bounded HTTP(S) navigation to open in the interactive browser.</summary>
internal sealed class LaunchActivation : IDisposable
{
    private readonly CancellationTokenSource stop=new();
    private readonly string name;
    private readonly Action<string?> open;
    private const int MaxBytes=8192;
    public LaunchActivation(string name,Action<string?> open){this.name=name;this.open=open;_=Listen();}
    internal static string? HttpAddress(string? value){
        if(string.IsNullOrWhiteSpace(value)||value.Length>MaxBytes||value.Any(char.IsControl)||value.Contains('\\')||Encoding.UTF8.GetByteCount(value)>MaxBytes)return null;
        return Uri.TryCreate(value,UriKind.Absolute,out var uri)&&uri.Scheme is "http" or "https"&&uri.Host.Length>0&&uri.UserInfo.Length==0&&Encoding.UTF8.GetByteCount(uri.AbsoluteUri)<=MaxBytes?uri.AbsoluteUri:null;
    }
    private async Task Listen(){
        var token=stop.Token;
        while(!token.IsCancellationRequested){
            try{
                using var pipe=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly|PipeOptions.FirstPipeInstance);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var pid)||!IsOurExecutable(pid))continue;
                using var timed=CancellationTokenSource.CreateLinkedTokenSource(token);timed.CancelAfter(TimeSpan.FromSeconds(1));
                var header=new byte[4];await pipe.ReadExactlyAsync(header,timed.Token).ConfigureAwait(false);
                var size=BinaryPrimitives.ReadInt32LittleEndian(header);if(size<0||size>MaxBytes)continue;
                var bytes=new byte[size];await pipe.ReadExactlyAsync(bytes,timed.Token).ConfigureAwait(false);
                string? uri=size==0?null:HttpAddress(new UTF8Encoding(false,true).GetString(bytes));if(size!=0&&uri==null)continue;
                open(uri);await pipe.WriteAsync(new byte[]{1},timed.Token).ConfigureAwait(false);
            }catch(OperationCanceledException) when(token.IsCancellationRequested){break;}
             catch(Exception ex) when(ex is IOException or OperationCanceledException or DecoderFallbackException or UnauthorizedAccessException){
                 if(token.IsCancellationRequested)break;try{await Task.Delay(150,token).ConfigureAwait(false);}catch(OperationCanceledException){break;}
             }
        }
    }
    internal static async Task<bool> Forward(string name,string? url){
        using var cts=new CancellationTokenSource(3000);
        try{
            using var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
            await pipe.ConnectAsync(cts.Token).ConfigureAwait(false);
            // A different executable running as this user may not impersonate the browser launch endpoint.
            if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var pid)||!IsOurExecutable(pid))return false;
            AllowSetForegroundWindow(pid);
            var data=url==null?[]:Encoding.UTF8.GetBytes(url);if(data.Length>MaxBytes)return false;
            var header=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(header,data.Length);
            await pipe.WriteAsync(header,cts.Token).ConfigureAwait(false);
            await pipe.WriteAsync(data,cts.Token).ConfigureAwait(false);
            byte[] ack=new byte[1];await pipe.ReadExactlyAsync(ack,cts.Token).ConfigureAwait(false);return ack[0]==1;
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException){return false;}
    }
    private static bool IsOurExecutable(uint pid){
        try{using var peer=Process.GetProcessById((int)pid);return Environment.ProcessPath is {} self&&string.Equals(peer.MainModule?.FileName,self,StringComparison.OrdinalIgnoreCase);}
        catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException){return false;}
    }
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint pid);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint pid);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint pid);
    public void Dispose(){stop.Cancel();}
    internal const string RegisteredName="LinoBrowser.Windows";
    internal static void OpenDefaultAppsSettings()
    {
        const string page = "ms-settings:defaultapps";
        try { using var _ = Process.Start(new ProcessStartInfo(page + "?registeredAppUser=" + Uri.EscapeDataString(RegisteredName)) { UseShellExecute=true }); }
        catch (System.ComponentModel.Win32Exception) {
            using var _ = Process.Start(new ProcessStartInfo(page) { UseShellExecute=true });
        }
    }
    internal static void RegisterForCurrentUser()
    {
        var exe=Environment.ProcessPath??throw new InvalidOperationException("Executable path unavailable.");
        if(!File.Exists(exe)||!exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Registration requires the packaged LinoBrowser.exe.");
        const string prog="LinoBrowser.Windows.URL", client=@"Software\Clients\StartMenuInternet\LinoBrowser.Windows", capabilities=client+@"\Capabilities";
        void Set(string key,string? name,string value){using var k=Registry.CurrentUser.CreateSubKey(key);k.SetValue(name,value,RegistryValueKind.String);}
        string icon="\""+exe+"\",0",cmd="\""+exe+"\" \"%1\"";
        Set(@"Software\Classes\"+prog,null,"Lino Browser URL");
        Set(@"Software\Classes\"+prog,"URL Protocol","");
        Set(@"Software\Classes\"+prog+@"\DefaultIcon",null,icon);Set(@"Software\Classes\"+prog+@"\shell\open\command",null,cmd);
        Set(client,null,"Lino Browser");Set(client+@"\DefaultIcon",null,icon);Set(client+@"\shell\open\command",null,"\""+exe+"\"");
        Set(capabilities,"ApplicationName","Lino Browser");Set(capabilities,"ApplicationDescription","Lino Browser for Windows");Set(capabilities,"ApplicationIcon",icon);
        Set(capabilities+@"\URLAssociations","http",prog);Set(capabilities+@"\URLAssociations","https",prog);
        Set(@"Software\RegisteredApplications",RegisteredName,capabilities);
        // Never write UserChoice, hash, HKLM, or replace an existing protocol default.
    }
}
