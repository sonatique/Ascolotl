using Ascolotl.Core.Models;
using Ascolotl.Core.Services;

namespace Ascolotl.Tests.Unit.Services;

public class DocumentLinterTests
{
    private static List<DocumentDiagnostic> Lint(string text, bool markdown = false, string? folder = null,
        IReadOnlyDictionary<string, string>? attributes = null) =>
        DocumentLinter.Lint(DocumentParser.Parse(text, markdown, folder, attributes), markdown, folder, text);

    [Fact]
    public void DuplicateBlockAnchor_IsTheParsersToReport()
    {
        // A block anchor belongs to the block below it, and the parser already warns about
        // the repeat. One mistake keeps one row: the checks say nothing about it.
        const string text = "[[a]]\nFirst.\n\n[[a]]\nSecond.\n";
        Assert.Empty(Lint(text, false, null));
        Assert.Contains(DocumentParser.Parse(text, false, null).Diagnostics,
            d => d.Message?.Contains("Duplicate", StringComparison.OrdinalIgnoreCase) == true);
    }

    [Fact]
    public void DuplicateInlineAnchor_IsReported()
    {
        var finding = Assert.Single(Lint("Some [[a]] text.\n\nMore [[a]] text.\n", false, null));
        Assert.Contains("a", finding.Message);
        Assert.Equal(2, finding.Line); // 0-based line of the second paragraph
        Assert.Equal(DiagnosticCategory.Lint, finding.Category);
    }

    [Fact]
    public void DuplicateBlockAnchorTheParserMisses_IsReported()
    {
        const string nested = "[[setup]]\n== Setup\n\nText.\n\n====\n[[setup]]\nInside.\n====\n";
        Assert.Empty(DocumentParser.Parse(nested, false, null).Diagnostics);
        var inBlock = Assert.Single(Lint(nested, false, null));
        Assert.Contains("setup", inBlock.Message);
        Assert.Equal(7, inBlock.Line); // the paragraph the second id belongs to

        var afterSentence = Assert.Single(Lint("Some [[a]] text.\n\n[[a]]\nBlock.\n", false, null));
        Assert.Equal(3, afterSentence.Line);
    }

    [Fact]
    public void AnchorAfterAllContent_IsNoAnchor()
    {
        // An anchor with no block below it is dropped by the parser: the reader sees no
        // anchor, so the link to it has no target and this check does not invent one.
        var finding = Assert.Single(Lint("See <<a>>.\n\n[[a]]\n", false, null));
        Assert.Contains("a", finding.Message);
    }

    [Fact]
    public void HeadingId_ResolvesTheCrossReference()
    {
        Assert.Empty(Lint("== Getting Started\n\nSee <<_getting_started>>.\n", false, null));
    }

    [Fact]
    public void ShortFormAnchorOnABlock_ResolvesTheCrossReference()
    {
        Assert.Empty(Lint("[#setup]\nSetup text.\n\nSee <<setup>>.\n", false, null));
    }

    [Fact]
    public void ShortFormAnchorOnAHeading_ResolvesTheCrossReference()
    {
        Assert.Empty(Lint("[#install]\n== Install\n\nSee <<install>>.\n", false, null));
    }

    [Fact]
    public void ShortFormDuplicateAnchor_IsTheParsersToReport()
    {
        const string blocks = "[#a]\nFirst.\n\n[#a]\nSecond.\n";
        Assert.Empty(Lint(blocks, false, null));
        Assert.Single(DocumentParser.Parse(blocks, false, null).Diagnostics);

        const string headings = "[#a]\n== One\n\n[#a]\n== Two\n";
        Assert.Empty(Lint(headings, false, null));
        Assert.Single(DocumentParser.Parse(headings, false, null).Diagnostics);
    }

    [Fact]
    public void RepeatedHeadings_GetTheirOwnIds()
    {
        Assert.Empty(Lint(
            "== Foo\n\nFirst.\n\n== Foo\n\nSecond.\n\nSee <<_foo>> and <<_foo_2>>.\n", false, null));
    }

    [Fact]
    public void HeadingId_DropsAnApostrophe()
    {
        Assert.Empty(Lint("== Don't Stop\n\nSee <<_dont_stop>>.\n", false, null));
    }

