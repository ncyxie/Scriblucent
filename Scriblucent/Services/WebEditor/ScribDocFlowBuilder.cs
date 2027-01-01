using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Scriblucent.Services.WebEditor;

/// <summary>
/// Builds a WPF FlowDocument from a <see cref="ScribDoc"/>, so code that reads notes as
/// FlowDocuments (card previews, edit history) handles the web editor's notes.
/// Lists and checklists use the same shapes the RichTextBox editor stored (checklists as a
/// marker-less list whose items start with "☐ " or "☑ "), and inline pictures become the U+FFFC
/// marker that previews already map to the note's attachments.
/// </summary>
internal static class ScribDocFlowBuilder
{
    internal static FlowDocument Build(JsonObject doc) => Build(doc, null, 0);

    /// <summary>The start of a note, in whole blocks holding at least <paramref name="characters"/>
    /// letters (the whole note when it has fewer): a card shows its first lines, and building a
    /// long note's thousands of paragraphs for them took a second of every save.</summary>
    internal static FlowDocument BuildStart(JsonObject doc, int characters)
    {
        if (doc["content"] is not JsonArray blocks) return Build(doc);
        var kept = 0;
        for (var left = characters; left > 0 && kept < blocks.Count; kept++) left -= Letters(blocks[kept]);
        while (blocks.Count > kept) blocks.RemoveAt(blocks.Count - 1);
        return Build(doc);
    }

    internal static bool HasLetters(JsonObject doc, int characters) => Letters(doc) >= characters;

    private static int Letters(JsonNode? node)
    {
        if (node is not JsonObject block) return 0;
        if (ScribDoc.Text(block["text"]) is { } text)
            // An old picture marker stands for one character of the card.
            return text.Contains("[[", StringComparison.Ordinal) ? 0 : text.Count(letter => !char.IsWhiteSpace(letter));
        return (block["content"] as JsonArray)?.Sum(Letters) ?? 0;
    }

    internal static FlowDocument BuildPortable(JsonObject doc, string mediaDirectory, FontFamily? family = null, double size = 14,
        double lineSpacing = 1, double indent = 48, JsonArray? layout = null, JsonObject? captions = null)
        => Build(ScribDocPortable.Project(doc, layout, captions), family, size, lineSpacing, indent, mediaDirectory, portable: true);

    /// <summary>A long note in parts of a few blocks each, for adding to what is shown as it is
    /// scrolled. The note is gone through once, for its captions' numbers; that needs no window.</summary>
    internal static IReadOnlyList<JsonObject> PortableParts(JsonObject doc)
    {
        const int PartBlocks = 20;
        var content = ScribDocFootnotes.Plain(ScribDocPortable.Project(doc), raised: true)["content"] as JsonArray ?? [];
        var blocks = content.ToArray();
        content.Clear();
        return [.. blocks.Chunk(PartBlocks).Select(part => new JsonObject { ["type"] = "doc", ["content"] = new JsonArray(part) })];
    }

    /// <summary>Adds one of <see cref="PortableParts"/> to the end of a shown note.</summary>
    internal static void AddPart(FlowDocument document, JsonObject part, string mediaDirectory, FontFamily family, double size, double lineSpacing, double indent)
    {
        var built = Build(part, family, size, lineSpacing, indent, mediaDirectory, portable: true);
        var blocks = built.Blocks.ToArray();
        built.Blocks.Clear();
        document.Blocks.AddRange(blocks);
    }

    /// <summary>With the note's font, paragraphs get the WPF line height the old editor gave
    /// them: their own spacing, or the note's for those without one (as the page shows them),
    /// × the largest run size × that run font's own line.</summary>
    internal static FlowDocument Build(JsonObject doc, FontFamily? family, double size, double noteLineSpacing = 1, double indentSize = 48, string? mediaDirectory = null, bool portable = false)
    {
        _portable = portable;
        _mediaDirectory = mediaDirectory;
        _indentStep = Math.Max(24, indentSize);
        _fontSize = size > 0 ? size : 14;
        var document = new FlowDocument();
        if (family is not null) document.FontFamily = family;
        if (size > 0) document.FontSize = size;
        AddBlocks(document.Blocks, ScribDocFootnotes.Plain(doc, raised: true)["content"] as JsonArray);
        if (document.Blocks.Count == 0)
            document.Blocks.Add(new Paragraph());
        ApplyLineSpacing(document.Blocks, size > 0 ? family : null, size, noteLineSpacing);
        return document;
    }

