namespace Lino.Windows.Engine;

/// <summary>Tracks the desired find query separately from native readiness.</summary>
internal sealed class FindQueryState
{
    public string Text { get; private set; } = "";
    public long Generation { get; private set; }
    public bool Ready { get; private set; }

    public long Request(string text)
    {
        if (text == Text) return Generation;
        Text = text;
        Ready = false;
        return ++Generation;
    }

    public bool IsCurrent(long request) => Text.Length != 0 && request == Generation;

    public bool Complete(long request)
    {
        if (!IsCurrent(request)) return false;
        Ready = true;
        return true;
    }

    // WebView2 already reports a one-based index (-1 if not active).
    public static int MatchOrdinal(int nativeIndex,int count) => count>0 ? Math.Clamp(nativeIndex,1,count) : 0;

    public void Reset()
    {
        Text = "";
        Ready = false;
        Generation++;
    }
}
