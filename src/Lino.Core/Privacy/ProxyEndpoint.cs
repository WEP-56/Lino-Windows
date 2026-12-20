using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Lino.Core.Privacy;

/// <summary>A single fixed Chromium proxy authority, never raw command-line flags or credentials.</summary>
public static class ProxyEndpoint
{
    public const string Preference = "network.proxy";

    public static string Normalize(string raw)
    {
        static FormatException Invalid() => new("Expected an HTTP, HTTPS or SOCKS5 endpoint, e.g. socks5://127.0.0.1:1080 (no credentials or path).");
        if (string.IsNullOrEmpty(raw) || raw.Length > 320 || raw.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) throw Invalid();
        int split = raw.IndexOf("://", StringComparison.Ordinal);
        if (split <= 0) throw Invalid();
        var scheme = raw[..split].ToLowerInvariant();
        int defaultPort = scheme switch { "http" => 80, "https" => 443, "socks5" => 1080, _ => throw Invalid() };
        var auth = raw[(split+3)..];
        if (auth.Length == 0 || auth.Any(c => c is '/' or '\\' or '@' or '?' or '#' or '%' or ';' or ',' or '=' or '"' or '\'')) throw Invalid();
        string host, suffix;
        if (auth.StartsWith('[')) {
            var end = auth.IndexOf(']');
            if (end < 2 || !IPAddress.TryParse(auth[1..end],out var addr) || addr.AddressFamily != AddressFamily.InterNetworkV6) throw Invalid();
            host = $"[{addr}]"; suffix = auth[(end+1)..];
        } else {
            var end = auth.IndexOf(':'); var name = end >= 0 ? auth[..end] : auth; suffix = end >= 0 ? auth[end..] : "";
            if (name.Length == 0) throw Invalid();
            if (IPAddress.TryParse(name,out var addr)) {
                // Chromium and .NET both accept shorthand/numeric/octal IPv4; reject ambiguous forms.
                if (addr.AddressFamily != AddressFamily.InterNetwork || addr.ToString() != name) throw Invalid();
                host = addr.ToString();
            } else {
                try { host = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(name).ToLowerInvariant(); }
                catch (ArgumentException) { throw Invalid(); }
                // Domain mappings can turn Unicode digits into ambiguous IPv4 syntax.
                if (IPAddress.TryParse(host,out var mapped) && mapped.ToString() != host) throw Invalid();
                if (host.Length > 253 || host.Split('.').Any(x => x.Length is 0 or >63 || x.StartsWith('-') || x.EndsWith('-') || x.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))) throw Invalid();
            }
        }
        var port = defaultPort;
        if (suffix.Length > 0 && (suffix[0] != ':' || !int.TryParse(suffix.AsSpan(1),NumberStyles.None,CultureInfo.InvariantCulture,out port) || port is <1 or >65535)) throw Invalid();
        return $"{scheme}://{host}:{port}";
    }
}
