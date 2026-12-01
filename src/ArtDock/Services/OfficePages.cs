using System.Globalization;
using System.IO;
using System.Text;
using System.IO.Compression;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace ArtDock.Services;

/// <summary>
/// The first page of an Office document with no preview saved in it, drawn from the document
/// itself — a Word document's first page, an Excel workbook's first sheet, a PowerPoint
/// presentation's first slide — and a text file's, from its lines: the text as grey bars
/// rather than letters.
/// </summary>
/// <remarks>
/// <para>
/// Unreadable on purpose: on the dock a page is a few dozen pixels tall, where letters would be
/// noise, and laying text out as Word does would take Word. What is kept is the page's shape —
/// where its headings, paragraphs, lists, tables and pictures are, how long its lines run, which
/// side they start from in a right-to-left language — which is what tells one document from
/// another at a glance, as a page seen across a room does.
/// </para>
/// <para>
/// Read with a streaming reader, and only as far as the page goes: a long document or a large
/// sheet costs no more than its first page. On the thread thumbnails are made on, never the
/// dock's (<see cref="DrawnThumbnails"/>).
/// </para>
/// </remarks>
internal static class OfficePages
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace WordDrawing = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Slide = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace Drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Relationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>An A4 page's height to its width.</summary>
    private const double PageRatio = 1.4142;

    /// <summary>How wide Word's text column is, in EMUs: six inches, near enough for A4 and Letter.</summary>
    private const double TextColumnEmu = 6 * 914400;

    private static readonly Brush Paper = Frozen(Colors.White);
    private static readonly Brush Body = Frozen(Color.FromRgb(0xA9, 0xAF, 0xB6));
    private static readonly Brush Strong = Frozen(Color.FromRgb(0x5E, 0x64, 0x6B));
    private static readonly Brush Light = Frozen(Color.FromRgb(0xC6, 0xCB, 0xD1));
    private static readonly Brush Picture = Frozen(Color.FromRgb(0xE2, 0xE5, 0xE9));
    private static readonly Pen Edge = FrozenPen(Color.FromRgb(0xD3, 0xD7, 0xDC), 1);
    private static readonly Pen Grid = FrozenPen(Color.FromRgb(0xE3, 0xE6, 0xEA), 0.6);

    /// <summary>
    /// The first page of the Office document a package holds — Word's, Excel's or PowerPoint's,
    /// told by its parts — its longer side <paramref name="longest"/>; null for any other package.
    /// </summary>
    public static ImageSource? Draw(IReadOnlyDictionary<string, ZipArchiveEntry> entries, int longest)
    {
        if (entries.TryGetValue("word/document.xml", out var document))
        {
            return WordPage(entries, document, longest);
        }

        if (entries.TryGetValue("xl/workbook.xml", out var workbook))
        {
            return ExcelSheet(entries, workbook, longest);
        }

        if (entries.TryGetValue("ppt/presentation.xml", out var presentation))
        {
            return PowerPointSlide(entries, presentation, longest);
        }

        return null;
    }

    // ---- Word ------------------------------------------------------------------------------

    /// <summary>How a kind of paragraph is drawn: its bars' thickness, the step to the next line, how many letters fill a line, and its colour.</summary>
    private sealed record Look(double Thickness, double Pitch, double LettersPerLine, Brush Brush);

    /// <summary>Lays out a Word document's first page from its body, block by block, until the page is full.</summary>
    private static ImageSource WordPage(IReadOnlyDictionary<string, ZipArchiveEntry> entries, ZipArchiveEntry document, int longest)
    {
        double height = longest, width = Math.Round(longest / PageRatio);
        var margin = width * 0.12;
        var column = width - (2 * margin);
        var bottom = height - margin;

        var body = new Look(height * 0.0115, height * 0.027, 78, Body);
        var title = new Look(height * 0.026, height * 0.055, 36, Strong);
        var heading = new Look(height * 0.018, height * 0.042, 50, Strong);
        var subheading = new Look(height * 0.0135, height * 0.032, 64, Strong);
        var styles = WordStyles.Read(entries);

        return Render(width, height, context =>
        {
            var y = margin;
            var rightToLeft = false;

            foreach (var block in Blocks(document, W + "body"))
            {
                if (y >= bottom)
                {
                    break;
                }

                if (block.Name == W + "p")
                {
                    y = WordParagraph(context, block, styles, (body, title, heading, subheading), margin, column, y, bottom, ref rightToLeft);
                }
                else if (block.Name == W + "tbl")
                {
                    y = WordTable(context, block, body, margin, column, y, bottom, rightToLeft);
                }
            }
        });
    }

    /// <summary>Draws one paragraph — or the picture it holds — and says where the next one starts.</summary>
    private static double WordParagraph(
        DrawingContext context, XElement paragraph, WordStyles styles,
        (Look Body, Look Title, Look Heading, Look Subheading) looks,
        double left, double column, double y, double bottom, ref bool rightToLeft)
    {
        var properties = paragraph.Element(W + "pPr");
        var style = properties?.Element(W + "pStyle")?.Attribute(W + "val")?.Value ?? styles.DefaultParagraph;
        var level = styles.LevelOf(style);
        var runs = paragraph.Descendants(W + "r").ToList();

        // Its own setting, else its style's, else the document's — and for a paragraph that says
        // nothing anywhere, its text: runs all marked right-to-left.
        var bidi = On(properties?.Element(W + "bidi"))
                   ?? styles.BidiOf(style)
                   ?? (runs.Count > 0 && runs.All(run => On(run.Element(W + "rPr")?.Element(W + "rtl")) == true));
        rightToLeft |= bidi;

        var letters = runs.Sum(run => run.Elements(W + "t").Sum(t => t.Value.Length) + (run.Elements(W + "tab").Count() * 4));
        var allBold = runs.Count > 0 && runs.All(run => run.Element(W + "rPr")?.Element(W + "b") is { } bold
                                                      && bold.Attribute(W + "val")?.Value is not ("0" or "false"));

        var look = level switch
        {
            1 => looks.Title,
            2 => looks.Heading,
            3 => looks.Subheading,
            _ => allBold && letters < 70 ? looks.Body with { Brush = Strong } : looks.Body
        };

        // A picture in the paragraph, as its box.
        foreach (var extent in paragraph.Descendants(WordDrawing + "extent"))
        {
            if (Emu(extent, "cx") is { } cx && Emu(extent, "cy") is { } cy && cx > 0)
            {
                var boxWidth = Math.Min(column, cx / TextColumnEmu * column);
                var boxHeight = Math.Min(bottom - y, boxWidth * cy / cx);
                var x = Aligned(properties, bidi, left, column, boxWidth, out _);
                context.DrawRoundedRectangle(Picture, null, new Rect(x, y, boxWidth, Math.Max(0, boxHeight)), 1, 1);
                y += boxHeight + looks.Body.Pitch;
            }
        }

        if (letters == 0)
        {
            return y + (look.Pitch * 0.8);
        }

        // A list item: its bullet, and the text in from it.
        var indent = 0.0;
        if (properties?.Element(W + "numPr") is not null)
        {
            indent = column * 0.06;
            var dot = look.Thickness * 1.1;
            var dotX = bidi ? left + column - dot : left;
            context.DrawEllipse(look.Brush, null, new Point(dotX + (dot / 2), y + (look.Thickness / 2)), dot / 2, dot / 2);
        }

        var lineColumn = column - indent;
        var lineLeft = bidi ? left : left + indent;
        var lines = (int)Math.Ceiling(letters / look.LettersPerLine);
        for (var line = 0; line < lines && y < bottom; line++)
        {
            var last = line == lines - 1;
            var share = last ? Math.Max(0.12, (letters - (line * look.LettersPerLine)) / look.LettersPerLine) : 1;
            var lineWidth = lineColumn * Math.Min(1, share);
            var x = Aligned(properties, bidi, lineLeft, lineColumn, lineWidth, out var justified);

            // Ragged as text is, unless justified: a full line ends a little short now and then.
            if (!last && !justified)
            {
                lineWidth *= 0.93 + (0.07 * Wobble(letters + line));
                x = Aligned(properties, bidi, lineLeft, lineColumn, lineWidth, out _);
            }

            context.DrawRoundedRectangle(look.Brush, null, new Rect(x, y, lineWidth, look.Thickness), look.Thickness / 2, look.Thickness / 2);
            y += look.Pitch;
        }

        return y + (look.Pitch * 0.45);
    }

    /// <summary>A table, row by row, as a grid with a bar in each cell that holds text.</summary>
    private static double WordTable(DrawingContext context, XElement table, Look body, double left, double column, double y, double bottom, bool rightToLeft)
    {
        var mirrored = rightToLeft || table.Element(W + "tblPr")?.Element(W + "bidiVisual") is not null;
        var rowHeight = body.Pitch * 1.7;

        foreach (var row in table.Elements(W + "tr"))
        {
            if (y + rowHeight > bottom)
            {
                break;
            }

            var cells = row.Elements(W + "tc").ToList();
            if (cells.Count == 0)
            {
                continue;
            }

            var cellWidth = column / cells.Count;
            for (var i = 0; i < cells.Count; i++)
            {
                var cellLeft = mirrored ? left + column - ((i + 1) * cellWidth) : left + (i * cellWidth);
                context.DrawRectangle(null, Grid, new Rect(cellLeft, y, cellWidth, rowHeight));

                var letters = cells[i].Descendants(W + "t").Sum(t => t.Value.Length);
                if (letters > 0)
                {
                    var pad = cellWidth * 0.12;
                    var barWidth = Math.Min(cellWidth - (2 * pad), letters * (column / body.LettersPerLine));
                    var barX = mirrored ? cellLeft + cellWidth - pad - barWidth : cellLeft + pad;
                    context.DrawRoundedRectangle(body.Brush, null, new Rect(barX, y + ((rowHeight - body.Thickness) / 2), barWidth, body.Thickness), body.Thickness / 2, body.Thickness / 2);
                }
            }

            y += rowHeight;
        }

        return y + body.Pitch;
    }

    /// <summary>
    /// Where a line starts across the column, by the paragraph's alignment — Word's "left" and
    /// "right" are its start and end in a right-to-left paragraph — and whether it is justified.
    /// </summary>
    private static double Aligned(XElement? properties, bool bidi, double left, double column, double width, out bool justified)
    {
        var alignment = properties?.Element(W + "jc")?.Attribute(W + "val")?.Value;
        justified = alignment is "both" or "distribute";
        var toEnd = alignment is "right" or "end";
        var atRight = bidi ? !toEnd && alignment is not "center" : toEnd;
        return alignment == "center" ? left + ((column - width) / 2)
            : atRight ? left + column - width
            : left;
    }

    /// <summary>A Word on-off property: true or false where it is set, null where it is not.</summary>
    private static bool? On(XElement? property) =>
        property is null ? null : property.Attribute(W + "val")?.Value is not ("0" or "false" or "off");

    /// <summary>
    /// What a document's styles say about its paragraphs: which are headings, and at what level —
    /// read by their names, since a document in another language gives them other ids (a Hebrew
    /// one calls Heading 1 "1") — and which run right to left, as a Hebrew document's Normal
    /// style does rather than each paragraph.
    /// </summary>
    private sealed class WordStyles
    {
        private readonly Dictionary<string, (int Level, bool? Bidi, string? BasedOn)> _styles = new(StringComparer.OrdinalIgnoreCase);
        private bool? _defaultBidi;

        /// <summary>The style a paragraph naming none has: the default paragraph style.</summary>
        public string? DefaultParagraph { get; private set; }

        public static WordStyles Read(IReadOnlyDictionary<string, ZipArchiveEntry> entries)
        {
            var styles = new WordStyles();
            styles._styles["Title"] = (1, null, null);
            styles._styles["Heading1"] = (2, null, null);
            styles._styles["Heading2"] = (3, null, null);
            styles._styles["Heading3"] = (3, null, null);

            if (!entries.TryGetValue("word/styles.xml", out var part))
            {
                return styles;
            }

            XElement? root;
            using (var stream = part.Open())
            {
                root = XDocument.Load(stream).Root;
            }

            styles._defaultBidi = On(root?.Element(W + "docDefaults")?.Element(W + "pPrDefault")?.Element(W + "pPr")?.Element(W + "bidi"));

            foreach (var style in root?.Elements(W + "style") ?? [])
            {
                if (style.Attribute(W + "type")?.Value is not ("paragraph" or null) || style.Attribute(W + "styleId")?.Value is not { } id)
                {
                    continue;
                }

                var name = style.Element(W + "name")?.Attribute(W + "val")?.Value?.ToLowerInvariant();
                var level = name switch
                {
                    "title" => 1,
                    "heading 1" => 2,
                    "heading 2" or "heading 3" => 3,
                    _ => 0
                };

                styles._styles[id] = (level, On(style.Element(W + "pPr")?.Element(W + "bidi")), style.Element(W + "basedOn")?.Attribute(W + "val")?.Value);
                if (style.Attribute(W + "default")?.Value is "1" or "true")
                {
                    styles.DefaultParagraph = id;
                }
            }

            return styles;
        }

        /// <summary>A style's heading level, 0 for none.</summary>
        public int LevelOf(string? id) => id is not null && _styles.TryGetValue(id, out var style) ? style.Level : 0;

        /// <summary>Whether a style runs right to left, by itself or the styles it is based on, else the document's default; null where nothing says.</summary>
        public bool? BidiOf(string? id)
        {
            for (var hops = 0; id is not null && hops < 8 && _styles.TryGetValue(id, out var style); hops++)
            {
                if (style.Bidi is { } bidi)
                {
                    return bidi;
                }

                id = style.BasedOn;
            }

            return _defaultBidi;
        }
    }

    // ---- Excel -----------------------------------------------------------------------------

    /// <summary>
    /// The first sheet's top-left corner as a page of grid: its columns as wide as saved, and a
    /// bar in each cell that holds something — text from the cell's start, a number from its end.
    /// </summary>
    private static ImageSource ExcelSheet(IReadOnlyDictionary<string, ZipArchiveEntry> entries, ZipArchiveEntry workbook, int longest)
    {
        double width = longest, height = Math.Round(longest / PageRatio);
        var rowHeight = height * 0.052;
        var defaultColumn = rowHeight * 3.2;
        var rows = (int)Math.Ceiling(height / rowHeight);

        var sheet = FirstPart(entries, workbook, Sheet + "sheets", Sheet + "sheet", "xl/", "xl/_rels/workbook.xml.rels")
                    ?? (entries.TryGetValue("xl/worksheets/sheet1.xml", out var first) ? first : null);
        var strings = SharedStringLengths(entries);

        var rightToLeft = false;
        var widths = new Dictionary<int, double>();
        var cells = new List<(int Row, int Column, int Letters, bool Number)>();

        if (sheet is not null)
        {
            foreach (var block in Blocks(sheet, null, stopAt: Sheet + "sheetData"))
            {
                if (block.Name == Sheet + "sheetViews")
                {
                    rightToLeft = block.Elements(Sheet + "sheetView").Any(view => view.Attribute("rightToLeft")?.Value is "1" or "true");
                }
                else if (block.Name == Sheet + "cols")
                {
                    foreach (var col in block.Elements(Sheet + "col"))
                    {
                        if (int.TryParse(col.Attribute("min")?.Value, out var min) && int.TryParse(col.Attribute("max")?.Value, out var max)
                            && double.TryParse(col.Attribute("width")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var chars))
                        {
                            for (var c = min; c <= Math.Min(max, 64); c++)
                            {
                                widths[c] = col.Attribute("hidden")?.Value is "1" or "true" ? 0 : defaultColumn * chars / 8.43;
                            }
                        }
                    }
                }
            }

            // Row by row, and no further than the page: a sheet's cells can run to millions.
            foreach (var row in Blocks(sheet, Sheet + "sheetData"))
            {
                if (row.Name != Sheet + "row")
                {
                    continue;
                }

                if (int.TryParse(row.Attribute("r")?.Value, out var number) && number > rows)
                {
                    break;
                }

                foreach (var cell in row.Elements(Sheet + "c"))
                {
                    if (CellAt(cell.Attribute("r")?.Value) is not { } at || at.Row > rows)
                    {
                        continue;
                    }

                    var type = cell.Attribute("t")?.Value;
                    var value = cell.Element(Sheet + "v")?.Value;
                    var letters = type switch
                    {
                        "s" when int.TryParse(value, out var index) && index >= 0 && index < strings.Count => strings[index],
                        "inlineStr" => cell.Descendants(Sheet + "t").Sum(t => t.Value.Length),
                        _ => value?.Length ?? 0
                    };

                    if (letters > 0)
                    {
                        cells.Add((at.Row, at.Column, letters, type is null or "n"));
                    }
                }
            }
        }

        // Where each column starts, left to right as stored, until the page is full.
        var starts = new List<(double Left, double Width)>();
        var across = 0.0;
        for (var c = 1; across < width && c <= 64; c++)
        {
            var columnWidth = widths.TryGetValue(c, out var saved) ? saved : defaultColumn;
            starts.Add((across, columnWidth));
            across += columnWidth;
        }

        double Mirror(double x, double w) => rightToLeft ? width - x - w : x;

        return Render(width, height, context =>
        {
            for (var r = 0; r <= rows; r++)
            {
                context.DrawLine(Grid, new Point(0, r * rowHeight), new Point(width, r * rowHeight));
            }

            foreach (var (left, columnWidth) in starts)
            {
                var x = Mirror(left, columnWidth);
                context.DrawLine(Grid, new Point(x, 0), new Point(x, height));
            }

            var thickness = rowHeight * 0.32;
            var letterWidth = rowHeight * 0.38;
            foreach (var (row, col, letters, number) in cells)
            {
                if (col > starts.Count || starts[col - 1].Width <= 0)
                {
                    continue;
                }

                var (left, columnWidth) = starts[col - 1];
                var pad = Math.Min(columnWidth * 0.1, rowHeight * 0.3);
                var barWidth = Math.Min(columnWidth - (2 * pad), letters * letterWidth);
                var fromEnd = number != rightToLeft;
                var cellX = Mirror(left, columnWidth);
                var barX = fromEnd ? cellX + columnWidth - pad - barWidth : cellX + pad;
                var top = ((row - 1) * rowHeight) + ((rowHeight - thickness) / 2);
                context.DrawRoundedRectangle(number ? Light : Body, null, new Rect(barX, top, Math.Max(0, barWidth), thickness), thickness / 2, thickness / 2);
            }
        });
    }

    /// <summary>The length of each shared string, in order, as far as a page could use: a sheet's text is kept there.</summary>
    private static List<int> SharedStringLengths(IReadOnlyDictionary<string, ZipArchiveEntry> entries)
    {
        var lengths = new List<int>();
        if (!entries.TryGetValue("xl/sharedStrings.xml", out var shared))
        {
            return lengths;
        }

        foreach (var item in Blocks(shared, null))
        {
            if (item.Name == Sheet + "si")
            {
                lengths.Add(item.Descendants(Sheet + "t").Sum(t => t.Value.Length));
                if (lengths.Count >= 20000)
                {
                    break;
                }
            }
        }

        return lengths;
    }

    /// <summary>A cell reference's row and column, from 1: "B3" is row 3, column 2.</summary>
    private static (int Row, int Column)? CellAt(string? reference)
    {
        if (reference is not { Length: > 1 })
        {
            return null;
        }

        var column = 0;
        var i = 0;
        for (; i < reference.Length && char.IsAsciiLetter(reference[i]); i++)
        {
            column = (column * 26) + (char.ToUpperInvariant(reference[i]) - 'A' + 1);
        }

        return column > 0 && int.TryParse(reference.AsSpan(i), out var row) ? (row, column) : null;
    }

    // ---- PowerPoint ------------------------------------------------------------------------

    /// <summary>
    /// The first slide, in its own shape: each text box's text as bars where the box sits, each
    /// picture as its box, and each shape filled with a colour of its own in that colour.
    /// </summary>
    private static ImageSource PowerPointSlide(IReadOnlyDictionary<string, ZipArchiveEntry> entries, ZipArchiveEntry presentation, int longest)
    {
        XElement? root;
        using (var stream = presentation.Open())
        {
            root = XDocument.Load(stream).Root;
        }

        var size = root?.Element(Slide + "sldSz");
        var slideWidth = Emu(size, "cx") ?? 12192000;
        var slideHeight = Emu(size, "cy") ?? 6858000;
        double width = longest, height = Math.Round(longest * slideHeight / slideWidth);
        var scale = width / slideWidth;

        var slide = FirstPart(entries, presentation, Slide + "sldIdLst", Slide + "sldId", "ppt/", "ppt/_rels/presentation.xml.rels")
                    ?? (entries.TryGetValue("ppt/slides/slide1.xml", out var first) ? first : null);

        XElement? tree = null;
        if (slide is not null)
        {
            using var stream = slide.Open();
            tree = XDocument.Load(stream).Root?.Element(Slide + "cSld")?.Element(Slide + "spTree");
        }

        return Render(width, height, context =>
        {
            foreach (var shape in tree?.Descendants() ?? [])
            {
                if (shape.Name != Slide + "sp" && shape.Name != Slide + "pic")
                {
                    continue;
                }

                var placeholder = shape.Descendants(Slide + "ph").FirstOrDefault()?.Attribute("type")?.Value;
                var isTitle = placeholder is "title" or "ctrTitle";
                var box = ShapeBox(shape, scale) ?? (isTitle
                    ? new Rect(width * 0.08, height * 0.1, width * 0.84, height * 0.2)
                    : new Rect(width * 0.08, height * 0.34, width * 0.84, height * 0.56));

                if (shape.Name == Slide + "pic")
                {
                    context.DrawRoundedRectangle(Picture, null, box, 1, 1);
                    continue;
                }

                var fill = shape.Element(Slide + "spPr")?.Element(Drawing + "solidFill")?.Element(Drawing + "srgbClr")?.Attribute("val")?.Value;
                if (fill is { Length: 6 } && uint.TryParse(fill, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
                {
                    context.DrawRectangle(Frozen(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)), null, box);
                }

                SlideText(context, shape, box, height, isTitle);
            }
        });
    }

    /// <summary>A text box's paragraphs as bars down the box, a title's thicker and darker.</summary>
    private static void SlideText(DrawingContext context, XElement shape, Rect box, double slideHeight, bool isTitle)
    {
        var thickness = slideHeight * (isTitle ? 0.055 : 0.028);
        var pitch = thickness * (isTitle ? 1.7 : 2.1);
        var letterWidth = thickness * 0.55;
        var brush = isTitle ? Strong : Body;
        var y = box.Top + (thickness * 0.4);

        foreach (var paragraph in shape.Descendants(Drawing + "p"))
        {
            if (y + thickness > box.Bottom + (pitch * 0.5))
            {
                break;
            }

            var letters = paragraph.Descendants(Drawing + "t").Sum(t => t.Value.Length);
            if (letters == 0)
            {
                y += pitch * 0.6;
                continue;
            }

            var properties = paragraph.Element(Drawing + "pPr");
            var alignment = properties?.Attribute("algn")?.Value;
            var rightToLeft = properties?.Attribute("rtl")?.Value is "1" or "true";
            var perLine = Math.Max(1, box.Width / letterWidth);
            var lines = (int)Math.Ceiling(letters / perLine);

            for (var line = 0; line < lines && y + thickness <= box.Bottom + (pitch * 0.5); line++)
            {
                var share = line == lines - 1 ? Math.Max(0.12, (letters - (line * perLine)) / perLine) : 1;
                var lineWidth = box.Width * Math.Min(1, share);
                var x = alignment == "ctr" ? box.Left + ((box.Width - lineWidth) / 2)
                    : (alignment == "r") != rightToLeft ? box.Right - lineWidth
                    : box.Left;
                context.DrawRoundedRectangle(brush, null, new Rect(x, y, lineWidth, thickness), thickness / 2, thickness / 2);
                y += pitch;
            }

            y += pitch * 0.3;
        }
    }

    /// <summary>Where a shape sits on the slide, from its own offset and size; null for one that takes its place from the layout.</summary>
    private static Rect? ShapeBox(XElement shape, double scale)
    {
        var transform = shape.Element(Slide + "spPr")?.Element(Drawing + "xfrm");
        var offset = transform?.Element(Drawing + "off");
        var extent = transform?.Element(Drawing + "ext");
        return Emu(offset, "x") is { } x && Emu(offset, "y") is { } y && Emu(extent, "cx") is { } cx && Emu(extent, "cy") is { } cy
            ? new Rect(x * scale, y * scale, cx * scale, cy * scale)
            : null;
    }

    // ---- Plain text ------------------------------------------------------------------------

    /// <summary>How much of a text file is read: more than a page holds, however long its lines.</summary>
    private const int TextLimit = 64 * 1024;

    /// <summary>How many letters fill a line of a text page: a monospaced editor's width.</summary>
    private const double TextLettersPerLine = 72;

    /// <summary>How UTF-16 marks itself at a file's start, little-end first and big.</summary>
    private static ReadOnlySpan<byte> Utf16Little => [0xFF, 0xFE];

    private static ReadOnlySpan<byte> Utf16Big => [0xFE, 0xFF];

    /// <summary>UTF-8's byte order mark.</summary>
    private static ReadOnlySpan<byte> Utf8Mark => [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// A text file's first page — notes, Markdown, code, a log, data — drawn from its lines: each
    /// a grey bar at its own indent and as long as it runs, a long one wrapped as prose is, a
    /// blank one a gap. So code reads as code and prose as paragraphs, as in an editor seen
    /// across a room; a line in Hebrew or Arabic starts from the right, and a Markdown heading is
    /// drawn darker.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="longest">The page's longer side.</param>
    /// <param name="markdown">Whether lines starting with <c>#</c> are headings.</param>
    public static ImageSource TextPage(string path, int longest, bool markdown)
    {
        var text = ReadText(path);

        double height = longest, width = Math.Round(longest / PageRatio);
        var margin = width * 0.1;
        var column = width - (2 * margin);
        var bottom = height - margin;
        var letter = column / TextLettersPerLine;
        var thickness = height * 0.0095;
        var pitch = height * 0.021;

        return Render(width, height, context =>
        {
            var y = margin;
            foreach (var raw in text.Split('\n'))
            {
                if (y >= bottom)
                {
                    break;
                }

                var line = raw.TrimEnd('\r').Replace("\t", "    ");
                var content = line.TrimStart();
                if (content.Length == 0)
                {
                    y += pitch;
                    continue;
                }

                var heading = markdown && content.StartsWith('#');
                var brush = heading ? Strong : Body;
                var barThickness = heading ? thickness * 1.5 : thickness;
                var indent = Math.Min(line.Length - content.Length, TextLettersPerLine * 0.6) * letter;
                var rightToLeft = StartsRightToLeft(content);

                // Wrapped as an editor wraps prose: whole lines at the column, the rest after.
                var room = column - indent;
                var letters = content.Length * letter;
                while (letters > 0 && y < bottom)
                {
                    var run = Math.Min(letters, room);
                    var x = rightToLeft ? margin + column - indent - run : margin + indent;
                    context.DrawRoundedRectangle(brush, null, new Rect(x, y, run, barThickness), barThickness / 2, barThickness / 2);
                    letters -= run;
                    y += heading ? pitch * 1.3 : pitch;
                }
            }
        });
    }

    /// <summary>
    /// The start of a text file as text: by its byte order mark if it has one, else as UTF-8 if it
    /// reads as UTF-8, else byte for byte — enough to measure lines by, in any encoding.
    /// </summary>
    private static string ReadText(string path)
    {
        var bytes = new byte[TextLimit];
        int read;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            read = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        }

        var span = bytes.AsSpan(0, read);
        if (span.StartsWith(Utf16Little))
        {
            return Encoding.Unicode.GetString(span[2..]);
        }

        if (span.StartsWith(Utf16Big))
        {
            return Encoding.BigEndianUnicode.GetString(span[2..]);
        }

        if (span.StartsWith(Utf8Mark))
        {
            span = span[3..];
        }

        // Where the read stopped short of the file's end it may have cut a character, which is no
        // sign of another encoding: what is checked ends before the cut one's first byte.
        if (read == TextLimit)
        {
            var end = span.Length;
            for (var back = 1; back <= 4 && back <= span.Length; back++)
            {
                if ((span[^back] & 0xC0) != 0x80)
                {
                    end = span.Length - back;
                    break;
                }
            }

            span = span[..end];
        }

        return System.Text.Unicode.Utf8.IsValid(span) ? Encoding.UTF8.GetString(span) : Encoding.Latin1.GetString(span);
    }

    /// <summary>Whether a line's first letter is in a script written right to left: Hebrew, Arabic and those near them.</summary>
    private static bool StartsRightToLeft(string line)
    {
        foreach (var c in line)
        {
            if (c is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﷿' or >= 'ﹰ' and <= '﻿')
            {
                return true;
            }

            if (char.IsLetter(c))
            {
                return false;
            }
        }

        return false;
    }

    // ---- Shared ----------------------------------------------------------------------------

    /// <summary>
    /// The part a list in a document's main part names first — a workbook's first sheet, a
    /// presentation's first slide — by its relationship id, resolved through the part's relationships.
    /// </summary>
    private static ZipArchiveEntry? FirstPart(
        IReadOnlyDictionary<string, ZipArchiveEntry> entries, ZipArchiveEntry main, XName list, XName item, string folder, string relationships)
    {
        string? id;
        using (var stream = main.Open())
        {
            id = XDocument.Load(stream).Root?.Element(list)?.Element(item)?.Attribute(Relationship + "id")?.Value;
        }

        if (id is null || !entries.TryGetValue(relationships, out var rels))
        {
            return null;
        }

        string? target;
        using (var stream = rels.Open())
        {
            target = XDocument.Load(stream).Root?
                .Elements(PackageRelationships + "Relationship")
                .FirstOrDefault(relationship => relationship.Attribute("Id")?.Value == id)?
                .Attribute("Target")?.Value;
        }

        if (target is null)
        {
            return null;
        }

        var path = target.StartsWith('/') ? target.TrimStart('/') : folder + target;
        return entries.TryGetValue(path, out var part) ? part : null;
    }

    /// <summary>
    /// The children of a part's root — or of the element named <paramref name="container"/>
    /// under it — one at a time, read as they are asked for, so a part is read no further
    /// than the page goes.
    /// </summary>
    /// <param name="part">The part.</param>
    /// <param name="container">The element whose children are wanted, or null for the root's.</param>
    /// <param name="stopAt">A child to stop before, unread, or null to read them all.</param>
    private static IEnumerable<XElement> Blocks(ZipArchiveEntry part, XName? container, XName? stopAt = null)
    {
        using var stream = part.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = true });

        reader.MoveToContent();
        var depth = reader.Depth + 1;
        if (container is not null)
        {
            if (!reader.ReadToDescendant(container.LocalName, container.NamespaceName))
            {
                yield break;
            }

            depth = reader.Depth + 1;
        }

        if (!reader.Read())
        {
            yield break;
        }

        while (!reader.EOF && reader.Depth >= depth)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == depth)
            {
                if (stopAt is not null && reader.LocalName == stopAt.LocalName && reader.NamespaceURI == stopAt.NamespaceName)
                {
                    yield break;
                }

                // Reading the element moves past it, onto whatever follows.
                yield return (XElement)XNode.ReadFrom(reader);
            }
            else if (!reader.Read())
            {
                yield break;
            }
        }
    }

    /// <summary>A length in EMUs, from an attribute.</summary>
    private static double? Emu(XElement? element, string attribute) =>
        double.TryParse(element?.Attribute(attribute)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>A steady number from 0 to 1 for a seed: the same document is drawn the same every time.</summary>
    private static double Wobble(int seed) => ((uint)(seed * 2654435761u) >> 8) / (double)(1 << 24);

    /// <summary>A white page with an edge, drawn on and made into a frozen image.</summary>
    private static ImageSource Render(double width, double height, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var page = new Rect(0, 0, width, height);
            context.DrawRectangle(Paper, null, page);
            context.PushClip(new RectangleGeometry(page));
            draw(context);
            context.Pop();
            context.DrawRectangle(null, Edge, new Rect(0.5, 0.5, width - 1, height - 1));
        }

        var target = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Color color, double thickness)
    {
        var pen = new Pen(Frozen(color), thickness);
        pen.Freeze();
        return pen;
    }
}
