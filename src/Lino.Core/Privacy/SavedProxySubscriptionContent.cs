using System.Text;

namespace Lino.Core.Privacy;

/// <summary>Local-only snapshot importer. This type has no URL fetch or settings operations.</summary>
public static class SavedProxySubscriptionContent
{
    public const int MaxInputBytes=64*1024;
    private const int MaxRows=100;
    private static readonly UTF8Encoding Utf8=new(false,true);

    public static string ReadText(Stream input)
    {
        byte[] bytes=new byte[MaxInputBytes+1];
        try
        {
            int length=input.ReadAtLeast(bytes,bytes.Length,throwOnEndOfStream:false);
            if(length>MaxInputBytes) throw Invalid();
            int offset=bytes.AsSpan(0,length).StartsWith(new byte[]{0xef,0xbb,0xbf})?3:0;
            return DecodeText(bytes.AsSpan(offset,length-offset));
        }
        finally {System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);}
    }

    internal static string NormalizeSnapshot(string text)
    {
        if(text.Length>MaxInputBytes) throw Invalid();
        try {if(Utf8.GetByteCount(text)>MaxInputBytes) throw Invalid();}
        catch(EncoderFallbackException) {throw Invalid();}
        text=text.TrimStart('\uFEFF').Trim();
        if(text.Length==0) return "";
        if(!text.Contains("://",StringComparison.Ordinal)) text=Unwrap(text);
        if(text.Length>SavedProxyProfiles.MaxImportCharacters || text.Contains('\0')) throw Invalid();
        return text;
    }

    public static (IReadOnlyList<SavedProxyProfile> Profiles,int Unsupported,int Duplicates) Preview(
        string text,IReadOnlyList<SavedProxyProfile> existing,bool includeLabels=true)
    {
        text=NormalizeSnapshot(text);
        if(text.Length==0)return ([],0,0);

        var accepted=new List<SavedProxyProfile>();
        var snapshot=new List<SavedProxyProfile>(existing);
        int rows=0,unsupported=0,duplicates=0;
        using var reader=new StringReader(text);
        while(reader.ReadLine() is { } raw)
        {
            string line=raw.Trim();
            if(line.Length==0) continue;
            if(++rows>MaxRows) throw Invalid();
            if(!TryPrepare(line,out var prepared))
            {
                unsupported++;
                continue;
            }
            try
            {
                // Remote providers can place arbitrary tokens, URLs or other
                // credential text in #labels. Remote callers explicitly omit
                // all provider labels; local user-authored imports retain them.
                int fragment=prepared.IndexOf('#');
                if(!includeLabels && fragment>=0)
                    prepared=prepared[..fragment];
                var result=SavedProxyProfiles.ParseImport(prepared,snapshot);
                if(result.Count==0) {duplicates++;continue;}
                accepted.Add(result[0]);
                snapshot.Add(result[0]);
            }
            catch(FormatException) {unsupported++;}
        }
        return (accepted,unsupported,duplicates);
    }

    private static bool TryPrepare(string line,out string prepared)
    {
        prepared="";
        int schemeEnd=line.IndexOf("://",StringComparison.Ordinal);
        if(schemeEnd<1) return false;
        string scheme=line[..schemeEnd].ToLowerInvariant();
        if(scheme is not ("http" or "https" or "socks5" or "socks5h" or "socks")) return false;
        int hash=line.IndexOf('#');
        if(hash>=0 && hash<schemeEnd+3) return false;
        string address=hash<0?line[(schemeEnd+3)..]:line[(schemeEnd+3)..hash];
        int colon=address.LastIndexOf(':');
        if(colon<1 || (address.StartsWith('[') && colon!=address.IndexOf(']')+1) ||
            (colon==address.Length-1) || !address[(colon+1)..].All(char.IsAsciiDigit))
            return false;
        // Use the same strict authority and label checks as typed local endpoints.
        // In particular never strip userinfo, URL paths or URL queries.
        prepared=(scheme is "socks5h" or "socks"?"socks5":scheme)+"://"+line[(schemeEnd+3)..];
        return true;
    }

    private static string Unwrap(string text)
    {
        var encoded=new StringBuilder(text.Length+2);
        foreach(char c in text)
        {
            if(c is ' ' or '\t' or '\r' or '\n') continue;
            if(!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '/' or '-' or '_' or '=')) throw Invalid();
            encoded.Append(c switch {'-'=>'+','_'=>'/',_=>c});
        }
        if(encoded.Length==0 || encoded.Length%4==1) throw Invalid();
        if(encoded.Length%4!=0)
        {
            if(encoded.ToString().Contains('=')) throw Invalid();
            encoded.Append('=',4-encoded.Length%4);
        }
        string decoded;
        try
        {
            byte[] bytes=Convert.FromBase64String(encoded.ToString());
            try {decoded=DecodeText(bytes).TrimStart('\uFEFF');}
            finally {System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);}
        }
        catch(FormatException) {throw Invalid();}
        if(!decoded.Contains("://",StringComparison.Ordinal)) throw Invalid();
        return decoded;
    }

    private static string DecodeText(ReadOnlySpan<byte> bytes)
    {
        try {return Utf8.GetString(bytes);}
        catch(DecoderFallbackException) {throw Invalid();}
    }

    private static FormatException Invalid()=>new("Expected a local UTF-8 or single Base64 subscription snapshot (at most 64 KiB and 100 lines).");
}