    [Fact]
    public void IdPrefixSetMidDocument_AppliesToTheNextHeading()
    {
        Assert.Empty(Lint(
            "== Foo\n\nText.\n\n:idprefix: p\n\n== Bar\n\nSee <<_foo>> and <<pbar>>.\n", false, null));
    }

    [Fact]
    public void BibliographyEntry_ResolvesTheCitation()
    {
        Assert.Empty(Lint(
            "See <<pp>>.\n\n[bibliography]\n== References\n\n- [[[pp]]] The Pragmatic Programmer.\n", false, null));
    }

    [Fact]
    public void AnchorInTheMiddleOfASentence_IsAnAnchor()
    {
        Assert.Empty(Lint("Some [[mid]] text.\n\nSee <<mid>>.\n", false, null));
    }

    [Fact]
    public void UnknownCrossReference_IsReported()
    {
        var finding = Assert.Single(Lint("See <<missing>>.\n", false, null));
        Assert.Contains("missing", finding.Message);
        Assert.Equal((5, 16), (finding.StartColumn, finding.EndColumn));
    }

    [Fact]
    public void MissingImage_IsReported_WhenTheFileIsNotThere()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            var finding = Assert.Single(Lint("image::missing.png[]\n", false, folder));
            Assert.Contains("missing.png", finding.Message);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void InlineCodeExamples_AreNotMacros()
    {
        Assert.Empty(Lint("Set `image::missing.png[]` in the document.\n", false, null));
    }

    [Fact]
    public void VerbatimAndCommentBlocks_AreIgnored()
    {
        Assert.Empty(Lint("----\n[[a]]\n[[a]]\n----\n", false, null));
        Assert.Empty(Lint("////\n[[a]]\n[[a]]\n////\n", false, null));
    }

