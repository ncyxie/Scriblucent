using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Scriblucent.Services.WebEditor;

/// <summary>
/// Writes a note as RTF, the form in which Word takes text with its pictures. Straight from the
/// note's blocks: through a FlowDocument and WPF's own writer, a very long note took seconds.
/// Lengths in the note are pixels; RTF counts in twips (15 a pixel) and half points (1.5 a pixel).
/// </summary>
internal sealed class RichTextWriter
{
    /// <summary>What a block inherits from those around it. Left is in twips.</summary>
    private sealed record Place(int Left = 0, string? Color = null, string? Fill = null, bool Quote = false, bool Bold = false, string? Align = null, int Table = 0, ListPlace? List = null);
    private sealed record ListPlace(int Id, int Level);
    private sealed record Level(int Format, string Bullet, int Start);

    private const int MaxLevels = 9, MarkerWidth = 360;
    private const string CodeFont = "Consolas", MathFont = "Cambria Math";

    private readonly StringBuilder _body = new();
    /// <summary>The footnotes' words, by id: in RTF they stand where their number is, and the reader numbers them.</summary>
    private readonly Dictionary<string, JsonObject> _footnotes = [];
    private readonly Dictionary<string, int> _fonts = [], _colors = [];
    private readonly Dictionary<string, double> _fontLines = [];
    private readonly List<Level?[]> _lists = [];
    private readonly string _directory, _family;
    private readonly double _size, _lineSpacing;
    private readonly int _step;
    /// <summary>Where the last paragraph's end was written; before anything, after a table, nowhere.</summary>
    private int _lastEnd = -1;
    /// <summary>The list marker or checkbox the next paragraph begins with.</summary>
    private string? _marker;

    private RichTextWriter(string directory, string family, double size, double lineSpacing, double indent)
    {
        (_directory, _family, _size, _lineSpacing) = (directory, family, size > 0 ? size : 14, lineSpacing);
        _step = Twips(Math.Max(24, indent));
        Font(family);
    }

    internal static string Write(JsonObject doc, string directory, string family, double size, double lineSpacing, double indent)
    {
        var writer = new RichTextWriter(directory, family, size, lineSpacing, indent);
        foreach (var note in ScribDocFootnotes.Notes(ScribDocFootnotes.List(doc))) if (ScribDoc.Text(Attrs(note)?["id"]) is { } id) writer._footnotes.TryAdd(id, note);
        writer.Blocks(doc, new Place());
        return writer.Whole();
    }

