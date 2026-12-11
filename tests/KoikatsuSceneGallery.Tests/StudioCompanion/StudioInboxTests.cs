using System.Text;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

/// <summary>
/// Events the Studio plugin leaves in a game's inbox (contract §3): what is
/// read, what is applied, and what happens to each file afterwards.
/// </summary>
public sealed class StudioInboxTests
{
    private static string Event(string id, string action, string value = "true", int version = 1,
        string format = "scenegallery-studio-event", string path = @"D:\\Lib\\a.png") =>
        $$"""
        {"format":"{{format}}","version":{{version}},"id":"{{id}}","at":"2026-12-04T21:35:00.0000000+08:00",
         "hash":"abc","path":"{{path}}","action":"{{action}}","value":{{value}}}
        """;

    // ------------------------------------------------------------------ parsing

    [Theory]
    [InlineData("queued", "Queued")]
    [InlineData("liked", "Liked")]
    [InlineData("hidden", "Hidden")]
    public void FlagEventsCarryTheirValue(string action, string expected)
    {
        var parsed = StudioInboxEventParser.Parse(Event("1", action, "false"));

        Assert.Equal(StudioInboxParseStatus.Ok, parsed.Status);
        Assert.Equal(Enum.Parse<StudioInboxAction>(expected), parsed.Event!.Action);
        Assert.False(parsed.Event.Flag);
        Assert.Equal(@"D:\Lib\a.png", parsed.Event.Path);
        Assert.Equal("abc", parsed.Event.Hash);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 21, 35, 0, TimeSpan.FromHours(8)), parsed.Event.At);
    }

    [Fact]
    public void UsedNeedsNoValue()
        => Assert.Equal(StudioInboxAction.Used, StudioInboxEventParser.Parse(Event("1", "used", "null")).Event!.Action);

    [Theory]
    [InlineData("2", 2)]
    [InlineData("0", 0)]
    [InlineData("null", null)]
    public void RatingEventsSetOrClear(string value, int? expected)
    {
        var parsed = StudioInboxEventParser.Parse(Event("1", "rating", value));

        Assert.Equal(StudioInboxParseStatus.Ok, parsed.Status);
        Assert.Equal(expected, parsed.Event!.Rating);
    }

    [Theory]
    [InlineData("rating", "3")]
    [InlineData("rating", "\"1\"")]
    [InlineData("liked", "null")]
    [InlineData("liked", "1")]
    [InlineData("teleport", "true")]
    public void BadActionsOrValuesAreRejected(string action, string value)
        => Assert.Equal(StudioInboxParseStatus.Rejected, StudioInboxEventParser.Parse(Event("1", action, value)).Status);

    [Fact]
    public void ANewerVersionIsLeftForANewerGallery()
        => Assert.Equal(StudioInboxParseStatus.FutureVersion, StudioInboxEventParser.Parse(Event("1", "used", version: 2)).Status);

    [Theory]
    [InlineData("{ broken")]
    [InlineData("[]")]
    [InlineData("""{"format":"something-else","version":1}""")]
    public void AnythingElseIsRejected(string json)
        => Assert.Equal(StudioInboxParseStatus.Rejected, StudioInboxEventParser.Parse(json).Status);

    [Fact]
    public void UnknownFieldsAreIgnored()
    {
        var json = Event("1", "used", "null").Replace("\"action\"", "\"extra\":{\"x\":1},\"action\"");

        Assert.Equal(StudioInboxParseStatus.Ok, StudioInboxEventParser.Parse(json).Status);
    }

    // ------------------------------------------------------------------ processing

    private sealed class Target(Func<StudioInboxEvent, StudioInboxApplyResult>? result = null)
    {
        public List<StudioInboxEvent> Applied { get; } = [];

        public Task<StudioInboxApplyResult> ApplyAsync(StudioInboxEvent e, CancellationToken _)
        {
            Applied.Add(e);
            return Task.FromResult(result?.Invoke(e) ?? StudioInboxApplyResult.Applied);
        }
    }

    private static string Put(TestDirectory directory, string name, string json)
        => directory.Write(name, Encoding.UTF8.GetBytes(json));

    [Fact]
    public async Task EventsAreAppliedOldestFirstAndDeleted()
    {
        using var directory = new TestDirectory();
        Put(directory, "00000000000000000002-b.json", Event("b", "liked"));
        Put(directory, "00000000000000000001-a.json", Event("a", "used", "null"));
        var target = new Target();

        var result = await new StudioInboxProcessor(target.ApplyAsync).ProcessAsync(directory.Path);

        Assert.Equal(["a", "b"], target.Applied.Select(e => e.Id));
        Assert.Equal(new StudioInboxPassResult(2, 0, 0, 0), result);
        Assert.Empty(Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task UnfinishedTempFilesAreNotRead()
    {
        using var directory = new TestDirectory();
        Put(directory, "00000000000000000001-a.json.tmp", Event("a", "used", "null"));
        var target = new Target();

        await new StudioInboxProcessor(target.ApplyAsync).ProcessAsync(directory.Path);

        Assert.Empty(target.Applied);
        Assert.Single(Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task BrokenEventsAreSetAside()
    {
        using var directory = new TestDirectory();
        Put(directory, "1-x.json", "{ broken");

        var result = await new StudioInboxProcessor(new Target().ApplyAsync).ProcessAsync(directory.Path);

        Assert.Equal(1, result.Rejected);
        Assert.True(File.Exists(Path.Combine(directory.Path, "rejected", "1-x.json")));
    }

    [Fact]
    public async Task NewerVersionsStayWhereTheyAre()
    {
        using var directory = new TestDirectory();
        var file = Put(directory, "1-x.json", Event("x", "used", version: 9));

        var result = await new StudioInboxProcessor(new Target().ApplyAsync).ProcessAsync(directory.Path);

        Assert.Equal(1, result.Kept);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task AnEventForACardThatIsGoneIsDropped()
    {
        using var directory = new TestDirectory();
        Put(directory, "1-x.json", Event("x", "liked"));

        var result = await new StudioInboxProcessor(new Target(_ => StudioInboxApplyResult.CardNotFound).ApplyAsync)
            .ProcessAsync(directory.Path);

        Assert.Equal(1, result.Dropped);
        Assert.Empty(Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task AnEventThatCouldNotBeSavedIsKeptForTheNextPass()
    {
        using var directory = new TestDirectory();
        var file = Put(directory, "1-x.json", Event("x", "liked"));

        var result = await new StudioInboxProcessor(new Target(_ => StudioInboxApplyResult.Retry).ApplyAsync)
            .ProcessAsync(directory.Path);

        Assert.Equal(1, result.Kept);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task AnIdAlreadyAppliedIsNotAppliedAgain()
    {
        using var directory = new TestDirectory();
        var target = new Target();
        var processor = new StudioInboxProcessor(target.ApplyAsync);
        Put(directory, "1-x.json", Event("same", "used", "null"));
        await processor.ProcessAsync(directory.Path);

        Put(directory, "2-x.json", Event("same", "used", "null"));
        var second = await processor.ProcessAsync(directory.Path);

        Assert.Single(target.Applied);
        Assert.Equal(1, second.Dropped);
        Assert.Empty(Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task AFailingApplyKeepsTheFile()
    {
        using var directory = new TestDirectory();
        var file = Put(directory, "1-x.json", Event("x", "liked"));
        var processor = new StudioInboxProcessor((_, _) => throw new IOException("locked"));

        var result = await processor.ProcessAsync(directory.Path);

        Assert.Equal(1, result.Kept);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task AMissingInboxIsNotAnError()
    {
        var result = await new StudioInboxProcessor(new Target().ApplyAsync)
            .ProcessAsync(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));

        Assert.Equal(new StudioInboxPassResult(0, 0, 0, 0), result);
    }
}
