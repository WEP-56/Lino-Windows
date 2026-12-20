using System.Windows;
using Microsoft.Win32;
using static Lino.Windows.MainWindow;

namespace Lino.Windows;

internal static class BrowserImportDialogs
{
    internal static bool? KeepSidebarFavorites(Window owner)
    {
        var dialog=new Window{Title=L("Import into sidebar","导入到侧栏"),Owner=owner,ShowInTaskbar=false,
            Width=460,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            ResizeMode=ResizeMode.NoResize};
        ToolWindowAppearance.Apply(dialog);
        var body=new System.Windows.Controls.StackPanel{Margin=new Thickness(18)};dialog.Content=body;
        body.Children.Add(ToolWindow.Label(L("Choose how to place imported tabs","选择如何放置导入的标签"),16,true));
        var help=ToolWindow.Label(L("Like Lino for macOS, the first eight eligible bookmark-bar links become Favorites; other links become pinned tabs. For HTML exports this means the first eight web links. Existing tabs stay unchanged and imported tabs load only when opened.",
            "与 Lino macOS 版类似，收藏栏的前八个有效链接会成为收藏卡片，其余变为固定标签。HTML 导出取前八个有效网页链接。已有标签不会改变，导入项只在打开时加载。"),12,muted:true);
        help.Margin=new Thickness(0,7,0,12);body.Children.Add(help);
        bool? result=null;
        void Add(string label,bool keep)
        {
            var button=ToolWindow.Button(label,()=>{result=keep;dialog.DialogResult=true;});
            button.HorizontalAlignment=HorizontalAlignment.Left;button.Margin=new Thickness(0,2,0,2);body.Children.Add(button);
        }
        Add(L("Use favorites and pinned tabs","按收藏和固定标签导入"),true);
        Add(L("Pin all imported tabs","全部导入为固定标签"),false);
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);
        cancel.IsCancel=true;cancel.HorizontalAlignment=HorizontalAlignment.Right;body.Children.Add(cancel);
        return dialog.ShowDialog()==true?result:null;
    }

    internal static string? Pick(Window owner,bool history,string title)
    {
        var file=new OpenFileDialog {
            Title=title, CheckFileExists=true, Multiselect=false,
            Filter=history
                ? L("Chromium History or Firefox places.sqlite|History;places.sqlite;*.sqlite;*.db|All files|*.*",
                    "Chromium History 或 Firefox places.sqlite|History;places.sqlite;*.sqlite;*.db|所有文件|*.*")
                : L("Bookmarks HTML, Chromium Bookmarks or Firefox places.sqlite|*.html;*.htm;Bookmarks;*.json;places.sqlite;*.sqlite;*.db|All files|*.*",
                    "书签 HTML、Chromium Bookmarks 或 Firefox places.sqlite|*.html;*.htm;Bookmarks;*.json;places.sqlite;*.sqlite;*.db|所有文件|*.*")
        };
        return file.ShowDialog(owner)==true?file.FileName:null;
    }
}
