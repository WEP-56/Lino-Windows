using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Lino.Core;
using Lino.Windows;
using Lino.Windows.Engine;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lino.Chrome.WindowsSmoke;

static partial class Program
{
    internal const string PasswordPolicySwitch = "--password-policy";
    private const string SavePasswordPreference = "privacy.passwordAutosave";
    private const string GeneralAutofillPreference = "privacy.generalAutofill";

    // Public native policy, through the product Settings and navigation entry points.
    // This does not save, inspect, or verify actual passwords.
    static async Task RunPasswordPolicyAsync()
    {
        const BindingFlags instance = BindingFlags.NonPublic | BindingFlags.Instance;
        using var fixture = new ContentFullscreenFixture();
        string root = Directory.CreateTempSubdirectory("Lino-password-policy-").FullName;
        string database = Path.Combine(root,"browser.db");
        string webRoot = Path.Combine(root,"webview");
        Guid normal, sibling;
        try
        {
            using (var store = new BrowserStore(database))
            {
                var settings = store.LoadSettings();
                settings.OnboardingComplete=true;
                settings.Language="en";
                settings.SettingsSection="passwords";
                settings.RestoreSession=false;
                store.SaveSettings(settings);
                var session=store.LoadSession();
                normal=session.SelectedSpaceId;
                var clean=new SpaceState { Name="Password fixture sibling" };
                sibling=clean.Id;
                session.Spaces.Add(clean);
                store.SaveSession(session);
            }

            var profileType = typeof(MainWindow).Assembly.GetType("Lino.Windows.BrowserProfile",throwOnError:true)!;
            IDisposable CreateProfile() =>
                (IDisposable)Activator.CreateInstance(profileType,instance,null,[database,null],null)!;
            MainWindow OpenNormal(IDisposable profile)
            {
                var window=(MainWindow)Activator.CreateInstance(typeof(MainWindow),instance,null,[profile],null)!;
                Find<TabSurface>(window,"Surface").ConfigureProfileRoot(webRoot);
                window.Show();
                return window;
            }

            async Task<CoreWebView2Profile> Visit(MainWindow window,string phase)
            {
                var ready=typeof(MainWindow).GetField("ready",instance)!;
                await Until(()=>(bool)ready.GetValue(window)!,"password policy browser ready: " + phase);
                var surface = Find<TabSurface>(window,"Surface");
                // A distinct loopback URL for each renderer; the existing fixture's
                // fallback page provides a deterministic title without needing form data.
                var address=fixture.Origin+"/password-policy?"+phase;
                const string expectedTitle="Fullscreen fixture next tab";
                TabPageState? latest=null;
                var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Observe(TabPageState state)
                {
                    if (state.Url!=address) return;
                    latest=state;
                    if (state.IsLoading) return;
                    if (state.Error is not null)
                        completion.TrySetException(new InvalidOperationException("Password policy loopback navigation failed: " + phase));
                    else if(state.Title==expectedTitle) completion.TrySetResult();
                }
                surface.PageChanged+=Observe;
                try
                {
                    typeof(MainWindow).GetMethod("OpenExternalAddress",instance)!.Invoke(window,[address]);
                    try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(25)); }
                    catch (TimeoutException ex)
                    {
                        throw new InvalidOperationException(
                            $"Password policy navigation timed out at {phase}. " +
                            $"Saw URL: {latest is not null}; loading: {latest?.IsLoading}; " +
                            $"title observed: {!string.IsNullOrEmpty(latest?.Title)}; expected title: {latest?.Title==expectedTitle}.",ex);
                    }
                    return ((Grid)surface.Content).Children.OfType<WebView2>()
                        .Single(view=>view.CoreWebView2?.Source==address).CoreWebView2.Profile;
                }
                finally { surface.PageChanged-=Observe; }
            }

            using (var profile=CreateProfile())
            {
                var window=OpenNormal(profile);
                try
                {
                    var initial=await Visit(window,"initial");
                    Check(!initial.IsInPrivateModeEnabled && !initial.IsPasswordAutosaveEnabled && initial.IsGeneralAutofillEnabled,
                        "a fresh normal Space does not offer to save passwords");
                    SetPasswordFixtureOptions(window,instance);
                    var changed=await Visit(window,"changed");
                    Check(changed.IsPasswordAutosaveEnabled && !changed.IsGeneralAutofillEnabled,
                        "product Settings opt-in and independent form setting apply on navigation");
                }
                finally { window.Close(); }
            }

