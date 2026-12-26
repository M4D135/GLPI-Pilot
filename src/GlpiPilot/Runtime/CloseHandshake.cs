namespace GlpiPilot.Runtime;

// All transitions run on the window thread. A slow save is still valid until
// the page replies or the user explicitly requests a new close.
internal sealed class CloseHandshake
{
    private string? _token;
    private bool _delayed;
    internal bool Ready { get; private set; }

    internal string? Request()
    {
        if (Ready || (_token is not null && !_delayed)) return null;
        _delayed = false;
        return _token = Guid.NewGuid().ToString("N");
    }

    internal bool MarkDelayed(string token)
    {
        if (_token != token || _delayed) return false;
        _delayed = true;
        return true;
    }

    internal bool TryReply(string? token, bool allow)
    {
        if (_token is null || token != _token) return false;
        _token = null;
        _delayed = false;
        Ready = allow;
        return true;
    }

    internal void Reset()
    {
        _token = null;
        _delayed = Ready = false;
    }
}
