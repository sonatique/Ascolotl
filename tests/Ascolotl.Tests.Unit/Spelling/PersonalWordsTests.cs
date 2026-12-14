using Ascolotl.Core.Spelling;

namespace Ascolotl.Tests.Unit.Spelling;

public sealed class PersonalWordsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ascolotl-words-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private PersonalWords Loaded()
    {
        Directory.CreateDirectory(_folder);
        var words = new PersonalWords();
        words.Load(Path.Combine(_folder, "words.txt"));
        return words;
    }

    [Fact]
    public void Add_WithItsFileLocked_KeepsTheWordForNow()
    {
        var words = Loaded();

        using (File.Open(Path.Combine(_folder, "words.txt"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            words.Add("Ascolotl"); // a sync client holds the file: the click must not end the app

        Assert.True(words.Contains("Ascolotl"));
    }

    [Fact]
    public void Ignore_KeepsTheWordAndListsIt()
    {
        var words = Loaded();

        words.Ignore("teh");

        Assert.True(words.Contains("teh"));
        Assert.Equal(new[] { "teh" }, words.Ignored);
    }

    [Fact]
    public void Unignore_TakesTheWordFromTheListAndFromMemory()
    {
        var words = Loaded();
        words.Ignore("teh");
        var changes = 0;
        words.Changed += () => changes++;

        Assert.True(words.Unignore("teh"));

        Assert.Empty(words.Ignored);
        Assert.False(words.Contains("teh"));
        Assert.Equal(1, changes);
        Assert.Empty(File.ReadAllLines(Path.Combine(_folder, "ignored.txt")));
    }

    [Fact]
    public void Unignore_TakesTheWordFromALanguageList()
    {
        var words = Loaded();
        words.Ignore("teh", "fr");

        Assert.True(words.Unignore("teh"));

        Assert.Empty(words.Ignored);
        Assert.False(words.Contains("teh", "fr"));
    }

    [Fact]
    public void AWordAddedForARegion_IsKnownInItsLanguage()
    {
        var words = Loaded();

        words.Add("huitante", "fr-CH");

        Assert.True(words.Contains("huitante", "fr"));
        Assert.True(Loaded().Contains("huitante", "fr"));
    }

    [Fact]
    public void Unignore_ChangesNothingForAWordNoListHolds()
    {
        var words = Loaded();

        Assert.False(words.Unignore("teh"));
        Assert.Empty(words.Ignored);
    }
}