            using (var profile=CreateProfile())
            {
                var window=OpenNormal(profile);
                try
                {
                    var session=(BrowserSession)typeof(MainWindow).GetField("session",instance)!.GetValue(window)!;
                    var switchSpace=typeof(MainWindow).GetMethod("SwitchSpace",instance)!;
                    var main=session.Spaces.Single(space=>space.Id==normal);
                    var other=session.Spaces.Single(space=>space.Id==sibling);
                    Check(bool.Parse(main.Preferences[SavePasswordPreference]) && !bool.Parse(main.Preferences[GeneralAutofillPreference]) &&
                        !other.Preferences.ContainsKey(SavePasswordPreference) && !other.Preferences.ContainsKey(GeneralAutofillPreference),
                        "actual Settings changes persist only in the selected Space after reopening the store");
                    switchSpace.Invoke(window,[main]);
                    var reopened=await Visit(window,"reopened");
                    Check(reopened.IsPasswordAutosaveEnabled && !reopened.IsGeneralAutofillEnabled,
                        "a recreated normal window reapplies its saved Space policy");
                    switchSpace.Invoke(window,[other]);
                    var isolated=await Visit(window,"sibling");
                    Check(!isolated.IsInPrivateModeEnabled && !isolated.IsPasswordAutosaveEnabled && isolated.IsGeneralAutofillEnabled &&
                        reopened.IsPasswordAutosaveEnabled && !reopened.IsGeneralAutofillEnabled,
                        "another normal Space retains defaults without changing the opted-in Space");

                    var ctor=typeof(MainWindow).GetConstructor(instance,null,
                        [typeof(BrowserSettings),typeof(IReadOnlyDictionary<string,string>)],null)!;
                    var privateWindow=(MainWindow)ctor.Invoke([new BrowserSettings { OnboardingComplete=true,Language="en" }, main.Preferences]);
                    try
                    {
                        privateWindow.Show();
                        var privatePolicy=await Visit(privateWindow,"private");
                        Check(privatePolicy.IsInPrivateModeEnabled && !privatePolicy.IsPasswordAutosaveEnabled &&
                            !privatePolicy.IsGeneralAutofillEnabled && reopened.IsPasswordAutosaveEnabled,
                            "actual private window suppresses both native policies even with opted-in preferences");
                    }
                    finally { privateWindow.Close(); }
                }
                finally { window.Close(); }
            }
            Console.WriteLine("Policy fixture only: native password prompt, stored password and actual fill were not tested.");
        }
        finally
        {
            try { Directory.Delete(root,recursive:true); }
            catch (IOException) { Console.WriteLine("Disposable password profile still in use by WebView2."); }
            catch (UnauthorizedAccessException) { Console.WriteLine("Disposable password profile still in use by WebView2."); }
        }
    }

    private static void SetPasswordFixtureOptions(MainWindow owner, BindingFlags instance)
    {
        Exception? failure = null;
        var scheduled=owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(() =>
        {
            var dialog=Application.Current.Windows.OfType<Window>()
                .SingleOrDefault(w=>w.Owner==owner && w.GetType().Name=="ToolWindow");
            try
            {
                if(dialog is null) throw new InvalidOperationException("The product Settings dialog did not open.");
                dialog.UpdateLayout();
                var controls=GetChecks(dialog).ToArray();
                var saves=controls.Single(c=>AutomationProperties.GetName(c)=="Offer to save passwords");
                var forms=controls.Single(c=>AutomationProperties.GetName(c)=="Save and autofill form data");
                Check(saves.IsChecked==false && forms.IsChecked==true,"Settings exposes the two different default policies");
                // WPF's CheckBox updates IsChecked before raising its Click event.
                saves.IsChecked=true;
                saves.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,saves));
                forms.IsChecked=false;
                forms.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,forms));
            }
            catch (Exception ex) { failure=ex; }
            finally { dialog?.Close(); }
        }));
        try { typeof(MainWindow).GetMethod("OpenSettings",instance)!.Invoke(owner,null); }
        finally { if(scheduled.Status==DispatcherOperationStatus.Pending) scheduled.Abort(); }
        if(failure is not null) throw new InvalidOperationException("Product Passwords settings did not complete.",failure);
        Check(scheduled.Status==DispatcherOperationStatus.Completed,"product Passwords settings controls exercised");

        static IEnumerable<CheckBox> GetChecks(DependencyObject parent)
        {
            if(parent is CheckBox check) yield return check;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
                foreach(var item in GetChecks(VisualTreeHelper.GetChild(parent,i))) yield return item;
        }
    }
}
