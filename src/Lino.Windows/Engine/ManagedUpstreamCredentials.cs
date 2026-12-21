using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.Json;
using Lino.Core.Privacy;

namespace Lino.Windows.Engine;

// One explicit launch credential, not part of the saved catalog or Space
// state. The child necessarily retains it in memory while that session runs.
internal sealed class ManagedUpstreamCredentials : IDisposable
{
    private static readonly UTF8Encoding StrictUtf8=new(false,true);
    private readonly Guid _profileId;
    private readonly string _endpoint;
    private readonly string _username;
    internal string? PublicCaPem {get;}
    private SecureString? _password;
    private int _used;

    internal ManagedUpstreamCredentials(SavedProxyProfile profile,string username,SecureString password,string? publicCaPem=null)
    {
        _profileId=profile.Id;
        _endpoint=ProxyEndpoint.Normalize(profile.Endpoint);
        bool socks=_endpoint.StartsWith("socks5://",StringComparison.Ordinal);
        if(_profileId==Guid.Empty || (!socks && !_endpoint.StartsWith("https://",StringComparison.Ordinal)) ||
            username.Length is <1 or >128 || (!socks && username.Contains(':')) || username.Any(char.IsControl) ||
            password.Length is <1 or >256)
            throw Invalid();
        if(socks && publicCaPem is not null) throw Invalid();
        PublicCaPem=publicCaPem is null?null:ManagedProtocolRoute.ValidatePublicCa(publicCaPem);
        _username=username;
        _password=password.Copy();
        try
        {
            _password.MakeReadOnly();
            int userBytes=StrictUtf8.GetByteCount(username);
            if(socks && userBytes>255) throw Invalid();
            UsePassword(_password,chars=>
            {
                if(chars.Any(char.IsControl)) throw Invalid();
                int bytes=StrictUtf8.GetByteCount(chars);
                // SOCKS5 username/password authentication encodes each length in one byte.
                if(socks && bytes>255) throw Invalid();
            });
        }
        catch(EncoderFallbackException) {Dispose();throw Invalid();}
        catch {Dispose();throw;}
    }

    internal void RequireFor(SavedProxyProfile profile)
    {
        if(_password is null || Volatile.Read(ref _used)!=0 || profile.Id!=_profileId ||
            !StringComparer.Ordinal.Equals(ProxyEndpoint.Normalize(profile.Endpoint),_endpoint))
            throw Invalid();
    }

    internal void WriteFields(Utf8JsonWriter writer)
    {
        var password=_password ?? throw Invalid();
        if(Interlocked.Exchange(ref _used,1)!=0) throw Invalid();
        writer.WriteString("username",_username);
        UsePassword(password,chars=>writer.WriteString("password",chars.AsSpan()));
    }

    public void Dispose()=>Interlocked.Exchange(ref _password,null)?.Dispose();

    private static void UsePassword(SecureString password,Action<char[]> use)
    {
        var chars=new char[password.Length];
        IntPtr pointer=Marshal.SecureStringToGlobalAllocUnicode(password);
        try {Marshal.Copy(pointer,chars,0,chars.Length);use(chars);}
        finally
        {
            Array.Clear(chars);
            Marshal.ZeroFreeGlobalAllocUnicode(pointer);
        }
    }

    private static FormatException Invalid()=>new("Invalid session-only upstream proxy credentials or route.");
}
