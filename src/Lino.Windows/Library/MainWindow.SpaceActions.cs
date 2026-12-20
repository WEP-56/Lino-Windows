using System.Windows;
using Lino.Core;
using Microsoft.Data.Sqlite;

namespace Lino.Windows;

public partial class MainWindow
{
    private void DuplicateSpace(SpaceState source)
    {
        if (privateMode || !session.Spaces.Contains(source)) return;

        SpaceState copy;
        try
        {
            copy = store.DuplicateSpace(session, source.Id, L($"{source.Name} Copy", $"{source.Name} 副本"));
        }
        catch (BrowserStateConflictException)
        {
            profile.ReportConflict();
            return;
        }
        catch (SqliteException)
        {
            MessageBox.Show(this, L("Could not save the Space copy. The original is unchanged.",
                "无法保存空间副本。原空间未受影响。"), "Lino", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ProfileChanged();
        SwitchSpace(copy);
    }
}
