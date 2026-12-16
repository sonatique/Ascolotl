# Live text: design

Type in the page itself. The text you edit looks like the finished page, and
the marks of the markup (`*`, `_`, `link:…[`) show only around the caret. This
replaces the block editor for text; code, tables' source and the like keep it.

Status: stages 1 to 5 are built (`LiveMarks`, `LiveText`, `PageText` and
`PageTextEditing`, and `PreviewView` for the typing); stage 6 is a proposal. Each
stage can ship alone.

## What changes for the writer

| | Before | Live text |
|---|---|---|
| Click on a paragraph | It opens in a tinted box, with every mark showing and the lines broken as in the source | The caret lands where you clicked. Nothing moves |
| Bold, code, links | The marks always show while the block is open | The marks show while the caret is in or beside the words |
| Keeping the text | `Ctrl+Enter`, the check, or leaving the block | Typing is enough |
| Dropping the text | `Esc` or the cross | `Ctrl+Z`, the same undo as in the source |
| The rest of the page | Waits until the block closes | Follows after a pause: numbers, links, the outline |

## Decisions

### One text at a time, not one editor for the page

The page stays drawn by Adoc.Net, block by block. The text with the caret (a
paragraph, a heading, one list item, one table cell) is swapped for an editor
that looks the same. Table cells already work this way.

Rejected:

- **One editor for the whole page.** It would have to draw tables, boxes and
  nested lists again, and they would drift from the exports. AvaloniaEdit also
  draws the wrapped lines of an indented text from the left edge.
- **One editor for a whole list,** as today. The bullets, numbers and indents
  would be drawn twice, once by the page and once by the editor.
- **A web view** with an existing Markdown editor. None of them edits AsciiDoc,
  and it would bring a browser engine and a second look for the page.
- **Our own text control.** Input methods, word movement, selection, spelling
  and completion all work in AvaloniaEdit now.

### AvaloniaEdit stays, with hidden marks

A `VisualLineElementGenerator` replaces each hidden mark by an element of no
width. The document keeps the mark, so offsets, undo, copy, spelling and
completion go on working on the source.

The marks of a run show when the caret is inside it or touches either end, or
when the selection touches it; the runs around it show theirs too. While the
mouse button is down nothing changes, so a click lands where it was aimed and a
drag doesn't jitter.

With every mark hidden, the editor breaks the lines where the page does. A
click is placed by the page: the position it gives to the run under the pointer,
then as many characters into the run's words, its opening mark skipped. That is
exact in styled words too, and needs no editor laid out first.

The marks of a block (`==`, `*`, `NOTE:`) never show: the editor holds only the
text. *Turn into*, `Ctrl+Shift+1` to `6`, `Tab`, and `Backspace` at the start
change them.

### The parser finds the marks

A pattern finds bold and italic one line at a time, and misses marks inside a
word or over two lines. Live text asks the parser instead, on every change, for
the open text alone. Rules that make its positions usable:

- **Parse the text alone,** not the document, so positions count from its start
  everywhere. In the whole document they do for items and cells, and for a
  paragraph with an attribute in it, but not for other paragraphs.
- **Swap `{` for a private character first.** The parser replaces attributes
  before it looks for marks, and counts in the replaced text: in
  `{nbsp}x *b*` the bold word is reported five columns too early. With the
  brace swapped every position in the samples was right.
- **Swap whole lines that are comments or directives** for the same character.
  The parser drops them and counts on without them.
- **Put a paragraph in front.** The first lines of a document are read as its
  title, author and attributes.
- **Check each range.** If the source there doesn't start and end with the marks
  of its kind, the run shows as source. A wrong guess may look plain; it never
  hides text.

Attributes that switch syntax on (`:experimental:` for `kbd:[…]`) are passed to
that parse.

