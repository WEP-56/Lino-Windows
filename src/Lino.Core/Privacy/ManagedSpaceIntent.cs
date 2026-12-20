namespace Lino.Core.Privacy;

/// <summary>A durable reservation, not an instruction to start a managed route.</summary>
public static class ManagedSpaceIntent
{
    public const string Preference="network.managedIntent";
    public const string ReservedV1="reserved-v1";
    private const string Version="reserved-v2";

    // Even an unknown or damaged value is reserved. Only absence permits an
    // ordinary browser; unrecognized configuration cannot open a direct route.
    public static bool ReservesOrdinaryRenderer(IReadOnlyDictionary<string,string> preferences) =>
        preferences.ContainsKey(Preference);

    internal static string EncodeBinding(SavedProxyProfile route)
    {
        string endpoint=ProxyEndpoint.Normalize(route.Endpoint);
        if (route.Id==Guid.Empty || !endpoint.StartsWith("http://",StringComparison.Ordinal))
            throw new ArgumentException("A saved unauthenticated HTTP route is required.",nameof(route));
        // The authority normalizer excludes the field delimiter.
        return $"{Version}|{route.Id:N}|{endpoint}";
    }

    /// <summary>Return the saved route only when it still matches the frozen
    /// V2 binding. Null never clears the reservation or permits a fallback.</summary>
    public static SavedProxyProfile? ResolveExactSavedRoute(IReadOnlyDictionary<string,string> preferences,
        IReadOnlyList<SavedProxyProfile> catalog)
    {
        if (!preferences.TryGetValue(Preference,out var raw) || raw is null || raw.Length>384 ||
            preferences.ContainsKey(ProxyEndpoint.Preference) ||
            preferences.ContainsKey(FixedProxyExceptions.Preference) ||
            !preferences.TryGetValue(SavedProxyProfiles.Preference,out var binding) ||
            !Guid.TryParse(binding,out var boundId)) return null;

        // V1, unknown formats and malformed records require an explicit,
        // restart-only recovery transaction. Do not auto-repair or remove them.
        if (raw.Split('|',3) is not [Version,var frozenId,var frozenEndpoint] ||
            !Guid.TryParseExact(frozenId,"N",out var expectedId) || expectedId==Guid.Empty ||
            frozenId!=expectedId.ToString("N") || expectedId!=boundId) return null;

        SavedProxyProfile? match=null;
        foreach (var profile in catalog)
        {
            if (profile.Id!=expectedId) continue;
            if (match!=null) return null;
            match=profile;
        }
        try { return match!=null && raw==EncodeBinding(match) ? match : null; }
        catch (FormatException) { return null; }
        catch (ArgumentException) { return null; }
    }
}
