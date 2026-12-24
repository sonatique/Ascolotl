<p align="center">
  <img src="src/Ascolotl.App/Assets/app-icon.png" alt="Ascolotl" width="96">
</p>

<h1 align="center">Ascolotl</h1>

<p align="center">A focused AsciiDoc and Markdown editor with live preview and PDF export.<br>
Windows · macOS · Linux</p>

---

Ascolotl keeps the screen for your document. Write AsciiDoc or Markdown on the
left and see it rendered on the right, or edit the rendered page directly. Then
export to PDF, HTML, EPUB, DocBook or Word. Everything runs locally: no browser engine,
no Ruby and no Java.

![Split view: AsciiDoc source, live preview and the outline](docs/screenshots/split.png)

<p align="center">
  <a href="docs/screenshots/wysiwyg.png"><img src="docs/screenshots/wysiwyg.png" alt="WYSIWYG view: edit the rendered page" width="32%"></a>
  <a href="docs/screenshots/read.png"><img src="docs/screenshots/read.png" alt="Read view in the dark theme: the page to read" width="32%"></a>
  <a href="docs/screenshots/page-preview.png"><img src="docs/screenshots/page-preview.png" alt="Page Preview: the document on its pages" width="32%"></a>
</p>

## User manual

The [user manual](docs/manual/manual.en.adoc) shows how to write, preview, style,
export and import, from a first document to your own PDF style. It is also in
[French](docs/manual/manual.fr.adoc), [German](docs/manual/manual.de.adoc),
[Italian](docs/manual/manual.it.adoc) and [Spanish](docs/manual/manual.es.adoc),
and inside the app under Help → User Manual, in the interface's language.

To learn the syntax by example, Help → AsciiDoc Syntax Examples and Help →
Markdown Syntax Examples open [a document](docs/examples/syntax-examples.adoc) of
each format's common constructs ([Markdown](docs/examples/syntax-examples.md)),
its source beside the page.

## Features

- **AsciiDoc and Markdown:** open, edit, preview and export `.adoc` and `.md`
  files. Markdown follows CommonMark, with GitHub's tables, task lists,
  strikethrough, autolinks, footnotes and alerts (`> [!NOTE]`). Syntax colouring
  follows each file's format, and the toolbar and menus write its syntax. Code
  blocks in C#, Java, JavaScript, Python, JSON, XML, HTML and SQL are coloured on
  the page and in PDF and HTML exports.
- **Four views:** Read, WYSIWYG, Split (source and live preview side by side)
  and Source. Switch from the toolbar's right end or with `Ctrl+1` to
  `Ctrl+4`. Each tab keeps its own view. Files open in WYSIWYG, and in Read when
  opened from Explorer or the command line: the page to read, with no edit
  outline and no spelling marks. Text is selected with the mouse as in a word
  processor, across paragraphs and table cells (`Shift`+click extends it, a
  double-click takes a word, `Ctrl+A` all), and copied formatted; web and mail
  links open in the browser or mail program; `Enter`, or
  Edit block in the right-click menu, edits a block. Click a text on the page and type (in
  Split, the source pane jumps there too): the words go into the document as you
  go, the page follows, and `Ctrl+Z` takes them back. The text keeps the look of the page:
  the marks of bold, code, links and the like show only around the caret,
  attributes, footnotes, pictures and formulas as on the page until the caret is there, and
  lines broken in the source alone run on; a bar over selected words makes them
  bold, italic, code or a link, and one over a link opens it or removes it; `/` on an empty line lists the blocks to insert; a click on a
  task's checkbox ticks it. Code, diagrams and the like open as source in a box:
  `Ctrl+Enter` applies it, `Esc` cancels it. The source text stays the single source of truth.
- **Toolbar:** New, Open (with the recent files) and Save; Undo and Redo; the
  Style and Import menus, Export as PDF and the Export menu. In Split and
  WYSIWYG, the formatting tools follow: bold, italic, code, links and, behind
  an arrow, underline, strikethrough, highlight, super- and subscript and formulas; headings,
  lists, quotes, code blocks, images, tables and notes, each
  applied to the selection or inserted at the caret; the right-click menu offers
  them too. At the right end, beside the views, the view's switches: Show Title
  & TOC, Page Preview, Fit Width, Sync Scrolling and the Outline, lit when on.
  In a narrow window, the tools that don't fit fold into » at the end.
