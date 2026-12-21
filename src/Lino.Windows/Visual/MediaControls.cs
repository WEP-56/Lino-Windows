using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Lino.Windows.Engine;

namespace Lino.Windows;

public partial class MainWindow
{
    private readonly Dictionary<string,(BrowserMediaState State,long Rank)> mediaCards = [];
    private readonly HashSet<string> dismissedMedia = [];
    private readonly HashSet<string> hiddenMediaPreviews = [];
    private Window? floatingMedia;
    private string? pinnedMediaSource;
    private DispatcherTimer? previewTimer;
    private Image? mediaPreview;
    private ContentPresenter? mediaThumbnailFallback;
    private Slider? mediaVolume;
    private ContextMenu? mediaOptions;
    private string? shownMedia;
    private long mediaRank;
    private bool closingMediaWindow, previewBusy, volumeVisible, syncingMediaVolume;

    private void BindMedia()
    {
        MediaDock.Visibility=Visibility.Collapsed;
        Surface.MediaChanged += (id,state)=>{
            if(!ready)return;
            if(state==null) mediaCards.Remove(id);
            else {
                var old=mediaCards.GetValueOrDefault(id);
                var rank=old.State==null || (state.Playing&&!old.State.Playing) ? ++mediaRank : old.Rank;
                mediaCards[id]=(state,rank);
                if (old.State!=null && (old.State with { Volume=state.Volume }) == state)
                {
                    if (shownMedia==id && mediaVolume is { IsMouseCaptureWithin:false } slider)
                    {
                        syncingMediaVolume=true;
                        try { slider.Value=state.Volume; } finally { syncingMediaVolume=false; }
                    }
                    return;
                }
            }
            RefreshMedia();
        };
        Surface.MediaTabClosed += id=>{
            dismissedMedia.Remove(id);
            hiddenMediaPreviews.Remove(id);
        };
        Surface.MediaTabSelected += id=>{ if(dismissedMedia.Remove(id))RefreshMedia(); };
        previewTimer = new DispatcherTimer(TimeSpan.FromSeconds(1),DispatcherPriority.Background,RefreshMediaPreview,Dispatcher);
        previewTimer.Stop();
        Closed += (_,_)=>{ previewTimer.Stop(); CloseMediaOptions(); CloseFloatingMedia(); };
    }

    private void UpdateMediaThumbnailFallback(string id)
    {
        if(shownMedia!=id || mediaThumbnailFallback is not { } fallback ||
           !mediaCards.TryGetValue(id,out var session))return;
        fallback.Content=Guid.TryParse(id,out var key) && icons.TryGetValue(key,out var icon)
            ? new Image { Source=icon, Width=24, Height=24, Stretch=Stretch.Uniform }
            : Glyph(session.State.HasVideo?"Video":"Audio",20,"LinoTextSecondary");
    }

    private void RefreshMedia()
    {
        if(!ready)return;
        CloseMediaOptions();
        var ids=mediaCards.Where(p=>!dismissedMedia.Contains(p.Key)).OrderByDescending(p=>p.Value.Rank).ToArray();
        var pinned = pinnedMediaSource is { } pinnedId
            ? ids.FirstOrDefault(p=>p.Key==pinnedId) : default;
        if (pinnedMediaSource != null && pinned.Key == null) ClearMediaPin();
        var primary=pinned.Key!=null?pinned:ids.FirstOrDefault();
        if(!settings.AutoPictureInPicture || primary.Key==null)
        {
            shownMedia=null;
            mediaPreview=null;
            mediaThumbnailFallback=null;
            mediaVolume=null;
            previewTimer?.Stop();
            MediaDock.Content=null;
            MediaDock.Visibility=Visibility.Collapsed;
            CloseFloatingMedia();
            return;
        }
        var id=primary.Key;
        var state=primary.Value.State;
        bool same=shownMedia==id && mediaPreview!=null;
        var oldFrame=same?mediaPreview!.Source:null;
        shownMedia=id;
        var child = MakeMediaCard(id,state,ids.Select(p=>p.Key).ToArray(),oldFrame);
        if(floatingMedia!=null)
        {
            MediaDock.Content=null;
            MediaDock.Visibility=Visibility.Collapsed;
            floatingMedia.Content=child;
        }
        else
        {
            bool opening=!MediaDock.IsVisible;
            MediaDock.Content=child;
            MediaDock.Visibility=Visibility.Visible;
            if(opening)LinoMotion.RevealOpacity(child,.65);
        }
        if(mediaPreview!=null)previewTimer?.Start();else previewTimer?.Stop();
    }

