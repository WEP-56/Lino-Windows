using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lino.Core.Privacy;

// Only the bounded typed fields implemented by the owned sing-box route are
// transferable. No raw links/provider labels or executable config leave parsing.
public sealed class AdvancedProxyImportLink : IDisposable
{
    private readonly SecureString credential;
    internal AdvancedProxyImportLink(string protocol,string endpoint,string? serverName,string? cipher,string secret)
    {
        Protocol=protocol;Endpoint=endpoint;TlsServerName=serverName;Cipher=cipher;
        credential=new SecureString();
        foreach(char c in secret)credential.AppendChar(c);
        credential.MakeReadOnly();
    }
    public string Protocol {get;}
    public string Endpoint {get;}
    public string? TlsServerName {get;}
    public string? Cipher {get;}
    public SecureString CopyCredential()=>credential.Copy();
    public override string ToString()=>"Advanced proxy import (protected credential)";
    public void Dispose()=>credential.Dispose();
}
public sealed class AdvancedProxyImportBatch(IReadOnlyList<AdvancedProxyImportLink> links,int unsupported):IDisposable
{
    public IReadOnlyList<AdvancedProxyImportLink> Links {get;}=links;
    public int Unsupported {get;}=unsupported;
    public void Dispose(){foreach(var link in Links)link.Dispose();}
}

