using System.Windows;
using System.Windows.Controls;

namespace Lino.Engine.WindowsSmoke;

// Walk the actual ContextMenu items (including unopened WPF submenu content),
// rather than depending on the former flat layout of the toolbar More menu.
internal static class NativeMenuTree
{
    internal static IEnumerable<MenuItem> Items(ItemsControl root)
    {
        foreach(var item in root.Items.OfType<MenuItem>())
        {
            yield return item;
            foreach(var nested in Items(item))yield return nested;
        }
    }

    internal static void Reveal(ContextMenu root,MenuItem target)
    {
        if(!root.IsOpen)throw new InvalidOperationException("The real menu is no longer open.");
        if(!Find(root,target,[]))throw new InvalidOperationException("The menu target is not on the actual reachable menu path.");

        static bool Find(ItemsControl parent,MenuItem target,List<MenuItem> ancestors)
        {
            foreach(var item in parent.Items.OfType<MenuItem>())
            {
                if(item.Visibility!=Visibility.Visible||!item.IsEnabled)continue;
                var path=new List<MenuItem>(ancestors){item};
                if(ReferenceEquals(item,target))
                {
                    foreach(var group in ancestors)
                    {
                        if(!group.HasItems)throw new InvalidOperationException("Menu path parent lost its submenu.");
                        group.IsSubmenuOpen=true;
                    }
                    return true;
                }
                if(Find(item,target,path))return true;
            }
            return false;
        }
    }
}
