using System.IO;
using System.Reflection;
using Lino.Core;
using Lino.Windows;
using Lino.Windows.Engine;
namespace Lino.Chrome.WindowsSmoke;
static partial class Program
{
    static (MainWindow Window,IDisposable Profile,string Directory) CreateNewTabFixtureWindow()
    {
        var profileType=typeof(MainWindow).Assembly.GetType("Lino.Windows.BrowserProfile",true)!;
        var settings=new BrowserSettings{OnboardingComplete=true,Theme="Dark",Language="en",ShowSidebar=true};
        var profile=(IDisposable)Activator.CreateInstance(profileType,BindingFlags.NonPublic|BindingFlags.Instance,null,[":memory:",settings],null)!;
        string directory=Path.Combine(Path.GetTempPath(),"Lino-new-tab-fixture-"+Guid.NewGuid().ToString("N"));
        try {
            var window=(MainWindow)Activator.CreateInstance(typeof(MainWindow),BindingFlags.NonPublic|BindingFlags.Instance,null,[profile],null)!;
            Find<TabSurface>(window,"Surface").ConfigureProfileRoot(directory);
            return (window,profile,directory);
        }
        catch{profile.Dispose();throw;}
    }
}