    private FrameworkElement MakeMediaCard(string id,BrowserMediaState state,string[] candidates,ImageSource? oldFrame)
    {
        var panel=new StackPanel();
        mediaPreview=null;
        mediaVolume=null;
        var header=new DockPanel { LastChildFill=true, Margin=new Thickness(0,0,0,2) };
        bool floating=floatingMedia!=null;
        var menu=new ContextMenu { Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom };
        mediaOptions=menu;
        bool IsCurrentMenu() => ReferenceEquals(mediaOptions,menu) && settings.AutoPictureInPicture &&
            shownMedia==id && menu.PlacementTarget is FrameworkElement { IsLoaded:true, IsVisible:true };
        void AddOption(string label,Action action) => AddMenu(menu,label,()=>{ if(IsCurrentMenu())action(); });
        var options=MediaButton("More",L("Media options","媒体选项"),()=>{ if(IsCurrentMenu())menu.IsOpen=true; });
        options.Unloaded+=(_,_)=>menu.IsOpen=false;
        AutomationProperties.SetAutomationId(options,"MediaOptions");
        menu.PlacementTarget=options;
        options.ContextMenu=menu;
        DockPanel.SetDock(options,Dock.Right);header.Children.Add(options);
        AddOption(floating?L("Dock media player","放回侧栏"):L("Float media player","浮动播放器"),()=>{
            if(floatingMedia!=null){ CloseFloatingMedia(); RefreshMedia(); }
            else OpenFloatingMedia();
        });
        AddOption(volumeVisible?L("Hide volume control","收起音量"):L("Volume…","音量…"),()=>{
            volumeVisible=!volumeVisible;RefreshMedia();
            if(volumeVisible && mediaVolume is { } slider)
            {
                slider.Focus();
                LinoMotion.RevealOpacity(slider,.65,LinoMotion.Control);
            }
        });
        bool previewAllowed=state.HasVideo && !hiddenMediaPreviews.Contains(id);
        if(state.HasVideo)
        {
            var previewOption=new MenuItem {
                Header=previewAllowed?L("Hide video preview","隐藏视频预览"):L("Show video preview","显示视频预览")
            };
            AutomationProperties.SetAutomationId(previewOption,"MediaVideoPreview");
            previewOption.Click+=(_,_)=>{
                if(!IsCurrentMenu())return;
                if(!hiddenMediaPreviews.Add(id))hiddenMediaPreviews.Remove(id);
                RefreshMedia();
            };
            menu.Items.Add(previewOption);
        }
        if(state.CanPictureInPicture || state.PictureInPicture)
        {
            Button pip=null!;
            string name=state.PictureInPicture?L("Close Picture-in-Picture","关闭画中画"):
                L("Picture-in-Picture","画中画");
            pip=MediaButton("Video",name,async ()=>{
                if(!IsCurrentMenu() || !(IsActive || floatingMedia?.IsActive==true) ||
                    !mediaCards.TryGetValue(id,out var current) || current.State.DocumentToken!=state.DocumentToken ||
                    current.State.PictureInPicture!=state.PictureInPicture)return;
                // Return to the actual playing tab first if it is in the background;
                // never grant a user gesture to whatever page happens to be active.
                if(!Guid.TryParse(id,out var key))return;
                if(Active?.Id!=key)ActivateMediaTab(key);
                Activate();
                if(!IsActive || Active?.Id!=key)return;
                pip.IsEnabled=false;
                try
                {
                    if(!await Surface.ChangeMediaPictureInPictureAsync(id,state.DocumentToken,!state.PictureInPicture) &&
                        pip.IsLoaded)
                    {
                        string failure=L("This video could not switch Picture-in-Picture.","此视频无法切换画中画。");
                        pip.ToolTip=failure;
                        AutomationProperties.SetHelpText(pip,failure);
                    }
                }
                finally { if(pip.IsLoaded)pip.IsEnabled=true; }
            });
            var icon=new System.Windows.Shapes.Path {Width=18,Height=14,Stretch=Stretch.Uniform,
                Data=Geometry.Parse("M1,1 H17 V13 H1 Z M10,7 H16 V12 H10 Z"),StrokeThickness=1.3};
            icon.SetBinding(System.Windows.Shapes.Path.StrokeProperty,new System.Windows.Data.Binding(nameof(Foreground)){Source=pip});
            pip.Content=icon;
            AutomationProperties.SetAutomationId(pip,"MediaPictureInPicture");
            DockPanel.SetDock(pip,Dock.Right);header.Children.Add(pip);
        }
        var muteOption=new MenuItem {
            Header=state.TabMuted?L("Tab is muted","标签页已静音"):state.Muted?
                L("Unmute media","取消媒体静音"):L("Mute media","静音媒体"),
            IsEnabled=!state.TabMuted
        };
        AutomationProperties.SetAutomationId(muteOption,"MediaElementMute");
        muteOption.Click+=(_,_)=>{
            if(IsCurrentMenu())_=Surface.SetMediaMutedAsync(id,!state.Muted);
        };
        menu.Items.Add(muteOption);
        if(candidates.Length>1)
        {
            var sessions=new MenuItem { Header=L($"Playing tabs ({candidates.Length})",$"媒体标签页（{candidates.Length}）") };
            foreach(var candidate in candidates)
            {
                var title=mediaCards[candidate].State.Title;
                var item=new MenuItem { Header=string.IsNullOrWhiteSpace(title)?L("Media tab","媒体标签页"):title };
                item.IsCheckable=true;
                item.IsChecked=candidate==id;
                item.Click+=(_,_)=>{
                    if(!IsCurrentMenu() || dismissedMedia.Contains(candidate) ||
                        !mediaCards.TryGetValue(candidate,out var current))return;
                    if(pinnedMediaSource!=null && pinnedMediaSource!=candidate)ClearMediaPin();
                    mediaCards[candidate]=(current.State,++mediaRank);
                    RefreshMedia();
                };
                sessions.Items.Add(item);
            }
            menu.Items.Add(sessions);
        }
        menu.Items.Add(new Separator());
        AddOption(L("Hide media and pause","隐藏卡片并暂停"),()=>{
            dismissedMedia.Add(id);
            _=Surface.PauseMediaAsync(id);
            RefreshMedia();
        });
        if (floatingMedia is { } popup && !privateMode)
        {
            var pin=new System.Windows.Controls.Primitives.ToggleButton {
                Width=32, Height=30, Padding=new Thickness(0), IsChecked=popup.Topmost,
                ToolTip=L("Keep the floating player above other apps","让浮动播放器置于其他应用上方")
            };
            pin.Content=Glyph("Pin");
            AutomationProperties.SetAutomationId(pin,"PinFloatingMedia");
            AutomationProperties.SetName(pin,L("Keep player above other apps","让播放器置于其他应用上方"));
            pin.Checked+=(_,_)=>{
                if(floatingMedia!=popup || shownMedia!=id)return;
                pinnedMediaSource=id;popup.Topmost=true;
            };
            pin.Unchecked+=(_,_)=>{ if(floatingMedia==popup)ClearMediaPin(); };
            DockPanel.SetDock(pin,Dock.Right);header.Children.Add(pin);
        }
        var type=Label(state.HasVideo?L("Video","视频"):L("Audio","音频"),12,"LinoTextSecondary");
        type.Margin=new Thickness(6,0,0,0);
        header.Children.Add(type);
        panel.Children.Add(header);

        if(floating && previewAllowed)
        {
            var image=new Image { Source=oldFrame, Stretch=Stretch.Uniform, MaxHeight=400,
                Visibility=oldFrame==null?Visibility.Collapsed:Visibility.Visible };
            image.SizeChanged+=(_,_)=>image.Clip=new RectangleGeometry(new Rect(0,0,image.ActualWidth,image.ActualHeight),6,6);
            mediaPreview=image;
            var previewLink=new Button { Content=image, Padding=new Thickness(0), MinHeight=0,
                Margin=new Thickness(4,0,4,4), HorizontalContentAlignment=HorizontalAlignment.Stretch };
            previewLink.SetResourceReference(StyleProperty,"ChromeButton");
            previewLink.SetBinding(VisibilityProperty,new System.Windows.Data.Binding(nameof(Visibility)) { Source=image });
            AutomationProperties.SetName(previewLink,L("Return to playing tab from video preview","从视频预览回到播放标签页"));
            previewLink.Click+=(_,_)=>ReturnToMediaTab(id);
            panel.Children.Add(previewLink);
        }

        // One target for title and thumbnail. The tile is a live frame when
        // permitted, otherwise it describes the media type without fake art.
        var summary=new DockPanel { LastChildFill=true };
        var thumbContent=new Grid { ClipToBounds=true };
        mediaThumbnailFallback=new ContentPresenter {
            HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center
        };
        UpdateMediaThumbnailFallback(id);
        thumbContent.Children.Add(mediaThumbnailFallback);
        if(!floating && previewAllowed)
        {
            var image=new Image { Source=oldFrame, Stretch=Stretch.UniformToFill,
                Visibility=oldFrame==null?Visibility.Collapsed:Visibility.Visible };
            mediaPreview=image;
            thumbContent.Children.Add(image);
        }
        var thumbnail=Rounded(thumbContent,"LinoSurfaceInset",6);
        thumbnail.Clip=new RectangleGeometry(new Rect(0,0,48,48),6,6);
        thumbnail.Width=48;thumbnail.Height=48;thumbnail.Margin=new Thickness(9,0,0,0);
        DockPanel.SetDock(thumbnail,Dock.Right);
        summary.Children.Add(thumbnail);
        var details=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
        string caption=string.IsNullOrWhiteSpace(state.Title)?L("Media tab","媒体标签页"):state.Title;
        var titleText=Label(caption,13,"LinoTextPrimary");
        titleText.FontWeight=FontWeights.SemiBold;
        details.Children.Add(titleText);
        var status=Label(state.Playing?L("Playing","正在播放"):L("Paused","已暂停"),11,"LinoTextSecondary");
        if(state.TabMuted||state.Muted)
            status.Text+=" · "+(state.TabMuted?L("Tab muted","标签页静音"):L("Muted","静音"));
        status.Margin=new Thickness(0,2,0,0);
        details.Children.Add(status);
        summary.Children.Add(details);
        var source=new Button { Content=summary, Padding=new Thickness(6,2,3,2),
            HorizontalContentAlignment=HorizontalAlignment.Stretch, VerticalContentAlignment=VerticalAlignment.Center,
            ToolTip=L("Return to playing tab","回到播放标签页") };
        source.SetResourceReference(StyleProperty,"ChromeButton");
        AutomationProperties.SetAutomationId(source,"MediaSource");
        AutomationProperties.SetName(source,L($"Return to playing tab: {caption}",$"回到播放标签页：{caption}"));
        source.Click+=(_,_)=>ReturnToMediaTab(id);
        panel.Children.Add(source);

        var transport=new StackPanel { Orientation=Orientation.Horizontal,
            HorizontalAlignment=HorizontalAlignment.Center, Margin=new Thickness(0,5,0,1) };
        void AddTrack(bool next)
        {
            bool enabled=next?state.CanNextTrack:state.CanPreviousTrack;
            var button=MediaButton(next?"Forward":"Back",next?L("Next track","下一曲"):L("Previous track","上一曲"),()=>{
                // This callback is bound to this card, not a global media session.
                if(!IsCurrentMenu() || !(IsActive || floatingMedia?.IsActive==true))return;
                _=Surface.ChangeMediaTrackAsync(id,state.DocumentToken,next);
            });
            button.Content=new System.Windows.Shapes.Path {
                Width=16,Height=16,Stretch=Stretch.Uniform,
                Data=Geometry.Parse(next?"M1,2 L12,8 1,14 Z M13,2 H15 V14 H13 Z":"M14,2 L3,8 14,14 Z M0,2 H2 V14 H0 Z"),
                Fill=button.Foreground
            };
            ((FrameworkElement)button.Content).SetBinding(System.Windows.Shapes.Path.FillProperty,
                new System.Windows.Data.Binding(nameof(Foreground)){Source=button});
            button.IsEnabled=enabled;
            AutomationProperties.SetAutomationId(button,next?"MediaNextTrack":"MediaPreviousTrack");
            transport.Children.Add(button);
        }
        AddTrack(false);
        if(state.CanSeek)
            transport.Children.Add(MediaButton("SkipBack",L("Back 10 seconds","后退 10 秒"),()=>_=Surface.SkipMediaAsync(id,false),skip:true));
        var play=MediaButton(state.Playing?"Pause":"Play",state.Playing?L("Pause media","暂停播放"):L("Play media","继续播放"),
            ()=>_=Surface.ToggleMediaAsync(id),primary:true);
        AutomationProperties.SetAutomationId(play,"MediaToggle");
        transport.Children.Add(play);
        if(state.CanSeek)
            transport.Children.Add(MediaButton("SkipForward",L("Forward 10 seconds","前进 10 秒"),()=>_=Surface.SkipMediaAsync(id,true),skip:true));
        AddTrack(true);
        panel.Children.Add(transport);
        if(volumeVisible)
        {
            var slider=new Slider { Minimum=0, Maximum=1, Value=state.Volume, Margin=new Thickness(7,1,7,6), SmallChange=.05, LargeChange=.15 };
            AutomationProperties.SetName(slider,L("Media volume","媒体音量"));
            slider.ValueChanged+=(_,_)=> { if(!syncingMediaVolume&&!slider.IsMouseCaptureWithin)_=Surface.SetMediaVolumeAsync(id,slider.Value); };
            slider.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
                new System.Windows.Controls.Primitives.DragCompletedEventHandler((_,_)=>_=Surface.SetMediaVolumeAsync(id,slider.Value)));
            mediaVolume=slider;
            panel.Children.Add(slider);
        }
        var card=Rounded(panel,"LinoSurfaceCard",8);
        card.SetResourceReference(Border.CornerRadiusProperty,"LinoRadiusCard");
        card.Padding=new Thickness(8,5,8,5);card.Margin=new Thickness(0,6,0,2);
        if(SystemParameters.HighContrast)
        {
            card.BorderThickness=new Thickness(1);
            card.SetResourceReference(Border.BorderBrushProperty,"LinoSeparator");
        }
        return card;
    }

    private void CloseMediaOptions()
    {
        var old=mediaOptions;
        mediaOptions=null;
        if(old is not null)old.IsOpen=false;
    }

    private void ReturnToMediaTab(string id)
    {
        if(Guid.TryParse(id,out var key))ActivateMediaTab(key);
        Activate();
    }

    private Button MediaButton(string glyph,string name,Action action,bool primary=false,bool skip=false)
    {
        FrameworkElement content=Glyph(glyph,primary?20:18);
        if(skip)
        {
            var stack=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
            stack.Children.Add(content);
            var seconds=Label("10",10,"LinoTextSecondary");seconds.Margin=new Thickness(2,0,0,0);stack.Children.Add(seconds);
            content=stack;
        }
        var button=new Button { Width=primary?42:34, Height=32, MinHeight=0, Padding=new Thickness(1),
            HorizontalContentAlignment=HorizontalAlignment.Center, VerticalContentAlignment=VerticalAlignment.Center,
            Content=content, ToolTip=name };
        button.SetResourceReference(StyleProperty,"ChromeButton");
        AutomationProperties.SetName(button,name);
        button.Click+=(_,_)=>action();
        return button;
    }

    private void OpenFloatingMedia()
    {
        if(!settings.AutoPictureInPicture || shownMedia==null || floatingMedia!=null)return;
        var window = new Window {
            Owner=this, ShowInTaskbar=false, ShowActivated=false, WindowStyle=WindowStyle.ToolWindow,
            ResizeMode=ResizeMode.CanResizeWithGrip, SizeToContent=SizeToContent.Height, Width=300, MinWidth=210,
            WindowStartupLocation=WindowStartupLocation.CenterOwner, Title=L("Media player","媒体播放")
        };
        ToolWindowAppearance.Apply(window);
        floatingMedia=window;
        window.Closed+=(_,_)=> {
            if(floatingMedia==window){ pinnedMediaSource=null;floatingMedia=null; }
            if(ready&&!closingMediaWindow)RefreshMedia();
        };
        RefreshMedia();
        window.Show();
        if(window.Content is UIElement content)LinoMotion.RevealOpacity(content,.65);
    }

    private void ClearMediaPin()
    {
        pinnedMediaSource=null;
        if(floatingMedia is { } window)window.Topmost=false;
    }

    private void CloseFloatingMedia()
    {
        if(floatingMedia is not { } window)return;
        ClearMediaPin();
        floatingMedia=null;
        closingMediaWindow=true;
        try { window.Close(); } finally { closingMediaWindow=false; }
    }

    private async void RefreshMediaPreview(object? sender,EventArgs e)
    {
        if(!ready || !settings.AutoPictureInPicture || previewBusy || mediaPreview is not { } image || shownMedia is not { } id ||
           (!MediaDock.IsVisible && floatingMedia?.IsVisible!=true) || WindowState==WindowState.Minimized)return;
        if (image.Source!=null && mediaCards.TryGetValue(id,out var session) && !session.State.Playing)return;
        previewBusy=true;
        try
        {
            var frame=await Surface.ReadMediaPreviewAsync(id);
            if(!ready || shownMedia!=id || mediaPreview!=image)return;
            BitmapImage? bitmap=null;
            if(frame!=null)
            {
                using var bytes=new MemoryStream(frame,false);
                bitmap=new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption=BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth=384;
                bitmap.StreamSource=bytes;
                bitmap.EndInit();
                bitmap.Freeze();
            }
            image.Source=bitmap;
            image.Visibility=bitmap==null?Visibility.Collapsed:Visibility.Visible;
        }
        catch(Exception ex) when(ex is ArgumentException or IOException or FormatException or NotSupportedException or InvalidOperationException)
        {
            image.Source=null;image.Visibility=Visibility.Collapsed;
        }
        finally{previewBusy=false;}
    }
}
