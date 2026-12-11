using System.Security.Cryptography;
using System.Text;

namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>
/// A short, stable hash of what is installed, used as a cache salt: a remote archive only needs
/// reopening when the set of installed identities/versions it could update has changed.
/// </summary>
public static class InventoryFingerprint
{
    public static string Of(InstalledInventory inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        var builder = new StringBuilder();
        foreach (var artifact in inventory.Artifacts
                     .OrderBy(a => a.Game)
                     .ThenBy(a => a.Kind)
                     .ThenBy(a => a.Guid ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(a => a.Version ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(a => a.FileName, StringComparer.OrdinalIgnoreCase))
        {
            builder.Append(artifact.Game).Append('|')
                .Append(artifact.Kind).Append('|')
                .Append(artifact.Guid ?? string.Empty).Append('|')
                .Append(artifact.Version ?? string.Empty).Append('|')
                .Append(artifact.FileName).Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }
}
