using System.Windows;
using Microsoft.Win32;
using static Lino.Windows.MainWindow;

namespace Lino.Windows;

internal static class BrowserImportDialogs
{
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
