namespace Lino.Core;

/// <summary>One renderer's favicon read state. The URI is only an opaque browser token.</summary>
public sealed class FaviconReadState
{
    private string? currentUri;
    private long generation;
    private bool pending, trailing, emptySettled;
    private byte[] published = [];

    public bool Reset()
    {
        generation++;
        currentUri = null;
        pending = trailing = emptySettled = false;
        bool hadIcon = published.Length > 0;
        published = [];
        return hadIcon;
    }

    public bool TryBegin(string uri, out long ticket)
    {
        ticket = generation;
        if (StringComparer.Ordinal.Equals(uri, currentUri))
        {
            if (pending)
            {
                trailing = true;
                return false;
            }
            if (uri.Length == 0 && emptySettled) return false;
        }
        currentUri = uri.Length <= 4096 ? uri : null; // Do not retain arbitrarily long data: URI tokens.
        ticket = ++generation;
        pending = true;
        trailing = emptySettled = false;
        return true;
    }

    public bool IsLatest(long ticket) => ticket == generation;
    public bool IsCurrent(long ticket) => pending && IsLatest(ticket);

    public void Abandon(long ticket)
    {
        if (IsCurrent(ticket)) pending = trailing = false;
    }

    // Only an empty URI is settled: a nonempty URI can gain new pixels.
    // A same-URI burst during an active read yields one trailing refresh.
    public bool Finish(long ticket, byte[]? result, out bool refresh)
    {
        refresh = false;
        if (!IsCurrent(ticket)) return false;
        pending = false;
        emptySettled = currentUri?.Length == 0 && result is not null;
        refresh = trailing && !emptySettled;
        trailing = false;
        var next = result ?? [];
        if (published.AsSpan().SequenceEqual(next)) return false;
        published = next;
        return true;
    }
}
