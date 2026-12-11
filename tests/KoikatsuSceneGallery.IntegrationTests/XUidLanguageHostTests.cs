using System.Diagnostics;

namespace KoikatsuSceneGallery.IntegrationTests;

/// <summary>
/// Runs the XAML test host once per language so <c>x:Uid</c> resolution is exercised
/// in a process that applied the language before XAML initialized. The Windows App SDK
/// app itself cannot be launched from these tests, so this is the only automated proof
/// that the language setting reaches the framework's own resource lookup.
/// </summary>
public sealed class XUidLanguageHostTests
{
    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-Hant")]
    [InlineData("zh-Hans")]
    public async Task XUidStringsFollowTheAppliedLanguage(string languageTag)
    {
        var output = await RunHostAsync("--language=" + languageTag);
        Assert.Contains($"PASS: x:Uid strings follow the app language ({languageTag})", output);
    }

    private static async Task<string> RunHostAsync(string argument)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "XamlHost", "KoikatsuSceneGallery.XamlTestHost.exe");
        Assert.True(File.Exists(path), "The XAML test host must be built and copied with the integration tests.");
        using var process = new Process
        {
            StartInfo = new(path)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(path)!
            }
        };
        process.StartInfo.ArgumentList.Add(argument);
        Assert.True(process.Start());
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            await process.WaitForExitAsync(deadline.Token);
            var output = await stdout;
            var error = await stderr;
            Assert.True(process.ExitCode == 0, $"XAML host exit={process.ExitCode}\n{output}\n{error}");
            return output;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }
}
