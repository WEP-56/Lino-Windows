namespace Lino.Windows;

// Chords are persisted as invariant strings. Unknown commands from a newer profile are ignored.
internal sealed record ShortcutCommand(string Id,string English,string Chinese,string Default,params string[] Aliases);

internal static class ShortcutTable
{
    internal static readonly ShortcutCommand[] Commands = [
        new("newWindow","New window","新建窗口","Ctrl+N"),new("privateWindow","New private window","新建隐私窗口","Ctrl+Shift+N"),
        new("newTab","New tab","新建标签页","Ctrl+T"),new("closeTab","Close tab","关闭标签页","Ctrl+W"),
        new("reopen","Reopen closed tab","恢复关闭的标签页","Ctrl+Shift+T"),new("address","Focus address","聚焦地址栏","Ctrl+L","F6"),new("address.copy","Copy URL","复制网址","Ctrl+Shift+C"),
        new("nextTab","Next tab","下一个标签页","Ctrl+Tab"),new("previousTab","Previous tab","上一个标签页","Ctrl+Shift+Tab"),
        new("pin","Pin or unpin tab","固定或取消固定","Ctrl+D"),new("back","Go back","后退","Alt+Left"),new("forward","Go forward","前进","Alt+Right"),
        new("reload","Reload page","刷新页面","Ctrl+R","F5"),new("find","Find in page","在页面中查找","Ctrl+F"),
        new("zoomIn","Zoom in","放大","Ctrl+Plus","Ctrl+Shift+Plus","Ctrl+NumPlus"),new("zoomOut","Zoom out","缩小","Ctrl+Minus","Ctrl+NumMinus"),
        new("zoomReset","Reset zoom","重置缩放","Ctrl+0","Ctrl+Num0"),new("print","Print page","打印网页","Ctrl+P"),
        new("history","History","历史记录","Ctrl+H"),new("bookmarks","Bookmarks","书签","Ctrl+Shift+O"),new("downloads","Downloads","下载","Ctrl+J"),
        new("sidebar","Toggle sidebar","切换侧栏","Ctrl+S"),new("sidebar.peek","Peek sidebar","临时展开侧栏","Ctrl+Shift+S"),new("toolbar","Toggle toolbar","切换工具栏","Ctrl+Shift+D"),
        new("fullscreen","Full screen","全屏","F11"),new("settings","Settings","设置","Ctrl+Comma")
    ];
    private static readonly Dictionary<string,ShortcutCommand> Defaults = Commands.SelectMany(c=>c.Aliases.Append(c.Default).Select(key=>(key,c))).ToDictionary(pair=>pair.key,pair=>pair.c);
    private static readonly HashSet<string> Reserved = ["Alt+F4","Alt+Space","Alt+Tab","Alt+Shift+Tab","Ctrl+Esc","Ctrl+Shift+Esc","Ctrl+Alt+Delete","Ctrl+A","Ctrl+C","Ctrl+V","Ctrl+X","Ctrl+Z","Ctrl+Y","Ctrl+Insert","Shift+Insert",..Enumerable.Range(1,9).Select(n=>"Ctrl+"+n)];
    private static readonly HashSet<string> Named = ["Left","Right","Up","Down","Space","Tab","Home","End","PageUp","PageDown","Insert","Delete","Comma","Period","Minus","Plus","NumPlus","NumMinus","Num0","Slash","Semicolon","Quote","BracketLeft","BracketRight","Backslash","Backquote"];
    private static bool Valid(string chord)
    {
        if(string.IsNullOrEmpty(chord) || chord.Length>40 || Reserved.Contains(chord))return false;
        var parts=chord.Split('+');string key=parts[^1];
        var mods=string.Join("+",parts[..^1]);
        bool fn=key.Length>1 && key[0]=='F' && int.TryParse(key.AsSpan(1),out int n) && n is >=1 and <=12 && key=="F"+n;
        bool named=key.Length==1 && (key[0] is >= 'A' and <= 'Z' or >= '0' and <= '9') || Named.Contains(key);
        return (fn || named) && (mods is "Ctrl" or "Alt" or "Ctrl+Shift" or "Alt+Shift" || (fn && mods is "" or "Shift"));
    }
    private static bool IsCandidate(ShortcutCommand command,string chord)=>Valid(chord) && (!Defaults.TryGetValue(chord,out var bound) || command.Id==bound.Id);
    internal static bool TryAssign(IReadOnlyDictionary<string,string> saved,ShortcutCommand command,string chord,out string? conflict)
    {
        conflict=null;
        if(!IsCandidate(command,chord)) { if(Defaults.TryGetValue(chord,out var b)&&b!=command) conflict=b.Id;return false; }
        foreach(var c in Commands)if(c!=command && saved.TryGetValue(c.Id,out var other) && other==chord && IsCandidate(c,other)) {conflict=c.Id;return false;}
        return true;
    }
    internal static string Current(IReadOnlyDictionary<string,string> saved,ShortcutCommand c)=>
        saved.TryGetValue(c.Id,out var val) && TryAssign(saved,c,val,out _) ? val : c.Default;
    // Null consumes an old default/alias; all unrelated keys pass through unchanged.
    internal static string? Resolve(IReadOnlyDictionary<string,string> saved,string chord)
    {
        if(saved.Count==0)return chord;
        foreach(var c in Commands)if(saved.TryGetValue(c.Id,out var raw) && raw==chord && Current(saved,c)==chord)return c.Default;
        return Defaults.TryGetValue(chord,out var previous) && Current(saved,previous)!=previous.Default ? null : chord;
    }
    internal static (string English,string Chinese) Category(string id)=>id switch
    {
        "newTab" or "closeTab" or "reopen" or "nextTab" or "previousTab" or "pin"=>("Tabs","标签页"),
        "back" or "forward" or "reload" or "address" or "address.copy"=>("Navigation","导航"),
        "newWindow" or "privateWindow" or "sidebar" or "sidebar.peek" or "toolbar" or "fullscreen"=>("Window","窗口"),
        "zoomIn" or "zoomOut" or "zoomReset"=>("Zoom","缩放"),
        "history" or "bookmarks" or "downloads"=>("Library","资料库"),
        _=>("App","应用")
    };
    internal static string Display(string chord)=>string.Join("+",chord.Split('+').Select(k=>k switch{
        "Comma"=>",","Period"=>".","Slash"=>"/","Semicolon"=>";","Minus"=>"−","Plus"=>"=","NumPlus"=>"Num +","NumMinus"=>"Num −","Num0"=>"Num 0",
        "Quote"=>"'","BracketLeft"=>"[","BracketRight"=>"]","Backslash"=>"\\","Backquote"=>"`",_=>k
    }));
}
