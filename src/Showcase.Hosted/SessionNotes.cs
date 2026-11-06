using System.ComponentModel;

namespace Showcase.Hosted;

public sealed class SessionNotes(string homeDirectory)
{
    public const string FileName = "notes.txt";
    private readonly string notePath = Path.Combine(homeDirectory, FileName);

    [Description("Read this hosted session's notes.txt file. A missing note is explicitly reported.")]
    public async Task<string> ReadNote(CancellationToken cancellationToken = default)
    {
        try
        {
            return await File.ReadAllTextAsync(notePath, cancellationToken);
        }
        catch (FileNotFoundException)
        {
            return "No notes.txt file has been saved in this hosted session.";
        }
    }

    [Description("Replace this hosted session's notes.txt with the supplied plain text. This does not execute code.")]
    public async Task<string> WriteNote(
        [Description("The complete plain text to save in notes.txt.")] string text,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var temporaryPath = Path.Combine(homeDirectory, $".notes-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporaryPath, text, cancellationToken);
            File.Move(temporaryPath, notePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }

        return "Saved notes.txt in this hosted session.";
    }
}