    private string Whole()
    {
        var text = new StringBuilder(_body.Length + 4096).Append(@"{\rtf1\ansi\ansicpg1252\uc1\deff0{\fonttbl");
        foreach (var (name, index) in _fonts) { text.Append(@"{\f").Append(index).Append(@"\fcharset0 "); Escape(text, name.Replace(";", "")); text.Append(";}"); }
        text.Append(@"}{\colortbl;");
        foreach (var color in _colors.Keys)
            text.Append(@"\red").Append(Hex(color, 0)).Append(@"\green").Append(Hex(color, 2)).Append(@"\blue").Append(Hex(color, 4)).Append(';');
        text.Append("}\n");
        if (_lists.Count > 0) Lists(text);
        // Word takes them for endnotes unless told where they stand.
        if (_footnotes.Count > 0) text.Append(@"\ftnbj");
        return text.Append(_body).Append('}').ToString();

        static int Hex(string color, int at) => int.Parse(color.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private void Lists(StringBuilder text)
    {
        text.Append(@"{\*\listtable");
        for (var id = 1; id <= _lists.Count; id++)
        {
            text.Append(@"{\list\listtemplateid").Append(id).Append(@"\listhybrid");
            for (var at = 0; at < MaxLevels; at++)
            {
                var (format, bullet, start) = _lists[id - 1][at] ?? new Level(0, "", 1);
                text.Append(@"{\listlevel\levelnfc").Append(format).Append(@"\levelnfcn").Append(format).Append(@"\leveljc0\leveljcn0\levelfollow0\levelstartat").Append(start).Append(@"\levelspace0\levelindent0{\leveltext");
                if (bullet.Length > 0) { text.Append(@"\'01"); Escape(text, bullet); text.Append(@";}{\levelnumbers;}"); }
                else text.Append(@"\'02\'0").Append(at).Append(@".;}{\levelnumbers\'01;}");
                text.Append(@"\fi-").Append(MarkerWidth).Append(@"\li").Append(_step * (at + 1)).Append('}');
            }
            text.Append(@"{\listname ;}\listid").Append(id).Append('}');
        }
        text.Append(@"}{\*\listoverridetable");
        for (var id = 1; id <= _lists.Count; id++) text.Append(@"{\listoverride\listid").Append(id).Append(@"\listoverridecount0\ls").Append(id).Append('}');
        text.Append("}\n");
    }

    private static IEnumerable<JsonObject> Children(JsonObject node) => (node["content"] as JsonArray)?.OfType<JsonObject>() ?? [];
    private static JsonObject? Attrs(JsonObject node) => node["attrs"] as JsonObject;
    private static int Twips(double pixels) => (int)Math.Round(pixels * 15);

    private void Blocks(JsonObject parent, Place place) { foreach (var block in Children(parent)) Block(block, place); }

    private void Block(JsonObject block, Place place)
    {
        var attrs = Attrs(block);
        switch (ScribDoc.Text(block["type"]))
        {
            case "paragraph" or "toggleTitle":
                Paragraph(block, place);
                break;
            case "heading":
                Heading(block, ScribDoc.Integer(attrs?["level"]) ?? 1, place);
                break;
            case "toggle":
                foreach (var child in Children(block))
                    if (ScribDoc.Text(child["type"]) == "toggleTitle" && ScribDoc.Integer(attrs?["level"]) is > 0 and var level) Heading(child, level, place);
                    else Block(child, place);
                break;
            case "toggleBody" or "columns" or "column":
                Blocks(block, place);
                break;
            case "blockquote":
                Blocks(block, place with { Left = place.Left + Twips(13), Quote = true });
                break;
            case "callout":
                var kind = ScribDoc.Text(attrs?["kind"]);
                var tint = Rgb(ScribDoc.Text(attrs?["tint"])) ?? Rgb(ScribDocCallouts.Color(kind));
                var box = place with { Left = place.Left + Twips(10), Fill = Mixed(tint, 0.1) };
                Line(ScribDocCallouts.Title(ScribDoc.Text(attrs?["title"]), kind), box with { Color = Rgb(ScribDoc.Text(attrs?["titleColor"])) ?? tint, Bold = true }, before: 4, after: 2);
                Blocks(block, box);
                break;
            case "codeBlock":
                Line(string.Concat(Children(block).Select(node => ScribDoc.Text(node["text"]))), place with { Fill = Mixed("7F7F7F", 0.12) }, 3, 3, CodeFont, _size * 0.93);
                break;
            case "mathBlock":
                Line(ScribDoc.Text(attrs?["latex"]) ?? "", place with { Align = "center" }, 4, 4, MathFont, ScribDocFlowBuilder.FontSize(attrs?["fontSize"]), italic: true);
                break;
            case "attachment":
                Line("[" + (ScribDoc.Text(attrs?["name"]) ?? "Attachment") + "]", place, 4, 4);
                break;
            case "horizontalRule":
                Start(place, 0, @"\sb90\sa90\brdrb\brdrs\brdrw15\brsp20\brdrcf" + Color("BFBFBF"));
                _body.Append(@"\fs2 ");
                End();
                break;
            case "bulletList" or "orderedList" or "taskList":
                List(block, place);
                break;
            case "table":
                Table(block, place);
                break;
            case "image":
                Start(place); Picture(block); End();
                break;
        }
    }

    // ---- paragraphs

    private void Heading(JsonObject block, int level, Place place)
    {
        var style = AppSettingsService.Load().Heading(Math.Clamp(level, 1, 6));
        Paragraph(block, place with { Bold = style.Bold, Color = Rgb(style.Color) ?? place.Color }, style, _size * 0.5, _size * 0.15);
    }

    /// <summary>A paragraph of the app's own words: a callout's title, a block of code.</summary>
    private void Line(string text, Place place, double before, double after, string? font = null, double? size = null, bool italic = false)
    {
        Start(place, 0, Spacing(before, after));
        Look(place, font ?? _family, size ?? _size, italic);
        Escape(_body, text);
        End();
    }

    private void Paragraph(JsonObject block, Place place, Models.NoteHeadingStyle? heading = null, double before = 0, double after = 0)
    {
        var attrs = Attrs(block);
        var size = heading is null ? _size : _size * heading.SizePercent / 100;
        var family = heading?.FontFamily ?? _family;
        var children = Children(block).ToList();
        var bold = place.Bold; var italic = heading?.Italic == true;
        if (children.Count == 0)
            foreach (var mark in (attrs?["emptyMarks"] as JsonArray ?? []).OfType<JsonObject>())
            {
                bold |= ScribDoc.Text(mark["type"]) == "bold"; italic |= ScribDoc.Text(mark["type"]) == "italic";
                family = Family(Attrs(mark)) ?? family; size = ScribDocFlowBuilder.FontSize(Attrs(mark)?["fontSize"]) ?? size;
            }
        var shape = Spacing(ScribDoc.Number(attrs?["spaceBefore"]) ?? before, ScribDoc.Number(attrs?["spaceAfter"]) ?? after);
        // Its own line spacing, or the note's; single spacing is the font's natural line.
        double? spacing = ScribDoc.Number(attrs?["lineHeight"]) is > 0 and var own ? own : Math.Abs(_lineSpacing - 1) >= 0.001 ? _lineSpacing : null;
        if (spacing is { } multiplier)
        {
            var line = children.Select(node => TextStyle(node) is { } style
                ? (ScribDocFlowBuilder.FontSize(style["fontSize"]) ?? size) * FontLine(Family(style) ?? family) : size * FontLine(family)).DefaultIfEmpty(size * FontLine(family)).Max();
            shape += $@"\sl{Math.Max(15, Twips(line * multiplier))}\slmult0";
        }
        Start(place with { Left = place.Left + Twips(Math.Max(0, ScribDoc.Number(attrs?["indent"]) ?? 0)), Align = ScribDoc.Text(attrs?["textAlign"]) ?? place.Align }, Twips(ScribDoc.Number(attrs?["firstLineIndent"]) ?? 0), shape);
        Look(place with { Bold = bold }, family, size, italic);
        if (heading?.Underline == true) _body.Append(@"\ul ");
        foreach (var node in children) Inline(node, size, family);
        End();
    }

    private static string Spacing(double before, double after) => (before > 0 ? @"\sb" + Twips(before) : "") + (after > 0 ? @"\sa" + Twips(after) : "");

    private void Start(Place place, int first = 0, string shape = "")
    {
        _body.Append(@"\pard\plain\ltrpar");
        if (place.Table > 0) _body.Append(@"\intbl\itap").Append(place.Table);
        if (_marker is { } marker && place.List is { } list)
        {
            // The marker as text comes first, for programs that do not number by themselves.
            _body.Append(@"{\listtext ").Append(marker).Append(@"\tab}\ls").Append(list.Id).Append(@"\ilvl").Append(list.Level).Append(@"\jclisttab\tx").Append(place.Left);
            first = -MarkerWidth;
        }
        else if (_marker is not null) first = -Twips(_size * 1.15);
        _body.Append(@"\li").Append(place.Left).Append(@"\fi").Append(first).Append(shape).Append(place.Align switch { "center" => @"\qc", "right" => @"\qr", "justify" => @"\qj", _ => @"\ql" });
        if (place.Quote) _body.Append(@"\brdrl\brdrs\brdrw45\brsp150\brdrcf").Append(Color("4169E1"));
        if (place.Fill is { } fill) _body.Append(@"\cbpat").Append(Color(fill));
    }

    private void End()
    {
        _marker = null;
        _lastEnd = _body.Length;
        _body.Append("\\par\n");
    }

    /// <summary>How the text of a paragraph looks where no mark of its own says otherwise.</summary>
    private void Look(Place place, string family, double size, bool italic)
    {
        _body.Append(@"\f").Append(Font(family)).Append(@"\fs").Append(HalfPoints(size));
        if (place.Bold) _body.Append(@"\b");
        if (italic) _body.Append(@"\i");
        if (place.Color is { } color) _body.Append(@"\cf").Append(Color(color));
        _body.Append(' ');
        // A checkbox is text: Word's lists have none.
        if (_marker is { } check && place.List is null) _body.Append(check);
    }

    private static int HalfPoints(double pixels) => Math.Max(2, (int)Math.Round(pixels * 1.5));

    // ---- text

    private static JsonObject? TextStyle(JsonObject node)
        => (node["marks"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(mark => ScribDoc.Text(mark["type"]) == "textStyle") is { } style ? Attrs(style) : null;
    private static string? Family(JsonObject? style) => ScribDoc.Text(style?["fontFamily"]) is { Length: > 0 } family ? family : null;

    private void Inline(JsonObject node, double size, string inheritedFamily)
    {
        switch (ScribDoc.Text(node["type"]))
        {
            case "hardBreak": _body.Append(@"\line "); return;
            case "image": Picture(node); return;
            case "mathInline":
                _body.Append(@"{\i\f").Append(Font(MathFont)).Append(' '); Escape(_body, ScribDoc.Text(Attrs(node)?["latex"]) ?? ""); _body.Append('}');
                return;
            case "footnoteRef":
                if (ScribDoc.Text(Attrs(node)?["id"]) is { } id && _footnotes.TryGetValue(id, out var words)) FootnoteWords(words);
                return;
            case "text": break;
            default: return;
        }
        var look = new StringBuilder(); string? link = null;
        foreach (var mark in (node["marks"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            var attrs = Attrs(mark);
            switch (ScribDoc.Text(mark["type"]))
            {
                case "bold": look.Append(@"\b"); break;
                case "italic": look.Append(@"\i"); break;
                case "underline": look.Append(@"\ul"); break;
                case "strike": look.Append(@"\strike"); break;
                case "subscript": look.Append(@"\sub"); break;
                case "superscript": look.Append(@"\super"); break;
                case "code": look.Append(@"\f").Append(Font(CodeFont)); break;
                case "highlight" when Rgb(ScribDoc.Text(attrs?["color"])) is { } highlight:
                    look.Append(@"\chshdng0\chcbpat").Append(Color(highlight)).Append(@"\cb").Append(Color(highlight)); break;
                case "textStyle":
                    if (Family(attrs) is { } family && family != inheritedFamily) look.Append(@"\f").Append(Font(family));
                    if (ScribDocFlowBuilder.FontSize(attrs?["fontSize"]) is { } own && own != size) look.Append(@"\fs").Append(HalfPoints(own));
                    if (Rgb(ScribDoc.Text(attrs?["color"])) is { } color) look.Append(@"\cf").Append(Color(color));
                    if (ScribDoc.Text(attrs?["fontWeight"]) == "normal") look.Append(@"\b0");
                    break;
                case "link" when ScribDoc.Text(attrs?["href"]) is { Length: > 0 } href && Uri.TryCreate(href, UriKind.Absolute, out _): link = href; break;
            }
        }
        var text = ScribDoc.Text(node["text"]) ?? "";
        if (link is not null)
        {
            _body.Append(@"{\field{\*\fldinst{HYPERLINK """); Escape(_body, link.Replace("\"", "%22")); _body.Append(@"""}}{\fldrslt{\ul\cf").Append(Color("4169E1")).Append(look).Append(' ');
            Escape(_body, text); _body.Append("}}}");
        }
        else if (look.Length > 0) { _body.Append('{').Append(look).Append(' '); Escape(_body, text); _body.Append('}'); }
        else Escape(_body, text);
    }

    private void FootnoteWords(JsonObject words)
    {
        var (end, marker) = (_lastEnd, _marker);
        var place = new Place(Left: Twips(_size * 1.15));
        _body.Append(@"{\super\chftn{\footnote ");
        // Its number stands before the first line, as a checkbox would.
        _marker = @"{\super\chftn} ";
        if (ScribDoc.Text(Children(words).FirstOrDefault()?["type"]) != "paragraph") Paragraph(new JsonObject(), place);
        foreach (var block in Children(words)) { Block(block, place); _marker = null; }
        // Its last paragraph ends with it.
        if (_lastEnd > 0) _body.Length = _lastEnd;
        _body.Append("}}");
        (_lastEnd, _marker) = (end, marker);
    }

    private static void Escape(StringBuilder target, string text)
    {
        foreach (var letter in text)
            switch (letter)
            {
                case '\\' or '{' or '}': target.Append('\\').Append(letter); break;
                case '\t': target.Append(@"\tab "); break;
                case '\n': target.Append(@"\line "); break;
                case < ' ': break;
                case < '\u0080': target.Append(letter); break;
                default: target.Append(@"\u").Append((short)letter).Append('?'); break;
            }
    }

    private void Picture(JsonObject node)
    {
        var attrs = Attrs(node); double width = ScribDoc.Number(attrs?["width"]) ?? 200, height = ScribDoc.Number(attrs?["height"]) ?? 150;
        if (NoteMediaStore.Resolve(_directory, ScribDoc.Text(attrs?["src"])) is { } path && NoteImageLoader.TryLoadFromFile(path, width, 1, out var image, out _) && image?.DisplaySource is { } source)
        {
            using var png = new MemoryStream();
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(source)); encoder.Save(png);
            _body.Append(@"{\*\shppict{\pict\picw").Append(source.PixelWidth).Append(@"\pich").Append(source.PixelHeight)
                .Append(@"\picwgoal").Append(Twips(width)).Append(@"\pichgoal").Append(Twips(height)).Append("\\pngblip\n")
                .Append(Convert.ToHexString(png.GetBuffer().AsSpan(0, (int)png.Length))).Append("}}");
        }
        else Escape(_body, "[" + Localization.LocalizationService.GetString("PictureUnavailable") + "]");
    }

    // ---- lists

    private void List(JsonObject block, Place place)
    {
        var attrs = Attrs(block); var type = ScribDoc.Text(block["type"]); var tasks = type == "taskList";
        var left = place.Left + (ScribDoc.Integer(attrs?["indent"]) ?? 0) * _step + _step;
        var start = ScribDoc.Integer(attrs?["start"]) is > 0 and var first ? first : 1;
        ListPlace? list = null; Level? level = null;
        if (!tasks)
        {
            level = type == "orderedList" ? new Level(ScribDoc.Text(attrs?["listStyle"]) switch { "upperRoman" => 1, "lowerRoman" => 2, "upperAlpha" => 3, "lowerAlpha" => 4, _ => 0 }, "", start)
                : new Level(23, ScribDoc.Text(attrs?["listStyle"]) switch { "circle" => "○", "square" => "■", _ => "•" }, 1);
            // A list inside another is a level of it, as far as its numbering agrees with what that level already is.
            var depth = place.List is { } outer ? outer.Level + 1 : 0;
            if (place.List is { } parent && depth < MaxLevels && (_lists[parent.Id - 1][depth] ??= level) == level) list = new(parent.Id, depth);
            else { _lists.Add(new Level?[MaxLevels]); depth = Math.Min(depth, MaxLevels - 1); _lists[^1][depth] = level; list = new(_lists.Count, depth); }
        }
        var index = 0;
        foreach (var item in Children(block))
        {
            var inside = place with { Left = left + Twips(Insets(Attrs(item)?["margin"])?[0] ?? 0), List = list };
            var marker = new StringBuilder();
            Escape(marker, ScribDocText.Marker(block, item, index) is var shown && tasks ? shown : shown.TrimEnd());
            _marker = marker.ToString(); index++;
            if (!Children(item).Any()) Paragraph(new JsonObject(), inside);
            foreach (var child in Children(item)) { Block(child, inside); _marker = null; }
        }
    }

    private static double[]? Insets(JsonNode? node) => node is JsonArray { Count: 4 } four ? [.. four.Select(side => ScribDoc.Number(side) ?? 0)] : null;

    // ---- tables

    private void Table(JsonObject block, Place place)
    {
        if (!ScribDocTables.TryRead(block, out var grid) || grid.Rows == 0) return;
        _marker = null;
        var rows = Children(block).ToList(); var depth = place.Table + 1;
        var edges = new int[grid.Columns + 1]; edges[0] = place.Left;
        for (var i = 0; i < grid.Columns; i++) edges[i + 1] = edges[i] + Math.Max(150, Twips(grid.Widths[i]));
        for (var r = 0; r < grid.Rows; r++)
        {
            var heading = Children(rows[r]).All(cell => ScribDoc.Text(cell["type"]) == "tableHeader");
            var shown = grid.Cells.Where(cell => cell.Row <= r && r < cell.Row + cell.RowSpan).OrderBy(cell => cell.Column).ToList();
            var row = new StringBuilder(@"\trowd\ltrrow\trleft").Append(place.Left).Append(@"\trpaddl90\trpaddr90\trpaddt60\trpaddb60\trpaddfl3\trpaddfr3\trpaddft3\trpaddfb3");
            foreach (var cell in shown)
            {
                var attrs = Attrs(cell.Node); var borders = Insets(attrs?["borderWidths"]) ?? [1, 1, 1, 1];
                if (cell.RowSpan > 1) row.Append(cell.Row == r ? @"\clvmgf" : @"\clvmrg");
                row.Append(@"\clvertalt");
                foreach (var (side, width) in new[] { ('l', borders[0]), ('t', borders[1]), ('r', borders[2]), ('b', borders[3]) })
                    row.Append(@"\clbrdr").Append(side).Append(width > 0 ? $@"\brdrs\brdrw{Math.Clamp(Twips(width), 1, 75)}\brdrcf{Color(Rgb(ScribDoc.Text(attrs?["borderColor"])) ?? "808080")}" : @"\brdrnone");
                if ((Rgb(ScribDoc.Text(attrs?["shading"])) ?? (ScribDoc.Text(cell.Node["type"]) == "tableHeader" ? Mixed("6080C0", 0.125) : null)) is { } fill) row.Append(@"\clcbpat").Append(Color(fill));
                row.Append(@"\cellx").Append(edges[Math.Min(grid.Columns, cell.Column + cell.ColumnSpan)]);
            }
            // The row says what it is before its text, and again after it, where Word looks.
            if (depth == 1) _body.Append(row).Append('\n');
            foreach (var cell in shown)
            {
                var inside = new Place(Table: depth, Bold: heading || ScribDoc.Text(cell.Node["type"]) == "tableHeader", Align: ScribDoc.Text(Attrs(cell.Node)?["align"]));
                var before = _body.Length;
                if (cell.Row == r) Blocks(cell.Node, inside);
                // A cell ends with a paragraph of its own.
                if (_lastEnd < before) Paragraph(new JsonObject(), inside);
                _body.Length = _lastEnd; _body.Append(depth == 1 ? "\\cell\n" : "\\nestcell{\\nonesttables\\par}\n");
            }
            if (depth == 1) _body.Append(row).Append("\\row\n"); else _body.Append(@"{\*\nesttableprops").Append(row).Append("\\nestrow}{\\nonesttables\\par}\n");
        }
        _lastEnd = -1;
    }

    // ---- fonts and colours

    private int Font(string family)
    {
        // A list of fonts, as the page writes one: Word knows only names.
        var name = family.Split(',')[0].Trim().Trim('"', '\'');
        if (!_fonts.TryGetValue(name, out var index)) _fonts[name] = index = _fonts.Count;
        return index;
    }

    private double FontLine(string family)
    {
        if (_fontLines.TryGetValue(family, out var line)) return line;
        try { line = new FontFamily(family).LineSpacing; } catch (ArgumentException) { line = 1.2; }
        return _fontLines[family] = line;
    }

    /// <summary>The colour's number in the file; 0 is the reader's own text colour.</summary>
    private int Color(string rgb)
    {
        if (!_colors.TryGetValue(rgb, out var index)) _colors[rgb] = index = _colors.Count + 1;
        return index;
    }

    private static string Rgb(Color color) => Mixed($"{color.R:X2}{color.G:X2}{color.B:X2}", color.A / 255.0);
    private static string? Rgb(string? color) => ScribDocFlowBuilder.TryColor(color) is { } known ? Rgb(known) : null;

    /// <summary>A colour laid thinly over white paper: RTF knows no transparency.</summary>
    private static string Mixed(string rgb, double strength)
        => string.Concat(Convert.FromHexString(rgb).Select(part => ((byte)Math.Round(255 - (255 - part) * strength)).ToString("X2", CultureInfo.InvariantCulture)));
}
