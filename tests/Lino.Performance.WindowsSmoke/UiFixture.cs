using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Lino.Core;
using Lino.Windows;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;

namespace Lino.Performance.WindowsSmoke;

internal static partial class Program
{
    // The actual normal browser window, shipping WPF popup and Settings
    // controls with a disposable catalog and UDF. No physical mouse timing is
    // simulated; setting ToolTip.IsOpen opens the real WPF tooltip.
    static int RunUi()
    {
        string root=Directory.CreateTempSubdirectory("Lino-Performance-Ui-").FullName;
        string database=Path.Combine(root,"profile.db");
        using (var store=new BrowserStore(database))
        {
            var settings=store.LoadSettings();
            settings.OnboardingComplete=true;
            settings.Language="en";
            settings.Theme="Light";
            settings.ShowSidebar=true;
            settings.SettingsSection="general";
            store.SaveSettings(settings);
        }
        using var fixture=new Fixture();
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
#pragma warning disable WPF0001
        app.ThemeMode=ThemeMode.System;
#pragma warning restore WPF0001
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source=new Uri("pack://application:,,,/LinoBrowser;component/Visual/Chrome.xaml")
        });
        app.Startup+=async (_,_)=>{
            int code=1;
            try
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(150));
                using (var profile=new BrowserProfile(database))
                {
                    var owner=new MainWindow(profile);
                    var surface=(TabSurface)owner.FindName("Surface");
                    surface.ConfigureProfileRoot(Path.Combine(root,"webview"));
                    owner.Width=Math.Max(owner.MinWidth,Math.Min(940,SystemParameters.WorkArea.Width*.85));
                    owner.Height=Math.Max(owner.MinHeight,Math.Min(640,SystemParameters.WorkArea.Height*.85));
                    bool closed=false;owner.Closed+=(_,_)=>closed=true;
                    try
                    {
                        owner.Show();owner.Activate();
                        await Until(()=>owner.IsLoaded&&owner.IsActive,"production normal window loaded and active",deadline.Token);
                        SetPerformanceOptions(owner,"1",preview:true,expectedSleep:"0",expectedPreview:true);
                        Require(profile.Settings.BackgroundTabSleepMinutes==1 && profile.Settings.TabHoverPreviewEnabled &&
                            profile.Store.LoadSettings().BackgroundTabSleepMinutes==1,
                            "The real performance combo did not save one-minute policy.");
                        await CheckUi(owner,surface,profile,fixture,deadline.Token);
                    }
                    finally { if (!closed) owner.Close(); }
                }
                using var reopened=new BrowserStore(database);
                var persisted=reopened.LoadSettings();
                Require(persisted.BackgroundTabSleepMinutes==0 && !persisted.TabHoverPreviewEnabled,
                    "A fresh catalog read did not retain the Settings controls' final values.");
                Console.WriteLine("PASS actual tab tooltip, blue page pixels, shared/native renderer labels, sleeping hover without wake, preview switch, and durable Settings round trip.");
                code=0;
            }
            catch(Exception e){Console.Error.WriteLine(e);}
            finally{app.Shutdown(code);}
        };
        return app.Run();
    }

    static async Task CheckUi(MainWindow owner,TabSurface surface,BrowserProfile profile,Fixture fixture,CancellationToken token)
    {
        owner.Activate();
        await Until(()=>owner.IsActive,"settings returned to the ordinary window",token);
        string a=fixture.Base+"a", b=fixture.Base+"current";
        string? aid=null;
        var seen=new Dictionary<string,TabPageState>();
        surface.PageChanged+=page=>seen[page.TabId]=page;
        owner.OpenExternalAddress(a);
        var ac=await WaitForCore(surface,a,token);
        await Until(()=>{
            aid=seen.Values.FirstOrDefault(p=>p.Url==a && p.Title=="idle state" && !p.IsLoading && p.Error==null)?.TabId;
            return aid!=null;
        },"production tab A completed navigation",token);
        string space=seen[aid!].SpaceId;
        await Until(()=>FindTabButton(owner,"idle state")!=null &&
            surface.ReadTabPerformance(space,aid!)?.Preview!=null,"real tab row and native cached preview",token);
        var firstTip=OpenTip(owner,"idle state");
        try
        {
            await Until(()=>Measured(Labels(firstTip),"Renderer (may share): ") && Measured(Labels(firstTip),"Space memory (shared): "),
                "actual active tooltip renderer and Space memory labels",token);
            Require(firstTip.IsOpen,"WPF tooltip was not actually open.");
            Require(Labels(firstTip).Contains("idle state") && Labels(firstTip).Contains(a),"Hover card shows wrong page identity.");
            VerifyBluePreview(firstTip);
            Require(!ac.IsSuspended,"Opening an active tab tooltip suspended the page.");
            Console.WriteLine("Active tooltip: "+string.Join("; ",Labels(firstTip).Where(t=>t.EndsWith("MiB",StringComparison.Ordinal))));
        }
        finally{firstTip.IsOpen=false;}
        owner.OpenExternalAddress(b);
        var bc=await WaitForCore(surface,b,token);
        await Until(()=>seen.Values.Any(p=>p.Url==b&&p.Title=="foreground"&&!p.IsLoading&&p.Error==null),
            "second real normal tab loaded",token);
        Console.WriteLine("Waiting for the production one-minute background timeout.");
        await Until(()=>ac.IsSuspended && surface.ReadTabPerformance(space,aid!)?.Sleeping==true,
            "original normal tab went to real WebView2 sleep",token);
        var sleepy=OpenTip(owner,"idle state");
        try
        {
            await Until(()=>Labels(sleepy).Any(t=>t.StartsWith("Sleeping",StringComparison.Ordinal)) &&
                Measured(Labels(sleepy),"Space memory (shared): "),"sleeping card shows actual Space memory and sleep state",token);
            VerifyBluePreview(sleepy);
            await Task.Delay(TimeSpan.FromSeconds(3),token);
            Require(sleepy.IsOpen && ac.IsSuspended && !bc.IsSuspended &&
                Labels(sleepy).Contains(a),"Opening hovered sleeping tab woke it or changed its identity.");
            Console.WriteLine("Sleeping tooltip: "+string.Join("; ",Labels(sleepy).Where(t=>t.EndsWith("MiB",StringComparison.Ordinal)||t.StartsWith("Sleeping",StringComparison.Ordinal))));
        }
        finally{sleepy.IsOpen=false;}

        SetPerformanceOptions(owner,"0",preview:false,expectedSleep:"1",expectedPreview:true);
        Require(profile.Settings.BackgroundTabSleepMinutes==0 && !profile.Settings.TabHoverPreviewEnabled &&
            !profile.Store.LoadSettings().TabHoverPreviewEnabled,
            "Preview toggle and Never policy did not save through production controls.");
        owner.Activate();
        await Until(()=>owner.IsActive && FindTabButton(owner,"idle state")!=null,"settings closed and rebuilt row",token);
        var noPreview=OpenTip(owner,"idle state");
        try
        {
            await Until(()=>Measured(Labels(noPreview),"Space memory (shared): "),"memory remains after disabled preview",token);
            Require(((StackPanel)noPreview.Content).Children.OfType<Image>().Count()==0 &&
                ac.IsSuspended && !bc.IsSuspended,"Disabled image preview appeared or tooltip woke renderer.");
        }
        finally{noPreview.IsOpen=false;}
        // The shipped row click, not an internal ShowAsync invocation.
        FindTabButton(owner,"idle state")!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Until(()=>!ac.IsSuspended,"production row selection resumed exact controller",token);
        Require(await ac.ExecuteScriptAsync("document.getElementById('state').value").WaitAsync(token)=="\"before sleep\"" &&
            fixture.Count("/a")==1,"Production selection reloaded or lost the sleeping page's form value.");
    }

    static void SetPerformanceOptions(MainWindow owner,string sleep,bool preview,string expectedSleep,bool expectedPreview)
    {
        Exception? failure=null;
        var op=owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
            var dialog=Application.Current.Windows.OfType<ToolWindow>().SingleOrDefault(w=>w.Owner==owner);
            try
            {
                Require(dialog!=null,"The product Settings window did not open.");
                dialog!.UpdateLayout();
                var picker=Descendants<ComboBox>(dialog).Single(c=>AutomationProperties.GetName(c)=="Sleep background tabs");
                var toggle=Descendants<CheckBox>(dialog).Single(c=>AutomationProperties.GetName(c)=="Show tab hover previews");
                Require(Equals(picker.SelectedValue,expectedSleep) && toggle.IsChecked==expectedPreview,
                    "The actual Settings controls did not reflect persisted values on opening.");
                picker.SelectedValue=sleep;
                if (toggle.IsChecked!=preview)
                {
                    toggle.IsChecked=preview;
                    toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,toggle));
                }
            }
            catch(Exception e){failure=e;}
            finally{dialog?.Close();}
        }));
        try{typeof(MainWindow).GetMethod("OpenSettings",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(owner,null);}
        finally{if(op.Status==DispatcherOperationStatus.Pending) op.Abort();}
        if(failure!=null)throw new InvalidOperationException("Failed actual performance Settings controls.",failure);
        Require(op.Status==DispatcherOperationStatus.Completed,"Actual Settings modal action was not run.");
    }

    static Button? FindTabButton(MainWindow owner,string title)=>
        Descendants<Button>((DependencyObject)owner.FindName("TabList"))
            .SingleOrDefault(button=>AutomationProperties.GetName(button)==title && button.ToolTip is ToolTip && button.IsVisible);

    static ToolTip OpenTip(MainWindow owner,string title)
    {
        var row=FindTabButton(owner,title)??throw new InvalidOperationException("Missing real row for "+title);
        var tip=(ToolTip)row.ToolTip;
        Require(tip.PlacementTarget==row && ToolTipService.GetInitialShowDelay(row)==650,
            "Tab row did not own its normal hover target.");
        tip.IsOpen=true;
        return tip;
    }

    static string[] Labels(ToolTip tip)=>((StackPanel)tip.Content).Children.OfType<TextBlock>().Select(t=>t.Text).ToArray();
    static bool Measured(string[] labels,string prefix)=>labels.Any(value=>
        Regex.IsMatch(value,"^"+Regex.Escape(prefix)+"[1-9][0-9]* MiB$"));

    static void VerifyBluePreview(ToolTip tip)
    {
        var image=((StackPanel)tip.Content).Children.OfType<Image>().SingleOrDefault();
        Require(image?.Source is BitmapSource,"Actual hover UI omitted the native webpage image.");
        var bmp=new FormatConvertedBitmap((BitmapSource)image!.Source,PixelFormats.Bgra32,null,0);
        var pixel=new byte[4];
        bmp.CopyPixels(new Int32Rect(bmp.PixelWidth*3/4,bmp.PixelHeight*2/3,1,1),pixel,4,0);
        Require(pixel[0]>pixel[1]+40 && pixel[0]>pixel[2]+40,"Actual hover UI image does not show the fixture's blue page.");
    }

    static IEnumerable<T> Descendants<T>(DependencyObject parent) where T:DependencyObject
    {
        if(parent is T match) yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            foreach(var item in Descendants<T>(VisualTreeHelper.GetChild(parent,i)))yield return item;
    }
}
