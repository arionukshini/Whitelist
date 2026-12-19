namespace FocusGuard.UI.ViewModels;

public sealed class SelectableItem<T> : ObservableObject
{
    private bool _isSelected;

    public SelectableItem(T value, string displayName, string detail)
    {
        Value = value;
        DisplayName = displayName;
        Detail = detail;
    }

    public T Value { get; }
    public string DisplayName { get; }
    public string Detail { get; }

    /// <summary>Shown after the name when something needs attention.</summary>
    public string Note { get; init; } = string.Empty;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
