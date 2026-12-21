using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Lino.Core;

namespace Lino.Windows;

public partial class MainWindow
{
    private void BindPerformance()
    {
        if (privateMode) return;
        Surface.BackgroundSleepMinutes=()=>settings.BackgroundTabSleepMinutes;
        Surface.HoverPreviewsEnabled=()=>settings.TabHoverPreviewEnabled;
        Surface.CanCapturePerformancePreview=()=>IsActive && IsVisible && WindowState!=WindowState.Minimized;
        Surface.PerformanceAllowedForTab=(space,tab)=>
            ready && !ExcludesPublicIntegrations && !agentFocusPending && !fullscreen && IsEnabled &&
            Guid.TryParse(space,out var spaceId) && Guid.TryParse(tab,out var id) &&
            rendererSpaces.GetValueOrDefault(id)==spaceId && profile.Windows.CanWrite(cursor,id);
    }

    private void AttachTabHover(Button item,TabState tab)
    {
        // Private and held managed Spaces retain the ordinary text tooltip.
        if (ExcludesPublicIntegrations) return;
        Guid spaceId=Space.Id;
        var card=new StackPanel { Width=240 };
        var tooltip=new ToolTip
        {
            Content=card, Padding=new Thickness(10), PlacementTarget=item,
            Placement=settings.SidebarRight?PlacementMode.Left:PlacementMode.Right
        };
        ToolTipService.SetInitialShowDelay(item,650);
        ToolTipService.SetShowDuration(item,12_000);
        item.ToolTip=tooltip;
        tooltip.Opened+=async (_,_)=>{
            card.Children.Clear();
            if (!ready || ExcludesPublicIntegrations || Space.Id!=spaceId || !Space.Tabs.Contains(tab))
            {
                tooltip.IsOpen=false;
                return;
            }
            var info=LocalDetails(tab);
            var title=Label(info.Title,14,"LinoTextPrimary");
            title.FontWeight=FontWeights.SemiBold;
            card.Children.Add(title);
            var address=Label(info.Url,12,"LinoTextSecondary");
            address.Margin=new Thickness(0,3,0,8);
            card.Children.Add(address);
            var snapshot=Surface.ReadTabPerformance(spaceId.ToString(),tab.Id.ToString());
            if (settings.TabHoverPreviewEnabled && snapshot?.Preview is { } preview)
            {
                var image=new Image { Source=preview,Height=132,Stretch=Stretch.Uniform,Margin=new Thickness(0,0,0,8) };
                card.Children.Add(image);
                card.Children.Add(Label(Active==tab?L("Recent preview","近期预览"):L("Last viewed","最近查看的画面"),11,"LinoTextSecondary"));
            }
            else if (settings.TabHoverPreviewEnabled)
                card.Children.Add(Label(L("Preview unavailable","暂无网页预览"),12,"LinoTextSecondary"));
            if (snapshot?.Sleeping==true)
                card.Children.Add(Label(L("Sleeping · resumes when selected","休眠中 · 选中后恢复"),12,"LinoTextSecondary"));
            var memory=Label(snapshot?.SpaceWorkingSetBytes is long bytes
                    ? L($"Space memory (shared): {bytes/1048576.0:F0} MiB",$"空间内存（共享）：{bytes/1048576.0:F0} MiB")
                    : L("Space memory unavailable","暂无空间内存数据"),12,"LinoTextSecondary");
            memory.Margin=new Thickness(0,6,0,0);
            memory.ToolTip=L("Sum of resident WebView2 process working sets, not private tab memory.",
                "WebView2 进程工作集之和，不是单个标签页的独占内存。");
            card.Children.Add(memory);
            var renderer=Label(L("Measuring tab renderer memory…","正在测量标签页渲染进程内存…"),12,"LinoTextSecondary");
            renderer.Margin=new Thickness(0,3,0,0);
            renderer.ToolTip=L("Actual working sets of associated renderer processes. They can be shared with other tabs.",
                "标签页关联渲染进程的实际工作集，可能与其他标签页共用。");
            card.Children.Insert(card.Children.Count-1,renderer);
            var rendererBytes=await Surface.ReadTabRendererWorkingSetAsync(spaceId.ToString(),tab.Id.ToString());
            if (tooltip.IsOpen && card.Children.Contains(renderer) && ready && Space.Id==spaceId && Space.Tabs.Contains(tab))
                renderer.Text=rendererBytes is long tabBytes
                    ? L($"Renderer (may share): {tabBytes/1048576.0:F0} MiB",$"渲染内存（可能共享）：{tabBytes/1048576.0:F0} MiB")
                    : L("Renderer memory unavailable","暂无渲染进程内存数据");
        };
    }
}
