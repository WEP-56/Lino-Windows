using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Lino.Windows.Engine;
using Microsoft.Win32;
using static Lino.Windows.MainWindow;

namespace Lino.Windows.Privacy;

internal static class RuntimeArchiveDialog
{
    internal static string? Choose(Window owner)
    {
        string title=L("Official sing-box runtime","官方 sing-box 运行时");
        var dialog=new Window
        {
            Title=title,Owner=owner,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            SizeToContent=SizeToContent.Height,Width=465,ResizeMode=ResizeMode.NoResize
        };
        ToolWindowAppearance.Apply(dialog);
        var body=new StackPanel();
        dialog.Content=ToolWindow.DialogContent(body);
        body.Children.Add(ToolWindow.Label(title,24,true));
        var notice=ToolWindow.Label(L(
            "Use the official sing-box 1.14.7 Windows x64 ZIP. Get runtime verifies any installed/cached archive or downloads only this version from GitHub through the system connection (up to 40 MB). Nothing starts until you explicitly start the managed Space.",
            "使用官方 sing-box 1.14.7 Windows x64 ZIP。「获取运行时」会验证已安装或缓存的压缩包，或通过系统网络从 GitHub 获取指定版本（最多 40 MB）。只有明确启动托管空间时才运行。"),12,muted:true);
        notice.TextWrapping=TextWrapping.Wrap;
        body.Children.Add(notice);
        var status=ToolWindow.Label("",12);
        status.TextWrapping=TextWrapping.Wrap;
        status.Margin=new Thickness(0,8,0,4);
        body.Children.Add(status);
        string? selected=null;
        bool closed=false;
        CancellationTokenSource? pending=null;
        var buttons=new WrapPanel {Margin=new Thickness(0,10,0,0)};
        var cancel=ToolWindow.Button(L("Cancel","取消"),()=>dialog.DialogResult=false);
        cancel.IsCancel=true;
        cancel.IsDefault=true;
        AutomationProperties.SetAutomationId(cancel,"RuntimeArchiveCancel");
        buttons.Children.Add(cancel);
        var get=ToolWindow.Button(L("Get official runtime","获取官方运行时"),()=>{});
        ToolWindow.Accent(get);
        AutomationProperties.SetAutomationId(get,"RuntimeArchiveGet");
        var local=ToolWindow.Button(L("Choose local ZIP…","选择本地 ZIP…"),()=>{});
        AutomationProperties.SetAutomationId(local,"RuntimeArchiveLocal");
        buttons.Children.Add(local);
        buttons.Children.Add(get);
        body.Children.Add(buttons);
        local.Click+=async (_,_)=>{
            if(closed || pending is not null) return;
            var picker=new OpenFileDialog
            {
                Title=L("Choose the official sing-box 1.14.7 Windows x64 ZIP","选择官方 sing-box 1.14.7 Windows x64 ZIP"),
                CheckFileExists=true,Multiselect=false,Filter=L("ZIP archives (*.zip)|*.zip","ZIP 压缩包 (*.zip)|*.zip")
            };
            if(picker.ShowDialog(dialog)!=true || closed) return;
            string path=picker.FileName;
            await AcquireAsync(async token=>{
                await Task.Run(()=>{
                    using var verified=PinnedSingBoxRelease.OpenVerifiedArchive(path);
                    token.ThrowIfCancellationRequested();
                },token);
                return path;
            });
        };
        get.Click+=async (_,_)=>await AcquireAsync(PinnedSingBoxDownload.AcquireAsync);
        dialog.Closed+=(_,_)=>{closed=true;pending?.Cancel();};

        async Task AcquireAsync(Func<CancellationToken,Task<string>> acquire)
        {
            if(closed || pending is not null) return;
            var attempt=new CancellationTokenSource();
            pending=attempt;
            get.IsEnabled=local.IsEnabled=false;
            status.Text=L("Checking the pinned runtime…","正在校验指定运行时…");
            try
            {
                string path=await acquire(attempt.Token);
                if(closed || attempt.IsCancellationRequested) return;
                selected=path;
                dialog.DialogResult=true;
            }
            catch(OperationCanceledException) when(attempt.IsCancellationRequested) {}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or
                PlatformNotSupportedException or InvalidOperationException or System.Net.Http.HttpRequestException or OperationCanceledException)
            {
                if(!closed) status.Text=L("Could not obtain the exact official runtime. No process started or existing cache overwritten. Retry or choose a valid local ZIP.",
                    "未能获取并校验指定官方运行时。未启动任何进程，也未覆盖已有缓存。请重试或选择有效的本地 ZIP。");
            }
            finally
            {
                pending=null;
                attempt.Dispose();
                if(!closed) get.IsEnabled=local.IsEnabled=true;
            }
        }
        return dialog.ShowDialog()==true?selected:null;
    }
}
