using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace Lino.Windows.Engine;

public sealed record PageFindState(string TabId,string Text,int Index,int Count,bool Available = true);

public sealed partial class TabSurface
{
    public event Action<PageFindState>? FindChanged;

    /// <summary>Start or update highlighting without advancing an existing match.</summary>
    public Task HighlightFindAsync(string text) => RunFindAsync(text,nextBackwards:null);

    /// <summary>Step an existing find, or highlight the query if it has not started.</summary>
    public Task FindAsync(string text,bool backwards=false) => RunFindAsync(text,nextBackwards:backwards);

    async Task RunFindAsync(string text,bool? nextBackwards)
    {
        if (selected is not { } page) return;
        if (string.IsNullOrEmpty(text)) { StopFind(page); return; }
        if (page.Core is not { } core)
        {
            FindChanged?.Invoke(new(page.TabId,text,0,0,Available:false));
            return;
        }

        var ticket=page.Find.Request(text);
        // WebView2 Find is one native session per document. Serialize starts so a
        // late reply cannot restore the old highlights after a newer query starts.
        await page.FindGate.WaitAsync();
        try
        {
            if (!CanReportFind(page,ticket))return;
            var find=core.Find;
            if (!page.Find.Ready)
            {
                find.Stop();
                var options=core.Environment.CreateFindOptions();
                options.FindTerm=text;
                options.IsCaseSensitive=false;
                options.ShouldHighlightAllMatches=true;
                options.SuppressDefaultFindDialog=true;
                await find.StartAsync(options).WaitAsync(page.Lifetime.Token);
                if (!CanReportFind(page,ticket) || !page.Find.Complete(ticket))
                {
                    if (page.Core==core) find.Stop();
                    return;
                }
            }
            else if (nextBackwards is bool backwards && find.MatchCount>0)
            {
                if (backwards)find.FindPrevious();else find.FindNext();
            }
            PublishFind(page,find);
        }
        catch (OperationCanceledException) when (page.Closed) { }
        catch (Exception e) when (e is COMException or NotImplementedException or InvalidOperationException)
        {
            if (CanReportFind(page,ticket))
            {
                page.Find.Reset();
                FindChanged?.Invoke(new(page.TabId,text,0,0,Available:false));
            }
        }
        finally { page.FindGate.Release(); }
    }

    bool CanReportFind(Page page,long ticket) => selected==page && page.Core!=null && page.Find.IsCurrent(ticket);

    void PublishFind(Page page,CoreWebView2Find find)
    {
        if (selected!=page || page.Closed || page.NativeInvalid || !page.Find.Ready)return;
        var count=find.MatchCount;
        var index=FindQueryState.MatchOrdinal(find.ActiveMatchIndex,count);
        FindChanged?.Invoke(new(page.TabId,page.Find.Text,index,count));
    }

    public void StopFind()
    {
        if (selected is { } page) StopFind(page);
    }

    void StopFind(Page page)
    {
        bool wasFinding=page.Find.Text.Length!=0;
        page.Find.Reset();
        if (!wasFinding)return;
        try { page.Core?.Find.Stop(); }
        catch (Exception e) when (e is COMException or NotImplementedException or InvalidOperationException) { }
        FindChanged?.Invoke(new(page.TabId,"",0,0));
    }
}
