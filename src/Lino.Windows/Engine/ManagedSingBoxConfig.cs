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
    private static readonly JsonSerializerOptions Options=new()
    {
        PropertyNamingPolicy=JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull
    };

    internal static byte[] Build(SavedProxyProfile profile,int ingressPort)
    {
        if(ingressPort is <1 or >65535) throw new ArgumentOutOfRangeException(nameof(ingressPort));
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
        var upstream=endpoint.Scheme switch
        {
            "http" => new Outbound("http",UpstreamTag,host,endpoint.Port),
            "https" => new Outbound("http",UpstreamTag,host,endpoint.Port,Tls:new(true)),
            "socks5" => new Outbound("socks",UpstreamTag,host,endpoint.Port,Version:"5",Network:"tcp"),
            _ => throw new FormatException("Unsupported managed proxy upstream.")
        };
        return JsonSerializer.SerializeToUtf8Bytes(new Config(
            new Log("warn"),[new("http","browser","127.0.0.1",ingressPort)],[upstream],new(UpstreamTag)),Options);
    }

    private sealed record Config(Log Log,Inbound[] Inbounds,Outbound[] Outbounds,Route Route);
    private sealed record Log(string Level);
    private sealed record Inbound(string Type,string Tag,string Listen,int ListenPort);
    private sealed record Outbound(string Type,string Tag,string Server,int ServerPort,
        Tls? Tls=null,string? Version=null,string? Network=null);
    private sealed record Tls(bool Enabled);
    private sealed record Route(string Final);
}