Still shown as written: the marks of a visible line break (` +`, `\`), a Markdown
reference link (`[text][ref]`), and `<<id>>` without a text of its own.

### Source lines flow together

A paragraph written one sentence a line is one flowing text on the page. The
editor shows each line break as a space, with the lines after the first
collapsed, as code folding does. The breaks stay in the file.

`CollapseLines` must be renewed on every change of the text. If it isn't,
AvaloniaEdit throws during layout ("Line 2 was skipped by a
VisualLineElementGenerator, but it is not collapsed"), which would close the
app. It belongs in one class, with a test that edits at random.

The editor runs no generator on a line of more than 3000 characters, so such a
line isn't joined to the next.

### Typing is the edit

- The typed text goes into the document after the pause that already starts a
  render, and at once when the caret leaves (`WriteTyping`). Until then
  `UnappliedEdit` holds it, so a save, a close or a crash loses nothing.
- Typing without a pause is one undo step, and the first one in a new paragraph
  goes with the paragraph. `Ctrl+Z` in the text is the document's undo, with one
  history for the page and the source.
- The page renders while you type. `TryReuseBlocks` leaves the open text in
  place and draws again only the blocks that changed around it.
- When the text becomes another block (`* ` typed at its start), that render
  replaces it and the caret goes on in the new one, through `_pendingReentry`.
- What isn't a block yet waits: a fence not closed, which would take the rest of
  the page with it, a text emptied, an attribute line. The page keeps its last
  look, and follows with the next pause that makes sense of it.
- If the document changes elsewhere (an undo, the source in Split, the file on
  disk), the open text moves with it, or takes its part of the change
  (`TakeOutsideChange`).

### Keys

| Key | In live text |
|---|---|
| `Enter` | Splits the paragraph, or starts the next item; on an empty item, leaves the list |
| `Shift+Enter` | A line break that shows on the page |
| `Backspace` at the start | A heading becomes a paragraph, an item moves back a level or leaves the list, a paragraph joins the one above |
| `Tab` / `Shift+Tab` | A list item one level in or back (`ListLevels`); in a cell, the next or previous cell |
| `↑` `↓` `←` `→` at an edge | The next or previous text |
| `Shift` + arrow at an edge | Selects whole blocks, as now |
| `Esc` | Leaves the text, its block selected. The text stays |
| `Ctrl+Enter` | In a cell, a row below; elsewhere, as `Esc` |

### What stays a box of source

Code, diagrams, formulas, raw blocks, comments, front matter, a table opened as
source, and a list, a quote or a note opened with *Edit source*. A block between two delimiter
lines (`====`, `____`) opens text by text, its lines out of reach; as source it
gets the box, since one of them half typed would take the rest of the document
with it. The box with its check and cross says that one edits the source. Read
view and Page Preview don't change.

## What was tried

Throwaway code, not kept, drew the same paragraph twice: with the page's kind of
control, and with an editor whose marks were hidden, in Inter at 16 px.

| Question | Result |
|---|---|
| Same line breaks and widths? | Yes, at 320 and 560 px, bold and italic words included |
| Same height? | Not with AvaloniaEdit 11.3.0: 21.6 px a line against 19.4. Yes with 11.4.1 and `LineHeightFactor = 1`: 77.45 and 77.45 px for four lines |
| Does the caret cross hidden marks? | Yes, one stop on each side of a mark, both ways |
| Source lines as one text? | Yes, through inserts, deletes, undo and a replaced text, when the collapsed lines are renewed each time |
| Wrapped lines under an item's text? | No: AvaloniaEdit starts them at the left edge, with either of its indent options |
| Cost of parsing a paragraph of 150 characters | 0.06 ms in AsciiDoc, 0.03 ms in Markdown |

Found while building:

- A hidden mark needs a width a hair under zero. Avalonia moves a drawn run that
  ends exactly at the edge to the next line, and a text only past it.
- It also needs the baseline of the font around it, or it makes the line taller.
- At 82 widths from 330 to 900 px, four paragraphs broke their lines as on the page
  and left the block below in place, in Inter and in the tests' stand-in fonts.
  The exception: the visible `\` of a Markdown line break can wrap a line.

Not tried: input methods (Chinese, Japanese, Korean) beside a hidden mark,
screen readers, the fonts of macOS and Linux, and a paragraph of many pages.

## Stages

| | Stage | Size | Done when |
|---|---|---|---|
| 1 | **Same height.** AvaloniaEdit 11.4.1, `LineHeightFactor` 1 in an open text, and the source view's spacing kept as it is | S | A paragraph opens without moving the one below |
| 2 | **Hidden marks** in paragraphs, headings and cells (and in lists, quotes and admonitions, still opened whole), for bold, italic, code, highlight, sub- and superscript and links. The box stays | M | With the caret away from marks, an open paragraph of one source line breaks where the page does |
| 3 | **Flowing lines** | S | A paragraph of one sentence a line opens without moving |
| 4 | **No box.** Typing is the edit, one undo, the page follows | L | No check, cross or tint on text; every typing test passes with the page rendering in between |
| 5 | **Lists, quotes, admonitions,** one text at a time | M | `Enter`, `Backspace` and `Tab` work through a nested list without the mouse |
| 6 | **Replaced text and objects:** attributes, dashes and quotes, pictures, footnotes, formulas show as on the page until the caret is there | M | A paragraph with each of them opens without moving |

Stages 1 to 5 are done.

For stage 5, Adoc.Net after 1.0.56 draws the bullet or number in a column of its
own, so that wrapped lines start under the text. With 1.0.56 the marker is part
of the item's text: `PageText.Replace` sets it beside the editor while one types.

## Tests

- **Marks:** for each kind of inline in both formats, what is hidden and what is
  joined (`LiveTextTests`).
- **Place:** for a set of paragraphs and widths, the line breaks and the place of
  the block below are the same before and after opening. The tests draw with
  stand-in fonts; real ones were checked by hand.
- **Click:** on each character of a paragraph, a heading, an item and a cell, the
  caret lands before that character.
- **Typing at random:** inserts, deletes, undo and pauses in a random order give
  the same document as the same edits in the source view, and never throw.
- **Keys:** each row of the table above, in AsciiDoc and Markdown.

## Risks

- **An exception during layout closes the app.** The generators run there. A
  mark outside the text, or a line not collapsed, must be dropped, not thrown.
- **The render moves the page while one types.** A block above that grows
  pushes the text away. The scroll must keep the caret's line in place.
- **Alignment.** AvaloniaEdit draws from the left only. A centred or
  right-aligned cell moves when it opens, as it does now.
- **Screen readers** hear the source, marks included, as now. Whether they
  should hear the shown text needs someone who uses one.
- **The gap while a block opens.** Between one text closing and the next opening,
  what is typed is kept and goes into the new one; other keys are lost.
- **Input methods.** A word being composed when the text becomes another block is
  cut short there.

## Settled for stage 4

1. `Esc` keeps the text, and `Ctrl+Z` takes it back. Two ways to drop an edit
   would need a moment when it isn't yet kept.
2. `Shift+Enter` writes a break that shows (` +` in AsciiDoc, a backslash in
   Markdown). A plain line break can't be seen on the page.
3. No setting to go back to the block editor. The source is one key away in
   Split and Source, and two editors would double the tests.

## Left out

Selecting text across blocks, dragging text, and typing in Page Preview.