- **Spell checking** (View → Check spelling) underlines misspelled words in the
  source and on the rendered page, a moment after typing; in the source and in
  a block being edited, a right-click offers suggestions, *Add to dictionary*
  and *Ignore*. Code, URLs,
  attributes and markup are left out. The language is the document's `:lang:`
  (or `lang:` in Markdown front matter), else the interface's. English (US and
  UK), French, German, Italian and Spanish dictionaries come with the app; for
  another language, put its Hunspell `.aff` and `.dic` in the `dictionaries`
  folder beside the settings (one there is used before the app's own).
  *Add to dictionary* and *Ignore* keep a word for that language only, in
  `words.<lang>.txt` or `ignored.<lang>.txt` beside the settings, where `<lang>`
  leaves out the region (`fr` for `fr-CH`); a `words.txt` or `ignored.txt` there
  counts for every language.
- **Adding an image**: paste one (a screenshot, an image copied from another
  app), drop image files on the text or the page, or pick them with **Image from
  file…** in the right-click menu. It is saved beside the saved document, in its
  `:imagesdir:` or `images/`; a file the document can already refer to stays
  where it is. On the page, a click on an image takes it: drag its corner for
  another size, or change its file; `Shift+F10` has its width too.
- **Table editing:** pick a new table's size on the toolbar; insert and delete
  rows and columns and align a column left, center or right, from the toolbar or
  a right-click, in the source, in the preview or while editing a cell; move rows
  and columns, and sort the rows by a column, from the right-click; on the page,
  drag a row or a column by the handle at the table's edge. AsciiDoc
  cells can also be merged and split. Markdown tables stay aligned.
- **Dragging blocks:** on the page, the handle beside the block under the pointer
  drags it, or the selected blocks, to another place; a click on it opens the
  block's menu.
- **Folding sections:** on the page, the arrow after a heading hides what is
  under it, and shows it again. A folded section is moved, copied or deleted as
  one block; finding something in it, or going to it from the outline, unfolds
  it. The document itself doesn't change.
- **Focus and typewriter modes** (View menu), on the page and in the source:
  focus mode dims all but the paragraph you are in, typewriter mode keeps the
  line you type on in the middle of the view.
- **Live preview** with images, checklists, quotes and highlighted text. Click
  the preview to jump to the source, and scrolling stays in sync.
- **Math and diagrams:** formulas (`stem:[]`, `latexmath:[]`, `asciimath:[]`,
  `[stem]` blocks; `$…$` and `$$` blocks in Markdown) are typeset offline, in
  the preview and the PDF, HTML and EPUB exports; DocBook and Word files carry
  the formula's source text. Diagram blocks (`[mermaid]`, `[plantuml]`,
  `[graphviz]`…) stay as code until you choose, under View → Diagrams, to draw
  them with the programs installed on your computer or with a Kroki web
  service, which then receives their source.
- **Outline panel** on the right, as wide as you drag it, to jump between
  sections; it highlights the section the caret is in as you write. **Project
  folders** show a file tree that selects the open document, which refreshes
  itself when files change on disk, with a refresh button too, and a box that
  narrows it by name; the
  folders you expand are kept for the next start.
- **Problems panel:** under the outline, the document's syntax errors and
  warnings with their lines; step through them with `F8` and `Shift+F8`. Click
  one to open it in place: its whole message, what to do about it, Show in
  source and, when the change is certain, a Fix button that makes it in one
  undo step. On the page, a warning mark beside each block with a problem opens
  it, and the cell, row or block it is about gets an amber outline. A funnel
  filters it to errors
  or warnings alone, and the filter is remembered for the next start; the empty
  list says No errors, No warnings or No problems. Its top edge drags to resize
  it, and its height is kept for the next start; right-click a row to copy its
  message or its location. View → Toggle Problems shows or hides it, and the
  palette's Show All Problems, Show Errors Only and Show Warnings Only set the
  filter. It also checks an AsciiDoc document itself: an anchor defined twice, a
  cross-reference to an anchor or a file that is not there, and an image that
  cannot be found.
