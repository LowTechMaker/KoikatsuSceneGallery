using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Windows and WinUI platform operations used by the launcher, kept separate from
/// <see cref="LauncherService"/> so the service and view model stay pure .NET and testable.
/// </summary>
internal static class LauncherPlatform
{
    public static ICurrentUserRegistry CurrentUserRegistry { get; } = new WindowsCurrentUserRegistry();

    /// <summary>
    /// True when this process runs at low integrity (a build run from a folder with a
    /// low label). A game it starts inherits that and cannot write its own UserData.
    /// </summary>
    public static bool RunsAtLowIntegrity { get; } = DetectLowIntegrity();

    /// <summary>Opens a folder or file in Explorer.</summary>
    public static void OpenFolder(string path)
    {
        if (!Directory.Exists(path) && !File.Exists(path)) return;
        using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    /// <summary>
    /// The size of monitor <paramref name="index"/> in pixels (the order the game
    /// settings list them in), or null when there is no such monitor.
    /// </summary>
    public static (int Width, int Height)? DisplaySize(int index)
    {
        var displays = Microsoft.UI.Windowing.DisplayArea.FindAll();
        if (index < 0 || index >= displays.Count) return null;
        var bounds = displays[index].OuterBounds;
        return bounds.Width > 0 && bounds.Height > 0 ? (bounds.Width, bounds.Height) : null;
    }

    private static bool DetectLowIntegrity()
    {
        const uint TokenQuery = 0x0008;
        const int TokenIntegrityLevel = 25;
        const int MediumRid = 0x2000;
        try
        {
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TokenQuery, out var token)) return false;
            try
            {
                GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out var length);
                var buffer = Marshal.AllocHGlobal(length);
                try
                {
                    if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, length, out _)) return false;
                    var sid = Marshal.ReadIntPtr(buffer);
                    var count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                    var rid = Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
                    return rid < MediumRid;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                CloseHandle(token);
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returnLength);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private sealed class WindowsCurrentUserRegistry : ICurrentUserRegistry
    {
        public void SetDWord(string subKey, string name, int value)
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);
            key.SetValue(name, value, RegistryValueKind.DWord);
        }
    }
}
