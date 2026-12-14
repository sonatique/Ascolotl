# Document checks

`DocumentLinter` (`src/Ascolotl.Core/Services/DocumentLinter.cs`) adds
warnings for mistakes the parser accepts:

- an anchor id the document uses twice (a repeat the parser already warns about
  is left to the parser; it counts no anchor inside a sentence and none inside
  an example, sidebar, open, quote or admonition block or an `a|` cell against
  the rest, so the checks report those repeats);
- a cross-reference (`<<id>>`, `xref:...`) whose anchor or file is not there;
- an `image::`/`image:` target that is not there.

The rows join the parser's in the Problems list, so F8 walks them too. The
`check` command of the CLI prints them beside the parser's findings.

## Where the findings come from

Every finding is read from the same parse the preview draws from, not from a
second look at the text:

- **Anchors** are the ids in the parse tree: a heading's id (with `:idprefix:`
  and `:idseparator:` already applied, and a number added to a repeat), an
  explicit `[[id]]` or `[#id]`, and a bibliography entry's `[[[id]]]`. A
  `<<link>>` may also name a heading's title (`<<Getting Started>>`) or an
  anchor's reftext, as the HTML export resolves it.
- **Files**: in `<<install#prereqs>>` and `xref:install#prereqs[]` the part
  before the `#` is a document, `install.adoc` when it has no extension.
- **Links and images** are the inline and block nodes of the parse, in bold,
  italic or highlighted words and in footnotes too. A macro in a code span, a
  comment block or a listing is text there, so no finding comes from it.
- **Conditions** are already decided by the parser: a block it drops has no
  nodes, and its anchors and links go with it.

Two consequences follow. A check cannot disagree with the page, and an anchor
the parser drops (for example one with no block below it) is no anchor here.

## Findings inside an included file

The editor shows only the main document, so a finding whose line comes from an
included file cannot be underlined. It is shown unanchored, with the file name
and the 1-based line in that file (`chapter.adoc:12`), the same way the parser's
own include diagnostics appear. A finding in the main document keeps its editor
line and can be clicked.

Links and images inside included files are checked like the main document's:
paths resolve against the document's folder, as Asciidoctor does, and
`:imagesdir:` is the value the parse ended with, wherever it was set.

A web address is not looked up, and neither is a path on another computer
(`\\server\share`, or `/\server/share`, which Windows reads the same way): the
preview never reads one, and a look there would send the user's Windows sign-in
to that server. Such a path is not reported as missing.

## Cost

The checks walk the parse tree once, and ask the disk about a path only
when they meet it, once per path per run. Measured on the Windows development
machine with a generated book of 3,364 lines, 40 headings, 40 images, 40
`NOTE:` lines, 40 one-row CSV tables and 3,200 findings, Release build, three
series of 20 runs after one run to warm the code:

| Step | Median | Slowest |
|---|---|---|
| Parse | 12.5 ms | - |
| Checks, files on disk | 3.8 ms | 10.4 ms |
| Checks, an unsaved document | 2.1 ms | 17.8 ms |

A `NOTE:` line and a separated table are the two blocks whose words the parse
counts no column for, so the checks need the text for them. A finding needs it
too: the parse counts columns with each `{attribute}` expanded, so a finding
that would end past its line is moved back onto it. The checks split the text
into lines once per run, and only when they meet such a block or a finding: a
document with neither reads no text at all. On this book that costs less than a
millisecond:
with no text given, the same checks take 3.0 ms with the files on disk, a
difference close to the spread between runs.

The first run in a new process costs more: 95 ms to parse and 14 ms to check.
The syntax example document (4,985 characters) checks in 0.12 ms. There is no
second parse and no second reading of any file.