- **Spelling pane:** under the problems panel, the document's misspelled words
  with their lines, shown by default. View → Spelling Pane shows or hides it,
  its ✕ closes only it, its top edge drags to resize, and its height is kept for the
  next start; click a row, or press `Enter`, to go to the word, or right-click one
  for suggestions, *Add to dictionary* or *Ignore*, or to copy it or its file and
  line. The empty
  list says No spelling errors, or Spelling is off while View → Check spelling
  is off. `F8` and `Shift+F8` walk whichever of the two lists you last used —
  click in one, or move into it with the keyboard — and the status bar shows the
  message or the word they land on.
- **Export** to PDF (portrait or landscape for wide tables), HTML, EPUB,
  DocBook XML, Word (`.docx`) and a linked static website of a whole folder. **Export
  profiles** save one-click export settings. PDFs can be made **accessible**
  (tagged PDF/UA-1, for screen readers) with Export → Accessible PDF.
- **Styles:** load an asciidoctor-pdf theme (`.yml`) once and it styles every
  PDF, HTML and EPUB export and the live preview, title page included. A
  document's own `:pdf-theme:` still wins.
- **Page Preview** shows the document as the exported PDF's pages: title page,
  table of contents, headers and footers. It is read-only: double-click the page to edit.
- **Emoji:** type `:` and the start of a name, as on GitHub (`:smi`), or pick one
  from *Insert → Emoji* in the right-click menu. The character itself goes into
  the document.
- **Completion and smart typing:** in AsciiDoc, macros, attributes and block
  snippets. In Markdown, link targets (files, headings, reference labels), code
  fence languages and block starters. Lists, quotes and code fences continue or
  close on `Enter`. `F1` opens a searchable syntax reference for the file's
  format.
- **Import** Word (`.docx`), Markdown, HTML, PDF and plain text files as
  AsciiDoc. A Word, PDF or HTML file you open or drop on the window opens
  converted; `ascolotl import <file>` converts on the command line.
- **Command palette** (`Ctrl+Shift+P`) to reach every command by name,
  including the problems filters, the spelling pane and switching the sidebar
  between the Files and Outline sections.
- **Find and replace on the page:** `Ctrl+F` and `Ctrl+H` work on the rendered
  text; words are replaced where they are written in the source, their marks kept.
