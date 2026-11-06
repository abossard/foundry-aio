using Xunit;

namespace Showcase.Hosted.Tests;

public sealed class SessionNotesTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"showcase-hosted-{Guid.NewGuid():N}");

    public SessionNotesTests() => Directory.CreateDirectory(root);

    [Theory]
    [InlineData("")]
    [InlineData("First line\nSecond line")]
    [InlineData("Visitor note: caf\u00e9")]
    public async Task NoteSurvivesNewToolInstance(string text)
    {
        await new SessionNotes(root).WriteNote(text);

        Assert.Equal(text, await new SessionNotes(root).ReadNote());
        Assert.Equal(text, await File.ReadAllTextAsync(Path.Combine(root, SessionNotes.FileName)));
        Assert.Single(Directory.GetFiles(root));
    }

    [Fact]
    public async Task WriteReplacesExistingNote()
    {
        var notes = new SessionNotes(root);
        await notes.WriteNote("Original");
        await notes.WriteNote("Replacement");

        Assert.Equal("Replacement", await notes.ReadNote());
        Assert.Single(Directory.GetFiles(root));
    }

    [Fact]
    public async Task SeparateSessionDirectoriesDoNotShareNotes()
    {
        var otherHome = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        var first = new SessionNotes(root);
        var second = new SessionNotes(otherHome);
        await first.WriteNote("First visitor");

        Assert.Contains("No notes.txt file", await second.ReadNote(), StringComparison.Ordinal);
        await second.WriteNote("Second visitor");
        Assert.Equal("First visitor", await first.ReadNote());
        Assert.Equal("Second visitor", await second.ReadNote());
    }

    [Fact]
    public async Task CancelledWritePreservesExistingNote()
    {
        var notes = new SessionNotes(root);
        await notes.WriteNote("Original");
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => notes.WriteNote("Replacement", cancellation.Token));

        Assert.Equal("Original", await notes.ReadNote());
        Assert.Single(Directory.GetFiles(root));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
