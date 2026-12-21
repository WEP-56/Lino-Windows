using System.Buffers;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lino.Core.Privacy;

namespace Lino.Windows.Engine;

// Generates only the fixed sing-box 1.14.7 shape below. No arbitrary
// configuration or network action is accepted or performed here.
internal static class ManagedSingBoxConfig
{
    private const string UpstreamTag="saved-upstream";
    private const string FirstHopTag="saved-first-hop";
    private static readonly JsonSerializerOptions Options=new()
    {
        PropertyNamingPolicy=JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull
    };

    internal static byte[] Build(SavedProxyProfile profile,int ingressPort)
    {
        ValidateIngressPort(ingressPort);
        return Serialize(ingressPort,[CreateOutbound(profile,ingressPort,UpstreamTag)],UpstreamTag);
    }

    internal static byte[] BuildForTemporaryBrowser(SavedProxyProfile profile,int ingressPort,BackendInboundTls? tls=null,
        ManagedUpstreamCredentials? credentials=null,SavedProxyProfile? secondHop=null,ManagedProtocolRoute? protocol=null)
    {
        ValidateIngressPort(ingressPort);
        // Match the request's destination, never the chosen upstream server.
        // No resolve/sniff rule: this is not a claim about names the upstream
        // proxy resolves on its side, and does not perform local DNS lookups.
        RejectRule[] blocked=[
            new("reject",Domain:["localhost","localhost.","localhost.localdomain","localhost.localdomain."],
                DomainSuffix:["localhost","localhost."]),
            new("reject",IpCidr:[
                "0.0.0.0/8","10.0.0.0/8","100.64.0.0/10","127.0.0.0/8","169.254.0.0/16",
                "172.16.0.0/12","192.168.0.0/16","::/128","::1/128","::ffff:0:0/96","fc00::/7","fe80::/10"
            ])
        ];
        if(protocol is not null)
        {
            if(credentials is not null || tls is null)throw new FormatException("Advanced route requires the managed backend and no other credential input.");
            if(secondHop is not null)
            {
                var entry=RequireHttpAdvancedChain(profile,secondHop,protocol,ingressPort);
                return SerializeSecret(ingressPort,blocked,tls,writer=>{
                    JsonSerializer.Serialize(writer,entry,Options);
                    protocol.WriteOutbound(writer,UpstreamTag,ingressPort,FirstHopTag);
                });
            }
            protocol.RequireFor(profile,ingressPort);
            return SerializeSecret(ingressPort,blocked,tls,writer=>protocol.WriteOutbound(writer,UpstreamTag,ingressPort));
        }
        if(secondHop is not null)
        {
            if(credentials is not null || tls is null)
                throw new FormatException("Two-hop launch requires managed backend TLS and no upstream credentials.");
            RequireHttpChain(profile,secondHop);
            return Serialize(ingressPort,CreateChain(profile,secondHop,ingressPort),UpstreamTag,blocked,tls);
        }
        var outbound=CreateOutbound(profile,ingressPort,UpstreamTag);
        if(credentials is null) return Serialize(ingressPort,[outbound],UpstreamTag,blocked,tls);
        credentials.RequireFor(profile);
        if(tls is null || (outbound.Type!="socks" &&
            !(outbound.Type=="http" && outbound.Tls?.Enabled==true)))
            throw new FormatException("Session credentials require an authenticated managed listener and an HTTPS or SOCKS5 upstream.");
        return SerializeAuthenticated(ingressPort,outbound,blocked,tls,credentials);
    }

    internal static byte[] Build(SavedProxyProfile firstHop,SavedProxyProfile secondHop,int ingressPort)
    {
        ValidateIngressPort(ingressPort);
        return Serialize(ingressPort,CreateChain(firstHop,secondHop,ingressPort),UpstreamTag);
    }

