using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Lino.Core;
using Lino.Windows;
using Lino.Windows.Engine;

namespace Lino.Chrome.WindowsSmoke;

internal static class MediaPinSmokeFixture
{
    const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;
    [DllImport("user32.dll", EntryPoint="GetWindowLongW")]
    static extern int GetWindowLong(nint hwnd, int index);

    internal static async Task Run()
    {
        // A real desktop HWND, but synthetic media metadata and no media files,
        // navigation, browser account, standard user profile, or Agent bridge.
        var profileType=typeof(MainWindow).Assembly.GetType("Lino.Windows.BrowserProfile",throwOnError:true)!;
        using var profile=(IDisposable)Activator.CreateInstance(profileType,Instance,null,
            [":memory:",new BrowserSettings{OnboardingComplete=true}],null)!;
        var owner=(MainWindow)Activator.CreateInstance(typeof(MainWindow),Instance,null,[profile],null)!;
        try
        {
            owner.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var cards=(Dictionary<string,(BrowserMediaState State,long Rank)>)
                typeof(MainWindow).GetField("mediaCards",Instance)!.GetValue(owner)!;
            var popupField=typeof(MainWindow).GetField("floatingMedia",Instance)!;
            var sourceField=typeof(MainWindow).GetField("shownMedia",Instance)!;
            void Call(string method)=>typeof(MainWindow).GetMethod(method,Instance)!.Invoke(owner,null);
            string sourceId=Guid.NewGuid().ToString(), otherId=Guid.NewGuid().ToString();
            var fallbackField=typeof(MainWindow).GetField("mediaThumbnailFallback",Instance)!;
            ContentPresenter Thumbnail()=>(ContentPresenter)fallbackField.GetValue(owner)!;
            void Icon(string id,byte[] bytes)=>typeof(MainWindow).GetMethod("ReceiveIcon",Instance)!.Invoke(owner,[id,bytes]);
            using var png=new MemoryStream();
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,
                new byte[]{0,90,220,255},4)));
            encoder.Save(png);
            byte[] icon=png.ToArray();
            cards[sourceId]=(new BrowserMediaState("First synthetic video",true,true,0.5,false),1);
            Call("RefreshMedia");
            owner.UpdateLayout();
            var card=(ContentControl)owner.FindName("MediaDock");
            var options=FindControl<Button>(card,"MediaOptions")
                ?? throw new Exception("The media card should have one secondary options target.");
            if(options.ContextMenu?.PlacementTarget!=options)
                throw new Exception("Media options must be anchored to their own accessible button.");
            if(FindControl<Button>(card,"MediaSource") is not { IsEnabled:true } source ||
                !AutomationProperties.GetName(source).Contains("First synthetic video") ||
                FindControl<Button>(card,"MediaToggle") is not { IsEnabled:true })
                throw new Exception("The source title and transport remain actionable controls.");
            if(FindControl<Button>(card,"MediaPreviousTrack") is not {IsEnabled:false} ||
               FindControl<Button>(card,"MediaNextTrack") is not {IsEnabled:false} ||
               FindControl<Button>(card,"MediaPictureInPicture")!=null)
                throw new Exception("Unsupported track controls must stay disabled and unsupported PiP hidden.");
            cards[sourceId]=(cards[sourceId].State with {CanNextTrack=true,CanPictureInPicture=true},1);
            Call("RefreshMedia");
            owner.UpdateLayout();
            if(FindControl<Button>(card,"MediaPreviousTrack") is not {IsEnabled:false} ||
               FindControl<Button>(card,"MediaNextTrack") is not {IsEnabled:true} ||
               FindControl<Button>(card,"MediaPictureInPicture") is not {IsEnabled:true})
                throw new Exception("The supported controls are not exposed in the actual card.");
            cards[sourceId]=(cards[sourceId].State with {CanNextTrack=false,CanPictureInPicture=false},1);
            Call("RefreshMedia");
            owner.UpdateLayout();
            source=FindControl<Button>(card,"MediaSource")!;
            options=FindControl<Button>(card,"MediaOptions")!;
            var fallback=Thumbnail();
            object glyph=fallback.Content ?? throw new Exception("Missing the no-favicon media glyph.");
            Icon(otherId,icon);
            if(!ReferenceEquals(fallback.Content,glyph))
                throw new Exception("A different tab's favicon replaced the media fallback.");
            Icon(sourceId,icon);
            if(!ReferenceEquals(fallback,Thumbnail()) || fallback.Content is not Image { Source:not null } ||
                !ReferenceEquals(source,FindControl<Button>(card,"MediaSource")))
                throw new Exception("The current tab's late favicon must update without rebuilding the controls.");
            Icon(sourceId,[]);
            if(fallback.Content is null or Image)
                throw new Exception("The favicon navigation-reset notification must restore the media glyph.");
            Icon(sourceId,icon);
            MenuItem MuteOption() => options.ContextMenu!.Items.OfType<MenuItem>()
                .Single(i=>AutomationProperties.GetAutomationId(i)=="MediaElementMute");
            if(!MuteOption().IsEnabled) throw new Exception("Ordinary media must expose its element mute control.");
            cards[sourceId]=(cards[sourceId].State with { TabMuted=true },1);
            Call("RefreshMedia");
            owner.UpdateLayout();
            options=FindControl<Button>(card,"MediaOptions")!;
            if(MuteOption().IsEnabled) throw new Exception("Media options must not bypass whole-tab mute.");
            cards[sourceId]=(cards[sourceId].State with { TabMuted=false },1);
            Call("RefreshMedia");
            owner.UpdateLayout();
            options=FindControl<Button>(card,"MediaOptions")!;
            var dismiss=(MenuItem)options.ContextMenu.Items[options.ContextMenu.Items.Count-1];
            Call("RefreshMedia");
            dismiss.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var dismissed=(HashSet<string>)typeof(MainWindow).GetField("dismissedMedia",Instance)!.GetValue(owner)!;
            if(dismissed.Contains(sourceId))
                throw new Exception("An action from an obsolete media options popup must not dismiss or pause playback.");
            Call("OpenFloatingMedia");
            var popup=(Window)popupField.GetValue(owner)!;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            static bool IsNativeTopmost(Window window) =>
                (GetWindowLong(new WindowInteropHelper(window).Handle,-20)&0x00000008)!=0;
            var previewImage=(Image?)typeof(MainWindow).GetField("mediaPreview",Instance)!.GetValue(owner);
            if(previewImage is not { MaxHeight:>=150, Stretch:Stretch.Uniform })
                throw new Exception("The detached player must retain its larger uncropped video preview.");
            // Exercise the actual floating window layout with a synthetic,
            // permitted preview. A fixed 190-DIP cap made resizing cosmetic.
            previewImage.Source=BitmapSource.Create(16,9,96,96,PixelFormats.Bgra32,null,
                new byte[16*9*4],16*4);
            previewImage.Visibility=Visibility.Visible;
            popup.UpdateLayout();
            double compactHeight=previewImage.ActualHeight;
            popup.Width=620;
            popup.UpdateLayout();
            double expandedHeight=previewImage.ActualHeight;
            if(compactHeight<=0 || expandedHeight<280 || expandedHeight<=compactHeight ||
                Math.Abs(previewImage.ActualWidth/expandedHeight-16d/9d)>.03)
                throw new Exception($"Resizing must enlarge the uncropped preview: {compactHeight:F1} -> {expandedHeight:F1}.");
            popup.Width=300;
            if(Thumbnail().Content is not Image { Source:not null })
                throw new Exception("The floating player must reuse the selected tab's cached favicon.");
            Console.WriteLine("PASS docked/floating cached media favicon, same-tab updates, and navigation-reset fallback");
            var mediaPreviewField=typeof(MainWindow).GetField("mediaPreview",Instance)!;
            MenuItem PreviewOption(DependencyObject host) =>
                FindControl<Button>(host,"MediaOptions")!.ContextMenu!.Items.OfType<MenuItem>()
                    .Single(item=>AutomationProperties.GetAutomationId(item)=="MediaVideoPreview");
            popup.UpdateLayout();
            PreviewOption(popup).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            popup.UpdateLayout();
            if(mediaPreviewField.GetValue(owner)!=null || !popup.IsVisible ||
               FindControl<Button>(popup,"MediaToggle") is not { IsEnabled:true } ||
               !cards[sourceId].State.Playing)
                throw new Exception("Hiding only the preview must stop the preview and keep the player and playback.");
            popup.Close();
            owner.UpdateLayout();
            // Redocking creates a new control. UpdateLayout builds its visual tree,
            // but the real menu ignores clicks until its placement target is Loaded.
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if(mediaPreviewField.GetValue(owner)!=null)
                throw new Exception("The same tab's preview preference must survive redocking.");
            var restoredOption=PreviewOption(card);
            if(FindControl<Button>(card,"MediaOptions") is not { IsLoaded:true, IsVisible:true })
                throw new Exception("The redocked media menu's placement target is not ready.");
            restoredOption.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            owner.UpdateLayout();
            if(mediaPreviewField.GetValue(owner) is not Image)
                throw new Exception("Showing the preview must restore it in the dock.");
            Call("OpenFloatingMedia");
            popup=(Window)popupField.GetValue(owner)!;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Console.WriteLine("PASS per-tab video preview toggles without pausing or closing the media player");
            if(popup.Topmost || IsNativeTopmost(popup))throw new Exception("Floating media starts pinned.");
            var toggle=FindPin(popup) ?? throw new Exception("Missing floating mini-player pin.");
            toggle.IsChecked=true;
            if(!popup.Topmost || !IsNativeTopmost(popup))throw new Exception("Pin did not raise its native window.");
            cards[otherId]=(new BrowserMediaState("Second synthetic video",true,true,0.5,false),2);
            Call("RefreshMedia");
            if((string?)sourceField.GetValue(owner)!=sourceId || !IsNativeTopmost(popup))
                throw new Exception("A new media session replaced the pinned session.");
            cards.Remove(sourceId);
            Call("RefreshMedia");
            if((string?)sourceField.GetValue(owner)!=otherId || popup.Topmost || IsNativeTopmost(popup))
                throw new Exception("A finished pinned session did not release foreground pin.");
            // Use the real window-close path. The internal teardown helper
            // deliberately does not restore the dock during shutdown.
            popup.Close();
            owner.UpdateLayout();
            if(popupField.GetValue(owner)!=null || popup.IsVisible)throw new Exception("Closing leaked the floating window.");
            Console.WriteLine("PASS floating player opt-in pin, native topmost state, source ownership, and cleanup");
            var settings=(BrowserSettings)typeof(MainWindow).GetField("settings",Instance)!.GetValue(owner)!;
            var dock=(ContentControl)owner.FindName("MediaDock");
            if(!dock.IsVisible)throw new Exception("The active player should be visible in the dock.");
            settings.AutoPictureInPicture=false;
            Call("ApplyPreferences");
            if(dock.Visibility!=Visibility.Collapsed || dock.Content!=null || !cards[otherId].State.Playing)
                throw new Exception("Disabling media controls must hide the dock without altering playback.");
            Call("RefreshMedia");
            Call("OpenFloatingMedia");
            if(popupField.GetValue(owner)!=null || dock.Visibility!=Visibility.Collapsed)
                throw new Exception("The disabled media card returned after refreshing the active session.");
            settings.AutoPictureInPicture=true;
            Call("ApplyPreferences");
            if(!dock.IsVisible)throw new Exception("Restoring the media setting did not show the dock.");
            Call("OpenFloatingMedia");
            var floating=(Window)popupField.GetValue(owner)!;
            settings.AutoPictureInPicture=false;
            Call("ApplyPreferences");
            if(floating.IsVisible || popupField.GetValue(owner)!=null || dock.Visibility!=Visibility.Collapsed)
                throw new Exception("Disabling media controls must close the floating player and leave the dock hidden.");
            Console.WriteLine("PASS media-card setting governs both dock and floating window without changing playback");
        }
        finally {owner.Close();}
    }

    static ToggleButton? FindPin(DependencyObject node) => FindControl<ToggleButton>(node,"PinFloatingMedia");

    static T? FindControl<T>(DependencyObject node,string id) where T:Control
    {
        if(node is T control && AutomationProperties.GetAutomationId(control)==id)return control;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            if(FindControl<T>(VisualTreeHelper.GetChild(node,i),id) is { } found)return found;
        return null;
    }
}