    [Fact]
    public void IncludeAnchors_ResolveTheCrossReference()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "chapter.adoc"), "[[chapter-anchor]]\nChapter.\n");
            var text = "= Book\n\ninclude::chapter.adoc[]\n\nSee <<chapter-anchor>>.\n";

            Assert.Empty(Lint(text, false, folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AnAnchorDefinedInAnIncludeTwice_IsReportedInThatFile()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "chapter.adoc"), "Chapter [[same]] text.\n");
            var text = "Root [[same]] text.\n\ninclude::chapter.adoc[]\n";

            var finding = Assert.Single(Lint(text, false, folder));
            Assert.Contains("same", finding.Message);
            Assert.True(finding.IsUnanchored);
            Assert.Equal("chapter.adoc", finding.SourceFile);
            Assert.Equal(1, finding.SourceFileLine);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ALinkAndAnImageInAnIncludedFile_AreCheckedThere()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "chapter.adoc"),
                "See xref:gone.adoc[].\n\nimage::gone.png[]\n");
            var text = "= Book\n\ninclude::chapter.adoc[]\n";

            var findings = Lint(text, false, folder);
            Assert.Equal(2, findings.Count);
            Assert.All(findings, finding =>
            {
                Assert.True(finding.IsUnanchored);
                Assert.Equal("chapter.adoc", finding.SourceFile);
            });
            Assert.Equal([1, 3], findings.Select(f => f.SourceFileLine));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void CrossReferenceToAnAnchor_IsNotTreatedAsAFile()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            Assert.Empty(Lint("[[here]]\nHere.\n\nSee xref:here[].\n", false, folder));
            var finding = Assert.Single(Lint("See xref:nowhere[].\n", false, folder));
            Assert.Contains("nowhere", finding.Message);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void MissingFileCrossReference_IsReported()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "chapter.adoc"), "[[part]]\nChapter.\n");
            Assert.Empty(Lint("See xref:https://example.com[].\n", false, folder));
            var finding = Assert.Single(Lint(
                "See xref:chapter.adoc[] and xref:gone.adoc#part[].\n", false, folder));
            Assert.Contains("gone.adoc", finding.Message);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("/\\server.invalid/share")]
    [InlineData("\\/server.invalid/share")]
    public void APathThatTurnsIntoANetworkShare_IsNotLookedUp(string share)
    {
        // \/server is a relative name on Linux, where a backslash is no separator.
        if (share[0] == '\\' && !OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            // A look would send the Windows sign-in to that server; a missing file
            // there would be a finding, so none means nothing was asked.
            Assert.Empty(Lint($"image::{share}/x.png[]\n\nSee <<{share}/a.adoc>>.\n", false, folder));
            Assert.Empty(Lint($":imagesdir: {share}\n\nimage::x.png[]\n", false, folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AFileBeforeTheHash_IsADocument()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "install.adoc"), "[[prereqs]]\nPrerequisites.\n");
            Assert.Empty(Lint("See <<install#prereqs>> and xref:install#prereqs[].\n", false, folder));

            var findings = Lint("See <<setup#prereqs>> and xref:setup#prereqs[].\n", false, folder);
            Assert.Equal(2, findings.Count);
            Assert.All(findings, finding => Assert.Contains("setup.adoc", finding.Message));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AHeadingTitleOrAReftext_ResolvesTheCrossReference()
    {
        Assert.Empty(Lint("== Getting Started\n\nSee <<Getting Started>> and <<getting started>>.\n", false, null));
        Assert.Empty(Lint("[#pre,reftext=\"Before You Begin\"]\n== Prerequisites\n\nSee <<Before You Begin>>.\n", false, null));
        Assert.Single(Lint("== Getting Started\n\nSee <<Getting Going>>.\n", false, null));
    }

    [Fact]
    public void UnsavedDocument_ChecksNoFiles()
    {
        Assert.Empty(Lint("image::missing.png[]\n\nSee xref:gone.adoc[].\n", false, null));
    }

    [Fact]
    public void AnchorInADroppedBlock_DoesNotResolveTheCrossReference()
    {
        var text = "ifdef::print[]\n[[cover]]\nCover.\nendif::[]\n\nSee <<cover>>.\n";
        var finding = Assert.Single(Lint(text, false, null));
        Assert.Contains("cover", finding.Message);
    }

    [Fact]
    public void AnchorInATakenBlock_ResolvesTheCrossReference()
    {
        Assert.Empty(Lint(
            "= Doc\n:print:\n\nifdef::print[]\n[[cover]]\nCover.\nendif::[]\n\nSee <<cover>>.\n", false, null));
        Assert.Empty(Lint(
            "= Doc\n\nifndef::print[]\n[[cover]]\nCover.\nendif::[]\n\nSee <<cover>>.\n", false, null));
    }

    [Fact]
    public void ConditionalBlockThatIsNotTaken_HidesItsDuplicateAnchor()
    {
        var dropped = "[[cover]]\nCover.\n\nifdef::print[]\n[[cover]]\nCover again.\nendif::[]\n";
        Assert.Empty(DocumentParser.Parse(dropped, false, null).Diagnostics);
        Assert.Empty(Lint(dropped, false, null));
        var taken = "[[cover]]\nCover.\n\nifndef::print[]\n[[cover]]\nCover again.\nendif::[]\n";
        Assert.Single(DocumentParser.Parse(taken, false, null).Diagnostics);
        Assert.Empty(Lint(taken, false, null));
    }

    [Fact]
    public void ACommaAsksForAnyName_APlusForAll()
    {
        // ifdef::one,two[] holds when one of them is set…
        Assert.Empty(Lint(
            "= Doc\n:one:\n\nifdef::one,two[]\n[[x]]\nX.\nendif::[]\n\nSee <<x>>.\n", false, null));
        // …ifdef::one+two[] only when both are.
        Assert.Single(Lint(
            "= Doc\n:one:\n\nifdef::one+two[]\n[[x]]\nX.\nendif::[]\n\nSee <<x>>.\n", false, null));
    }

    [Fact]
    public void AttributesTheAppSets_DecideWhatIsRead()
    {
        var text = "ifdef::app-flag[]\n[[kept]]\nKept.\nendif::[]\n\n"
            + "ifeval::[{app-level} > 2]\n[[levelled]]\nLevelled.\nendif::[]\n\n"
            + "See <<kept>> and <<levelled>>.\n";

        Assert.Empty(Lint(text, false, null,
            new Dictionary<string, string> { ["app-flag"] = "", ["app-level"] = "3" }));
        Assert.Equal(2, Lint(text, false, null).Count);
        Assert.Single(Lint(text, false, null,
            new Dictionary<string, string> { ["app-flag"] = "", ["app-level"] = "1" }));
    }

    [Fact]
    public void NestedBlocks_FollowTheOuterOne()
    {
        var text = "= Doc\n:outer:\n\nifdef::outer[]\nifdef::inner[]\n[[hidden]]\nHidden.\nendif::[]\n"
            + "[[shown]]\nShown.\nendif::[]\n\nSee <<hidden>> and <<shown>>.\n";
        var finding = Assert.Single(Lint(text, false, null));
        Assert.Contains("hidden", finding.Message);
    }

    [Fact]
    public void AnUnsetName_ClosesTheBlockBelow()
    {
        Assert.Single(Lint(
            "= Doc\n:print:\n:!print:\n\nifdef::print[]\n[[cover]]\nCover.\nendif::[]\n\nSee <<cover>>.\n", false, null));
    }

    [Fact]
    public void SingleLineConditionalText_IsRead()
    {
        // The parser drops the brackets of a one-line condition and keeps the text inside them
        // when the condition holds; the text is content, so a link in it is checked.
        var finding = Assert.Single(Lint("= Doc\n:print:\n\nifdef::print[See <<missing>>.]\n", false, null));
        Assert.Contains("missing", finding.Message);
    }

    [Fact]
    public void TextAfterTheBrackets_IsTextTheParserKeeps()
    {
        // The parser reads no one-line form of ifeval: the whole line is text, taken or not.
        Assert.Single(Lint("ifeval::[1 == 1] See <<missing>>.\n", false, null));
        Assert.Single(Lint("ifeval::[1 == 2] See <<missing>>.\n", false, null));
        Assert.Single(Lint("ifdef::print[] See <<missing>>.\n", false, null));
        Assert.Single(Lint("ifeval::[1 == 2] tail\n\nSee <<below>>.\n", false, null));
    }

    [Fact]
    public void IncludeInsideADroppedBlock_IsNotRead()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "chapter.adoc"), "[[chapter-anchor]]\nChapter.\n");
            var text = "= Book\n\nifdef::print[]\ninclude::chapter.adoc[]\nendif::[]\n\nSee <<chapter-anchor>>.\n";

            var finding = Assert.Single(Lint(text, false, folder));
            Assert.Contains("chapter-anchor", finding.Message);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AnIncludeInOneLineConditionText_IsOnlyText()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "chapter.adoc"), "[[chapter-anchor]]\nChapter.\n");
            var finding = Assert.Single(Lint(
                "= Book\n:print:\n\nifdef::print[include::chapter.adoc[]]\n\nSee <<chapter-anchor>>.\n",
                false, folder));
            Assert.Contains("chapter-anchor", finding.Message);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void IncludedFile_FollowsTheAttributesOfTheDocument()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "chapter.adoc"),
                "ifdef::print[]\n[[print-only]]\nPrint.\nendif::[]\n[[always]]\nAlways.\n");

            Assert.Empty(Lint(
                "= Book\n:print:\n\ninclude::chapter.adoc[]\n\nSee <<print-only>> and <<always>>.\n", false, folder));
            var finding = Assert.Single(Lint(
                "= Book\n\ninclude::chapter.adoc[]\n\nSee <<print-only>> and <<always>>.\n", false, folder));
            Assert.Contains("print-only", finding.Message);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ImagesDir_SetsTheFolderTheImageIsLookedUpIn()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "img"));
            File.WriteAllBytes(Path.Combine(folder, "img", "here.png"), []);
            Assert.Empty(Lint(":imagesdir: img\n\nimage::here.png[]\n", false, folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AnAttributeSetInAnInclude_AppliesAfterIt()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "print.adoc"), ":print:\n");
            var text = "= Book\n\ninclude::print.adoc[]\n\nifdef::print[]\n[[cover]]\nCover.\nendif::[]\n\nSee <<cover>>.\n";

            Assert.Empty(Lint(text, false, folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AnAttributeUnsetInAnInclude_AppliesAfterIt()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "plain.adoc"), ":!print:\n");
            var text = "= Book\n:print:\n\ninclude::plain.adoc[]\n\nifdef::print[]\n[[cover]]\nCover.\nendif::[]\n\nSee <<cover>>.\n";

            var finding = Assert.Single(Lint(text, false, folder));
            Assert.Contains("cover", finding.Message);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ALaterInclude_SeesWhatTheOneBeforeItSet()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "sets.adoc"), ":print:\n");
            File.WriteAllText(Path.Combine(folder, "condition.adoc"),
                "ifdef::print[]\n[[print-only]]\nPrint.\nendif::[]\n");
            var text = "= Book\n\ninclude::sets.adoc[]\n\ninclude::condition.adoc[]\n\nSee <<print-only>>.\n";

            Assert.Empty(Lint(text, false, folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ContentUnderAFalseIfeval_IsNotRead()
    {
        var text = "ifeval::[1 == 2]\n[[inner]]\nInner.\nendif::[]\n\nSee <<inner>>.\n";
        var finding = Assert.Single(Lint(text, false, null));
        Assert.Contains("inner", finding.Message);
    }

    [Fact]
    public void ContentUnderATrueIfeval_IsRead()
    {
        var text = "= Doc\n:count: 5\n\nifeval::[\"{count}\" > \"3\"]\n[[shown]]\nShown.\nendif::[]\n\nSee <<shown>>.\n";
        Assert.Empty(Lint(text, false, null));
    }

    [Fact]
    public void Ifeval_ComparesNumbersButNotText()
    {
        // Ten is more than nine as a number; the parser gives text no order.
        Assert.Empty(Lint(
            "ifeval::[\"10\" > \"9\"]\n[[big]]\nBig.\nendif::[]\n\nSee <<big>>.\n", false, null));
        Assert.Single(Lint(
            "ifeval::[\"a\" > \"b\"]\n[[big]]\nBig.\nendif::[]\n\nSee <<big>>.\n", false, null));
        Assert.Single(Lint(
            "ifeval::[banana]\n[[big]]\nBig.\nendif::[]\n\nSee <<big>>.\n", false, null));
    }

    [Fact]
    public void Ifeval_ReadsTheValueAnIncludeSet()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "settings.adoc"), ":count: 7\n");
            var text = "= Book\n\ninclude::settings.adoc[]\n\nifeval::[\"{count}\" > \"5\"]\n[[big]]\nBig.\nendif::[]\n\nSee <<big>>.\n";

            Assert.Empty(Lint(text, false, folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AnAttributeSetInATrueIfeval_AppliesAfterIt()
    {
        var text = "= Doc\n\nifeval::[1 == 1]\n:print:\nendif::[]\n\nifdef::print[]\n[[cover]]\nCover.\nendif::[]\n\nSee <<cover>>.\n";
        Assert.Empty(Lint(text, false, null));
    }

    [Fact]
    public void ImagesDir_SetInAnInclude_AppliesToTheDocument()
    {
        var folder = Directory.CreateTempSubdirectory("lint-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "img"));
            File.WriteAllBytes(Path.Combine(folder, "img", "here.png"), []);
            File.WriteAllText(Path.Combine(folder, "settings.adoc"), ":imagesdir: img\n");
            var text = "= Book\n\ninclude::settings.adoc[]\n\nimage::here.png[]\n";

            Assert.Empty(Lint(text, false, folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void UnicodeIds_ResolveTheCrossReference()
    {
        Assert.Empty(Lint("[[café]]\nText.\n\nSee <<café>>.\n", false, null));
        Assert.Empty(Lint("== Übersicht\n\nSee <<_übersicht>>.\n", false, null));
        Assert.Empty(Lint("== 日本語\n\nSee <<_日本語>>.\n", false, null));
    }

    [Fact]
    public void FindingInAMarkedBlock_StartsAtTheWords()
    {
        // Inline positions count from the block's text, not its marker: a list item's words start at column 3 (past "* "), a cell's at column 2 (past "|"), a description's at column 8 (past "Term:: ").
        var item = Assert.Single(Lint("* item with <<missing>>\n", false, null));
        Assert.Equal((0, 13), (item.Line, item.StartColumn));

        var cell = Assert.Single(Lint("|===\n|cell with <<missing>>\n|===\n", false, null));
        Assert.Equal((1, 12), (cell.Line, cell.StartColumn));

        var description = Assert.Single(Lint("Term:: desc with <<missing>>\n", false, null));
        Assert.Equal((0, 18), (description.Line, description.StartColumn));
    }

    [Fact]
    public void FindingInAHeadingTitle_StartsAtTheWords()
    {
        var heading = Assert.Single(Lint("== Title with <<missing>>\n", false, null));
        Assert.Equal((0, 15), (heading.Line, heading.StartColumn));

        var attributed = Assert.Single(Lint("[#id]\n=== Second with <<missing>>\n", false, null));
        Assert.Equal((1, 17), (attributed.Line, attributed.StartColumn));
    }

    [Fact]
    public void FindingInAShortAdmonitionOrASeparatedCell_StartsAtTheWords()
    {
        var admonition = Assert.Single(Lint("NOTE: Text with <<missing>>\n", false, null));
        Assert.Equal((0, 17), (admonition.Line, admonition.StartColumn));

        var csv = Assert.Single(Lint("[format=csv]\n|===\na,bb <<missing>>\n|===\n", false, null));
        Assert.Equal((2, 6), (csv.Line, csv.StartColumn));

        var dsv = Assert.Single(Lint("[format=dsv]\n|===\na:bb <<missing>>\n|===\n", false, null));
        Assert.Equal((2, 6), (dsv.Line, dsv.StartColumn));

        var tsv = Assert.Single(Lint("[format=tsv]\n|===\na\tbb <<missing>>\n|===\n", false, null));
        Assert.Equal((2, 6), (tsv.Line, tsv.StartColumn));
    }

    [Fact]
    public void AFindingAfterAnAttribute_StaysOnItsLine()
    {
        // The parse counts columns with {app} expanded, which puts the link far past
        // the line's end; it is kept on the line, not drawn under the whole line.
        const string line = "See {app} <<missing>>.";
        var finding = Assert.Single(Lint($":app: Ascolotl Editor With A Long Name\n\n{line}\n", false, null));
        Assert.Equal(2, finding.Line);
        Assert.InRange(finding.StartColumn, 1, line.Length);
        Assert.InRange(finding.EndColumn, finding.StartColumn + 2, line.Length + 1);
    }

    [Fact]
    public void LinksInListsTablesAndDescriptionLists_AreChecked()
    {
        var text = "* item with <<none-in-list>>\n\nTerm:: desc with <<none-in-description>>\n\n"
            + "|===\n|cell <<none-in-table>>\n|===\n";

        var findings = Lint(text, false, null);

        Assert.Equal(3, findings.Count);
        Assert.All(findings, finding => Assert.Contains("none-in-", finding.Message));
    }

    [Fact]
    public void LinksInBoldItalicHighlightAndFootnotes_AreChecked()
    {
        var bold = Assert.Single(Lint("Read *<<missing>>* first.\n", false, null));
        Assert.Equal((0, 7), (bold.Line, bold.StartColumn));
        Assert.Single(Lint("Read _<<missing>>_ first.\n", false, null));
        Assert.Single(Lint("Read #<<missing>># first.\n", false, null));

        var footnote = Assert.Single(Lint("Text.footnote:[See <<missing>>.]\n", false, null));
        Assert.Equal((0, 20), (footnote.Line, footnote.StartColumn));
        var named = Assert.Single(Lint("Text.footnote:fn1[See <<missing>>.]\n", false, null));
        Assert.Equal((0, 23), (named.Line, named.StartColumn));

        Assert.Empty(Lint("The *[[term]]term* is defined.\n\nSee <<term>>.\n", false, null));
    }

    [Fact]
    public void Markdown_HasNoneOfTheseConstructs()
    {
        Assert.Empty(Lint("See <<missing>>.\n\nimage::missing.png[]\n", markdown: true));
    }
}
