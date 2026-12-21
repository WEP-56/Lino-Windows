using System.Text.Json;

namespace Lino.Windows.Extensions;

internal static class ExtensionCommands
{
    internal static IReadOnlyDictionary<string, string> Read(byte[] manifest)
    {
        using var doc = JsonDocument.Parse(manifest);
        var bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!doc.RootElement.TryGetProperty("commands", out var commands)) return bindings;
        foreach (var entry in commands.EnumerateObject())
        {
            if (!entry.Value.TryGetProperty("suggested_key", out var keys) ||
                !(keys.TryGetProperty("windows", out var key) || keys.TryGetProperty("default", out key)) ||
                key.GetString() is not { Length: > 0 } chord) continue;
            string[] parts = chord.Split('+', StringSplitOptions.TrimEntries);
            var mods = parts[..^1].ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!mods.IsSubsetOf(["Alt", "Ctrl", "Shift"]) || (!mods.Contains("Ctrl") && !mods.Contains("Alt"))) continue;
            var name = parts[^1] switch { "Ins" => "Insert", "Del" => "Delete", var k => k };
            var normalized = (mods.Contains("Ctrl") ? "Ctrl+" : "") + (mods.Contains("Alt") ? "Alt+" : "") +
                (mods.Contains("Shift") ? "Shift+" : "") + name;
            if (!bindings.TryAdd(normalized, entry.Name)) conflicts.Add(normalized);
        }
        foreach (var chord in conflicts) bindings.Remove(chord);
        return bindings;
    }
}