- **Find in Files, Quick Open and Go to Line:** `Ctrl+Shift+F` searches every
  `.adoc`, `.asciidoc`, `.md` and `.markdown` file in the open folder, with match case, whole word and
  regular expression options; `Ctrl+P` opens a file by typing part of its path;
  `Ctrl+G` goes to a line (`12:5` also to its fifth column, `+10` or `-5` from
  the caret's line). Each opens a dialog, and a hit opens the file at its
  line and column. The file tree, Find in Files, Quick Open, the website export
  and `check` skip documents whose names start with a dot, and those in
  dot-folders and in `bin`, `obj`, `node_modules`, `target`, `build`, `dist`,
  `out` and `vendor` folders.
- **Print:** `Ctrl+Alt+P` lays the document out as a PDF and opens it in your
  PDF viewer, ready to print.
- **Tabs and session restore:** reopen a closed tab, and come back to the tab
  you were on, each tab in its view and where it was scrolled. A tab with errors
  or warnings carries a red or amber dot, so a broken document in the background
  shows. Unsaved work is recovered after a crash. Preferences (`Ctrl+,`) can
  also save changed files to disk automatically, every 30 seconds or the interval you choose.
- **Light, dark or system theme**, with zoom for each tab and word wrap for the source.
- **English, French, German, Italian or Spanish** interface, following the system language by
  default (View → Language).

## Install

On Windows, the simplest way is the
[Microsoft Store](https://apps.microsoft.com/detail/9P7D87ZZK47D): it keeps
Ascolotl up to date and registers `.adoc` and `.md` files.

Or download the archive for your system from the
[Releases](https://github.com/sonatique/Ascolotl/releases) page. Each build is
self-contained, so you don't need to install .NET.

| System | Archive |
|---|---|
| Windows (x64) | `Ascolotl-<version>-win-x64.zip` |
| Windows (ARM64) | `Ascolotl-<version>-win-arm64.zip` |
| macOS, Apple Silicon | `Ascolotl-<version>-osx-arm64.tar.gz` |
| macOS, Intel | `Ascolotl-<version>-osx-x64.tar.gz` |
| Linux (x64) | `Ascolotl-<version>-linux-x64.tar.gz` |
| Linux (ARM64) | `Ascolotl-<version>-linux-arm64.tar.gz` |

Each archive holds the app (`Ascolotl.app` on macOS), its license (`LICENSE.txt`) and the licenses
of the components it includes (`THIRD-PARTY-NOTICES.txt`, also under
Help → About → Open-Source Licenses).

The archives don't register file types. To open `.adoc` and `.md` files with a
double-click, use your system's *Open with* once and choose Ascolotl, with
*Always* (Windows) or *Change All* (macOS, in Get Info). The Store version
registers them, and lists Ascolotl under *Open with* for `.pdf`, `.docx` and
`.html` files, which it opens converted.

**Windows:** unzip the archive and run `Ascolotl.exe`. The build is not signed,
so SmartScreen may warn you the first time. Choose *More info*, then *Run anyway*.

**macOS:** unpack the archive and move `Ascolotl.app` to Applications. The
build is not signed or notarized, so clear the quarantine flag once before the
first start:

```bash
tar -xzf Ascolotl-1.0.11-osx-arm64.tar.gz
```

```bash
xattr -dr com.apple.quarantine Ascolotl.app
```

```bash
open Ascolotl.app
```

**Linux:** needs X11, fontconfig and ICU (`libicu`), which standard desktop
distributions include. Unpack the archive and run `./Ascolotl`:

```bash
tar -xzf Ascolotl-1.0.11-linux-x64.tar.gz && ./Ascolotl
```

To add it to your applications menu, with its icon:

```bash
install -Dm755 Ascolotl ~/.local/bin/Ascolotl
install -Dm644 ascolotl.desktop ~/.local/share/applications/ascolotl.desktop
install -Dm644 ascolotl.png ~/.local/share/icons/hicolor/256x256/apps/ascolotl.png
```

To open `.adoc` files with it from your file manager, register the AsciiDoc file type
(Linux has none of its own):

```bash
install -Dm644 ascolotl-mime.xml ~/.local/share/mime/packages/ascolotl.xml
update-mime-database ~/.local/share/mime
update-desktop-database ~/.local/share/applications
```

## Keyboard shortcuts

On a Mac, `Cmd` stands for `Ctrl` in these keys, except in `Ctrl+Tab` and `Ctrl+Space`. Replace is `Cmd+Alt+F` there, not `Cmd+H`.

| Action | Shortcut |
|---|---|
| New / Open / Open folder | `Ctrl+N` / `Ctrl+O` / `Ctrl+Shift+O` |
| Save / Save As / Save All | `Ctrl+S` / `Ctrl+Shift+S` / `Ctrl+Alt+S` |
| Close tab / Reopen closed tab | `Ctrl+W` / `Ctrl+Shift+T` |
| Next / previous tab | `Ctrl+Tab` / `Ctrl+Shift+Tab` |
| Export to PDF | `Ctrl+E` |
| Command palette | `Ctrl+Shift+P` |
| Find in Files / Quick Open / Go to Line | `Ctrl+Shift+F` / `Ctrl+P` / `Ctrl+G` |
| Print / Preferences | `Ctrl+Alt+P` / `Ctrl+,` |
| Apply / cancel an edit in a box of source on the page | `Ctrl+Enter` / `Esc` |
| Completion | `Ctrl+Space` or `Tab` |
| Emoji | `:` and its name, as `:smile:` |
| List item one level in / back, with what is nested in it | `Tab` / `Shift+Tab` |
| Read / WYSIWYG / Split / Source | `Ctrl+1` / `Ctrl+2` / `Ctrl+3` / `Ctrl+4` |
| Syntax reference (AsciiDoc or Markdown) | `F1` |
| Toggle outline | `Ctrl+Shift+L` |
| Focus mode / typewriter mode | `Ctrl+Shift+J` / `Ctrl+Shift+G` |
| Bold / italic / underline / inline code / link (in the source or an open block) | `Ctrl+B` / `Ctrl+I` / `Ctrl+U` / `Ctrl+Shift+C` / `Ctrl+K` |
| Strikethrough / highlight / formula / clear formatting (there too) | `Ctrl+Shift+D` / `Ctrl+Shift+H` / `Ctrl+Shift+M` / `Ctrl+Shift+R` |
| Tick or clear the checkbox on the caret's line (in the source or an open block) | `Ctrl+Shift+X` |
| Paste formatted text (a web page, Word, a spreadsheet) as AsciiDoc / as plain text | `Ctrl+V` / `Ctrl+Shift+V` |
| Zoom in / out / reset | `Ctrl++` / `Ctrl+-` / `Ctrl+0` |
| Move between the source, the page and the sidebar (backwards: `Shift+F6`) | `F6` |
| Next / previous problem or misspelling, in the list last used, with its message in the status bar | `F8` / `Shift+F8` |

On the WYSIWYG page (and the page in Split), one block at a time has the keyboard:

| Action | Keys |
|---|---|
| Previous / next block (below the last one: a new paragraph) | `↑` / `↓` |
| First / last block | `Home` / `End` |
| Edit the block (a table: its first cell) | `Enter` or `F2` |
| Block menu | `Shift+F10` or the Menu key |
| On a heading: fold / unfold its section (with the mouse: the arrow after it) | `←` / `→` |
| Select several blocks / all of them (`Esc`: none; with the mouse: `Shift`+click) | `Shift+↑` / `Shift+↓` / `Ctrl+A` |
| Copy / cut the block or the selected blocks: as source in editors, formatted in Teams, Outlook, Word or a GitHub comment | `Ctrl+C` / `Ctrl+X` |
| Paste text or an image as new blocks after the block | `Ctrl+V` |
| Move the block (or the selected blocks) up / down (with the mouse: drag its handle) | `Ctrl+Shift+↑` / `Ctrl+Shift+↓` |
| Duplicate / delete the block | `Ctrl+Alt+D` / `Delete` |
| New paragraph after the block | `Ctrl+Shift+N` |
| Turn the block into a heading, list, quote, code block… | `Ctrl+/` (where `/` is `Shift+7`: `Ctrl+Shift+7`) |
| Heading level 1 to 6 / back to a paragraph (also in the source) | `Ctrl+Shift+1`…`6` / `Ctrl+Shift+0` |
| Undo / redo (also in the Edit menu; a new paragraph and its text are one step) | `Ctrl+Z` / `Ctrl+Y` or `Ctrl+Shift+Z` |
| Find on the page (next / previous: `Enter` or `F3` / with `Shift`) | `Ctrl+F` |
| Replace on the page (next: `Enter`, all: `Ctrl+Enter`) | `Ctrl+H` |
| Leave the page | `Tab` / `Shift+Tab` |

While a block is open, an arrow that can't move further inside it
opens the block above or below; below the last block, a new paragraph. `Esc` leaves a
text and goes back to moving between blocks; what you typed stays, and a new paragraph
not typed in goes away again. In a paragraph or heading, `Enter` splits it in two at the caret (at its
start or end: a new paragraph above or below); in a paragraph, `Shift+Enter` breaks the line.
`Backspace` at the start of a paragraph joins it to the paragraph or heading above, and makes a heading a paragraph.
In a list, `Enter` starts the next item, and on an empty one leaves the list; `Tab` and `Shift+Tab` move the item
a level in or back, and `Backspace` at its start moves it back, then out of the list.
`Ctrl+A` selects the open block's text, then (in a table cell) its table, then every block.

In a table cell, `Tab` and `Shift+Tab` go to the next and previous cell, and the arrows
go on to the cell beside, above or below once they can't move further inside the cell,
`↑` and `↓` keeping to the column across merged cells. Past the
first or last cell they leave the table. `Ctrl+Enter` adds a row below the cell.

## Screen readers

On Windows (Narrator, NVDA) and macOS (VoiceOver), screen readers can read the
menus, dialogs, tabs and the WYSIWYG page. On the page, the block with the
keyboard is read out with its text; headings give their level and images their
alt text. The source editor gives them its whole text at once, not line by line. On Linux, the UI toolkit Ascolotl uses
(Avalonia 11) has no screen-reader support yet.

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet build Ascolotl.slnx
```

```bash
dotnet test Ascolotl.slnx
```

```bash
dotnet run --project src/Ascolotl.App
```

The command-line tool exports, checks, watches and serves a document or a
folder without a window:

```bash
dotnet run --project src/Ascolotl.Cli -- export guide.adoc --format pdf
dotnet run --project src/Ascolotl.Cli -- check docs --strict
dotnet run --project src/Ascolotl.Cli -- watch guide.adoc --format html
dotnet run --project src/Ascolotl.Cli -- serve guide.adoc --port 8080
```

`export` and `watch` take `--format` (`pdf`, `pdf-landscape`, `html`, `epub`,
`docbook` or `docx`; PDF when left out), `--out` or `-o` (by default beside the
document, with the format's extension) and `--theme <theme.yml>`. `serve`
listens on 127.0.0.1 only, on port 8080 unless `--port` says otherwise, and
renders the document again on each request. It gives the page the images and
style sheets of the document's folder, never a hidden one, one outside the
folder or one reached through a link, and answers 403 to a request that names a host other than 127.0.0.1 or localhost.

`check` exits 1 on an error, and on a warning too with `--strict`; the document
checks (a broken cross-reference, a missing image) report warnings, so they
fail it only with `--strict`. A failed export exits 1; a missing file or a
wrong argument, such as a port that is not a number, exits 2. Every command
takes `--quiet`, `--project <folder>` (the folder includes may reach across)
and `--help`; `export` and `check` take `--json`, and `--version` prints the
version.
Until the tool is on NuGet, build it from source, or install the package that
`publish.ps1` packs:

```bash
dotnet tool install --global Ascolotl.Cli --add-source ./publish/tool
ascolotl --version
```

To make release builds, run `publish.ps1` in PowerShell. It runs the tests first,
then publishes one self-contained, trimmed executable per runtime to
`publish/<runtime>/` and the release archives to `publish/dist/`:

```powershell
.\publish.ps1                     # win, osx and linux, each x64 and arm64
.\publish.ps1 -Runtime win-x64    # a single runtime
```

## Project layout

| Path | Contents |
|---|---|
| `src/Ascolotl.App` | Avalonia desktop app: windows, views, dialogs and file pickers |
| `src/Ascolotl.Core` | View models, editing logic (formatting, tables, completion), document model and the AsciiDoc and Markdown parsing |
| `src/Ascolotl.Infrastructure` | Settings, session, crash-recovery storage and the log |
| `src/Ascolotl.Cli` | Command-line export, import, check, watch and preview server |
| `src/Ascolotl.Export` | PDF, HTML, EPUB, DocBook, Word and website export; Word, Markdown, HTML and PDF import |
| `tests/Ascolotl.Tests.Unit` | Unit tests |
| `docs/manual` | The user manual, one file per interface language; the app carries it |
| `example-documents/` | Sample AsciiDoc files for manual testing |

Ascolotl is built on [Avalonia](https://avaloniaui.net/),
[AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) and
[AdocNet](https://github.com/sonatique/Adoc.Net), a managed AsciiDoc (and
Markdown) parser and renderer.

## Privacy

This program will not transfer any information to other networked
systems unless specifically requested by the user or the person installing or
operating it, with one exception: the GitHub builds ask GitHub at most once a
day whether a newer release is out. That request is anonymous; GitHub sees the
IP address and the user agent `Ascolotl/<version>`. The "Check GitHub for new
versions" switch in the About box turns it off. The Microsoft Store build never
checks: the Store updates it.

## License

Copyright (C) 2026 Sylvain Fasel

Ascolotl is free software, licensed under the
[GNU General Public License v3.0](LICENSE).
