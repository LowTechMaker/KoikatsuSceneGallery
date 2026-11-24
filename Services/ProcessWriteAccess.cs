using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Describes why this process may be unable to write a folder its ACL allows: a process
/// started below medium integrity, inside an AppContainer, or with a restricted token
/// (a sandboxed terminal, some launchers) can read the user's files but not change them.
/// Used only to explain a failed save — never to decide behaviour.
/// </summary>
internal static class ProcessWriteAccess
{
    internal readonly record struct TokenFacts(int? IntegrityRid, bool? AppContainer, bool? Restricted)
    {
        /// <summary>True when the token, not the folder, is the likely reason a write is refused.</summary>
        public bool IsLimited =>
            IntegrityRid is < MediumRid || AppContainer == true || Restricted == true;
    }

    private const int MediumRid = 0x2000;

    public static TokenFacts ReadToken()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
            var handle = identity.AccessToken.DangerousGetHandle();
            return new TokenFacts(ReadIntegrityRid(handle), ReadAppContainer(handle), IsTokenRestricted(handle));
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or InvalidOperationException
                                       or SecurityException or ExternalException)
        {
            return new TokenFacts(null, null, null);
        }
    }

    /// <summary>Whether a new file can be created and removed in <paramref name="folder"/> right now.</summary>
    public static string ProbeFolder(string folder)
    {
        var probe = Path.Combine(folder, $".write-probe.{Guid.NewGuid():N}.tmp");
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }
            return "writable";
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return $"not writable ({ex.GetType().Name}, HRESULT 0x{ex.HResult:X8})";
        }
    }

    public static string Describe(TokenFacts facts) =>
        $"integrity={IntegrityName(facts.IntegrityRid)}, appContainer={YesNo(facts.AppContainer)}, restrictedToken={YesNo(facts.Restricted)}";

    private static string YesNo(bool? value) => value switch { true => "yes", false => "no", null => "unknown" };

    private static string IntegrityName(int? rid) => rid switch
    {
        null => "unknown",
        < 0x1000 => $"untrusted(0x{rid:X})",
        < 0x2000 => $"low(0x{rid:X})",
        < 0x3000 => $"medium(0x{rid:X})",
        < 0x4000 => $"high(0x{rid:X})",
        _ => $"system(0x{rid:X})",
    };

    private const int TokenIntegrityLevel = 25;
    private const int TokenIsAppContainer = 29;

    private static int? ReadIntegrityRid(IntPtr token)
    {
        GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out var needed);
        if (needed <= 0) return null;
        var buffer = Marshal.AllocHGlobal(needed);
        try
        {
            if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, needed, out _)) return null;
            // TOKEN_MANDATORY_LABEL starts with SID_AND_ATTRIBUTES, whose first field is the SID pointer.
            var sid = new SecurityIdentifier(Marshal.ReadIntPtr(buffer));
            var parts = sid.Value.Split('-');
            return int.TryParse(parts[^1], out var rid) ? rid : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool? ReadAppContainer(IntPtr token)
    {
        var buffer = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            return GetTokenInformation(token, TokenIsAppContainer, buffer, sizeof(int), out _)
                ? Marshal.ReadInt32(buffer) != 0
                : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass,
        IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsTokenRestricted(IntPtr tokenHandle);
}
