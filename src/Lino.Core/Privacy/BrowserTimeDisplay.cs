namespace Lino.Core.Privacy;

/// <summary>Explicit choices for top-level website time display. Missing means the runtime default.</summary>
public static class BrowserTimeDisplay
{
    public const string Preference = "browserTimeDisplayZone";

    // Only offer values covered by the native display canary.
    public static IReadOnlyList<(string Tag, string Label, string ChineseLabel)> Choices { get; } =
        Array.AsReadOnly(new[]
        {
            ("Asia/Shanghai", "Beijing / Shanghai (Asia/Shanghai)", "北京 / 上海（Asia/Shanghai）"),
            ("Asia/Singapore", "Singapore (Asia/Singapore)", "新加坡（Asia/Singapore）"),
            ("Asia/Tokyo", "Tokyo (Asia/Tokyo)", "东京（Asia/Tokyo）"),
            ("UTC", "UTC", "协调世界时 UTC"),
            ("Europe/London", "London (Europe/London)", "伦敦（Europe/London）"),
            ("America/New_York", "New York (America/New_York)", "纽约（America/New_York）"),
            ("America/Los_Angeles", "Los Angeles (America/Los_Angeles)", "洛杉矶（America/Los_Angeles）")
        });

    public static bool IsSupported(string? value) =>
        value is not null && Choices.Any(option => string.Equals(option.Tag, value, StringComparison.Ordinal));
}
