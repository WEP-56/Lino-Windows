namespace Lino.Core.Privacy;

/// <summary>A validated route read, not an authorization to open a browser.</summary>
public sealed record ManagedStartupRoute(SavedProxyProfile First,SavedProxyProfile? Second=null,SavedManagedProxyNode? AdvancedNode=null,SavedHttpAdvancedChain? MixedChain=null);

/// <summary>A durable reservation, not an instruction to start a managed route.</summary>
public static class ManagedSpaceIntent
{
    public const string Preference="network.managedIntent";
    public const string ReservedV1="reserved-v1";
    private const string Version="reserved-v2";
    private const string HttpChainVersion="reserved-v3";
    private const string AdvancedVersion="reserved-v4";
    private const string MixedVersion="reserved-v5";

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

    internal static string EncodeHttpChain(SavedProxyProfile first,SavedProxyProfile second)
    {
        string a=ProxyEndpoint.Normalize(first.Endpoint),b=ProxyEndpoint.Normalize(second.Endpoint);
        if(!SavedHttpProxyChains.TryResolveFrozenHops(new(first.Id,a),new(second.Id,b),[first,second],out _,out _))
            throw new FormatException("Two distinct saved HTTP proxy endpoints are required.");
        return $"{HttpChainVersion}|{first.Id:N}|{a}|{second.Id:N}|{b}";
    }

