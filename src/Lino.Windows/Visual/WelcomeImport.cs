using System.IO;
using System.Windows;
using System.Windows.Input;
using Lino.Core;

namespace Lino.Windows;

public partial class MainWindow
{
    private async Task<string?> ImportForWelcome(Window wizard,SpaceState target,bool history,bool pins)
    {
        string title=history?L("Import browsing history","导入浏览历史"):pins?L("Import into sidebar","导入到侧栏"):L("Import bookmarks","导入书签");
        var path=BrowserImportDialogs.Pick(wizard,history,title);
        if(path==null)return null;
        bool preserve=false;
        if(pins) {
            if(BrowserImportDialogs.KeepSidebarFavorites(wizard) is not {} choice)return null;
            preserve=choice;
        }
        wizard.IsEnabled=false;wizard.Cursor=Cursors.Wait;
        try
        {
            // Pins update the canonical UI-thread session. Library-only records may be read off the dispatcher.
            int count=pins?ImportSidebarTabs(target.Id,path,preserve):await Task.Run(()=>history?store.ImportHistory(target.Id,path):store.ImportBookmarks(target.Id,path));
            return history?L($"{count} history entries imported or updated in {target.Name}.",$"已向 {target.Name} 导入或更新 {count} 条浏览历史。")
                :pins?L($"{count} sidebar tabs imported into {target.Name}. They load when opened.",$"已向 {target.Name} 导入 {count} 个侧栏标签，打开后才加载。")
                :L($"{count} new bookmarks imported into {target.Name}.",$"已向 {target.Name} 导入 {count} 个新书签。");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or ArgumentException or Microsoft.Data.Sqlite.SqliteException or BrowserStateConflictException)
        {
            LinoContentDialog.Notice(wizard,title,ex.Message);
            return null;
        }
        finally { wizard.IsEnabled=true;wizard.Cursor=null; }
    }

    internal int ImportSidebarTabs(Guid target,string file,bool preserveFavorites)
    {
        if(!preserveFavorites)return ImportPinnedTabs(target,file);
        if(privateMode)throw new InvalidOperationException("Private windows do not import into the profile.");
        var imported=store.ImportPinnedTabs(session,target,file,preserveFavorites:true);
        if(imported>0)ProfileChanged();
        return imported;
    }

    private SpaceState? CreateWelcomeSpace(Window wizard)
    {
        if(SpaceEditDialog.Show(wizard,null) is not {} draft)return null;
        var target=new SpaceState{Name=draft.Name,Icon=draft.Icon};
        session.Spaces.Add(target);
        try{store.SaveSession(session);}
        catch(BrowserStateConflictException){session.Spaces.Remove(target);profile.ReportConflict();return null;}
        ProfileChanged();SwitchSpace(target);return target;
    }
}
