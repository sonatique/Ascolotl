# Adoc.Net reports to send

Bugs found in AdocNet (the parser behind Ascolotl) that Ascolotl cannot fix in
its own code. Each entry is ready to post as an Adoc.Net issue.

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
