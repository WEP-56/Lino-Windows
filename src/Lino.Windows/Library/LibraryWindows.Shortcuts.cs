using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static Lino.Windows.ToolWindow;

namespace Lino.Windows;
internal static partial class LibraryWindows
{
    private static string? CaptureShortcut(Window owner,IReadOnlyDictionary<string,string> saved,ShortcutCommand binding)
    {
        var w=new Window{Owner=owner,Title=L("Change shortcut","修改快捷键"),Width=400,SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        ToolWindowAppearance.Apply(w);
        var col=new StackPanel{Margin=new Thickness(20)};w.Content=col;
        col.Children.Add(Label(L(binding.English,binding.Chinese),16,true));
        var hint=Label(L("Press a shortcut with Ctrl or Alt, or a function key. Esc cancels.","按下含 Ctrl 或 Alt 的组合键，或功能键。Esc 取消。"),12,muted:true);
        hint.Margin=new Thickness(0,6,0,6);col.Children.Add(hint);
        var value=Label(ShortcutTable.Display(ShortcutTable.Current(saved,binding)),16);col.Children.Add(Box(value));
        var status=Label("",12,muted:true);status.Margin=new Thickness(0,6,0,6);col.Children.Add(status);
        string? result=null;
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=Button(L("Cancel","取消"),()=>w.DialogResult=false);var ok=Button(L("Save","保存"),()=>w.DialogResult=true);
        ok.IsEnabled=false;ok.Margin=new Thickness(5,0,0,0);actions.Children.Add(cancel);actions.Children.Add(ok);col.Children.Add(actions);
        w.PreviewKeyDown+=(_,e)=>{
            var k=e.Key==Key.System?e.SystemKey:e.Key;
            if(k==Key.Escape){e.Handled=true;w.DialogResult=false;return;}
            if(k==Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)return;
            if(k==Key.Enter && Keyboard.Modifiers==ModifierKeys.None) {
                if(Keyboard.FocusedElement is not System.Windows.Controls.Button && result!=null){w.DialogResult=true;e.Handled=true;}return;
            }
            if(k is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)return;
            var chord=ShortcutBindings.Encode(k,Keyboard.Modifiers);e.Handled=true;
            string? conflict=null;
            if(chord==null || !ShortcutTable.TryAssign(saved,binding,chord,out conflict)) {
                result=null;ok.IsEnabled=false;
                var other=ShortcutTable.Commands.FirstOrDefault(c=>c.Id==conflict);
                status.Text=other==null?L("This key is reserved or unsupported.","此组合键已保留或不受支持。"):L("Already assigned: ","已用于：")+L(other.English,other.Chinese);return;
            }
            result=chord;value.Text=ShortcutTable.Display(chord);ok.IsEnabled=true;status.Text=L("Press Save to apply.","点击保存后生效。");
        };
        return w.ShowDialog()==true?result:null;
    }
}
