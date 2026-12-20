using System.Windows.Input;

namespace Lino.Windows;

internal static class ShortcutBindings
{
    private static readonly Dictionary<Key,string> Named=new() {
        [Key.Left]="Left",[Key.Right]="Right",[Key.Up]="Up",[Key.Down]="Down",[Key.Space]="Space",[Key.Tab]="Tab",
        [Key.Home]="Home",[Key.End]="End",[Key.PageUp]="PageUp",[Key.PageDown]="PageDown",[Key.Insert]="Insert",[Key.Delete]="Delete",
        [Key.OemComma]="Comma",[Key.OemPeriod]="Period",[Key.OemMinus]="Minus",[Key.OemPlus]="Plus",[Key.Add]="NumPlus",
        [Key.Subtract]="NumMinus",[Key.NumPad0]="Num0",[Key.OemQuestion]="Slash",[Key.OemSemicolon]="Semicolon",[Key.OemQuotes]="Quote",
        [Key.OemOpenBrackets]="BracketLeft",[Key.OemCloseBrackets]="BracketRight",[Key.OemBackslash]="Backslash",[Key.OemTilde]="Backquote"
    };
    internal static string? Encode(Key key,ModifierKeys m)
    {
        if((m&ModifierKeys.Windows)!=0)return null;
        var name=key switch {
            >=Key.A and <=Key.Z=>((char)('A'+(key-Key.A))).ToString(),
            >=Key.D0 and <=Key.D9=>((char)('0'+(key-Key.D0))).ToString(),
            >=Key.F1 and <=Key.F12=>"F"+(int)(key-Key.F1+1),
            _=>Named.GetValueOrDefault(key)
        };
        if(name==null)return null;
        return (m.HasFlag(ModifierKeys.Control)?"Ctrl+":"")+(m.HasFlag(ModifierKeys.Alt)?"Alt+":"")+(m.HasFlag(ModifierKeys.Shift)?"Shift+":"")+name;
    }
    internal static string Hint(IReadOnlyDictionary<string,string> saved,string fallback)
    {
        var normalized=fallback=="Ctrl+,"?"Ctrl+Comma":fallback;
        var item=ShortcutTable.Commands.FirstOrDefault(c=>c.Default==normalized||c.Aliases.Contains(normalized));
        return item==null?fallback:ShortcutTable.Display(ShortcutTable.Current(saved,item));
    }
    internal static bool Route(IReadOnlyDictionary<string,string>? saved,ref Key key,ref ModifierKeys mods)
    {
        if(saved is not {Count:>0} || (mods==ModifierKeys.None && key is not (>=Key.F1 and <=Key.F12)) || Encode(key,mods) is not {} input)return true;
        var routed=ShortcutTable.Resolve(saved,input);if(routed==input)return true;if(routed==null)return false;
        var pieces=routed.Split('+');mods=ModifierKeys.None;
        foreach(var m in pieces[..^1])mods|=m switch {"Ctrl"=>ModifierKeys.Control,"Alt"=>ModifierKeys.Alt,"Shift"=>ModifierKeys.Shift,_=>ModifierKeys.None};
        var name=pieces[^1];
        key=name.Length==1 && char.IsAsciiLetter(name[0])?Key.A+(name[0]-'A'):
            name.Length==1 && char.IsAsciiDigit(name[0])?Key.D0+(name[0]-'0'):
            name.StartsWith('F') && int.TryParse(name.AsSpan(1),out var n)?Key.F1+n-1:
            Named.First(pair=>pair.Value==name).Key;
        return true;
    }
}
