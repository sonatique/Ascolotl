# Adoc.Net reports to send

Bugs found in AdocNet (the parser behind Ascolotl) that Ascolotl cannot fix in
its own code. Each entry is ready to post as an Adoc.Net issue.

## A one-line `ifeval` around an include drops the rest of the document

Package: AdocNet.Parser 1.0.55.

Input:

```asciidoc
= Doc

ifeval::[1 == 1] include::chapter.adoc[]

After.
```

Expected: the condition holds, the include is read (or the line is text, as a
one-line `ifdef` with text after the brackets is), and `After.` stays.

Actual: every line after the `ifeval` line is missing from the parsed document,
with the warning `Unclosed conditional directive`. `chapter.adoc` is not read.

Notes:

- `ifdef::print[same]` keeps the rest of the document.
- Plain `ifeval::[1 == 1]` text on a line of its own also keeps everything.
- The loss is silent for the reader of the page: content simply stops.

Impact on Ascolotl: the preview, the outline and the document checks all read
this parse, so a document with this line loses its content in all three.

## Inline admonition and separated cell text start at the block origin

Package: AdocNet.Layout 1.0.55 with AdocNet.Parser 1.0.55.

Input:

```asciidoc
NOTE: Text with <<cost>>.

[format=csv]
|===
a,bb <<cost>>
|===
```

Expected: each link starts at the words. `<<cost>>` in the `NOTE:` line starts
at column 17, and in the cell at column 6.

Actual: both start at the block's own column. In the `NOTE:` line the link
reports column 11, and in the cell column 4. Every word of that text is early by
the width of the marker (`NOTE: `, six columns) or of what comes before it in
the row (`a,`, two columns): a click on its first word lands on column 1.

Notes:

- The parser gives an inline admonition the start of its `NOTE: ` marker, and
  gives each cell of a CSV, DSV or TSV table the start of its row line. Both are
  column 1. The layout adds the link's column in the text to that start.
- A `|===` table cell is right: it carries its own range.
- A block admonition (`[NOTE]` over `====`) is right for the same reason: its
  text is a paragraph of its own.

Impact on Ascolotl: with Split view open, a click on a word of such a block puts
the caret before the word, by as much as the marker or the row start. The
document checks now give such a finding the words' own column, so a warning
underlines the words while the click lands before them.

## A repeated anchor id inside a nested block gets no warning

Package: AdocNet.Parser 1.0.56.

Input:

```asciidoc
[[setup]]
== Setup

====
[[setup]]
Inside.
====
```

Expected: the warning `Duplicate anchor ID 'setup'` on the second `[[setup]]`,
as when both ids sit outside the `====` block.

Actual: no diagnostic. The page has two elements with the id `setup`, and a
link to it goes to the first.

Notes:

- An example, sidebar, open, quote or admonition block, and an `a|` table cell,
  is parsed by a new `BlockParser.Parse` call with its own list of seen ids
  (`BlockParser.cs`, the calls beside `AddNestedChildren` and in
  `CreateTableCell`). Its ids are never compared with the rest of the document.
- `AddNestedChildren` keeps the inner parse's nodes and drops its diagnostics,
  so even `[[a]]` twice inside one `====` block is not reported.
- Anchors inside a sentence (`Some [[a]] text.`) are not in the list either, so
  a block id that repeats one is not reported.

Impact on Ascolotl: the document checks report these repeats themselves when
the parser's diagnostics hold no `Duplicate anchor ID` for that id. Once the
parser reports them, that check leaves them to it with no change.

## Inline positions count in the text with its attributes expanded

Package: AdocNet.Parser 1.0.56.

Input:

```asciidoc
:app: Ascolotl Editor

See {app} docs and <<missing>>.
```

Expected: the `<<missing>>` node's range starts at column 20 of its line, where
it is in the source.

Actual: it starts at column 30, ten columns late: `Ascolotl Editor` is ten
characters longer than `{app}`. Every inline node after an attribute reference
is off by the difference, later when the value is longer and earlier when it is
shorter, and may point past the end of the line.

Notes:

- `InlineParser.Parse` expands the attribute references first
  (`text = ExpandAttributes(text, attributes);`) and then counts every position
  in the expanded text. Nothing maps them back to the source.
- A line with no attribute reference before the node is right.

Impact on Ascolotl: a document check's warning after an `{attribute}` underlines
the wrong words. The checks keep such a warning on its line when it would end
past it, so it never underlines the whole line, but they cannot put it back in
place.

## An AsciiDoc list ends on the first line of its last item

Package: AdocNet.Layout 1.0.56 with AdocNet.Parser 1.0.56.

Input:

```asciidoc
* a
b

After.
```

Expected: the list's source range is lines 1 to 2, as for the same list in
Markdown.

Actual: it is line 1 alone. `* a`, `+`, `b` on three lines ends on line 1 too.
An item that isn't the last one keeps its lines.

Impact on Ascolotl: a list opened on the page lacks the last item's other lines.
They stay in the document, but can be edited only in the source.
