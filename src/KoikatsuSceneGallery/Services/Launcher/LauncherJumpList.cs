using System.Diagnostics;
using KoikatsuSceneGallery.Helpers;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.UI.StartScreen;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// The taskbar's jump list (user request, 2026-12-02): right-click the app's icon
/// to start an install's game or Studio without opening the window. A start from
/// the list runs in a windowless instance that starts the game and quits, so it
/// does not count play time (only the open launcher watches the game).
/// </summary>
internal static class LauncherJumpList
{
    private const string LaunchSwitch = "--launch";
    private const string TargetSwitch = "--target";
    private static string? _shown;

    /// <summary>Keeps the list in step with the installs; quietly does nothing where jump lists are not supported.</summary>
    public static void Attach(LauncherService launcher, IAppLogger logger)
    {
        launcher.Changed += () => UpdateAsync(launcher, logger).Observe(logger, "Launcher.JumpList");
        UpdateAsync(launcher, logger).Observe(logger, "Launcher.JumpList");
    }

    private static async Task UpdateAsync(LauncherService launcher, IAppLogger logger)
    {
        var installs = launcher.State.Installs;
        var signature = string.Join("|", installs.Select(install => $"{install.Id}:{install.Name}:{install.Folder}"));
        if (signature == _shown) return;
        _shown = signature;
        try
        {
            if (!JumpList.IsSupported()) return;
            var list = await JumpList.LoadCurrentAsync();
            list.SystemGroupKind = JumpListSystemGroupKind.None;
            list.Items.Clear();
            foreach (var install in installs)
            {
                var info = GameInstallProbe.Probe(install.Folder, install.Game);
                if (info.Option(LaunchTarget.Game) is not null)
                    list.Items.Add(Item(install, LaunchTarget.Game, Helpers.UiText.Format("JumpList_Start", install.Name)));
                if (info.Option(LaunchTarget.Studio) is not null)
                    list.Items.Add(Item(install, LaunchTarget.Studio, Helpers.UiText.Format("JumpList_Studio", install.Name)));
            }
            await list.SaveAsync();
        }
        catch (Exception ex)
        {
            // Unpackaged builds and some shells have no jump list: nothing to show then.
            _shown = null;
            logger.LogError("Launcher.JumpList", ex);
        }

        static JumpListItem Item(GameInstallation install, LaunchTarget target, string text)
        {
            var item = JumpListItem.CreateWithArguments($"{LaunchSwitch} {install.Id} {TargetSwitch} {target}", text);
            item.GroupName = Helpers.UiText.Get("JumpList_Group");
            item.Logo = new Uri("ms-appx:///Assets/Square44x44Logo.png");
            return item;
        }
    }

    /// <summary>The arguments this instance was started with, packaged or not.</summary>
    public static string LaunchArguments(string fromXaml)
    {
        if (!string.IsNullOrWhiteSpace(fromXaml)) return fromXaml;
        try
        {
            if (AppInstance.GetCurrent().GetActivatedEventArgs() is { Kind: ExtendedActivationKind.Launch, Data: ILaunchActivatedEventArgs launch })
                return launch.Arguments ?? string.Empty;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
        }
        return string.Join(' ', Environment.GetCommandLineArgs().Skip(1));
    }

    /// <summary>
    /// When the arguments ask for a start (<c>--launch &lt;id&gt; --target Studio</c>),
    /// starts it and returns true; the caller then quits without a window.
    /// </summary>
    public static async Task<bool> TryQuickLaunchAsync(string arguments, string stateFile, IAppLogger logger)
    {
        var parts = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var at = Array.IndexOf(parts, LaunchSwitch);
        if (at < 0 || at + 1 >= parts.Length) return false;
        var id = parts[at + 1];
        var targetAt = Array.IndexOf(parts, TargetSwitch);
        var target = targetAt >= 0 && targetAt + 1 < parts.Length && Enum.TryParse<LaunchTarget>(parts[targetAt + 1], out var parsed)
            ? parsed
            : LaunchTarget.Game;

        try
        {
            var state = await new LauncherStateStore(stateFile).LoadAsync(null, null);
            if (state.Installs.FirstOrDefault(install => install.Id == id) is not { } install) return false;
            var info = GameInstallProbe.Probe(install.Folder, install.Game);
            if (info.Option(target) is not { } option) return false;
            var allInfos = state.Installs.Select(item => GameInstallProbe.Probe(item.Folder, item.Game));
            if (LauncherService.IsSlotProcessRunning(info, option.Slot, allInfos)) return true;
            using var _ = Process.Start(new ProcessStartInfo(option.ExePath)
            {
                Arguments = option.Arguments,
                WorkingDirectory = install.Folder,
                UseShellExecute = false,
            });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Could not start: open the window as usual, where the launcher shows why.
            logger.LogError("Launcher.QuickLaunch", ex, arguments);
            return false;
        }
    }
}
