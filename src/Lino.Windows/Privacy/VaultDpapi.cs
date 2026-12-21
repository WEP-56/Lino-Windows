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
        return Transform(input,bytes,protect);
    }

    // Distinct purpose entropy, bound to the stable source ID. A copied vault
    // blob or ciphertext from another source cannot be opened here.
    internal static string ProtectSubscriptionUrl(string url,Guid source)
    {
        byte[] plain=Utf8.GetBytes(url);
        try
        {
            if(plain.Length is <1 or >8192) throw new CryptographicException("Invalid protected subscription URL.");
            return Convert.ToBase64String(Transform(plain,SubscriptionBinding(source),protect:true));
        }
        finally {CryptographicOperations.ZeroMemory(plain);}
    }

    internal static string OpenSubscriptionUrl(string protectedUrl,Guid source)
    {
        if(protectedUrl.Length is <4 or >44_000) throw new CryptographicException("Invalid protected subscription URL.");
        byte[] encrypted;
        try {encrypted=Convert.FromBase64String(protectedUrl);}
        catch(FormatException){throw new CryptographicException("Invalid protected subscription URL.");}
        if(encrypted.Length is <1 or >32_768) throw new CryptographicException("Invalid protected subscription URL.");
        byte[] plain=Transform(encrypted,SubscriptionBinding(source),protect:false);
        try
        {
            if(plain.Length is <1 or >8192) throw new CryptographicException("Invalid protected subscription URL.");
            return Utf8.GetString(plain);
        }
        finally {CryptographicOperations.ZeroMemory(plain);}
    }

    internal static string ProtectManagedProxyPayload(byte[] plain,Guid node,string binding)
    {
        if(plain.Length is <1 or >MaxPlaintext) throw new CryptographicException("Invalid protected managed proxy payload.");
        return Convert.ToBase64String(Transform(plain,ManagedNodeBinding(node,binding),protect:true));
    }

    internal static byte[] OpenManagedProxyPayload(string protectedPayload,Guid node,string binding)
    {
        if(protectedPayload.Length is <4 or >131_072) throw new CryptographicException("Invalid protected managed proxy payload.");
        byte[] encrypted;
        try {encrypted=Convert.FromBase64String(protectedPayload);}
        catch(FormatException){throw new CryptographicException("Invalid protected managed proxy payload.");}
        if(encrypted.Length is <1 or >MaxCiphertext) throw new CryptographicException("Invalid protected managed proxy payload.");
        return Transform(encrypted,ManagedNodeBinding(node,binding),protect:false);
    }

    private static byte[] ManagedNodeBinding(Guid node,string binding)
    {
        if(node==Guid.Empty || binding.Length!=64 || binding.Any(c=>!Uri.IsHexDigit(c)))
            throw new CryptographicException("Invalid managed proxy route binding.");
        return Utf8.GetBytes($"Lino managed proxy node payload v1:{node:D}:{binding}");
    }

    private static byte[] SubscriptionBinding(Guid source)
    {
        if(source==Guid.Empty) throw new CryptographicException("Invalid protected subscription source.");
        return Utf8.GetBytes($"Lino proxy subscription URL v1:{source:D}");
    }

    private static byte[] Transform(byte[] input,byte[] entropy,bool protect)
    {
        using var source=new NativeBuffer(input);
        using var binding=new NativeBuffer(entropy);
        Blob output=default;
        nint description=0;
        try
        {
            var sourceBlob=source.Value;
            var entropyBlob=binding.Value;
            bool okay=protect
                ? CryptProtectData(ref sourceBlob,null,ref entropyBlob,0,0,NoUi,out output)
                : CryptUnprotectData(ref sourceBlob,out description,ref entropyBlob,0,0,NoUi,out output);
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