    internal static string EncodeAdvanced(SavedManagedProxyNode node)
    {
        SavedManagedProxyNodes.Validate([node]);
        string ciphertext=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(node.ProtectedPayload)));
        return $"{AdvancedVersion}|{node.Id:N}|{SavedManagedProxyNodes.BindingDigest(node)}|{ciphertext}";
    }

    public static bool CanReserveAdvanced(IReadOnlyDictionary<string,string> preferences,
        IReadOnlyList<SavedProxyProfile> ordinaryCatalog) =>
        !ReservesOrdinaryRenderer(preferences) && CompatibleAdvancedPreferences(preferences,ordinaryCatalog) &&
        ordinaryCatalog.Where(route=>route is not null).GroupBy(route=>route.Id).Where(group=>group.Count()==1)
            .Select(group=>group.Single()).Any(ValidRecoveryRoute);

    private static bool ValidRecoveryRoute(SavedProxyProfile route)
    {
        if(route.Name is null || route.Endpoint is null) return false;
        try {return SavedProxyProfiles.Create(route.Name,route.Endpoint,[],route.Id)==route;}
        catch(Exception error) when(error is ArgumentException or FormatException) {return false;}
    }

    private static bool CompatibleAdvancedPreferences(IReadOnlyDictionary<string,string> preferences,
        IReadOnlyList<SavedProxyProfile> ordinaryCatalog)
    {
        if(preferences.ContainsKey(ProxyEndpoint.Preference) || preferences.ContainsKey(FixedProxyExceptions.Preference) ||
           preferences.ContainsKey(BrowserTimeDisplay.Preference) || (BrowserWebRtcPolicy.IsEnabled(preferences) || BrowserControlledExtensions.IsEnabled(preferences))) return false;
        if(!preferences.TryGetValue(SavedProxyProfiles.Preference,out var binding)) return true;
        if(!Guid.TryParse(binding,out var id) || id==Guid.Empty) return false;
        var candidates=ordinaryCatalog.Where(x=>x.Id==id).Take(2).ToArray();
        try {return candidates.Length==1 && ProxyEndpoint.Normalize(candidates[0].Endpoint)==candidates[0].Endpoint;}
        catch(FormatException) {return false;}
    }

    internal static ManagedStartupRoute? ResolveExactAdvancedRoute(IReadOnlyDictionary<string,string> preferences,
        IReadOnlyList<SavedProxyProfile> ordinaryCatalog,IReadOnlyList<SavedManagedProxyNode> nodes)
    {
        if(!preferences.TryGetValue(Preference,out var raw) || raw is null || raw.Length>180 ||
           raw.Split('|',4) is not [AdvancedVersion,var idText,_,_] ||
           !Guid.TryParseExact(idText,"N",out var id) || !CompatibleAdvancedPreferences(preferences,ordinaryCatalog)) return null;
        var matches=nodes.Where(node=>node.Id==id).Take(2).ToArray();
        if(matches.Length!=1) return null;
        try
        {
            var node=matches[0];
            return raw==EncodeAdvanced(node)?new(new SavedProxyProfile(node.Id,node.Name,node.Endpoint),AdvancedNode:node):null;
        }
        catch(FormatException) {return null;}
    }

    internal static string EncodeMixed(SavedHttpAdvancedChain chain,SavedProxyProfile entry,SavedManagedProxyNode exit)
    {
        SavedHttpAdvancedChains.Validate([chain]);
        if(!SavedHttpAdvancedChains.TryResolve(chain,[entry],[exit],out _,out _))throw new FormatException("Exact HTTP/VLESS pair required.");
        string named=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(chain.Name)));
        return $"{MixedVersion}|{chain.Id:N}|{named}|{entry.Id:N}|{entry.Endpoint}|{EncodeAdvanced(exit)}";
    }

    internal static ManagedStartupRoute? ResolveExactMixedRoute(IReadOnlyDictionary<string,string> preferences,
        IReadOnlyList<SavedProxyProfile> ordinary,IReadOnlyList<SavedManagedProxyNode> nodes,IReadOnlyList<SavedHttpAdvancedChain> chains)
    {
        if(!preferences.TryGetValue(Preference,out var raw) || raw is null || raw.Length>720 ||
            raw.Split('|',6) is not [MixedVersion,var idText,_,_,_,_] || !Guid.TryParseExact(idText,"N",out var id) ||
            !CompatibleAdvancedPreferences(preferences,ordinary))return null;
        var matches=chains.Where(chain=>chain.Id==id).Take(2).ToArray();
        if(matches.Length!=1 || !SavedHttpAdvancedChains.TryResolve(matches[0],ordinary,nodes,out var entry,out var exit))return null;
        try{return raw==EncodeMixed(matches[0],entry,exit)?new(entry,new SavedProxyProfile(exit.Id,exit.Name,exit.Endpoint),exit,matches[0]):null;}
        catch(FormatException){return null;}
    }

    public static ManagedStartupRoute? ResolveExactStartupRoute(IReadOnlyDictionary<string,string> preferences,
        IReadOnlyList<SavedProxyProfile> catalog,bool allowChain=false)
    {
        if(ResolveExactSavedRoute(preferences,catalog) is {} single) return new(single);
        if(!allowChain || !preferences.TryGetValue(Preference,out var raw) || raw is null || raw.Length>720 ||
            preferences.ContainsKey(ProxyEndpoint.Preference) || preferences.ContainsKey(FixedProxyExceptions.Preference) ||
            preferences.ContainsKey(BrowserTimeDisplay.Preference) || (BrowserWebRtcPolicy.IsEnabled(preferences) || BrowserControlledExtensions.IsEnabled(preferences)) ||
            !preferences.TryGetValue(SavedProxyProfiles.Preference,out var binding) ||
            !Guid.TryParse(binding,out var bound) ||
            raw.Split('|',5) is not [HttpChainVersion,var aId,var aEndpoint,var bId,var bEndpoint] ||
            !Guid.TryParseExact(aId,"N",out var firstId) || !Guid.TryParseExact(bId,"N",out var secondId) ||
            firstId!=bound || !SavedHttpProxyChains.TryResolveFrozenHops(new(firstId,aEndpoint),new(secondId,bEndpoint),
                catalog,out var first,out var second) || raw!=EncodeHttpChain(first,second))
            return null;
        return new(first,second);
    }

    /// <summary>Return the saved route only when it still matches the frozen
    /// V2 binding. Null never clears the reservation or permits a fallback.</summary>
    public static SavedProxyProfile? ResolveExactSavedRoute(IReadOnlyDictionary<string,string> preferences,
        IReadOnlyList<SavedProxyProfile> catalog)
    {
        if (!preferences.TryGetValue(Preference,out var raw) || raw is null || raw.Length>384 ||
            preferences.ContainsKey(ProxyEndpoint.Preference) ||
            preferences.ContainsKey(FixedProxyExceptions.Preference) || preferences.ContainsKey(BrowserTimeDisplay.Preference) ||
            (BrowserWebRtcPolicy.IsEnabled(preferences) || BrowserControlledExtensions.IsEnabled(preferences)) ||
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
