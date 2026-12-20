using Lino.Core;
using Lino.Windows;

int passed=0;
void Check(bool assertion,string caption){
    if(!assertion)throw new InvalidOperationException(caption);
    Console.WriteLine($"PASS {++passed}: {caption}");
}
var home=LauncherLayout.Measure(1180,823,true);
Check(home.HeroTop+96==home.Top&&home.ShortcutsTop==home.Top+64,"full-size Home separates the mark, editor and shortcuts");
Check(home.Inset==24&&home.Width==560,"full-size Home caps the native editor at a readable 560 DIPs");
var modal=LauncherLayout.Measure(1180,820,false);
Check(modal.Top==236&&modal.Width==home.Width,"modal and inline share the compact width with independent vertical placement");
Check(modal.ResultsHeight==320&&home.ResultsHeight==320,"suggestions have a bounded viewport");
var shortHome=LauncherLayout.Measure(225,305,true);
Check(shortHome.HeroTop+82<shortHome.Top,"small Home keeps its title above search rather than covering the editor");
Check(shortHome.Top+54<305&&shortHome.ShortcutsTop>shortHome.Top+54,"small Home retains the field with room before the shortcut tiles");
Check(shortHome.Width+2*shortHome.Inset<=225&&shortHome.Width>=185,"minimum-size docked shell has a usable launcher without overflow");
var shortModal=LauncherLayout.Measure(225,265,false);
Check(shortModal.Top<250&&shortModal.Top+54+shortModal.ResultsHeight<265,"short page modal remains on-screen including suggestions");
var invalid=LauncherLayout.Measure(double.NaN,double.PositiveInfinity,true);
Check(invalid.Width==0&&invalid.Top>=0&&invalid.ResultsHeight>=28,"early/invalid WPF layout produces finite fallback geometry");
var now = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
HistoryEntry Visit(string url, string title, int count = 1, int hoursAgo = 0) =>
    new(url, title, count, now.AddHours(-hoursAgo));
IReadOnlyList<HistoryEntry> Rank(string query, params HistoryEntry[] entries) =>
    LauncherHistoryRanker.Rank(entries, query, 10, now);

var split = Visit("https://example.test/releases", "Widget manual");
Check(Rank("  RELEASES    widget   ", split, Visit("https://example.test/news", "Widget")).SequenceEqual([split]),
    "every history token must match, with URL/title mixing and ordinal case folding");
var host = Visit("https://www.example.test/", "Portal", hoursAgo:720);
var title = Visit("https://other.test/", "Example", hoursAgo:0);
Check(Rank("example", title, host).First()==host,"host relevance beats a fresher title-only hit");
var oldFrequent = Visit("https://a.test/", "Guide", count:9, hoursAgo:6);
var recent = Visit("https://b.test/", "Guide");
Check(Rank("guide", recent, oldFrequent).First()==oldFrequent,"log-frequency contributes independently of recency");
var duplicate = Visit("http://WWW.docs.test/guide/?utm_campaign=fixture&b=two&a=one#intro", "Docs", hoursAgo:72);
var winner = Visit("https://docs.test/guide?a=one&b=two&fbclid=fixture", "Published Docs");
var distinct = Visit("https://docs.test/guide?a=three&b=two", "Other Docs");
Check(Rank("guide", duplicate, winner, distinct).SequenceEqual([winner,distinct]),
    "dedup ignores tracking and reorder but navigates to the untouched winning URL");
var encoded = Visit("https://params.test/find?a=x%26b%3Dy", "Find one");
var separate = Visit("https://params.test/find?a=x&b=y", "Find two");
Check(Rank("find", encoded, separate).Count==2,"escaped value delimiters do not alias separate parameters");
var root = Visit("https://hub.test/", "Home");
var p1 = Visit("https://hub.test/one", "Links from here");
var p1TitleClone = Visit("https://hub.test/clone", "  Links   FROM here ", hoursAgo:24);
var p2 = Visit("https://hub.test/two", "Second");
var p3 = Visit("https://hub.test/three", "Third", hoursAgo:48);
Check(Rank("hub", p3, p1TitleClone, p1, p2, root).SequenceEqual([root,p1,p2]),
    "root is exempt from two-subpage cap and normalized same-host titles are deduplicated");
Check(LauncherHistoryRanker.Rank([title, host],"",1,now).SequenceEqual([title]),"empty query preserves existing input order");
var favicon = new FaviconReadState();
Check(favicon.TryBegin("first",out long firstIcon) && !favicon.TryBegin("first",out _) &&
    !favicon.TryBegin("first",out _) && favicon.Finish(firstIcon,[1,2],out bool refresh) && refresh,
    "a favicon burst during a read schedules one trailing refresh");
Check(favicon.TryBegin("first",out long reread) && !favicon.Finish(reread,[1,2],out refresh) && !refresh &&
    favicon.TryBegin("first",out long changedPixels) && favicon.Finish(changedPixels,[2,3],out refresh) && !refresh,
    "same-URI pixel changes are read and only changed pixels repaint");
Check(favicon.TryBegin("other-uri",out long unchangedIcon) && !favicon.Finish(unchangedIcon,[2,3],out _),
    "different favicon URI with identical bytes does not repaint the tab");
Check(favicon.TryBegin("delayed-uri",out long delayedIcon) && !favicon.TryBegin("delayed-uri",out _) &&
    favicon.Reset() && !favicon.Finish(delayedIcon,[3],out refresh) && !refresh &&
    favicon.TryBegin("delayed-uri",out _),
    "navigation clears old pixels and their trailing reads while allowing the same URI again");
var anotherFavicon = new FaviconReadState();
Check(anotherFavicon.TryBegin("delayed-uri",out long independentIcon) &&
    !anotherFavicon.Finish(independentIcon,null,out _) && anotherFavicon.TryBegin("delayed-uri",out independentIcon),
    "new renderers stay independent and temporary favicon read failures remain retryable");
anotherFavicon.Abandon(independentIcon);
Check(!anotherFavicon.Finish(independentIcon,[7],out _) &&
    anotherFavicon.TryBegin("different-current-uri",out long replacementIcon) && anotherFavicon.Finish(replacementIcon,[8],out _) &&
    anotherFavicon.TryBegin("",out long noIcon) && anotherFavicon.Finish(noIcon,[],out _) && !anotherFavicon.TryBegin("",out _),
    "superseded reads are discarded and duplicate no-icon notifications do not repaint");

Console.WriteLine($"{passed} launcher and favicon checks passed.");
