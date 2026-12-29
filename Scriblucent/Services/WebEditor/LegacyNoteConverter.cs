using System.Globalization;
using System.IO;
using System.IO.Packaging;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent.Models;
using DocumentList = System.Windows.Documents.List;

namespace Scriblucent.Services.WebEditor;

internal enum NoteContentStatus { Ready, Unsupported, Unreadable }

internal sealed record NoteContentResult(NoteContentStatus Status, JsonObject? Document, string? Reason = null, IReadOnlyList<NoteImageAttachment>? Media = null)
{
    internal static NoteContentResult Ready(JsonObject doc, IReadOnlyList<NoteImageAttachment>? media = null) => new(NoteContentStatus.Ready, doc, Media: media);
}

/// <summary>Reads legacy documents without an editor window or any live editing/layout machinery.
/// Conversion is conservative: formatting the editor cannot represent exactly makes the note
/// read-only and keeps its stored bytes. When the owner chooses to simplify it, that formatting
/// is dropped or approximated instead, but never text: the result is refused if any is lost.</summary>
internal static class LegacyNoteConverter
{
    internal static bool TryDecode(string content, out byte[] bytes, out string format)
    {
        bytes = []; format = string.Empty;
        try { bytes = System.Convert.FromBase64String(content); }
        catch (FormatException) { return false; }
        if (bytes.Length >= 5 && Encoding.ASCII.GetString(bytes, 0, 5) == "{\\rtf") format = DataFormats.Rtf;
        else if (bytes.Length >= 2 && bytes[0] == 'P' && bytes[1] == 'K') format = DataFormats.XamlPackage;
        return format.Length > 0;
    }

    internal static FlowDocument Load(byte[] bytes, string format, string family = "Calibri", double size = 14)
    {
        if (format == DataFormats.Rtf && !CompleteRtf(bytes)) throw new InvalidDataException("Incomplete RTF document.");
        // What the text does not say itself is as in the old editor: a document by itself justifies, in black.
        var flow = new FlowDocument { FontFamily = new FontFamily(family), FontSize = size > 0 ? size : 14,
            TextAlignment = TextAlignment.Left, Foreground = new SolidColorBrush(ThemeText) };
        using var stream = new MemoryStream(bytes, writable: false);
        new TextRange(flow.ContentStart, flow.ContentEnd).Load(stream, format);
        LegacyDocument.RemoveLegacyPads(flow);
        return flow;
    }

