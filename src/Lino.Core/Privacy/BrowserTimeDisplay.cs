namespace Lino.Core.Privacy;

/// <summary>Explicit choices for top-level website time display. Missing means the runtime default.</summary>
public static class BrowserTimeDisplay
{
    public const string Preference = "browserTimeDisplayZone";

    // Only offer values covered by the native display canary.
    public static IReadOnlyList<(string Tag, string Label)> Choices { get; } =
        Array.AsReadOnly(new[] { ("Asia/Tokyo", "Tokyo (Asia/Tokyo)"), ("America/New_York", "New York (America/New_York)") });

    public static bool IsSupported(string? value) =>
        value is not null && Choices.Any(option => string.Equals(option.Tag, value, StringComparison.Ordinal));
}