public static class AdvancedProxySubscriptionContent
{
    private static readonly UTF8Encoding Utf8=new(false,true);
    private static readonly HashSet<string> Ciphers=new(StringComparer.Ordinal)
        {"aes-128-gcm","aes-192-gcm","aes-256-gcm","chacha20-ietf-poly1305","xchacha20-ietf-poly1305"};
    public static AdvancedProxyImportBatch Preview(string snapshot)
    {
        snapshot=SavedProxySubscriptionContent.NormalizeSnapshot(snapshot);
        var links=new List<AdvancedProxyImportLink>();int rows=0,unsupported=0;
        try
        {
            using var reader=new StringReader(snapshot);
            while(reader.ReadLine() is { } raw)
            {
                var line=raw.Trim();if(line.Length==0)continue;
                if(++rows>100)throw Invalid();
                try {links.Add(Parse(line));}
                catch(Exception error) when(error is FormatException or ArgumentException or JsonException or OverflowException)
                {unsupported++;}
            }
            return new(links.AsReadOnly(),unsupported);
        }
        catch {foreach(var link in links)link.Dispose();throw;}
    }
    private static AdvancedProxyImportLink Parse(string raw)
    {
        if(raw.Length>8192)throw Invalid();
        int hash=raw.IndexOf('#');string line=hash<0?raw:raw[..hash]; // Provider label is never exposed.
        if(line.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)||c=='\\'))throw Invalid();
        int schemeEnd=line.IndexOf("://",StringComparison.Ordinal);
        if(schemeEnd<1)throw Invalid();
        string scheme=line[..schemeEnd].ToLowerInvariant(),body=line[(schemeEnd+3)..];
        if(scheme=="vmess")return ParseVMess(body);
        if(scheme=="ss")return ParseShadowsocks(body);
        string kind=scheme switch {"vless"=>"Vless","trojan"=>"Trojan","hysteria2" or "hy2"=>"Hysteria2",_=>throw Invalid()};
        int queryAt=body.IndexOf('?');string q=queryAt<0?"":body[(queryAt+1)..];
        string authority=queryAt<0?body:body[..queryAt];
        if(authority.EndsWith('/'))authority=authority[..^1];
        var query=ReadQuery(q);
        foreach(string key in query.Keys)
            if(key is not ("sni" or "peer" or "security" or "type" or "allowInsecure" or "insecure" or "encryption" or "flow"))throw Invalid();
        if(query.TryGetValue("security",out var security)?security!="tls":kind=="Vless")throw Invalid();
        if(query.TryGetValue("type",out var transport) && (kind=="Hysteria2" || transport!="tcp"))throw Invalid();
        if(query.TryGetValue("flow",out var flow) && (kind!="Vless" || flow.Length!=0))throw Invalid();
        if(query.TryGetValue("encryption",out var encryption) && (kind!="Vless" || encryption!="none"))throw Invalid();
        if(query.TryGetValue("allowInsecure",out var insecure) && insecure is not ("0" or "false"))throw Invalid();
        if(query.TryGetValue("insecure",out var insecure2) && insecure2 is not ("0" or "false"))throw Invalid();
        string? name=query.GetValueOrDefault("sni"),peer=query.GetValueOrDefault("peer");
        if(name is not null && peer is not null && name!=peer)throw Invalid();
        int at=authority.IndexOf('@');if(at<=0 || at!=authority.LastIndexOf('@'))throw Invalid();
        string secret=DecodeComponent(authority[..at]);
        if(kind=="Vless" && (!Guid.TryParseExact(secret,"D",out var uuid)||uuid==Guid.Empty))throw Invalid();
        if(authority[..at].Contains(':'))throw Invalid(); // no ambiguous username/password syntax
        return Create(kind,authority[(at+1)..],name??peer,null,secret,defaultPort:kind=="Hysteria2");
    }
    private static AdvancedProxyImportLink ParseVMess(string body)
    {
        byte[] bytes=DecodeBase64(body);
        try
        {
            using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=3});
            if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw Invalid();
            var map=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
            foreach(var item in doc.RootElement.EnumerateObject())
                if(!map.TryAdd(item.Name,item.Value) || item.Name is not ("v" or "ps" or "add" or "port" or "id" or "aid" or "scy" or "net" or "type" or "host" or "path" or "tls" or "sni" or "alpn" or "fp" or "allowInsecure" or "insecure"))throw Invalid();
            string Field(string key,string fallback="")
            {
                if(!map.TryGetValue(key,out var value))return fallback;
                if(value.ValueKind==JsonValueKind.String)return value.GetString()??throw Invalid();
                if((key is "v" or "port" or "aid" or "allowInsecure" or "insecure") && value.ValueKind==JsonValueKind.Number)return value.ToString();
                if((key is "allowInsecure" or "insecure") && (value.ValueKind is JsonValueKind.True or JsonValueKind.False))return value.ToString();
                throw Invalid();
            }
            if(Field("v","2")!="2" || Field("tls")!="tls" || Field("net","tcp")!="tcp" || Field("scy","auto")!="auto" ||
                Field("aid","0")!="0" || Field("type","none") is not ("none" or "") || Field("path").Length!=0 ||
                Field("alpn").Length!=0 || Field("fp").Length!=0 || Field("allowInsecure","0").ToLowerInvariant() is not ("0" or "false") ||
                Field("insecure","0").ToLowerInvariant() is not ("0" or "false"))throw Invalid();
            string host=Field("add"),port=Field("port"),secret=Field("id");
            if(!Guid.TryParseExact(secret,"D",out var uuid) || uuid==Guid.Empty || host.Length==0 || port.Length==0)throw Invalid();
            string sni=Field("sni"),fallback=Field("host");if(sni.Length!=0 && fallback.Length!=0 && sni!=fallback)throw Invalid();
            if(host.Contains(':')&&!host.StartsWith('['))host="["+host+"]";
            return Create("VMess",host+":"+port,sni.Length>0?sni:fallback,null,secret,false);
        }
        finally {CryptographicOperations.ZeroMemory(bytes);}
    }
    private static AdvancedProxyImportLink ParseShadowsocks(string body)
    {
        // SIP002 and legacy full Base64. No plugins or query options.
        if(body.Contains('?'))throw Invalid();
        if(body.EndsWith('/'))body=body[..^1];
        int at=body.IndexOf('@');string user,authority;
        if(at>0 && at==body.LastIndexOf('@'))
        {
            string raw=body[..at];user=raw.Contains(':')||raw.Contains('%')?DecodeComponent(raw):DecodeBase64Text(raw);
            authority=body[(at+1)..];
        }
        else if(at<0)
        {
            string decoded=DecodeBase64Text(body);at=decoded.LastIndexOf('@');if(at<=0)throw Invalid();
            user=decoded[..at];authority=decoded[(at+1)..];
        }
        else throw Invalid();
        int colon=user.IndexOf(':');if(colon<=0)throw Invalid();
        string cipher=user[..colon];if(!Ciphers.Contains(cipher))throw Invalid();
        return Create("Shadowsocks",authority,null,cipher,user[(colon+1)..],false);
    }
    private static AdvancedProxyImportLink Create(string kind,string authority,string? sni,string? cipher,string secret,bool defaultPort)
    {
        int colon=authority.StartsWith('[')?authority.IndexOf(']')+1:authority.IndexOf(':');
        if(!defaultPort && (colon<1 || colon>=authority.Length-1 || authority[colon]!=':'))throw Invalid();
        string endpoint=ProxyEndpoint.Normalize("https://"+authority);
        if(secret.Length is <1 or >256 || secret.Any(char.IsControl) || Utf8.GetByteCount(secret)>1024)throw Invalid();
        if(sni is {Length:>253} || sni is not null && sni.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)||c is '/' or '\\' or '@' or '?' or '#' or '%'))throw Invalid();
        return new(kind,endpoint,string.IsNullOrEmpty(sni)?null:sni,cipher,secret);
    }
    private static Dictionary<string,string> ReadQuery(string text)
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        if(text.Length==0)return result;
        foreach(string item in text.Split('&'))
        {
            int equal=item.IndexOf('=');if(equal<=0)throw Invalid();
            string key=DecodeComponent(item[..equal]),value=DecodeComponent(item[(equal+1)..]);
            if(!result.TryAdd(key,value))throw Invalid();
        }
        return result;
    }
    private static string DecodeComponent(string value)
    {
        // Percent-decode once with strict UTF-8. Invalid escaped UTF-8 is not
        // interpreted as a different literal credential by a later parser.
        var result=new StringBuilder(value.Length);byte[] bytes=new byte[value.Length];
        try
        {
            for(int i=0;i<value.Length;)
            {
                if(value[i]!='%'){result.Append(value[i++]);continue;}
                int count=0;
                while(i<value.Length && value[i]=='%')
                {
                    if(i+2>=value.Length || !char.IsAsciiHexDigit(value[i+1]) || !char.IsAsciiHexDigit(value[i+2]))throw Invalid();
                    bytes[count++]=Convert.ToByte(value.Substring(i+1,2),16);i+=3;
                }
                result.Append(Utf8.GetString(bytes,0,count));
            }
            string decoded=result.ToString();if(decoded.Any(char.IsControl))throw Invalid();return decoded;
        }
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    private static byte[] DecodeBase64(string value)
    {
        if(value.Length is <1 or >8192 || value.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c is not ('_' or '-' or '+' or '/' or '=')))throw Invalid();
        string normalized=value.Replace('_','/').Replace('-','+');
        int mod=normalized.Length%4;if(mod==1 || mod!=0&&normalized.Contains('='))throw Invalid();
        if(mod!=0)normalized+=new string('=',4-mod);
        return Convert.FromBase64String(normalized);
    }
    private static string DecodeBase64Text(string value)
    {
        byte[] bytes=DecodeBase64(value);
        try{return Utf8.GetString(bytes);}finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    private static FormatException Invalid()=>new("Unsupported advanced share link (typed TLS/AEAD options only).");
}
