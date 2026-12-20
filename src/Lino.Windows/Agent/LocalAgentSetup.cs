using System.IO;
using System.Text.Json;

namespace Lino.Windows.Agent;

// Data only. This never launches a client or writes a client's configuration.
internal static class LocalAgentSetup
{
    internal static string? ReadPackagedMcpConfig(string installDirectory)
    {
        var executable=Path.Combine(Path.GetFullPath(installDirectory),"lino-agent.exe");
        if (!File.Exists(executable)) return null;
        return JsonSerializer.Serialize(new {
            mcpServers = new {
                lino = new { command=executable, args=new[] { "mcp" } }
            }
        },new JsonSerializerOptions { WriteIndented=true });
    }
}

internal static class LocalAgentWorkspace
{
    internal static Guid? Resolve(Guid? configured,Guid current,IEnumerable<Guid> visibleSpaces,bool privateWindow)
    {
        if (privateWindow) return null;
        var requested=configured ?? current;
        return requested!=Guid.Empty && visibleSpaces.Contains(requested) ? requested : null;
    }
}
