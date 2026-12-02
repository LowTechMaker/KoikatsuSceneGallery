using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

public sealed class AtomicJsonFileTests
{
    [Fact]
    public async Task ReplacesExistingDocumentUsingCallerOptionsAndRemovesTemporaryFile()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.Path, "document.json");
        File.WriteAllText(path, "old document");
        var document = new Document("新名稱");
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
        await AtomicJsonFile.WriteAsync(path, document, options, default);
        Assert.Equal(JsonSerializer.Serialize(document, options), File.ReadAllText(path));
        Assert.Equal(new[] { path }, Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task SerializationFailurePreservesOldDocumentAndCleansTemporaryFile()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.Path, "document.json");
        File.WriteAllText(path, "old document");
        var expected = new InvalidOperationException("serializer failed");
        var options = Options(() => throw expected);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AtomicJsonFile.WriteAsync(path, new Document("new"), options, default));
        Assert.Same(expected, error);
        Assert.Equal("old document", File.ReadAllText(path));
        Assert.Equal(new[] { path }, Directory.GetFiles(directory.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationBeforeOrDuringSerializationPreservesOldDocument(bool duringSerialization)
    {
        using var directory = new TestDirectory();
        using var cancellation = new CancellationTokenSource();
        var path = Path.Combine(directory.Path, "document.json");
        File.WriteAllText(path, "old document");
        bool entered = false;
        var options = Options(() => { entered = true; cancellation.Cancel(); });
        if (!duringSerialization) cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AtomicJsonFile.WriteAsync(path, new Document("new"), options, cancellation.Token));
        if (duringSerialization) Assert.True(entered);
        Assert.Equal("old document", File.ReadAllText(path));
        Assert.Equal(new[] { path }, Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task FailedReplacementCleansTemporaryFileAndLeavesDestinationIntact()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.Path, "destination.json");
        Directory.CreateDirectory(path);
        var sentinel = Path.Combine(path, "keep.txt");
        File.WriteAllText(sentinel, "keep");
        var error = await Record.ExceptionAsync(() =>
            AtomicJsonFile.WriteAsync(path, new Document("new"), new JsonSerializerOptions(), default));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString() ?? "Expected replacement failure");
        Assert.Empty(Directory.GetFiles(directory.Path));
        Assert.Equal("keep", File.ReadAllText(sentinel));
    }

    [Fact]
    public async Task RetriesTransientIoAndUnauthorizedAccessExceptionsBeforeSucceeding()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.Path, "document.json");
        File.WriteAllText(path, "old document");
        var options = new JsonSerializerOptions();
        var document = new Document("retried");
        var attempts = 0;

        await AtomicJsonFile.WriteAsync(
            path,
            document,
            options,
            CancellationToken.None,
            move: (src, dst) =>
            {
                attempts++;
                if (attempts == 1) throw new IOException("locked transiently");
                if (attempts == 2) throw new UnauthorizedAccessException("scanner holding destination");
                File.Move(src, dst, overwrite: true);
            },
            maxAttempts: 5,
            initialDelay: TimeSpan.FromMilliseconds(1));

        Assert.Equal(3, attempts);
        Assert.Equal(JsonSerializer.Serialize(document, options), File.ReadAllText(path));
        Assert.Equal(new[] { path }, Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task ThrowsAfterExhaustingRetriesAndCleansUpTemporaryFile()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.Path, "document.json");
        File.WriteAllText(path, "old document");
        var attempts = 0;

        var error = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            AtomicJsonFile.WriteAsync(
                path,
                new Document("new"),
                new JsonSerializerOptions(),
                CancellationToken.None,
                move: (_, _) =>
                {
                    attempts++;
                    throw new UnauthorizedAccessException("still locked");
                },
                maxAttempts: 4,
                initialDelay: TimeSpan.FromMilliseconds(1)));

        Assert.Equal("still locked", error.Message);
        Assert.Equal(4, attempts);
        Assert.Equal("old document", File.ReadAllText(path));
        Assert.Equal(new[] { path }, Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task HonorsCancellationDuringRetryBackoffAndCleansUpTemporaryFile()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.Path, "document.json");
        File.WriteAllText(path, "old document");
        using var cts = new CancellationTokenSource();
        var attempts = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AtomicJsonFile.WriteAsync(
                path,
                new Document("new"),
                new JsonSerializerOptions(),
                cts.Token,
                move: (_, _) =>
                {
                    attempts++;
                    cts.Cancel();
                    throw new IOException("transient");
                },
                maxAttempts: 5,
                initialDelay: TimeSpan.FromSeconds(10)));

        Assert.Equal(1, attempts);
        Assert.Equal("old document", File.ReadAllText(path));
        Assert.Equal(new[] { path }, Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task AtomicFileReplaceWriteLinesWritesUtf8WithoutBomAndRetriesTransientFailure()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.Path, "lines.jsonl");
        File.WriteAllText(path, "stale\n");
        var attempts = 0;

        await AtomicFileReplace.WriteLinesAsync(
            path,
            ["alpha", "中文"],
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            CancellationToken.None,
            maxAttempts: 3,
            initialDelay: TimeSpan.FromMilliseconds(1),
            move: (src, dst) =>
            {
                attempts++;
                if (attempts == 1) throw new IOException("transient");
                File.Move(src, dst, overwrite: true);
            });

        Assert.Equal(2, attempts);
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal(["alpha", "中文"], File.ReadAllLines(path, Encoding.UTF8));
        Assert.Equal(new[] { path }, Directory.GetFiles(directory.Path));
    }

    private static JsonSerializerOptions Options(Action onWrite)
    {
        var options = new JsonSerializerOptions();
        options.Converters.Add(new ControlledConverter(onWrite));
        return options;
    }

    private sealed record Document(string DisplayName);
    private sealed class ControlledConverter(Action onWrite) : JsonConverter<Document>
    {
        public override Document? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, Document value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value.DisplayName);
            onWrite();
        }
    }
}
