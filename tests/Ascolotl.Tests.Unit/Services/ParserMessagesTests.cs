using System.Globalization;
using AdocNet;
using AdocNet.Parser;
using Ascolotl.Core.Models;
using Ascolotl.Core.Services;

namespace Ascolotl.Tests.Unit.Services;

/// <summary>The parser's problems in the reader's language, with advice: the app knows each by its
/// English words, so each is made here by the parser itself, and a new wording fails.</summary>
public sealed class ParserMessagesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("asc-messages").FullName;

    public ParserMessagesTests()
    {
        File.WriteAllText(Path.Combine(_dir, "loop.adoc"), "include::loop.adoc[]\n");
        File.WriteAllText(Path.Combine(_dir, "tagged.adoc"), "// tag::a[]\nA\n// end::a[]\n");
        for (var i = 0; i < 12; i++)
            File.WriteAllText(Path.Combine(_dir, $"d{i}.adoc"), $"include::d{i + 1}.adoc[]\n");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    // Each source makes one kind of problem, in the app's own parse.
    private static readonly string[] SourceTexts =
    [
        "= T\n\n----\ncode\n",
        "Intro.\n\n```ruby\nputs 1\n",
        "Intro.\n\n|===\n| a | b\n",
        "Intro.\n\n////\ncomment\n",
        ":stem:\n\nIntro.\n\n$$\nx\n",
        "Intro.\n\nendif::[]\nMore.\n",
        "ifdef::x[]\nText.\n",
        string.Concat(Enumerable.Repeat("ifdef::x[]\n", 70)),
        "Intro.\n\nfoo::bar[]\n",
        ":bad attr\n\nText.\n",
        "[[a]]\nOne.\n\n[[a]]\nTwo.\n",
        "|===\n| A | B | C\n\n| 1 | 2\n|===\n",
        "|===\n| A | B\n\n.3+| a | b\n|===\n",
        "include::missing.adoc[]\n",
        "include::loop.adoc[]\n",
        "include::d0.adoc[]\n",
        "include::tagged.adoc[tag=b]\n",
        "include::tagged.adoc[tag=a,lines=1]\n",
        "include::tagged.adoc[foo=bar]\n",
        "include::{nope}.adoc[]\n",
        "include::../outside.adoc[]\n",
        "include::https://example.com/x.adoc[]\n",
        $":a: {new string('x', 1000)}\n:b: {string.Concat(Enumerable.Repeat("{a}", 70))}\n\nText.\n",
    ];

    public static TheoryData<string> Sources => new(SourceTexts);

    private IReadOnlyList<Diagnostic> Parse(string source) => DocumentParser.Parse(source, false, _dir).Diagnostics;

    // What only other options than the app's report: a stricter safe mode (the library's default), front matter skipped.
    private IEnumerable<string> AllTheParserSays() =>
        SourceTexts.SelectMany(s => Parse(s))
            .Concat(AdocParser.Parse("include::tagged.adoc[]\n", new ParseOptions { BaseDirectory = _dir, SafeMode = SafeMode.Secure }).Diagnostics)
            .Concat(AdocParser.Parse("include::../outside.adoc[]\n", new ParseOptions { BaseDirectory = _dir, SafeMode = SafeMode.Safe }).Diagnostics)
            .Concat(AdocParser.Parse("---\ntitle: x\n\nText.\n", new ParseOptions { Attributes = new Dictionary<string, string> { ["skip-front-matter"] = "" } }).Diagnostics)
            .Select(d => d.Message);

    [Theory]
    [MemberData(nameof(Sources))]
    public void EachProblemTheParserGives_IsOneTheAppKnows(string source)
    {
        var found = Parse(source);

        Assert.NotEmpty(found);
        Assert.All(found, d => Assert.True(ParserMessages.Known(d.Message) >= 0, $"not known: {d.Message}"));
    }

    [Fact]
    public void EachWordingTheAppKnows_IsOneTheParserGives()
    {
        var known = AllTheParserSays().Select(ParserMessages.Known).ToHashSet();

        var never = Enumerable.Range(0, ParserMessages.Count).Where(i => !known.Contains(i) && !ParserMessages.Unprovoked.Contains(i));
        Assert.Empty(never);
    }

    [Fact]
    public void AProblem_IsSaidInTheInterfaceLanguage_WithItsValues()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de");
            var text = ParserMessages.Text("Unclosed table starting at line 3");
            Assert.NotEqual("Unclosed table starting at line 3", text);
            Assert.Contains("3", text);
            Assert.Contains("chapter2.adoc", ParserMessages.Text("Include file not found: chapter2.adoc (line 7)"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void EveryProblemTheParserGives_IsSaidInEveryLanguage_WithItsValues()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var code in UiLanguage.Codes)
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(code);
                foreach (var english in AllTheParserSays())
                {
                    var text = ParserMessages.Text(english);
                    Assert.False(string.IsNullOrWhiteSpace(text));
                    Assert.All(System.Text.RegularExpressions.Regex.Matches(english, @"'[^']+'|\b\d+\b").Select(m => m.Value.Trim('\'')),
                        value => Assert.Contains(value, text));
                }
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void AWordingTheAppDoesNotKnow_IsShownAsTheParserGaveIt()
    {
        Assert.Equal("Something new happened", ParserMessages.Text("Something new happened"));
        Assert.Null(ParserMessages.Hint("Something new happened"));
    }

    [Theory]
    [InlineData("= T\n\n----\ncode\n")]
    [InlineData("Intro.\n\n```ruby\nputs 1\n")]
    [InlineData("Intro.\n\n|===\n| a | b\n")]
    [InlineData("Intro.\n\n////\ncomment\n")]
    [InlineData("Intro.\n\nendif::[]\nMore.\n")]
    [InlineData("ifdef::x[]\nText.\n")]
    [InlineData("Intro.\n\nfoo::bar[]\n")]
    [InlineData(":bad attr\n\nText.\n")]
    [InlineData("include::missing.adoc[]\n")]
    public void TheCommonProblems_AreExplained(string source)
    {
        var problem = DiagnosticMapper.Map(Parse(source)).Single();

        Assert.NotNull(problem.Hint);
    }

    [Fact]
    public void ADocumentCheck_KeepsItsOwnWords()
    {
        var check = new DocumentDiagnostic(0, 1, 2, Core.Models.DiagnosticSeverity.Warning, "Unclosed table starting at line 3", Category: DiagnosticCategory.Lint);

        Assert.Equal(check.Message, check.Text);
    }
}
