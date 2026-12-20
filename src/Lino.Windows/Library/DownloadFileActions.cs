using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Lino.Windows;

internal static class DownloadFileActions
{
    private static readonly ConcurrentDictionary<string,Lazy<Task<ImageSource?>>> Icons=new(StringComparer.OrdinalIgnoreCase);

    internal static Task<ImageSource?> IconFor(string fileName)
    {
        string ext=Path.GetExtension(fileName).ToLowerInvariant();
        // Ask Windows about a synthetic extension, rather than opening a potentially untrusted file.
        if(ext.Length>17||!ext.Skip(1).All(char.IsAsciiLetterOrDigit))ext="";
        if(Icons.Count>=128&&!Icons.ContainsKey(ext))ext="";
        return Icons.GetOrAdd(ext,key=>new Lazy<Task<ImageSource?>>(()=>Task.Run(()=>GetIcon(key)))).Value;
    }
    private static ImageSource? GetIcon(string ext)
    {
        int co=CoInitializeEx(0,0);
        if(co<0)return null;
        FileInfo info=default;
        try {
            const uint UseFileAttributes=0x0010, Icon=0x0100, IconShellSize=0x0004, FileAttributeNormal=0x0080;
            if(SHGetFileInfoW("lino-file"+(ext==""?".file":ext),FileAttributeNormal,out info,(uint)Marshal.SizeOf<FileInfo>(),
                UseFileAttributes|Icon|IconShellSize)==0||info.Icon==0)return null;
            var source=Imaging.CreateBitmapSourceFromHIcon(info.Icon,Int32Rect.Empty,BitmapSizeOptions.FromWidthAndHeight(32,32));
            source.Freeze();return source;
        } catch(Exception e) when(e is ArgumentException or COMException or InvalidOperationException) { return null; }
        finally { if(info.Icon!=0)DestroyIcon(info.Icon);CoUninitialize();}
    }

    internal static string? LocalFilePath(string path)
    {
        try {
            if(path.Length<4||path[1]!=':'||!char.IsAsciiLetter(path[0])||path[2] is not ('\\' or '/')||path.IndexOf(':',3)>=0)return null;
            if(!Path.IsPathFullyQualified(path)||path.Any(char.IsControl))return null;
            var full=Path.GetFullPath(path);
            return new DriveInfo(full[..3]).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram?full:null;
        } catch(Exception e) when(e is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException) {return null;}
    }

    internal static bool Reveal(string path)
    {
        if(LocalFilePath(path) is not {} file||!File.Exists(file))return false;
        if(SHParseDisplayName(file,0,out var pidl,0,0)<0||pidl==0)return false;
        try { return SHOpenFolderAndSelectItems(pidl,0,0,0)>=0; }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct FileInfo
    {
        public nint Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)] public string TypeName;
    }

    [DllImport("shell32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)] private static extern nint SHGetFileInfoW(string path,uint attributes,out FileInfo info,uint size,uint flags);
    [DllImport("shell32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)] private static extern int SHParseDisplayName(string path,nint bind,out nint pidl,uint flags,nint attributes);
    [DllImport("shell32.dll",ExactSpelling=true)] private static extern int SHOpenFolderAndSelectItems(nint pidl,uint count,nint items,uint flags);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(nint icon);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved,uint apartment);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
}
