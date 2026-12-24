using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scriblucent.Controls;
using Scriblucent.Icons;
using Scriblucent.Models;

namespace Scriblucent.Services;

public enum EditorDocumentKind { Note, Flashcards, Quiz, MindMap }
public readonly record struct EditorDocumentKey(EditorDocumentKind Kind, Guid Id);

/// <summary>The retained controller owns editing state; the workspace owns window lifetime.</summary>
public interface IHostedDocumentEditor
{
    string WorkspaceTitle { get; }
    /// <summary>It holds something that is not saved.</summary>
    bool WorkspaceDirty { get; }
    /// <summary>What it holds is whole: not while it opens, or something writes into it.</summary>
    bool WorkspaceCanSave { get; }
    /// <summary>The person changed something.</summary>
    event Action? WorkspaceStateChanged;
    /// <param name="save">Saves it, and tells later whether it was.</param>
    FrameworkElement AttachToWorkspace(Window owner, Action<Action<bool>?> save, Action close);
    /// <summary>Completed once the content can be seen whole; a new window waits for it.</summary>
    Task WorkspaceReady => Task.CompletedTask;
    /// <summary>Takes in what its fields still hold to themselves.</summary>
    /// <param name="exact">With the last keystroke too, for which the editor may have to be asked.</param>
    void CommitWorkspaceEdits(bool exact = false);
    /// <summary>Takes note of what the editor holds now, and returns what marks just that as saved:
    /// a write takes a while, and what is typed meanwhile is not in it.</summary>
    Action CaptureSaved();
    void SetWorkspaceActive(bool active);
    /// <summary>A key pressed in the window while this document is in front, wherever in it the keyboard
    /// is: on a tab or a button just pressed too, but not in the pages beside it.</summary>
    void WorkspaceKeyDown(System.Windows.Input.KeyEventArgs e) { }
    void DisposeWorkspaceEditor();
    /// <summary>Opens the kept versions; the workspace sets it for the kinds whose versions the library keeps.</summary>
    Action? OpenHistory { get => null; set { } }
}

internal sealed class EditorSession : IDisposable
{
    public required EditorDocumentKey Key { get; init; }
    public required IHostedDocumentEditor Editor { get; init; }
    public required FrameworkElement Content { get; init; }
    /// <summary>Hands over what the editor holds; told later whether it was saved. True: with the last
    /// keystroke, for which the editor may have to be asked; false: what it reported by itself will do.</summary>
    public required Action<bool, Action<bool>> Save { get; init; }
    /// <summary>Whether its library is there to be saved in.</summary>
    public Func<bool>? LibraryReady { get; init; }
    public bool CanSave => Editor.WorkspaceCanSave && LibraryReady?.Invoke() != false;
    public SaveClock Clock { get; } = new();
    /// <summary>What it holds this moment is handed over to be written. Returns what marks it as saved.</summary>
    public Action Capture()
    {
        Clock.Taken();
        return Editor.CaptureSaved();
    }
    /// <summary>The last save did not reach the disk.</summary>
    public bool SaveFailed { get; set; }
    /// <summary>When its editing began: its History keeps what it was then.</summary>
    public DateTime OpenedAt { get; } = DateTime.UtcNow;
    public EditorTitleStatus? Status => Content.FindName("EditedIndicatorText") as EditorTitleStatus;
    /// <summary>What was handed over is still being written.</summary>
    public bool IsSaving => Saves > 0;
    public int Saves { get; set; }
    public AppIconKind Icon => Library.DocumentKinds.Icon(Key.Kind);
    /// <summary>Made for the person (by AI) and in no library yet: to be saved as it is.</summary>
    public bool IsDraft { get; set; }
    public bool HasEntered { get; set; }
    public IInputElement? FocusTarget { get; set; }
    public bool IsDisposed { get; private set; }
    public bool IsDirty => IsDraft || Editor.WorkspaceDirty;
    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        Scriblucent.Animations.HostedEditorMotion.Settle(Content);
        Scriblucent.Animations.UiMotion.Cleanup(Content);
        Editor.DisposeWorkspaceEditor();
    }
}

internal static class EditorHosting
{
    public static T Clone<T>(T document) => document is NoteDocument note
        ? (T)(object)CloneNote(note)
        : JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(document))!;

    private static NoteDocument CloneNote(NoteDocument source)
    {
        // Serialized note/history content and legacy photo data are immutable strings. Keep those
        // references rather than round-tripping megabytes of text merely to isolate small lists.
        var copy = Copy(source);
        copy.Tags = source.Tags is null ? [] : [.. source.Tags];
        copy.Images = source.Images?.Select(Copy).ToList() ?? [];
        copy.Attachments = source.Attachments?.Select(f => f.Clone()).ToList() ?? [];
        copy.Schedules = source.Schedules?.Select(Copy).ToList() ?? [];
        copy.EditHistory = source.EditHistory?.Select(h => h.Clone()).ToList() ?? [];
        foreach (var history in copy.EditHistory)
        {
            history.Images = history.Images?.Select(Copy).ToList();
            history.Attachments = history.Attachments?.Select(f => f.Clone()).ToList();
        }
        return copy;
    }
    /// <summary>A copy that shares what the original refers to: a whole library's notes are copied for
    /// each save, on the window's thread, and property by property that took it 13 ms.</summary>
    internal static T Copy<T>(T source) where T : class => (T)Shallow(source);
    private static readonly Func<object, object> Shallow = typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.CreateDelegate<Func<object, object>>();

    /// <summary>The properties a note keeps: one the store leaves out, such as its text read from its
    /// file, is made from another and would only be read in full to be copied.</summary>
    internal static class ScalarProperties<T>
    {
        internal static readonly System.Reflection.PropertyInfo[] Values = typeof(T).GetProperties()
            .Where(property => property.CanRead && property.CanWrite
                && System.Reflection.CustomAttributeExtensions.GetCustomAttribute<JsonIgnoreAttribute>(property) is not { Condition: JsonIgnoreCondition.Always })
            .ToArray();
    }

    public static FrameworkElement Detach(Window controller, Window owner)
    {
        var content = ShellWindowChrome.DetachContent(controller);
        if (content is FeatureWindowShell shell)
        {
            content = shell.Body as UIElement;
            shell.Body = null!;
        }
        var root = content as FrameworkElement ?? throw new InvalidOperationException("Editor content is missing.");
        root.Resources.MergedDictionaries.Add(controller.Resources);
        if (NameScope.GetNameScope(controller) is { } names) NameScope.SetNameScope(root, names);
        root.DataContext = controller.DataContext;
        EditorChromeContext.SetController(root, controller);
        root.Opacity = 1;
        root.Visibility = Visibility.Visible;
        return root;
    }

    public static void CommitBindings(DependencyObject root)
    {
        if (root is TextBox text) text.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) CommitBindings(VisualTreeHelper.GetChild(root, i));
    }
}
