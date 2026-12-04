using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

internal sealed record RequestRecord(HttpMethod Method, Uri Url, string? Range, string? IfNoneMatch, string? Authorization);

/// <summary>A handler that answers from a callback, for both the sync and async paths the Core uses.</summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
    private readonly object _gate = new();

    public FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

    public List<RequestRecord> Requests { get; } = [];

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        => Record(request);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(Record(request));

    private HttpResponseMessage Record(HttpRequestMessage request)
    {
        lock (_gate)
        {
            Requests.Add(new RequestRecord(
                request.Method,
                request.RequestUri!,
                request.Headers.Range?.ToString(),
                request.Headers.TryGetValues("If-None-Match", out var values) ? values.FirstOrDefault() : null,
                request.Headers.Authorization?.Parameter));
        }
        return _respond(request);
    }
}

/// <summary>A handler that never answers until the request is cancelled, for timeout tests.</summary>
internal sealed class StallingHandler : HttpMessageHandler
{
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.WaitHandle.WaitOne();
        throw new OperationCanceledException(cancellationToken);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        throw new OperationCanceledException(cancellationToken);
    }
}

internal static class TestHttp
{
    public static HttpResponseMessage Whole(byte[] data, string mediaType = "application/octet-stream")
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return response;
    }

    public static HttpResponseMessage Head(byte[] data)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
        response.Content.Headers.ContentLength = data.Length;
        return response;
    }

    public static HttpResponseMessage Range(HttpRequestMessage request, byte[] data, bool ignoreRange = false)
    {
        var range = request.Headers.Range?.Ranges.FirstOrDefault();
        if (!ignoreRange && range?.From is { } from)
        {
            var end = Math.Min(range.To ?? data.Length - 1, data.Length - 1);
            var slice = data[(int)from..(int)(end + 1)];
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(slice) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, end, data.Length);
            return response;
        }
        return Whole(data);
    }

    public static HttpResponseMessage Json(string json, string? etag = null, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (etag is not null) response.Headers.ETag = new EntityTagHeaderValue(etag);
        return response;
    }

    public static HttpResponseMessage Status(HttpStatusCode status)
        => new(status) { Content = new ByteArrayContent([]) };

    public static HttpResponseMessage Html(string html, string? etag = null, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(html, Encoding.UTF8, "text/html") };
        if (etag is not null) response.Headers.ETag = new EntityTagHeaderValue(etag);
        return response;
    }
}

internal static class TestArchives
{
    /// <summary>
    /// Compiles a tiny assembly carrying a <c>[BepInPlugin]</c> and any <paramref name="processes"/>
    /// (as <c>[BepInProcess("name")]</c>) into the returned bytes, using the in-box Roslyn compiler so
    /// the real metadata reader sees a genuine attribute.
    /// </summary>
    public static byte[] PluginDll(string guid, string name, string version, params string[] processes)
    {
        var csc = FindCsc() ?? throw new InvalidOperationException(
            "Unable to locate Roslyn csc.dll under DOTNET_ROOT or %ProgramFiles%\\dotnet\\sdk.");

        var processAttributes = string.Concat(processes.Select(p => $"[BepInProcess(\"{Escape(p)}\")]"));
        var source = $$"""
            using System;
            namespace Plugin
            {
                public sealed class BepInPluginAttribute : Attribute
                {
                    public BepInPluginAttribute(string guid, string name, string version) { }
                }
                [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
                public sealed class BepInProcessAttribute : Attribute
                {
                    public BepInProcessAttribute(string processName) { }
                }
                {{processAttributes}}
                [BepInPlugin("{{Escape(guid)}}", "{{Escape(name)}}", "{{Escape(version)}}")]
                public sealed class ThePlugin { }
            }
            """;

        var work = Directory.CreateTempSubdirectory("scg-dll");
        try
        {
            var sourcePath = Path.Combine(work.FullName, "Plugin.cs");
            var outputPath = Path.Combine(work.FullName, "Plugin.dll");
            File.WriteAllText(sourcePath, source, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var startInfo = new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            startInfo.ArgumentList.Add(csc);
            startInfo.ArgumentList.Add("-nologo");
            startInfo.ArgumentList.Add("-target:library");
            startInfo.ArgumentList.Add("-r:" + typeof(object).Assembly.Location);
            startInfo.ArgumentList.Add("-out:" + outputPath);
            startInfo.ArgumentList.Add(sourcePath);
            using var process = System.Diagnostics.Process.Start(startInfo)
                ?? throw new InvalidOperationException("Failed to start dotnet csc.dll process.");
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60_000))
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new TimeoutException("Timed out compiling synthetic plugin DLL.");
            }
            var stdout = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult();
            if (process.ExitCode != 0 || !File.Exists(outputPath))
                throw new InvalidOperationException($"csc.dll exited with {process.ExitCode}: {stderr}\n{stdout}");
            return File.ReadAllBytes(outputPath);
        }
        finally
        {
            try { work.Delete(recursive: true); } catch (IOException) { }
        }
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string? FindCsc()
    {
        var roots = new List<string>();
        var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(dotnetRoot)) roots.Add(Path.Combine(dotnetRoot, "sdk"));
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "sdk"));

        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            var found = Directory.EnumerateFiles(root, "csc.dll", SearchOption.AllDirectories)
                .Where(path => path.Replace('\\', '/').Contains("/Roslyn/bincore/", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (found is not null) return found;
        }
        return null;
    }

    public static byte[] Zipmod(string guid, string version, string? name = null, params string[] games)
    {
        var gamesXml = string.Concat(games.Select(game => $"<game>{game}</game>"));
        var manifest = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <manifest>
              <guid>{guid}</guid>
              <name>{name ?? guid}</name>
              <version>{version}</version>
              {gamesXml}
            </manifest>
            """;
        return Zip(("manifest.xml", Encoding.UTF8.GetBytes(manifest)));
    }

    public static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (entryName, data) in entries)
            {
                var entry = archive.CreateEntry(entryName);
                using var entryStream = entry.Open();
                entryStream.Write(data);
            }
        }
        return stream.ToArray();
    }
}
