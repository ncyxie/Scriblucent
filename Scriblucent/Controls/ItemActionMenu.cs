using System.Windows.Controls;
using System.Windows.Threading;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls;

/// <summary>The menu of flashcards, a quiz or a mind map, the same from its card on the dashboard and
/// its row in the side panel; each of the two runs what is chosen its own way.</summary>
internal static class ItemActionMenu
{
    internal static void Fill(ContextMenu menu, EditorDocumentKind kind, bool grouped, bool favorite, Action<PageAction> run, Action<Exception> failed)
        => Fill(menu, PageActionCatalog.ItemMenu(grouped).Select(group => group.Select(action =>
            (action == PageAction.Delete && kind == EditorDocumentKind.Flashcards ? "DeleteFlashcardSet" : PageActionCatalog.HeaderKey(action, favorite),
                true, (Action)(() => run(action))))), failed);

    /// <summary>Items in groups, a line between them; what was in the menu before goes.</summary>
    internal static void Fill(ContextMenu menu, IEnumerable<IEnumerable<(string Key, bool Enabled, Action Run)>> groups, Action<Exception> failed)
    {
        menu.Items.Clear();
        foreach (var group in groups)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            foreach (var (key, enabled, run) in group)
            {
                var item = new MenuItem { Header = LocalizationService.GetString(key), IsEnabled = enabled };
                // After the menu has closed and given the keyboard back.
                item.Click += (_, _) => item.Dispatcher.BeginInvoke(() =>
                {
                    try { run(); }
                    catch (System.IO.IOException error) { failed(error); }
                }, DispatcherPriority.Input);
                menu.Items.Add(item);
            }
        }
    }
}
