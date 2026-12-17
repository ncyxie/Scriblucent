namespace Scriblucent.Services;

/// <summary>View-scoped selection presentation; document commands stay with their owner.</summary>
public interface ICollectionSelectionScope
{
    bool IsActive { get; }
    bool CanSelect { get; }
    int Count { get; }
    int TotalCount { get; }
    int MatchingSelectedCount => Count;
    string StatusText { get; }
    event Action? Changed;
    bool Contains(Guid id);
    void Begin(Guid? initial = null);
    void Toggle(Guid id, bool range = false, bool additive = false);
    /// <summary>Its items are documents: a click opens one, Ctrl+click opens it behind.</summary>
    bool OpensItems => false;
    /// <summary>The item last clicked or reached, where a Shift+click's range starts.</summary>
    void Anchor(Guid id) { }
    void SelectAll();
    void Clear();
    void ClearMatching() => Clear();
    void End();
}