    // TextRange.Load accepts a truncated RTF as an empty document. Check the envelope first,
    // including escaped braces and binary runs, so corruption cannot become a valid blank save.
    private static bool CompleteRtf(byte[] bytes)
    {
        if (bytes.Length < 8 || bytes[5] is < (byte)'0' or > (byte)'9') return false;
        var depth = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            var c = bytes[i];
            if (c == '{') { if (++depth > 512) return false; }
            else if (c == '}')
            {
                if (--depth < 0) return false;
                if (depth == 0) return bytes.AsSpan(i + 1).IndexOfAnyExcept(" \r\n\t"u8) < 0;
            }
            else if (c == '\\')
            {
                if (++i >= bytes.Length) return false;
                if (bytes[i] == 'b' && i + 2 < bytes.Length && bytes[i + 1] == 'i' && bytes[i + 2] == 'n')
                {
                    var at = i + 3;
                    var length = 0;
                    while (at < bytes.Length && bytes[at] is >= (byte)'0' and <= (byte)'9')
                    {
                        if (length > bytes.Length / 10) return false;
                        length = length * 10 + bytes[at++] - '0';
                    }
                    if (at > i + 3)
                    {
                        if (at < bytes.Length && bytes[at] == ' ') at++;
                        if (length > bytes.Length - at) return false;
                        i = at + length - 1;
                    }
                }
            }
        }
        return false;
    }

    /// <summary>The reason given for pictures the converter cannot place. Simplifying never
    /// helps with these, because it would mean leaving the pictures out.</summary>
    internal const string PicturesReason = "pictures";

    internal static NoteContentResult Convert(NoteDocument note, bool simplify = false)
    {
        var content = note.Content ?? string.Empty;
        if (!TryDecode(content, out var bytes, out var format))
        {
            try { return NoteContentResult.Ready(LegacyPictures.Attach(ScribDoc.FromPlainText(content), note)); }
            catch (Exception error) when (error is LegacyPictures.InvalidPictureException or FormatException) { return new(NoteContentStatus.Unsupported, null, PicturesReason); }
        }
        try
        {
            var flow = Load(bytes, format, string.IsNullOrWhiteSpace(note.FontFamily) ? "Calibri" : note.FontFamily, note.FontSize);
            var metadata = ReadMetadata(bytes, format, simplify);
            var context = new Conversion(note, flow, metadata, simplify);
            var blocks = context.Blocks(flow.Blocks);
            var doc = ScribDoc.Doc(blocks.Count > 0 ? blocks.ToArray() : [ScribDoc.Paragraph(null)]);
            if (simplify && !SameText(RunText(flow.ContentStart, flow.ContentEnd), DocumentText(doc)))
                return new(NoteContentStatus.Unsupported, null, "simplified-text");
            var allMedia = (note.Images ?? []).Concat(context.EmbeddedPictures).ToArray();
            return NoteContentResult.Ready(LegacyPictures.Attach(doc, note, context.EmbeddedPictures), allMedia);
        }
        catch (LegacyPictures.InvalidPictureException) { return new(NoteContentStatus.Unsupported, null, PicturesReason); }
        catch (UnsupportedContent error) { return new(NoteContentStatus.Unsupported, null, error.Message); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CrashLog.Append("LegacyNoteRead", error);
            return new(NoteContentStatus.Unreadable, null, "legacy-content");
        }
    }

    private static LegacyDocument.MetadataEntry[] ReadMetadata(byte[] bytes, string format, bool simplify)
    {
        if (format != DataFormats.XamlPackage) return [];
        using var stream = new MemoryStream(bytes, writable: false);
        using var package = Package.Open(stream, FileMode.Open, FileAccess.Read);
        var uri = new Uri("/Scriblucent/ListMetadata.json", UriKind.Relative);
        if (!package.PartExists(uri)) return [];
        using var part = package.GetPart(uri).GetStream();
        LegacyDocument.Metadata? metadata;
        try { metadata = JsonSerializer.Deserialize<LegacyDocument.Metadata>(part); }
        catch (JsonException) when (simplify) { return []; }
        if (metadata is not { Version: 1, Lists: not null }) return simplify ? [] : throw new UnsupportedContent("list-metadata");
        return metadata.Lists;
    }

    private sealed class UnsupportedContent(string reason) : Exception(reason);

    /// <summary>The text of every run, without list markers or other generated content.</summary>
    private static string RunText(TextPointer start, TextPointer end)
    {
        var text = new StringBuilder();
        for (var pointer = start; pointer is not null && pointer.CompareTo(end) < 0; pointer = pointer.GetNextContextPosition(LogicalDirection.Forward))
            if (pointer.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text) text.Append(pointer.GetTextInRun(LogicalDirection.Forward));
        return text.ToString();
    }

    private static string DocumentText(JsonNode? node)
    {
        if (node is not JsonObject value) return string.Empty;
        if (ScribDoc.Text(value["type"]) == "text") return ScribDoc.Text(value["text"]) ?? string.Empty;
        return value["content"] is JsonArray content ? string.Concat(content.Select(DocumentText)) : string.Empty;
    }

    // Line breaks become paragraphs or hard breaks, and checkbox prefixes become checklist items.
    private static bool SameText(string original, string converted)
    {
        static string Letters(string text) => new(text.Where(c => !char.IsWhiteSpace(c) && c is not '☐' and not '☑').ToArray());
        return Letters(original) == Letters(converted);
    }

    private sealed class Conversion
    {
        internal List<NoteImageAttachment> EmbeddedPictures { get; } = [];
        private readonly NoteDocument _note;
        private readonly bool _simplify;
        private readonly Dictionary<DocumentList, LegacyDocument.MetadataEntry> _metadata = new();
        private readonly Dictionary<Guid, string> _logicalIds = new();
        private readonly Dictionary<DocumentList, string> _ids = new();
        private readonly Dictionary<JsonObject, string> _groups = new();

        internal Conversion(NoteDocument note, FlowDocument flow, LegacyDocument.MetadataEntry[] metadata, bool simplify)
        {
            _note = note;
            _simplify = simplify;
            var lists = LegacyDocument.Lists(flow.Blocks).ToArray();
            var seen = new HashSet<Guid>();
            var ordinals = new HashSet<int>();
            foreach (var entry in metadata)
            {
                if (entry is null || entry.Ordinal < 0 || entry.Ordinal >= lists.Length || entry.Id == Guid.Empty
                    || !seen.Add(entry.Id) || !ordinals.Add(entry.Ordinal)) { Simplify("list-metadata"); continue; }
                _metadata[lists[entry.Ordinal]] = entry;
                _logicalIds[entry.Id] = (entry.TypographyGroup ?? entry.Id).ToString();
            }
            for (var i = 0; i < lists.Length; i++)
                _ids[lists[i]] = _metadata.TryGetValue(lists[i], out var entry) ? _logicalIds[entry.Id] : $"legacy-{i}";
            if (metadata.Any(entry => entry?.ContinuesFromId is { } id && !_logicalIds.ContainsKey(id)))
                Simplify("list-continuation");
        }

        /// <summary>Formatting the editor cannot represent exactly: refused unless simplifying,
        /// in which case the caller drops or approximates it.</summary>
        private void Simplify(string reason)
        {
            if (!_simplify) throw new UnsupportedContent(reason);
        }

        private T Simplified<T>(string reason, T fallback)
        {
            Simplify(reason);
            return fallback;
        }

        private static JsonObject TextParagraph(TextElement element) => ScribDoc.Paragraph(RunText(element.ContentStart, element.ContentEnd));

        internal List<JsonNode> Blocks(BlockCollection blocks)
        {
            var result = new List<JsonNode>();
            foreach (Block block in blocks)
            {
                if (Equals(block.Tag, LegacyDocument.ExtentPadTag) || Equals(block.Tag, LegacyDocument.EditorEndPadTag)) continue;
                CheckBlock(block);
                switch (block)
                {
                    case Paragraph paragraph:
                        // Early checklists were stored as prefixed paragraphs rather than lists.
                        var converted = Paragraph(paragraph, out var standaloneChecked);
                        if (standaloneChecked is { } check)
                        {
                            var item = Node("taskItem", [converted], new() { ["checked"] = check });
                            if (result.LastOrDefault() is JsonObject previous && ScribDoc.Text(previous["type"]) == "taskList")
                                ((JsonArray)previous["content"]!).Add(item);
                            else result.Add(Node("taskList", [item]));
                        }
                        else result.Add(converted);
                        break;
                    case Section section:
                        result.AddRange(Blocks(section.Blocks));
                        break;
                    case DocumentList list:
                        var convertedList = List(list);
                        if (_metadata.TryGetValue(list, out var state) && state.TypographyGroup is not null
                            && result.LastOrDefault() is JsonObject prior && ScribDoc.Text(prior["type"]) == ScribDoc.Text(convertedList["type"])
                            && _groups.GetValueOrDefault(prior) == _ids[list])
                        {
                            var target = (JsonArray)prior["content"]!;
                            foreach (var child in ((JsonArray)convertedList["content"]!).ToArray()) target.Add(child!.DeepClone());
                        }
                        else { result.Add(convertedList); _groups[convertedList] = _ids[list]; }
                        break;
                    case Table table:
                        result.AddRange(ConvertTable(table));
                        break;
                    default:
                        Simplify("blocks");
                        if (TextParagraph(block) is { } text && text["content"] is not null) result.Add(text);
                        break;
                }
            }
            return result;
        }

        private JsonObject List(DocumentList list)
        {
            var state = _metadata.GetValueOrDefault(list);
            var checklist = state?.Checklist == true || list.MarkerStyle == TextMarkerStyle.None
                && list.ListItems.Cast<ListItem>().All(item => item.Blocks.FirstBlock is Paragraph p && CheckboxText(p) is not null);
            var style = list.MarkerStyle switch
            {
                TextMarkerStyle.Disc => "disc", TextMarkerStyle.Circle => "circle", TextMarkerStyle.Square => "square",
                TextMarkerStyle.Decimal => "decimal", TextMarkerStyle.LowerLatin => "lowerAlpha", TextMarkerStyle.UpperLatin => "upperAlpha",
                TextMarkerStyle.LowerRoman => "lowerRoman", TextMarkerStyle.UpperRoman => "upperRoman",
                TextMarkerStyle.None when checklist => "check",
                TextMarkerStyle.Box => Simplified("list-style", "square"),
                _ => Simplified("list-style", "disc")
            };
            var ordered = list.MarkerStyle is TextMarkerStyle.Decimal or TextMarkerStyle.LowerLatin or TextMarkerStyle.UpperLatin or TextMarkerStyle.LowerRoman or TextMarkerStyle.UpperRoman;
            var attrs = new JsonObject { ["listStyle"] = style, ["explicitStyle"] = state?.ExplicitStyle ?? true };
            var margin = Finite(list.Margin.Left);
            var step = _note.IndentSize is > 0 ? Math.Max(24, _note.IndentSize.Value) : 48;
            if (margin > 0)
            {
                var levels = Math.Round(margin / step);
                if (Math.Abs(margin - levels * step) > .5 || levels > 8) { Simplify("list-indent"); levels = Math.Min(8, levels); }
                attrs["indent"] = (int)levels;
            }
            if (ordered)
            {
                attrs["start"] = list.StartIndex;
                attrs["listId"] = _ids[list];
                if (state?.ContinuesFromId is { } preceding && _logicalIds.TryGetValue(preceding, out var id) && id != _ids[list])
                    attrs["continuesFrom"] = id;
            }
            var items = new List<JsonNode>();
            foreach (ListItem item in list.ListItems)
            {
                CheckBlockValues(item.Padding, item.BorderThickness);
                // Negative margins are read as zero.
                if (new[] { item.Margin.Left, item.Margin.Right, item.Margin.Top, item.Margin.Bottom }.Any(v => Finite(v) < 0))
                    Simplify("list-item-margin");
                var children = new List<JsonNode>();
                var check = false;
                foreach (Block child in item.Blocks)
                {
                    if (child is Paragraph p)
                    {
                        CheckBlock(p);
                        var paragraph = Paragraph(p, out var checkedState, stripCheckbox: checklist && children.Count == 0);
                        check = children.Count == 0 && checkedState == true || check;
                        children.Add(paragraph);
                    }
                    else
                    {
                        // Preserve structural traversal and metadata ordinals for nested lists.
                        if (child is DocumentList nested) { CheckBlock(nested); children.Add(List(nested)); }
                        else if (child is Table table) { CheckBlock(table); children.AddRange(ConvertTable(table)); }
                        else if (child is Section section) children.AddRange(Blocks(section.Blocks));
                        else { Simplify("list-content"); children.Add(TextParagraph(child)); }
                    }
                }
                if (children.Count == 0) children.Add(ScribDoc.Paragraph(null));
                if (ScribDoc.Text(children[0]?["type"]) != "paragraph") children.Insert(0, ScribDoc.Paragraph(null));
                var itemAttrs = checklist ? new JsonObject { ["checked"] = check } : new JsonObject();
                if (new[] { item.Margin.Left, item.Margin.Top, item.Margin.Right, item.Margin.Bottom }.Any(v => Finite(v) != 0))
                    itemAttrs["margin"] = Insets(item.Margin);
                items.Add(Node(checklist ? "taskItem" : "listItem", children, itemAttrs));
            }
            return Node(checklist ? "taskList" : ordered ? "orderedList" : "bulletList", items, attrs);
        }

        /// <summary>The table, or when simplifying a grid the editor cannot hold, its cells' contents in order.</summary>
        private List<JsonNode> ConvertTable(Table table)
        {
            if (new[] { table.Margin.Left, table.Margin.Top, table.Margin.Right, table.Margin.Bottom }.Any(v => Finite(v) != 0))
                Simplify("table-spacing");
            var rows = NoteTableData.Rows(table);
            var converted = new List<JsonNode>();
            for (var r = 0; r < rows.Length; r++)
            {
                var row = rows[r];
                var header = r == 0 && row.Background is not null && row.FontWeight == FontWeights.Bold;
                var cells = new List<JsonNode>();
                foreach (TableCell cell in row.Cells)
                {
                    var attrs = new JsonObject { ["colspan"] = cell.ColumnSpan, ["rowspan"] = cell.RowSpan };
                    var background = cell.Background ?? row.Background ?? (row.Parent as TableRowGroup)?.Background;
                    // The standard header gets the current theme; authored shading stays explicit.
                    if (background is SolidColorBrush { Color.A: > 0 } brush
                        && !(header && cell.Background is null && brush.Color == System.Windows.Media.Color.FromArgb(32, 96, 128, 192)))
                        attrs["shading"] = Color(brush.Color);
                    else if (background is not null and not SolidColorBrush) Simplify("table-background");
                    attrs["padding"] = Insets(cell.Padding);
                    attrs["borderWidths"] = Insets(cell.BorderThickness);
                    if (cell.BorderBrush is SolidColorBrush border) attrs["borderColor"] = Color(border.Color);
                    else
                    {
                        if (cell.BorderBrush is not null) Simplify("table-border");
                        attrs["borderColor"] = "transparent";
                    }
                    var blocks = Blocks(cell.Blocks);
                    if (blocks.Count == 0) blocks.Add(ScribDoc.Paragraph(null));
                    cells.Add(Node(header ? "tableHeader" : "tableCell", blocks, attrs));
                }
                converted.Add(Node("tableRow", cells));
            }
            var result = Node("table", converted, new() { ["cellSpacing"] = table.CellSpacing });
            if (!ScribDocTables.TryRead(result, out var grid))
            {
                Simplify("table-grid");
                return converted.SelectMany(row => row["content"]!.AsArray()).SelectMany(cell => cell!["content"]!.AsArray())
                    .Select(block => block!.DeepClone()).ToList();
            }
            if (table.Columns.Count > grid.Columns) Simplify("table-columns");
            var widths = Enumerable.Range(0, grid.Columns).Select(i => i < table.Columns.Count && table.Columns[i].Width.IsAbsolute
                && table.Columns[i].Width.Value > 0 ? table.Columns[i].Width.Value : NoteTableData.DefaultColumnWidth).ToArray();
            foreach (var cell in grid.Cells)
                ((JsonObject)cell.Node["attrs"]!)["colwidth"] = new JsonArray(widths.Skip(cell.Column).Take(cell.ColumnSpan).Select(w => (JsonNode?)JsonValue.Create(w)).ToArray());
            return [result];
        }

        private static JsonArray Insets(Thickness value)
            => new(new[] { value.Left, value.Top, value.Right, value.Bottom }.Select(v => (JsonNode?)JsonValue.Create(Math.Max(0, Finite(v)))).ToArray());

        private JsonObject Paragraph(Paragraph paragraph, out bool? checkbox, bool stripCheckbox = true)
        {
            checkbox = stripCheckbox ? CheckboxText(paragraph) : null;
            var skip = checkbox.HasValue ? 2 : 0;
            var inlines = new List<JsonNode>();
            Inlines(paragraph.Inlines, inlines, ref skip);
            var attrs = new JsonObject();
            if (inlines.Count == 0)
            {
                var marks = new JsonArray();
                var style = new JsonObject();
                if (PrimaryFamily(paragraph.FontFamily.Source) != PrimaryFamily(_note.FontFamily)) style["fontFamily"] = PrimaryFamily(paragraph.FontFamily.Source);
                if (Math.Abs(paragraph.FontSize - _note.FontSize) > .01) style["fontSize"] = paragraph.FontSize.ToString("0.####", CultureInfo.InvariantCulture) + "px";
                if (style.Count > 0) marks.Add(Node("textStyle", null, style));
                if (paragraph.FontWeight != FontWeights.Normal && !HeaderAncestor(paragraph))
                {
                    if (paragraph.FontWeight != FontWeights.Bold) Simplify("font-weight");
                    if (Bold(paragraph.FontWeight)) marks.Add(Node("bold", null));
                }
                if (paragraph.FontStyle != FontStyles.Normal)
                {
                    if (paragraph.FontStyle != FontStyles.Italic) Simplify("font-style");
                    marks.Add(Node("italic", null));
                }
                if (marks.Count > 0) attrs["emptyMarks"] = marks;
            }
            Add(attrs, "indent", Finite(paragraph.Margin.Left));
            Add(attrs, "spaceBefore", Finite(paragraph.Margin.Top));
            Add(attrs, "spaceAfter", Finite(paragraph.Margin.Bottom));
            Add(attrs, "firstLineIndent", paragraph.TextIndent);
            if (paragraph.TextAlignment != TextAlignment.Left) attrs["textAlign"] = paragraph.TextAlignment.ToString().ToLowerInvariant();
            if (double.IsFinite(paragraph.LineHeight))
            {
                var largest = Runs(paragraph.Inlines).Select(run => run.FontSize * run.FontFamily.LineSpacing).DefaultIfEmpty(paragraph.FontSize * paragraph.FontFamily.LineSpacing).Max();
                attrs["lineHeight"] = NoteLineSpacing.ReadMultiplier(paragraph.LineHeight, paragraph.FontSize, largest);
            }
            return Node("paragraph", inlines, attrs);
        }

        private void Inlines(InlineCollection source, List<JsonNode> target, ref int skip)
        {
            foreach (Inline inline in source)
            {
                switch (inline)
                {
                    case Run run:
                        var text = run.Text;
                        if (skip > 0) { var count = Math.Min(skip, text.Length); text = text[count..]; skip -= count; }
                        if (text.Length == 0) continue;
                        var node = new JsonObject { ["type"] = "text", ["text"] = text };
                        var marks = Marks(run);
                        if (marks.Count > 0) node["marks"] = marks;
                        target.Add(node);
                        break;
                    case LineBreak: target.Add(new JsonObject { ["type"] = "hardBreak" }); break;
                    case InlineUIContainer { Child: System.Windows.Controls.Image { Source: BitmapSource bitmap } image }:
                        using (var png = new MemoryStream())
                        {
                            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(png);
                            var imageBytes = png.ToArray();
                            var identity = System.Security.Cryptography.SHA256.HashData(imageBytes);
                            for (var i = 0; i < 4; i++) identity[i] ^= (byte)(EmbeddedPictures.Count >> (i * 8));
                            var attachment = new NoteImageAttachment { Id = new Guid(identity.AsSpan(0,16)), Data = System.Convert.ToBase64String(imageBytes),
                                Width = double.IsFinite(image.Width) && image.Width > 0 ? image.Width : bitmap.Width,
                                Height = double.IsFinite(image.Height) && image.Height > 0 ? image.Height : bitmap.Height, WrapMode = NoteImageWrapMode.Inline };
                            EmbeddedPictures.Add(attachment);
                            var picture = Node("image", null, ScribDocImages.Attributes(attachment, NoteMediaStore.FileName(attachment.Id, imageBytes)));
                            for (DependencyObject? ancestor = inline; ancestor is Inline parent; ancestor = parent.Parent)
                                if (parent is Hyperlink { NavigateUri: { } uri })
                                {
                                    if (AllowedLink(uri)) picture["marks"] = new JsonArray(Node("link", null, new JsonObject { ["href"] = uri.OriginalString }));
                                    else Simplify("link-target");
                                }
                            target.Add(picture);
                        }
                        break;
                    case Span span:
                        if (span is Hyperlink { NavigateUri: null }) Simplify("link-target");
                        Inlines(span.Inlines, target, ref skip); break;
                    default:
                        Simplify("inline-content");
                        var plain = RunText(inline.ContentStart, inline.ContentEnd);
                        if (plain.Length > 0) target.Add(new JsonObject { ["type"] = "text", ["text"] = plain });
                        break;
                }
            }
        }

        private JsonArray Marks(Run run)
        {
            if (run.FontStretch != FontStretches.Normal || run.FlowDirection != FlowDirection.LeftToRight) Simplify("text-direction-or-stretch");
            var marks = new JsonArray();
            void Mark(string name, JsonObject? attrs = null) => marks.Add(Node(name, null, attrs));
            var header = HeaderAncestor(run);
            if (run.FontWeight != FontWeights.Bold && run.FontWeight != FontWeights.Normal) Simplify("font-weight");
            var bold = Bold(run.FontWeight);
            if (bold && (!header || LocalWeight(run))) Mark("bold");
            if (run.FontStyle != FontStyles.Normal)
            {
                if (run.FontStyle != FontStyles.Italic) Simplify("font-style");
                Mark("italic");
            }
            for (DependencyObject? element = run; element is Inline inline; element = inline.Parent)
            {
                if (inline is Hyperlink link && link.NavigateUri is { } uri)
                {
                    if (AllowedLink(uri)) Mark("link", new() { ["href"] = uri.OriginalString });
                    else Simplify("link-target");
                }
                foreach (var decoration in inline.TextDecorations ?? [])
                {
                    if (decoration.Pen is not null || decoration.PenOffset != 0) Simplify("text-decoration");
                    var type = decoration.Location switch { TextDecorationLocation.Underline => "underline", TextDecorationLocation.Strikethrough => "strike", _ => Simplified<string?>("text-decoration", null) };
                    if (type is not null && !marks.OfType<JsonObject>().Any(m => ScribDoc.Text(m["type"]) == type)) Mark(type);
                }
            }
            if (run.BaselineAlignment == BaselineAlignment.Subscript) Mark("subscript");
            else if (run.BaselineAlignment == BaselineAlignment.Superscript) Mark("superscript");
            else if (run.BaselineAlignment != BaselineAlignment.Baseline) Simplify("baseline");
            var style = new JsonObject();
            if (header && !bold) style["fontWeight"] = "normal";
            var family = PrimaryFamily(run.FontFamily.Source);
            if (family != PrimaryFamily(_note.FontFamily)) style["fontFamily"] = family;
            if (Math.Abs(run.FontSize - _note.FontSize) > .01) style["fontSize"] = run.FontSize.ToString("0.####", CultureInfo.InvariantCulture) + "px";
            if ((SpecifiedBrush(run, TextElement.ForegroundProperty) ?? (run.Foreground as SolidColorBrush)?.Color) is { } foreground
                && !ThemeColor(foreground)) style["color"] = Color(foreground);
            if (style.Count > 0) Mark("textStyle", style);
            if (SpecifiedBrush(run, TextElement.BackgroundProperty) is { A: > 0 } background) Mark("highlight", new() { ["color"] = Color(background) });
            return marks;
        }

        private Color? SpecifiedBrush(TextElement element, DependencyProperty property)
        {
            for (DependencyObject? current = element; current is TextElement text; current = text.Parent)
            {
                if (property == TextElement.BackgroundProperty && text is TableCell or TableRow or TableRowGroup or Table) break;
                var value = text.ReadLocalValue(property);
                if (value == DependencyProperty.UnsetValue || value is null) continue;
                return value is SolidColorBrush brush ? brush.Color : Simplified<Color?>("text-brush", null);
            }
            return null;
        }

        private static bool HeaderAncestor(TextElement element)
        {
            if (NoteTableData.Ancestor<TableRow>(element) is not { FontWeight: var weight, Background: not null } row
                || weight != FontWeights.Bold || NoteTableData.Ancestor<Table>(row) is not { } table) return false;
            foreach (TableRowGroup group in table.RowGroups)
                if (group.Rows.Count > 0) return ReferenceEquals(group.Rows[0], row);
            return false;
        }

        private static bool LocalWeight(TextElement element)
        {
            for (TextElement? current = element; current is not null and not TableRow; current = current.Parent as TextElement)
                if (current.ReadLocalValue(TextElement.FontWeightProperty) != DependencyProperty.UnsetValue) return true;
            return false;
        }

        // Block decoration the editor has no equivalent for: right margins, backgrounds, borders,
        // padding and right-to-left blocks. Simplifying leaves it out.
        private void CheckBlock(Block block)
        {
            // The old list engine's left padding is a calculated marker gutter, not authored spacing.
            CheckBlockValues(block is DocumentList ? new Thickness(0, block.Padding.Top, block.Padding.Right, block.Padding.Bottom) : block.Padding, block.BorderThickness);
            if (block.FlowDirection != FlowDirection.LeftToRight || Finite(block.Margin.Right) != 0
                || block.Background is not null && block.Background is not SolidColorBrush { Color.A: 0 }) Simplify("block-formatting");
            if (block is Section && new[] { block.Margin.Left, block.Margin.Top, block.Margin.Bottom }.Any(v => Finite(v) != 0))
                Simplify("section-spacing");
            if (block is DocumentList && (Finite(block.Margin.Left) < 0 || Finite(block.Margin.Top) != 0 || Finite(block.Margin.Bottom) != 0))
                Simplify("list-spacing");
        }
        private void CheckBlockValues(Thickness padding, Thickness border)
        {
            if (new[] { padding.Left, padding.Right, padding.Top, padding.Bottom, border.Left, border.Right, border.Top, border.Bottom }.Any(v => Finite(v) != 0))
                Simplify("block-padding-or-border");
        }
    }

    private static bool Bold(FontWeight weight) => weight.ToOpenTypeWeight() >= FontWeights.SemiBold.ToOpenTypeWeight();

    private static IEnumerable<Run> Runs(InlineCollection inlines)
    {
        foreach (Inline inline in inlines)
            if (inline is Run run) yield return run;
            else if (inline is Span span) foreach (var child in Runs(span.Inlines)) yield return child;
    }
    private static bool? CheckboxText(Paragraph p)
        => LegacyDocument.Checkbox(p, out _, out var check) ? check : null;
    private static bool AllowedLink(Uri uri) => uri.IsAbsoluteUri && uri.Scheme is "http" or "https" or "mailto" or "scriblucent-note";
    private static double Finite(double value) => double.IsFinite(value) ? value : 0;
    private static string PrimaryFamily(string? family) => (family ?? "Calibri").Split(',')[0].Trim().Trim('"', '\'');
    private static readonly Color ThemeText = System.Windows.Media.Color.FromRgb(0x1C, 0x1C, 0x1C);
    private static bool ThemeColor(Color color) => color.A == 255 && (color == Colors.White || color == ThemeText);
    private static string Color(Color color) => color.A == 255 ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
        : $"rgba({color.R}, {color.G}, {color.B}, {(color.A / 255.0).ToString("0.###", CultureInfo.InvariantCulture)})";
    private static void Add(JsonObject attrs, string key, double value) { if (double.IsFinite(value) && value != 0) attrs[key] = value; }
    private static JsonObject Node(string type, IEnumerable<JsonNode>? content, JsonObject? attrs = null)
    {
        var node = new JsonObject { ["type"] = type };
        if (content is not null) node["content"] = new JsonArray(content.ToArray());
        if (attrs is { Count: > 0 }) node["attrs"] = attrs;
        return node;
    }
}
