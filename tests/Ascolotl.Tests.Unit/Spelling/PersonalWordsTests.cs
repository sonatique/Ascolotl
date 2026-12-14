using Ascolotl.Core.Spelling;

namespace Ascolotl.Tests.Unit.Spelling;

public class PersonalWordsTests
{
    private static string NewFolder() => Directory.CreateTempSubdirectory("words-").FullName;

    [Fact]
    public void WordsAddedForOneLanguage_StayInThatLanguage()
    {
        var folder = NewFolder();
        try
        {
            var words = new PersonalWords();
            words.Load(Path.Combine(folder, "words.txt"));
            words.Add("Bonjour", "fr");

            var again = new PersonalWords();
            again.Load(Path.Combine(folder, "words.txt"));
            Assert.True(again.Contains("Bonjour", "fr"));
            Assert.False(again.Contains("Bonjour", "en"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void IgnoredWords_AreKept()
    {
        var folder = NewFolder();
        try
        {
            var words = new PersonalWords();
            words.Load(Path.Combine(folder, "words.txt"));
            words.Ignore("kubectl");

            var again = new PersonalWords();
            again.Load(Path.Combine(folder, "words.txt"));
            Assert.True(again.Contains("kubectl", "en"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AWordAddedForARegion_IsKnownInItsLanguage()
    {
        var folder = NewFolder();
        try
        {
            var words = new PersonalWords();
            words.Load(Path.Combine(folder, "words.txt"));
            words.Add("huitante", "fr-CH");

            Assert.True(words.Contains("huitante", "fr"));
            var again = new PersonalWords();
            again.Load(Path.Combine(folder, "words.txt"));
            Assert.True(again.Contains("huitante", "fr"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
