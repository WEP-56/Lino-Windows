namespace Lino.Core.Privacy;

/// <summary>A durable reservation, not an instruction to start a managed route.</summary>
public static class ManagedSpaceIntent
{
    public const string Preference="network.managedIntent";
    public const string ReservedV1="reserved-v1";

    // Even an unknown or damaged value is reserved. Only absence permits an
    // ordinary browser; unrecognized configuration cannot open a direct route.
    public static bool ReservesOrdinaryRenderer(IReadOnlyDictionary<string,string> preferences) =>
        preferences.ContainsKey(Preference);
}
