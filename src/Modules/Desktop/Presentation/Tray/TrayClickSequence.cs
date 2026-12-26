namespace NiTorrent.Presentation.Tray;

public sealed class TrayClickSequence
{
    private long? _singleDueAt;
    private bool _ignoreRelease;

    public void Press() => _ignoreRelease = false;

    public bool Release(long now, uint doubleClickMilliseconds)
    {
        if (_ignoreRelease)
        {
            _ignoreRelease = false;
            return false;
        }
        _singleDueAt = now + doubleClickMilliseconds;
        return true;
    }

    public void DoubleClick()
    {
        _singleDueAt = null;
        _ignoreRelease = true;
    }

    public long? Remaining(long now) => _singleDueAt is { } dueAt ? Math.Max(0, dueAt - now) : null;

    public void Reset()
    {
        _singleDueAt = null;
        _ignoreRelease = false;
    }
}