    internal static void RequireHttpChain(SavedProxyProfile first,SavedProxyProfile second)
    {
        if(!ProxyEndpoint.Normalize(first.Endpoint).StartsWith("http://",StringComparison.Ordinal) ||
           !ProxyEndpoint.Normalize(second.Endpoint).StartsWith("http://",StringComparison.Ordinal))
            throw new FormatException("A managed two-hop window requires two unauthenticated HTTP proxies.");
        _=CreateChain(first,second,0); // Validate both profiles independently of a later allocated listener.
    }

    internal static void ValidateHttpAdvancedChain(SavedProxyProfile first,SavedProxyProfile second,ManagedProtocolRoute protocol) =>
        _=RequireHttpAdvancedChain(first,second,protocol,0);

    private static Outbound RequireHttpAdvancedChain(SavedProxyProfile first,SavedProxyProfile second,ManagedProtocolRoute protocol,int ingressPort)
    {
        if(!first.Endpoint.StartsWith("http://",StringComparison.Ordinal) || !protocol.SupportsMixedTcpExit ||
            !second.Endpoint.StartsWith("https://",StringComparison.Ordinal) || first.Id==second.Id)
            throw new FormatException("Mixed managed route requires an unauthenticated HTTP entry and one protected VLESS exit.");
        var a=CreateOutbound(first,ingressPort,FirstHopTag);var b=CreateOutbound(second,ingressPort,UpstreamTag);
        protocol.RequireFor(second,ingressPort);
        if(a.ServerPort==b.ServerPort && StringComparer.OrdinalIgnoreCase.Equals(NormalizeAuthorityHost(a.Server),NormalizeAuthorityHost(b.Server)))
            throw new FormatException("Mixed route requires distinct authorities.");
        return a;
    }

    private static Outbound[] CreateChain(SavedProxyProfile firstHop,SavedProxyProfile secondHop,int ingressPort)
    {
        var first=CreateOutbound(firstHop,ingressPort,FirstHopTag);
        var second=CreateOutbound(secondHop,ingressPort,UpstreamTag) with { Detour=FirstHopTag };
        if(firstHop.Id==secondHop.Id || (first.ServerPort==second.ServerPort &&
            StringComparer.OrdinalIgnoreCase.Equals(NormalizeAuthorityHost(first.Server),NormalizeAuthorityHost(second.Server))))
            throw new FormatException("Managed proxy hops must use distinct saved profiles and authorities.");

        // The route selects the exit; that exit reaches its server via the first hop.
        return [first,second];
    }

    private static void ValidateIngressPort(int ingressPort)
    {
        if(ingressPort is <1 or >65535) throw new ArgumentOutOfRangeException(nameof(ingressPort));
    }

    private static string NormalizeAuthorityHost(string host) =>
        IPAddress.TryParse(host,out var ip) && ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4().ToString() : host;

