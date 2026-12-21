using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Lino.Windows.Privacy;

// DPAPI CurrentUser, UI forbidden. The optional entropy binds protected data to
// the exact vault record, Space and purpose (metadata vs password). This protects
// secrets at rest from other Windows users, not malware running as this user.
internal static class VaultDpapi
{
    const uint NoUi=1; // CRYPTPROTECT_UI_FORBIDDEN; never pass LOCAL_MACHINE.
    const int MaxPlaintext=32*1024, MaxCiphertext=96*1024;
    static readonly Encoding Utf8=new UTF8Encoding(false,true);

    internal static byte[] Protect(string text,Guid space,Guid entry,bool secret)
    {
        byte[] plain=Utf8.GetBytes(text);
        try
        {
            if(plain.Length>MaxPlaintext)throw new CryptographicException("Credential is too large.");
            return Transform(plain,space,entry,secret,protect:true);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal static string Open(byte[] ciphertext,Guid space,Guid entry,bool secret)
    {
        if(ciphertext.Length is <=0 or >MaxCiphertext)
            throw new CryptographicException("Invalid protected credential.");
        byte[] plain=Transform(ciphertext,space,entry,secret,protect:false);
        try { return Utf8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    static byte[] Transform(byte[] input,Guid space,Guid entry,bool secret,bool protect)
    {
        if(space==Guid.Empty || entry==Guid.Empty)throw new CryptographicException("Invalid vault scope.");
        byte[] bytes=Utf8.GetBytes($"Lino local credential vault v1:{space:D}:{entry:D}:{(secret?"secret":"metadata")}");
        using var source=new NativeBuffer(input);
        using var binding=new NativeBuffer(bytes);
        Blob output=default;
        nint description=0;
        try
        {
            var sourceBlob=source.Value;
            var entropy=binding.Value;
            bool okay=protect
                ? CryptProtectData(ref sourceBlob,null,ref entropy,0,0,NoUi,out output)
                : CryptUnprotectData(ref sourceBlob,out description,ref entropy,0,0,NoUi,out output);
            if(!okay)
                throw new CryptographicException("Windows could not protect or open this credential.",
                    new Win32Exception(Marshal.GetLastPInvokeError()));
            int cap=protect?MaxCiphertext:MaxPlaintext;
            if(output.Data==0 || output.Size<0 || output.Size>cap)
                throw new CryptographicException("Invalid protected credential data.");
            byte[] result=new byte[output.Size];
            Marshal.Copy(output.Data,result,0,output.Size);
            return result;
        }
        finally
        {
            if(output.Data!=0)
            {
                if(output.Size is >0 and <=MaxCiphertext)Zero(output.Data,output.Size);
                LocalFree(output.Data);
            }
            if(description!=0) LocalFree(description);
        }
    }

    static void Zero(nint data,int bytes)
    {
        for(int i=0;i<bytes;i++)Marshal.WriteByte(data,i,0);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Blob {public int Size; public nint Data;}

    sealed class NativeBuffer:IDisposable
    {
        internal readonly Blob Value;
        internal NativeBuffer(byte[] bytes)
        {
            nint data=Marshal.AllocHGlobal(Math.Max(bytes.Length,1));
            try {Marshal.Copy(bytes,0,data,bytes.Length);}
            catch {Zero(data,bytes.Length);Marshal.FreeHGlobal(data);throw;}
            Value=new(){Size=bytes.Length,Data=data};
        }
        public void Dispose(){Zero(Value.Data,Value.Size);Marshal.FreeHGlobal(Value.Data);}
    }

    [DllImport("crypt32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptProtectData(ref Blob data,string? description,ref Blob entropy,nint reserved,nint prompt,
        uint flags,out Blob output);

    [DllImport("crypt32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptUnprotectData(ref Blob data,out nint description,ref Blob entropy,nint reserved,nint prompt,
        uint flags,out Blob output);

    [DllImport("kernel32.dll")]static extern nint LocalFree(nint value);
}
