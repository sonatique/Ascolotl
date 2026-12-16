# Markdown Syntax Examples

Each section below shows one kind of Markdown construct.
Read the source on the left and the page on the right: they scroll together.
Change anything you like to see what it does.
Your changes are forgotten when you close this tab; *File → Save As* keeps a copy.

## Paragraphs and line breaks

A paragraph is lines of text with a blank line before and after.
Lines that follow each other join into one paragraph,
however the source breaks them.

A backslash at the end of a line\
keeps the line break on the page.

## Text formatting

This is **bold**, this is *italic*, and this is `monospace`.
They combine: ***bold italic***, and ~~struck through~~.

A backslash shows a mark as itself: \*not italic\*.

## Headings

A heading starts with number signs, one per level.
The title above has one; this section has two.

### A level 3 heading

#### A level 4 heading

## Lists

- An item of an unordered list
- Another item
  - A nested item, indented
    - Deeper still

1. The first step
2. The second step
   1. A sub-step
3. The third step

- [x] A task that is done
- [ ] A task still to do

1. A list item can hold more than one paragraph.

   An indented paragraph after a blank line belongs to the item.
2. The list goes on.

## Links

A web address in angle brackets becomes a link: <https://commonmark.org>.
Give it your own text: [the CommonMark guide](https://commonmark.org/help/ "A title shown on hover").
A reference link keeps long addresses out of the text: [the GitHub flavour][gfm].

[gfm]: https://github.github.com/gfm/

A heading is a target too: [go to the tables](#tables).

## Images

![A sun over hills and water](syntax-examples.png "A block image")

The text in brackets describes the picture for those who can't see it.
The path is relative to the document's folder.

## Quotes

> A quote is a paragraph whose lines start with a greater-than sign.
>
> > Quotes nest, too.

## Notes

> [!NOTE]
> A note is a quote whose first line is this label.

> [!TIP]
> The other labels are `[!TIP]`, `[!IMPORTANT]`, `[!WARNING]` and `[!CAUTION]`.

## Code

Inline code goes between backticks: `git status`.

A fenced block names its language for highlighting:

```csharp
public static int Add(int a, int b)
{
    return a + b;
}
```

    A block indented by four spaces is code too,
    without highlighting.

## Tables

| Fruit  | Colour | Price |
| :----- | :----: | ----: |
| Apple  | Red    |  1.20 |
| Banana | Yellow |  0.50 |
| Grape  | Green  |  2.80 |

The colons in the line under the header align each column: left, centred, right.

## Footnotes

A sentence can carry a footnote.[^1]

[^1]: The footnote's text appears at the end of the document.

## Math

Inline math: $\sqrt{a^2 + b^2}$.

$$
\sum_{k=1}^{n} k = \frac{n(n+1)}{2}
$$

## Front matter

A document can start with front matter, between two lines of three dashes, to set its title, author, date and spelling language:

```yaml
---
title: My Document
author: Ada Lovelace
lang: en
---
```

## Breaks

Three dashes, alone between blank lines, draw a line across the page:

---

That's the tour. The syntax reference (F1) lists every construct, and inserts any of them at the caret.
