using System.Collections.Frozen;

namespace Lino.Core.Privacy;

/// <summary>Explicit user-extension consent, scoped to one ordinary Space.</summary>
public static class BrowserControlledExtensions
{
    public const string ImmersiveTranslatePackageId="immersive-translate";
    public const string ImmersiveTranslatePreference="extensions.immersiveTranslate.enabled";
    public const string PackagePreferencePrefix="extensions.package.";

    public static bool IsPackageId(string packageId) =>
        packageId==ImmersiveTranslatePackageId ||
        packageId.Length==32 && packageId.All(c=>c is >= 'a' and <= 'p');

    public static bool IsEnabled(IReadOnlyDictionary<string,string> preferences) =>
        EnabledPackageIds(preferences).Count>0;

    public static bool IsEnabled(IReadOnlyDictionary<string,string> preferences,string packageId) =>
        IsPackageId(packageId) && preferences.TryGetValue(Preference(packageId),out var value) &&
        bool.TryParse(value,out var enabled) && enabled;

    public static IReadOnlySet<string> EnabledPackageIds(IReadOnlyDictionary<string,string> preferences)
    {
        var ids=new HashSet<string>(StringComparer.Ordinal);
        if(IsEnabled(preferences,ImmersiveTranslatePackageId)) ids.Add(ImmersiveTranslatePackageId);
        foreach(var entry in preferences)
        {
            if(!entry.Key.StartsWith(PackagePreferencePrefix,StringComparison.Ordinal))continue;
            var id=entry.Key[PackagePreferencePrefix.Length..];
            if(id!=ImmersiveTranslatePackageId && IsEnabled(preferences,id))ids.Add(id);
        }
        return ids.ToFrozenSet(StringComparer.Ordinal);
    }

    public static void SetEnabled(IDictionary<string,string> preferences,string packageId,bool enabled)
    {
        if(!IsPackageId(packageId))throw new ArgumentException("Invalid extension package identifier.",nameof(packageId));
        if(enabled)preferences[Preference(packageId)]="true";
        else preferences.Remove(Preference(packageId));
    }

    public static void Clear(IDictionary<string,string> preferences)
    {
        foreach(var key in preferences.Keys.Where(key=>key==ImmersiveTranslatePreference ||
            key.StartsWith(PackagePreferencePrefix,StringComparison.Ordinal)).ToArray())
            preferences.Remove(key);
    }

    private static string Preference(string packageId)=>packageId==ImmersiveTranslatePackageId
        ? ImmersiveTranslatePreference : PackagePreferencePrefix+packageId;
}