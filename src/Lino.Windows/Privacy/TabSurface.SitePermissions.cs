using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

public sealed record SavedMediaPermission(string Origin, CoreWebView2PermissionKind Kind, CoreWebView2PermissionState State);

public sealed partial class TabSurface
{
    public Task<IReadOnlyList<SavedMediaPermission>> ReadSpaceMediaPermissionsAsync(string spaceId) =>
        ReadMediaPermissionsAsync(NormalSpaceProfile(spaceId));

    public Task<bool> ResetSpaceMediaPermissionAsync(string spaceId, SavedMediaPermission selection)
    {
        return ResetAsync(NormalSpaceProfile(spaceId), selection);

        static async Task<bool> ResetAsync(CoreWebView2Profile profile,SavedMediaPermission selection)
        {
            // Use the selected native entry, not a free-form hostname or another profile.
            // Refuse a stale row if its choice was changed since the dialog loaded.
            if (!(await ReadMediaPermissionsAsync(profile)).Contains(selection)) return false;
            await profile.SetPermissionStateAsync(selection.Kind,selection.Origin,CoreWebView2PermissionState.Default);
            return true;
        }
    }

    private static async Task<IReadOnlyList<SavedMediaPermission>> ReadMediaPermissionsAsync(CoreWebView2Profile profile) =>
        (await profile.GetNonDefaultPermissionSettingsAsync())
            .Where(row => row.PermissionKind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone)
            .Select(row => new SavedMediaPermission(row.PermissionOrigin,row.PermissionKind,row.PermissionState))
            .OrderBy(row => row.Origin,StringComparer.Ordinal)
            .ThenBy(row => row.Kind)
            .ToArray();
}