    /// <summary>Without the note's font (card previews) the spacing is only cleared away.</summary>
    private static void ApplyLineSpacing(BlockCollection blocks, FontFamily? family, double size, double noteLineSpacing)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph { Tag: FixedLine } fixedLine:
                    fixedLine.Tag = null;
                    break;
                case Paragraph paragraph:
                    var own = paragraph.Tag as double?;
                    paragraph.Tag = null;
                    // Single spacing without a value of its own is WPF's natural line.
                    if (family is null || own is null && Math.Abs(noteLineSpacing - 1) < 0.001)
                        break;
                    var multiplier = own ?? noteLineSpacing;
                    var line = 0d;
                    foreach (var run in Runs(paragraph.Inlines))
                    {
                        var runSize = run.ReadLocalValue(TextElement.FontSizeProperty) is double local ? local : size;
                        var runFamily = run.ReadLocalValue(TextElement.FontFamilyProperty) as FontFamily ?? family;
                        line = Math.Max(line, runSize * runFamily.LineSpacing);
                    }
                    if (line <= 0) line = paragraph.FontSize * paragraph.FontFamily.LineSpacing;
                    paragraph.LineStackingStrategy = LineStackingStrategy.MaxHeight;
                    paragraph.LineHeight = Math.Max(1, line * multiplier);
                    break;
                case List list:
                    foreach (var item in list.ListItems) ApplyLineSpacing(item.Blocks, family, size, noteLineSpacing);
                    break;
                case Section section:
                    ApplyLineSpacing(section.Blocks, family, size, noteLineSpacing);
                    break;
                case Table table:
                    foreach (var cell in table.RowGroups.SelectMany(group => group.Rows).SelectMany(row => row.Cells))
                        ApplyLineSpacing(cell.Blocks, family, size, noteLineSpacing);
                    break;
            }
        }
    }

    private static IEnumerable<Inline> Runs(InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            if (inline is Span span)
            {
                foreach (var child in Runs(span.Inlines)) yield return child;
            }
            yield return inline;
        }
    }

    private static IEnumerable<JsonObject> Children(JsonNode? node)
        => (node?["content"] as JsonArray)?.OfType<JsonObject>() ?? [];

    private static JsonObject? Attrs(JsonObject node) => node["attrs"] as JsonObject;

    private static void AddBlocks(BlockCollection target, JsonArray? blocks)
    {
        foreach (var block in blocks?.OfType<JsonObject>() ?? [])
            if (BuildBlock(block) is { } built)
                target.Add(built);
    }

    /// <summary>The note's font size while a document is built: headings are sized from it.</summary>
    [ThreadStatic] private static double _fontSize;
    [ThreadStatic] private static bool _portable;

    private static readonly FontFamily CodeFont = new("Consolas, Cascadia Mono, Courier New");
    /// <summary>Formulas in a card show their source in Windows' math font.</summary>
    private static readonly FontFamily MathFont = new("Cambria Math, Cambria, Times New Roman");

    /// <summary>A paragraph the note's line spacing leaves alone (a divider, a code block).</summary>
    private const string FixedLine = "fixed-line";

    private static Block? BuildBlock(JsonObject block) => ScribDoc.Text(block["type"]) switch
    {
        "paragraph" => BuildParagraph(block),
        "toggleTitle" => BuildParagraph(block),
        "toggle" or "toggleBody" or "columns" or "column" => BuildContainer(block),
        "attachment" or ScribDocEmbeds.Type => new Paragraph(new Run("[" + (ScribDoc.Text(Attrs(block)?["name"] ?? Attrs(block)?["title"]) ?? "Attachment") + "]")) { Margin = new Thickness(0, 4, 0, 4) },
        "heading" => BuildHeading(block),
        "blockquote" => BuildQuote(block),
        "codeBlock" => BuildCode(block),
        "callout" => BuildCallout(block),
        "mathBlock" => BuildMathBlock(block),
        "horizontalRule" => new Paragraph
        {
            Margin = new Thickness(0, 6, 0, 6),
            FontSize = 1,
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x73, 0x7F, 0x7F, 0x7F)),
            Tag = FixedLine,
        },
        "bulletList" => BuildList(block, ScribDocText.BulletStyle(ScribDoc.Text(Attrs(block)?["listStyle"])), task: false),
        "orderedList" => BuildList(block, ScribDocText.OrderedStyle(ScribDoc.Text(Attrs(block)?["listStyle"])), task: false),
        "taskList" => BuildList(block, TextMarkerStyle.None, task: true),
        "table" => BuildTable(block),
        "image" => new Paragraph(new Run(ScribDocText.ImageSlot.ToString())) { Margin = new Thickness(0) },
        _ => null
    };

    private static Section BuildContainer(JsonObject block)
    {
        var section = new Section { Margin = new Thickness(0) };
        var content = block["content"] as JsonArray;
        if (ScribDoc.Text(block["type"]) == "toggle" && content?.FirstOrDefault() is JsonObject summary)
        {
            if (ScribDoc.Integer(Attrs(block)?["level"]) is > 0 and var level)
            {
                var heading = (JsonObject)summary.DeepClone(); heading["type"] = "heading"; heading["attrs"] = new JsonObject { ["level"] = level };
                section.Blocks.Add(BuildHeading(heading));
            }
            else section.Blocks.Add(BuildParagraph(summary));
            foreach (var child in content.Skip(1).OfType<JsonObject>()) if (BuildBlock(child) is { } nested) section.Blocks.Add(nested);
        }
        else AddBlocks(section.Blocks, content);
        if (section.Blocks.Count == 0) section.Blocks.Add(new Paragraph());
        return section;
    }

    private static Paragraph BuildHeading(JsonObject block)
    {
        var paragraph = BuildParagraph(block);
        var level = Math.Clamp(ScribDoc.Integer(Attrs(block)?["level"]) ?? 1, 1, 6);
        var size = _fontSize > 0 ? _fontSize : 14;
        var style = AppSettingsService.Load().Heading(level);
        paragraph.FontSize = size * style.SizePercent / 100;
        if (style.FontFamily is { } family) paragraph.FontFamily = new FontFamily(family);
        if (TryColor(style.Color) is { } color) paragraph.Foreground = new SolidColorBrush(color);
        else if (level == 6 && !_portable && Application.Current?.TryFindResource("TextColorSecondary") is Brush secondary) paragraph.Foreground = secondary;
        paragraph.FontWeight = style.Bold ? FontWeights.Bold : FontWeights.Normal;
        if (style.Italic) paragraph.FontStyle = FontStyles.Italic;
        if (style.Underline) paragraph.TextDecorations = TextDecorations.Underline;
        paragraph.Margin = new Thickness(paragraph.Margin.Left, size * 0.5, 0, size * 0.15);
        return paragraph;
    }

    /// <summary>A quote: its blocks behind an accent rule, in the secondary text colour.</summary>
    private static Section BuildQuote(JsonObject block)
    {
        var section = new Section
        {
            Margin = new Thickness(0, 3, 0, 3),
            Padding = new Thickness(10, 0, 0, 0),
            BorderThickness = new Thickness(3, 0, 0, 0),
            BorderBrush = !_portable ? Application.Current?.TryFindResource("AccentPrimary") as Brush ?? Brushes.RoyalBlue : Brushes.RoyalBlue,
        };
        if (!_portable && Application.Current?.TryFindResource("TextColorSecondary") is Brush secondary) section.Foreground = secondary;
        AddBlocks(section.Blocks, block["content"] as JsonArray);
        if (section.Blocks.Count == 0) section.Blocks.Add(new Paragraph { Margin = new Thickness(0) });
        return section;
    }

    /// <summary>A callout: a box tinted in its kind's colour, its title in that colour above its blocks.</summary>
    private static Section BuildCallout(JsonObject block)
    {
        var kind = ScribDoc.Text(Attrs(block)?["kind"]);
        var color = ScribDocCallouts.Color(kind);
        if (ScribDoc.Text(Attrs(block)?["tint"]) is { } tint) color = (Color)ColorConverter.ConvertFromString(tint);
        var section = new Section
        {
            Margin = new Thickness(0, 4, 0, 4),
            Padding = new Thickness(10, 6, 10, 6),
            Background = new SolidColorBrush(Color.FromArgb(26, color.R, color.G, color.B)),
        };
        section.Blocks.Add(new Paragraph(new Run(ScribDocCallouts.Title(ScribDoc.Text(Attrs(block)?["title"]), kind)))
        {
            Margin = new Thickness(0, 0, 0, 2), FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(ScribDoc.Text(Attrs(block)?["titleColor"]) is { } titleColor ? (Color)ColorConverter.ConvertFromString(titleColor) : color)
        });
        AddBlocks(section.Blocks, block["content"] as JsonArray);
        return section;
    }

    private static Paragraph BuildMathBlock(JsonObject block)
    {
        var attrs = Attrs(block);
        var paragraph = new Paragraph(new Run(ScribDoc.Text(attrs?["latex"]) ?? string.Empty))
        {
            Margin = new Thickness(0, 4, 0, 4), TextAlignment = TextAlignment.Center, FontFamily = MathFont, FontStyle = FontStyles.Italic
        };
        if (FontSize(attrs?["fontSize"]) is { } size) paragraph.FontSize = size;
        return paragraph;
    }

    /// <summary>A code block: its plain text in the monospace font on a tinted background.</summary>
    private static Paragraph BuildCode(JsonObject block)
    {
        var text = string.Concat((block["content"] as JsonArray)?.OfType<JsonObject>().Select(node => ScribDoc.Text(node["text"]) ?? string.Empty) ?? []);
        return new Paragraph(new Run(text))
        {
            Margin = new Thickness(0, 3, 0, 3),
            Padding = new Thickness(9, 6, 9, 6),
            FontFamily = CodeFont,
            FontSize = (_fontSize > 0 ? _fontSize : 14) * 0.93,
            Background = new SolidColorBrush(Color.FromArgb(0x1F, 0x7F, 0x7F, 0x7F)),
            Tag = FixedLine,
        };
    }

    private static Paragraph BuildParagraph(JsonObject block, string? prefix = null)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        var attrs = Attrs(block);
        if (!Children(block).Any() && attrs?["emptyMarks"] is JsonArray emptyMarks)
        {
            foreach (var mark in emptyMarks.OfType<JsonObject>())
            {
                var format = Attrs(mark);
                if (ScribDoc.Text(mark["type"]) == "bold") paragraph.FontWeight = FontWeights.Bold;
                if (ScribDoc.Text(mark["type"]) == "italic") paragraph.FontStyle = FontStyles.Italic;
                if (ScribDoc.Text(format?["fontFamily"]) is { } name) paragraph.FontFamily = new FontFamily(name);
                if (FontSize(format?["fontSize"]) is { } fontSize) paragraph.FontSize = fontSize;
            }
        }
        if (ScribDoc.Number(attrs?["indent"]) is { } indent && indent > 0)
            paragraph.Margin = new Thickness(indent, 0, 0, 0);
        if (attrs?["spaceBefore"] is not null || attrs?["spaceAfter"] is not null)
            paragraph.Margin = new Thickness(paragraph.Margin.Left, ScribDoc.Number(attrs?["spaceBefore"]) ?? 0, 0, ScribDoc.Number(attrs?["spaceAfter"]) ?? 0);
        if (ScribDoc.Number(attrs?["firstLineIndent"]) is { } firstLine)
            paragraph.TextIndent = firstLine;
        // Resolved into a line height once the note's font is known (Build with a font).
        if (ScribDoc.Number(attrs?["lineHeight"]) is { } lineHeight && lineHeight > 0)
            paragraph.Tag = lineHeight;
        paragraph.TextAlignment = ScribDoc.Text(attrs?["textAlign"]) switch
        {
            "center" => TextAlignment.Center,
            "right" => TextAlignment.Right,
            "justify" => TextAlignment.Justify,
            _ => TextAlignment.Left
        };
        if (prefix is not null)
            paragraph.Inlines.Add(new Run(prefix));
        foreach (var node in Children(block))
            if (BuildInline(node) is { } inline)
                paragraph.Inlines.Add(inline);
        return paragraph;
    }

    private static Inline? BuildInline(JsonObject node)
    {
        switch (ScribDoc.Text(node["type"]))
        {
            case "text":
                Inline inline = new Run(ScribDoc.Text(node["text"]) ?? string.Empty);
                foreach (var mark in (node["marks"] as JsonArray)?.OfType<JsonObject>() ?? [])
                    inline = ApplyMark(inline, mark);
                return inline;
            case "hardBreak":
                return new LineBreak();
            case "image":
                return Picture(node);
            case "mathInline":
                return new Run(ScribDoc.Text(Attrs(node)?["latex"]) ?? string.Empty) { FontFamily = MathFont, FontStyle = FontStyles.Italic };
            default:
                return null;
        }
    }

    [ThreadStatic] private static string? _mediaDirectory;
    private static Inline Picture(JsonObject node)
    {
        var a = Attrs(node) ?? new JsonObject(); var id = Guid.TryParse(ScribDoc.Text(a["mediaId"]),out var parsed) ? parsed : Guid.Empty;
        if (_mediaDirectory is { } directory && NoteMediaStore.Resolve(directory,ScribDoc.Text(a["src"])) is { } path
            && NoteImageLoader.TryLoadFromFile(path,ScribDoc.Number(a["width"]) ?? 200,1,out var image,out _) && image is not null)
        {
            var bitmap = new System.Windows.Controls.Image { Source=image.DisplaySource, Width=ScribDoc.Number(a["width"]) ?? 200,
                Height=ScribDoc.Number(a["height"]) ?? 150, Stretch=Stretch.Fill };
            return new InlineUIContainer(bitmap) { Tag=id };
        }
        if (_mediaDirectory is not null) return new Run("[" + Localization.LocalizationService.GetString("PictureUnavailable") + "]");
        return new Run(ScribDoc.Text(a["wrap"]) is null or "inline" ? ScribDocText.ImageSlot.ToString() : "") { Tag=id };
    }

    private static Inline ApplyMark(Inline inline, JsonObject mark)
    {
        var attrs = Attrs(mark);
        switch (ScribDoc.Text(mark["type"]))
        {
            case "bold":
                inline.FontWeight = FontWeights.Bold;
                break;
            case "code":
                inline.FontFamily = CodeFont;
                break;
            case "italic":
                inline.FontStyle = FontStyles.Italic;
                break;
            case "underline":
                AddDecorations(inline, TextDecorations.Underline);
                break;
            case "strike":
                AddDecorations(inline, TextDecorations.Strikethrough);
                break;
            case "subscript":
                inline.BaselineAlignment = BaselineAlignment.Subscript;
                break;
            case "superscript":
                inline.BaselineAlignment = BaselineAlignment.Superscript;
                break;
            case "highlight" when TryColor(ScribDoc.Text(attrs?["color"])) is { } highlight:
                inline.Background = new SolidColorBrush(highlight);
                break;
            case "textStyle":
                if (ScribDoc.Text(attrs?["fontFamily"]) is { Length: > 0 } family)
                    inline.FontFamily = new FontFamily(family);
                if (FontSize(attrs?["fontSize"]) is { } size)
                    inline.FontSize = size;
                if (TryColor(ScribDoc.Text(attrs?["color"])) is { } color)
                    inline.Foreground = new SolidColorBrush(color);
                if (ScribDoc.Text(attrs?["fontWeight"]) == "normal") inline.FontWeight = FontWeights.Normal;
                break;
            case "link" when ScribDoc.Text(attrs?["href"]) is { Length: > 0 } href
                && Uri.TryCreate(href, UriKind.Absolute, out var uri):
                // Coloured as the old editor coloured an inserted link (AccentPrimary).
                var link = new Hyperlink(inline) { NavigateUri = uri, TextDecorations = null };
                if (_portable) link.Foreground = Brushes.RoyalBlue;
                else if (Application.Current?.TryFindResource("AccentPrimary") is Brush accent) link.Foreground = accent;
                return link;
        }
        return inline;
    }

    private static void AddDecorations(Inline inline, TextDecorationCollection added)
    {
        var decorations = new TextDecorationCollection(inline.TextDecorations ?? []);
        foreach (var decoration in added)
            decorations.Add(decoration);
        inline.TextDecorations = decorations;
    }

    /// <summary>Font sizes are CSS lengths in the page ("14px"); bare numbers are DIPs too.</summary>
    internal static double? FontSize(JsonNode? value) => FontSize(value?.ToString());

    internal static double? FontSize(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase)) text = text[..^2];
        return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var size)
            && double.IsFinite(size) && size > 0 ? Math.Clamp(size, 1, 300) : null;
    }

    internal static Color? TryColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if ((value.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase) || value.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase)) && value.EndsWith(')'))
        {
            var parts = value[(value.IndexOf('(') + 1)..^1].Split(',');
            if (parts.Length is 3 or 4 && byte.TryParse(parts[0].Trim(), out var r) && byte.TryParse(parts[1].Trim(), out var g)
                && byte.TryParse(parts[2].Trim(), out var b)
                && double.TryParse(parts.Length == 4 ? parts[3].Trim() : "1", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var alpha)
                && double.IsFinite(alpha) && alpha is >= 0 and <= 1)
                return Color.FromArgb((byte)Math.Round(alpha * 255), r, g, b);
            return null;
        }
        try { return (Color)ColorConverter.ConvertFromString(value); }
        catch (FormatException) { return null; }
    }

    /// <summary>The note's indent size while a document is built: list gutters and margin levels.</summary>
    [ThreadStatic] private static double _indentStep;

    private static List BuildList(JsonObject block, TextMarkerStyle style, bool task)
    {
        // A gutter of one indent, and the margin levels of a first item indented on its own.
        var step = _indentStep > 0 ? _indentStep : 48;
        var levels = ScribDoc.Integer(Attrs(block)?["indent"]) ?? 0;
        var list = new List { MarkerStyle = style, Margin = new Thickness(levels * step, 0, 0, 0), Padding = new Thickness(step, 0, 0, 0) };
        if (ScribDoc.Integer(Attrs(block)?["start"]) is { } start && start > 0)
            list.StartIndex = start;
        foreach (var item in Children(block))
        {
            var listItem = new ListItem { Margin = Insets(Attrs(item)?["margin"], new Thickness(0)) };
            var prefix = task ? ScribDoc.Flag(Attrs(item)?["checked"]) == true ? LegacyDocument.CheckedPrefix : LegacyDocument.UncheckedPrefix : null;
            foreach (var child in Children(item))
            {
                // The checkbox belongs to the item's first paragraph, as the RichTextBox stored it.
                if (prefix is not null && ScribDoc.Text(child["type"]) == "paragraph")
                {
                    listItem.Blocks.Add(BuildParagraph(child, prefix));
                    prefix = null;
                }
                else if (BuildBlock(child) is { } built)
                {
                    listItem.Blocks.Add(built);
                }
            }
            if (listItem.Blocks.Count == 0)
                listItem.Blocks.Add(new Paragraph(prefix is null ? null : new Run(prefix)) { Margin = new Thickness(0) });
            list.ListItems.Add(listItem);
        }
        return list;
    }

    private static Table BuildTable(JsonObject block)
    {
        var table = new Table { CellSpacing = ScribDoc.Number(Attrs(block)?["cellSpacing"]) ?? 0, Margin = new Thickness(0) };
        if (!ScribDocTables.TryRead(block, out var grid)) return table;
        var group = new TableRowGroup();
        table.RowGroups.Add(group);
        var headerBrush = !_portable && Application.Current?.TryFindResource("AccentPrimary") is SolidColorBrush accent
            ? new SolidColorBrush(Color.FromArgb(32, accent.Color.R, accent.Color.G, accent.Color.B))
            : new SolidColorBrush(Color.FromArgb(32, 96, 128, 192));
        foreach (var rowNode in Children(block))
        {
            var row = new TableRow();
            var headerRow = Children(rowNode).Any() && Children(rowNode).All(cell => ScribDoc.Text(cell["type"]) == "tableHeader");
            if (headerRow) { row.FontWeight = FontWeights.Bold; row.Background = headerBrush; }
            foreach (var cellNode in Children(rowNode))
            {
                var attrs = Attrs(cellNode);
                var cell = new TableCell
                {
                    BorderBrush = TryColor(ScribDoc.Text(attrs?["borderColor"])) is { } border ? new SolidColorBrush(border)
                        : !_portable ? Application.Current?.TryFindResource("IconButtonBorder") as Brush ?? Brushes.Gray : Brushes.Gray,
                    BorderThickness = Insets(attrs?["borderWidths"], new Thickness(1)),
                    Padding = Insets(attrs?["padding"], new Thickness(6, 4, 6, 4)),
                    ColumnSpan = Math.Max(1, ScribDoc.Integer(attrs?["colspan"]) ?? 1),
                    RowSpan = Math.Max(1, ScribDoc.Integer(attrs?["rowspan"]) ?? 1)
                };
                if (TryColor(ScribDoc.Text(attrs?["shading"])) is { } shading)
                {
                    cell.Background = new SolidColorBrush(shading);
                    // As the editor page (textOn in tables.ts): the note's own colour may not read on the fill.
                    if (shading.A >= 128) cell.Foreground = Rendering.SurfaceMaterialPalette.Contrast(shading, Colors.Black) > Rendering.SurfaceMaterialPalette.Contrast(shading, Colors.White) ? Brushes.Black : Brushes.White;
                }
                if (!headerRow && ScribDoc.Text(cellNode["type"]) == "tableHeader")
                { cell.FontWeight = FontWeights.Bold; cell.Background ??= headerBrush; }
                if (ScribDoc.Text(attrs?["align"]) is { } align)
                    cell.SetValue(Block.TextAlignmentProperty, align switch { "center" => TextAlignment.Center, "right" => TextAlignment.Right, _ => TextAlignment.Left });
                AddBlocks(cell.Blocks, cellNode["content"] as JsonArray);
                if (cell.Blocks.Count == 0)
                    cell.Blocks.Add(new Paragraph());
                row.Cells.Add(cell);
            }
            group.Rows.Add(row);
        }
        for (var i = 0; i < grid.Columns; i++)
            table.Columns.Add(new TableColumn
            {
                Width = new GridLength(grid.Widths[i])
            });
        return table;
    }

    private static Thickness Insets(JsonNode? node, Thickness fallback)
        => node is JsonArray { Count: 4 } array ? new Thickness(ScribDoc.Number(array[0]) ?? 0, ScribDoc.Number(array[1]) ?? 0,
            ScribDoc.Number(array[2]) ?? 0, ScribDoc.Number(array[3]) ?? 0) : fallback;
}
