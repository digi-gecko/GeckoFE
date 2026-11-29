namespace WinPEExplorer.Core;

/// <summary>Tracks browser-style location history without knowing how a location is rendered.</summary>
public sealed class NavigationHistory<T>(IEqualityComparer<T>? comparer = null)
    where T : notnull
{
    private readonly List<T> _entries = [];
    private readonly IEqualityComparer<T> _comparer = comparer ?? EqualityComparer<T>.Default;
    private int _index = -1;

    public bool CanGoBack => _index > 0;

    public bool CanGoForward => _index >= 0 && _index < _entries.Count - 1;

    public void Visit(T location)
    {
        ArgumentNullException.ThrowIfNull(location);

        if (_index >= 0 && _comparer.Equals(_entries[_index], location))
        {
            return;
        }

        if (CanGoForward)
        {
            _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
        }

        _entries.Add(location);
        _index = _entries.Count - 1;
    }

    public bool TryGoBack(out T? location)
    {
        if (!CanGoBack)
        {
            location = default;
            return false;
        }

        location = _entries[--_index];
        return true;
    }

    public bool TryGoForward(out T? location)
    {
        if (!CanGoForward)
        {
            location = default;
            return false;
        }

        location = _entries[++_index];
        return true;
    }
}
