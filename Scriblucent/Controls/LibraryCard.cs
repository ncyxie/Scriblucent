using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Library;

namespace Scriblucent.Controls;

/// <summary>A document's card on its dashboard, whichever kind it is of. What stands on it is the page's
/// one template for a card, and what only that kind shows (its dictionary in Looks).</summary>
public sealed class LibraryCard : Border
{
    public LibraryCard() => DataContextChanged += (_, _) =>
    {
        // Lit as the place to drop on, and then used for another document.
        if (CollectionSelectionFrame.For(this)?.Face is { } face) DropArea.Leave(face);
    };

    /// <summary>What is seen of it: all but its shadow and the room around it. What moves is this.</summary>
    internal Border Face => ((Panel)Child).Children.OfType<SurfaceMaterialBorder>().First();

    /// <summary>Its "...", under which its menu opens for the keyboard.</summary>
    internal Button MenuButton => Parts(this).OfType<CardActions>().First().Children.OfType<Button>().Last();

    private static IEnumerable<DependencyObject> Parts(DependencyObject under)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(under); i++)
        {
            var part = VisualTreeHelper.GetChild(under, i);
            if (part is UIElement { Visibility: Visibility.Collapsed }) continue;
            yield return part;
            // A button is one thing, whatever is drawn on it.
            if (part is not ButtonBase) foreach (var inner in Parts(part)) yield return inner;
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new CardPeer(this);

    /// <summary>
    /// A card reads as one item: its title, with what else stands on it as its description, and only its
    /// buttons inside. Each text, picture and shadow layer of its own would be one more element that WPF
    /// builds and announces for every card shown while any UI Automation client listens (many programs
    /// do), which made a card cost four times as much.
    /// </summary>
    private sealed class CardPeer(LibraryCard owner) : FrameworkElementAutomationPeer(owner)
    {
        private string Title => (owner.DataContext as ILibraryItem)?.Title ?? string.Empty;
        protected override string GetClassNameCore() => nameof(LibraryCard);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetNameCore() => Title;
        protected override string GetHelpTextCore() => string.Join(" · ", Parts(owner)
            .Select(part => part switch { TextBlock text => text.Text, NotePreviewPresenter preview => CreatePeerForElement(preview).GetName(), _ => null })
            .Where(text => !string.IsNullOrWhiteSpace(text) && text != Title));
        protected override List<AutomationPeer> GetChildrenCore() => [.. Parts(owner).OfType<ButtonBase>().Select(CreatePeerForElement).OfType<AutomationPeer>()];
    }
}