    private static Outbound CreateOutbound(SavedProxyProfile profile,int ingressPort,string tag)
    {
        var validated=SavedProxyProfiles.Create(profile.Name,profile.Endpoint,[],profile.Id);
        var endpoint=new Uri(validated.Endpoint,UriKind.Absolute);
        // Also refuse same-port hostnames: a DNS change could otherwise
        // point them at the locally owned ingress after validation.
        if(endpoint.Port==ingressPort) throw new FormatException("Proxy upstream must use a different port from the managed listener.");
        string host=endpoint.IdnHost.Trim('[',']');
        if(IPAddress.TryParse(host,out var ip))
        {
            if(ip.IsIPv4MappedToIPv6) ip=ip.MapToIPv4();
            if(ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any))
                throw new FormatException("Proxy upstream requires a specific destination address.");
        }
        return endpoint.Scheme switch
        {
            "http" => new Outbound("http",tag,host,endpoint.Port),
            "https" => new Outbound("http",tag,host,endpoint.Port,Tls:new(true)),
            "socks5" => new Outbound("socks",tag,host,endpoint.Port,Version:"5",Network:"tcp"),
            _ => throw new FormatException("Unsupported managed proxy upstream.")
        };
    }

    private static byte[] Serialize(int ingressPort,Outbound[] outbounds,string finalTag,RejectRule[]? rules=null,
        BackendInboundTls? tls=null) =>
        JsonSerializer.SerializeToUtf8Bytes(new Config(
            new Log("warn"),[new("http","browser","127.0.0.1",ingressPort,tls)],outbounds,new(finalTag,rules)),Options);

    private static byte[] SerializeAuthenticated(int port,Outbound outbound,RejectRule[] rules,BackendInboundTls tls,
        ManagedUpstreamCredentials credentials) =>
        SerializeSecret(port,rules,tls,writer=>
        {
            writer.WriteStartObject();
            writer.WriteString("type",outbound.Type);
            writer.WriteString("tag",outbound.Tag);
            writer.WriteString("server",outbound.Server);
            writer.WriteNumber("server_port",outbound.ServerPort);
            if(outbound.Tls is not null)
            {
                writer.WriteStartObject("tls");
                writer.WriteBoolean("enabled",true);
                writer.WriteBoolean("insecure",false);
                writer.WriteString("server_name",outbound.Server);
                writer.WriteString("min_version","1.2");
                if(credentials.PublicCaPem is {} pem)
                {
                    // sing-box 1.14.7 replaces RootCAs with this exact CA.
                    // Without an explicit CA the system trust remains intact.
                    writer.WriteStartArray("certificate");
                    writer.WriteStringValue(pem);
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
            }
            if(outbound.Version is not null) writer.WriteString("version",outbound.Version);
            if(outbound.Network is not null) writer.WriteString("network",outbound.Network);
            credentials.WriteFields(writer);
            writer.WriteEndObject();
        });

    private static byte[] SerializeSecret(int port,RejectRule[] rules,BackendInboundTls tls,Action<Utf8JsonWriter> writeOutbound)
    {
        // Bound inputs are small enough for this initial allocation. The
        // password is written from a temporary span, never a managed string.
        var buffer=new ArrayBufferWriter<byte>(256*1024);
        try
        {
            using var writer=new Utf8JsonWriter(buffer);
            writer.WriteStartObject();
            writer.WritePropertyName("log");
            JsonSerializer.Serialize(writer,new Log("warn"),Options);
            writer.WritePropertyName("inbounds");
            JsonSerializer.Serialize(writer,new[]{new Inbound("http","browser","127.0.0.1",port,tls)},Options);
            writer.WriteStartArray("outbounds");
            writeOutbound(writer);
            writer.WriteEndArray();
            writer.WritePropertyName("route");
            JsonSerializer.Serialize(writer,new Route(UpstreamTag,rules),Options);
            writer.WriteEndObject();
            writer.Flush();
            return buffer.WrittenSpan.ToArray();
        }
        finally {buffer.Clear();}
    }

    internal sealed record BackendInboundTls(string[] Certificate,string[] Key,string[] ClientCertificate)
    {
        public bool Enabled=>true;
        public string ClientAuthentication=>"require-and-verify";
        public string MinVersion=>"1.2";
        public string MaxVersion=>"1.2";
    }

    private sealed record Config(Log Log,Inbound[] Inbounds,Outbound[] Outbounds,Route Route);
    private sealed record Log(string Level);
    private sealed record Inbound(string Type,string Tag,string Listen,int ListenPort,BackendInboundTls? Tls);
    private sealed record Outbound(string Type,string Tag,string Server,int ServerPort,
        Tls? Tls=null,string? Version=null,string? Network=null,string? Detour=null);
    private sealed record Tls(bool Enabled);
    private sealed record Route(string Final,RejectRule[]? Rules);
    private sealed record RejectRule(string Action,string[]? Domain=null,string[]? DomainSuffix=null,string[]? IpCidr=null);
}
