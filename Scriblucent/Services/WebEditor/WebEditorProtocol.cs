namespace Scriblucent.Services.WebEditor;

// The names the app and the editor page use for their messages. The page's src/protocol.ts holds
// the same lists, and WebEditorProtocolTests fails when the two differ, so a misspelled name is a
// build or test failure instead of a command that silently does nothing.

/// <summary>Messages the app sends to the page.</summary>
internal static class HostMessage
{
    internal const string PageNavigation = "pageNavigation";
    internal const string LoadStart = "loadStart";
    internal const string Load = "load";
    internal const string Flush = "flush";
    internal const string CopySelection = "copySelection";
    internal const string ParseClipboardHtml = "parseClipboardHtml";
    internal const string PrepareOutput = "prepareOutput";
    internal const string DrawSvg = "drawSvg";
    internal const string SelectionText = "selectionText";
    internal const string PictureInsertion = "pictureInsertion";
    internal const string SelectLink = "selectLink";
    internal const string Find = "find";
    internal const string FindStep = "findStep";
    internal const string ReplaceMatch = "replaceMatch";
    internal const string ReplaceAll = "replaceAll";
    internal const string Options = "options";
    internal const string Command = "command";
    internal const string Focus = "focus";
    internal const string SpellReset = "spellReset";
    internal const string SpellResults = "spellResults";
    internal const string Painted = "painted";
    internal const string ShowPlace = "showPlace";
    internal const string Embeds = "embeds";
}

/// <summary>Messages the page sends to the app, other than replies to requests.</summary>
internal static class PageMessage
{
    internal const string BlockLink = "blockLink";
    internal const string BlockMissing = "blockMissing";
    internal const string NoteAction = "noteAction";
    internal const string Ready = "ready";
    internal const string Changed = "changed";
    internal const string Snapshot = "snapshot";
    internal const string Selection = "selection";
    internal const string ContextMenu = "contextmenu";
    internal const string Counts = "counts";
    internal const string Shortcut = "shortcut";
    internal const string Link = "link";
    internal const string Zoom = "zoom";
    internal const string FontLines = "fontLines";
    internal const string SlashLink = "slashLink";
    internal const string SpellCheck = "spellCheck";
    internal const string ImageAction = "imageAction";
    internal const string DropFiles = "dropFiles";
    internal const string Invalid = "invalid";
    internal const string UnknownCommand = "unknownCommand";
    internal const string Embeds = "embeds";
}

/// <summary>Editing commands, sent in a <see cref="HostMessage.Command"/> message.</summary>
internal static class EditorCommand
{
    internal const string InsertBlock = "insertBlock";
    internal const string Container = "container";
    internal const string BlockLink = "blockLink";
    internal const string GoToBlock = "goToBlock";
    internal const string GoToPlace = "goToPlace";
    internal const string Attachment = "attachment";
    internal const string Embed = "embed";
    internal const string AudioState = "audioState";
    internal const string CalloutStyle = "calloutStyle";
    internal const string CancelInsertion = "cancelInsertion";
    internal const string Image = "image";
    internal const string Table = "table";
    internal const string PasteGrid = "pasteGrid";
    internal const string Bold = "bold";
    internal const string Italic = "italic";
    internal const string Underline = "underline";
    internal const string Strike = "strike";
    internal const string Undo = "undo";
    internal const string Redo = "redo";
    internal const string SelectAll = "selectAll";
    internal const string FieldSelectAll = "fieldSelectAll";
    internal const string FieldPaste = "fieldPaste";
    internal const string DeleteSelection = "deleteSelection";
    internal const string FontFamily = "fontFamily";
    internal const string FontSize = "fontSize";
    internal const string Color = "color";
    internal const string Highlight = "highlight";
    internal const string ClearFormatting = "clearFormatting";
    internal const string SetBlockType = "setBlockType";
    internal const string InsertDivider = "insertDivider";
    internal const string LineSpacing = "lineSpacing";
    internal const string RescaleIndent = "rescaleIndent";
    internal const string ToggleList = "toggleList";
    internal const string SetListStyle = "setListStyle";
    internal const string RemoveList = "removeList";
    internal const string ListIndent = "listIndent";
    internal const string ListOutdent = "listOutdent";
    internal const string RestartNumbering = "restartNumbering";
    internal const string ContinueNumbering = "continueNumbering";
    internal const string SetListStart = "setListStart";
    internal const string ToggleCheckbox = "toggleCheckbox";
    internal const string SwitchFormula = "switchFormula";
    internal const string EditFormula = "editFormula";
    internal const string FootnoteAction = "footnoteAction";
    internal const string FindClear = "findClear";
    internal const string ReplaceRange = "replaceRange";
    internal const string SetLink = "setLink";
    internal const string RemoveLink = "removeLink";
    internal const string ReplaceDocument = "replaceDocument";
    internal const string CutSelection = "cutSelection";
    internal const string PasteFragment = "pasteFragment";
    internal const string PasteDocument = "pasteDocument";
    internal const string Paste = "paste";
}

/// <summary>Actions of the <see cref="EditorCommand.Table"/> command.</summary>
internal static class TableAction
{
    internal const string Insert = "insert";
    internal const string PasteTable = "pasteTable";
    internal const string Fit = "fit";
    internal const string Distribute = "distribute";
    internal const string Header = "header";
    internal const string Shade = "shade";
    internal const string Align = "align";
    internal const string RowAbove = "rowAbove";
    internal const string RowBelow = "rowBelow";
    internal const string ColumnLeft = "columnLeft";
    internal const string ColumnRight = "columnRight";
    internal const string DuplicateRow = "duplicateRow";
    internal const string DuplicateColumn = "duplicateColumn";
    internal const string MoveRowUp = "moveRowUp";
    internal const string MoveRowDown = "moveRowDown";
    internal const string MoveColumnLeft = "moveColumnLeft";
    internal const string MoveColumnRight = "moveColumnRight";
    internal const string ClearCell = "clearCell";
    internal const string ClearRow = "clearRow";
    internal const string ClearColumn = "clearColumn";
    internal const string SelectRow = "selectRow";
    internal const string SelectColumn = "selectColumn";
    internal const string SelectTable = "selectTable";
    internal const string DeleteRow = "deleteRow";
    internal const string DeleteColumn = "deleteColumn";
    internal const string DeleteTable = "deleteTable";
    internal const string MergeCells = "mergeCells";
    internal const string SplitCell = "splitCell";
}

/// <summary>Actions of the <see cref="EditorCommand.Image"/> command.</summary>
internal static class PictureAction
{
    internal const string Insert = "insert";
    internal const string Update = "update";
    internal const string Delete = "delete";
    internal const string Lock = "lock";
    internal const string Forward = "forward";
    internal const string Backward = "backward";
}
