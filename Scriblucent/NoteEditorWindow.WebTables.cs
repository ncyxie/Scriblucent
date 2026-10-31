using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent;

public partial class NoteEditorWindow
{
    private bool? _tableToolsContext;
    private void UpdateTableToolsState()
    {
        var inside = WebStateFlag("inTable");
        if (_tableToolsContext == inside) return;
        _tableToolsContext = inside;
        InsertTableButton.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(inside ? "[TableToolsHint]" : "[InsertTable]") { Source = FindResource("Loc") });
    }
    private void WebTableCommand(string action, JsonObject? args = null)
    {
        args ??= new JsonObject();
        args["action"] = action;
        SendWebEditorCommand("table", args);
    }

    private void OpenWebTableTools()
    {
        if (_webToolbarState?["table"] is not JsonObject table) { OpenTableSizePicker(); return; }
        var info = (JsonObject)_webToolbarState.DeepClone();
        info["table"] = table.DeepClone();
        OpenWebEditorMenu(new Point(), info, InsertTableButton, PlacementMode.Bottom);
    }

    private void AddWebTableMenu(ContextMenu menu, JsonObject table)
    {
        var rectangular = ScribDoc.Flag(table["rectangular"]) == true;
        var row = ScribDoc.Integer(table["row"]) ?? 0;
        var column = ScribDoc.Integer(table["column"]) ?? 0;
        var rows = ScribDoc.Integer(table["rows"]) ?? 1;
        var columns = ScribDoc.Integer(table["columns"]) ?? 1;
        MenuItem Item(ItemsControl parent, string key, string action, bool enabled = true, JsonNode? value = null)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key), Tag = key, IsEnabled = enabled };
            item.Click += (_, _) => WebTableCommand(action, new JsonObject { ["value"] = value?.DeepClone() });
            parent.Items.Add(item);
            return item;
        }
        MenuItem Group(string key)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key), Tag = key };
            menu.Items.Add(item);
            return item;
        }
        var insertAnother = new MenuItem { Header = LocalizationService.GetString("InsertAnotherTable"), Tag = "InsertAnotherTable" };
        insertAnother.Click += (_, _) => OpenTableSizePicker();
        menu.Items.Add(insertAnother);
        menu.Items.Add(new Separator());
        var layout = Group("TableLayout");
        Item(layout, "TableFitToNote", "fit");
        Item(layout, "TableDistributeColumns", "distribute");
        var header = Item(menu, "TableHeaderRow", "header");
        header.IsCheckable = true;
        header.IsChecked = ScribDoc.Flag(table["header"]) == true;
        var shading = Group("TableCellShading");
        foreach (var (key, value) in new (string, string?)[]
        {
            ("None", null), ("Gray", "rgba(128,128,128,0.176)"), ("Blue", "rgba(80,140,230,0.216)"),
            ("Green", "rgba(70,170,105,0.216)"), ("Yellow", "rgba(220,175,50,0.216)"), ("Red", "rgba(220,85,90,0.216)")
        }) Item(shading, "TableShading" + key, "shade", value: value is null ? null : JsonValue.Create(value));
        menu.Items.Add(new Separator());
        var insert = Group("TableInsert");
        Item(insert, "TableInsertRowAbove", "rowAbove", rectangular);
        Item(insert, "TableInsertRowBelow", "rowBelow", rectangular);
        insert.Items.Add(new Separator());
        Item(insert, "TableInsertColumnLeft", "columnLeft", rectangular);
        Item(insert, "TableInsertColumnRight", "columnRight", rectangular);
        var duplicate = Group("TableDuplicate");
        Item(duplicate, "TableDuplicateRow", "duplicateRow", rectangular);
        Item(duplicate, "TableDuplicateColumn", "duplicateColumn", rectangular);
        var move = Group("TableMove");
        Item(move, "TableMoveRowUp", "moveRowUp", rectangular && row > 0);
        Item(move, "TableMoveRowDown", "moveRowDown", rectangular && row < rows - 1);
        move.Items.Add(new Separator());
        Item(move, "TableMoveColumnLeft", "moveColumnLeft", rectangular && column > 0);
        Item(move, "TableMoveColumnRight", "moveColumnRight", rectangular && column < columns - 1);
        var clear = Group("TableClear");
        Item(clear, "TableClearCell", "clearCell");
        Item(clear, "TableClearRow", "clearRow");
        Item(clear, "TableClearColumn", "clearColumn");
        var align = Group("TableAlign");
        Item(align, "TableAlignLeft", "align", value: JsonValue.Create("left"));
        Item(align, "TableAlignCenter", "align", value: JsonValue.Create("center"));
        Item(align, "TableAlignRight", "align", value: JsonValue.Create("right"));
        var select = Group("TableSelect");
        Item(select, "TableSelectRow", "selectRow");
        Item(select, "TableSelectColumn", "selectColumn");
        Item(select, "TableSelectTable", "selectTable");
        var delete = Group("TableDelete");
        Item(delete, "TableDeleteRow", "deleteRow", rectangular);
        Item(delete, "TableDeleteColumn", "deleteColumn", rectangular);
        delete.Items.Add(new Separator());
        Item(delete, "TableDeleteTable", "deleteTable");
        menu.Items.Add(new Separator());
    }

    private void PasteWebTable()
    {
        if (TryGetClipboard() is not { } data || !NoteTableData.TryReadGrid(data, out var grid)) return;
        WebTableCommand("pasteTable", new JsonObject { ["grid"] = JsonSerializerGrid(grid) });
    }

    private static JsonArray JsonSerializerGrid(string[][] grid)
        => new(grid.Select(row => (JsonNode)new JsonArray(row.Select(cell => (JsonNode?)JsonValue.Create(cell)).ToArray())).ToArray());
}
