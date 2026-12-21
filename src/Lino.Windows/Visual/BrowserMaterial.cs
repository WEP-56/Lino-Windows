using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lino.Windows;

public partial class MainWindow
{
    private (int Left,int Right,int Top,int Bottom,bool Solid)? lastMaterial;
    private bool materialQueued,forceMaterialAfterLayout,resetMaterialFrame;
    private bool? lastFrameDark;

    private void RefreshBrowserBackdrop()
    {
        resetMaterialFrame=true;
        ApplyBrowserMaterial(force:true);
    }

    // The v0.1.13 native material rendered on the user's actual desktop after
    // a sidebar resize. The startup pass was too early and its cached declared
    // margins did not get reapplied following WPF's native/client layout.
    private void ApplyBrowserMaterial(bool force)
    {
        if(frameHandle==IntPtr.Zero||HwndSource.FromHwnd(frameHandle)?.CompositionTarget is not {} target)return;
        if(fullscreen||SystemParameters.HighContrast||
            !OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))
        {
            if(force||lastMaterial?.Solid!=true)ApplySolidBrowserMaterial(target);
            lastMaterial=(0,0,0,0,true);
            forceMaterialAfterLayout=false;
            return;
        }

        // Coalesce all layout/frame events into one post-layout application.
        // Do not let an early SourceInitialized result starve the first real
        // ContentRendered pass. Size/state/activation notifications force
        // reapplication even if the calculated margins did not change.
        forceMaterialAfterLayout|=force;
        if(materialQueued)return;
        materialQueued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
            materialQueued=false;
            bool refresh=forceMaterialAfterLayout;forceMaterialAfterLayout=false;
            if(!IsLoaded||HwndSource.FromHwnd(frameHandle)?.CompositionTarget is not {} current)return;
            ApplyArrangedBrowserMaterial(current,refresh);
        }));
    }

    private void ApplyArrangedBrowserMaterial(HwndTarget target,bool force)
    {
        if(fullscreen||SystemParameters.HighContrast||
            !OperatingSystem.IsWindowsVersionAtLeast(10,0,22621)||
            DwmIsCompositionEnabled(out bool composed)<0||!composed)
        {if(force||lastMaterial?.Solid!=true)ApplySolidBrowserMaterial(target);lastMaterial=(0,0,0,0,true);return;}

        // The Card's actual arranged position defines every exposed edge.
        // No guessed sidebar width and no full-client glass. PageSeam and
        // the opaque content itself are not changed by this material.
        if(!Card.IsArrangeValid||Card.ActualWidth<=0||Card.ActualHeight<=0||
            BrowserFrame.ActualWidth<=0||BrowserFrame.ActualHeight<=0)
        {if(force||lastMaterial?.Solid!=true)ApplySolidBrowserMaterial(target);lastMaterial=(0,0,0,0,true);return;}
        var rect=Card.TransformToAncestor(BrowserFrame).TransformBounds(new Rect(new Point(),Card.RenderSize));
        var dpi=VisualTreeHelper.GetDpi(this);
        var entry=(Left:(int)Math.Ceiling(Math.Max(0,rect.Left)*dpi.DpiScaleX),
            Right:(int)Math.Ceiling(Math.Max(0,BrowserFrame.ActualWidth-rect.Right)*dpi.DpiScaleX),
            Top:(int)Math.Ceiling(Math.Max(0,rect.Top)*dpi.DpiScaleY),
            Bottom:(int)Math.Ceiling(Math.Max(0,BrowserFrame.ActualHeight-rect.Bottom)*dpi.DpiScaleY),
            Solid:false);
        if(!force&&lastMaterial==entry)return;
        int mica=2; // DWMSBT_MAINWINDOW: the same standard Mica as Settings.
        var margins=new MaterialMargins{Left=entry.Left,Right=entry.Right,Top=entry.Top,Bottom=entry.Bottom};
        // DWM can retain the inactive solid fill even when the backdrop
        // attribute still reads MAINWINDOW. Repeating identical margins has
        // no effect. Re-establish the glass region in the same dispatcher pass.
        if(resetMaterialFrame)
        {
            resetMaterialFrame=false;
            var zero=new MaterialMargins();
            DwmExtendFrameIntoClientArea(frameHandle,ref zero);
        }
        if(DwmSetWindowAttribute(frameHandle,38,ref mica,sizeof(int))>=0&&
            DwmExtendFrameIntoClientArea(frameHandle,ref margins)>=0)
        {
            target.BackgroundColor=Colors.Transparent;
            BrowserFrame.Background=Brushes.Transparent;
            Background=Brushes.Transparent;
            lastMaterial=entry;
            return; // DWM controls the user's transparency policy.
        }
        ApplySolidBrowserMaterial(target);
        lastMaterial=(entry.Left,entry.Right,entry.Top,entry.Bottom,true);
    }

    private void ApplySolidBrowserMaterial(HwndTarget target)
    {
        if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))
        {
            int none=1;
            var zero=new MaterialMargins();
            DwmSetWindowAttribute(frameHandle,38,ref none,sizeof(int));
            DwmExtendFrameIntoClientArea(frameHandle,ref zero);
        }
        if(TryFindResource("LinoSurfaceWindow") is SolidColorBrush {Color.A:255} role)
        {
            BrowserFrame.SetResourceReference(Panel.BackgroundProperty,"LinoSurfaceWindow");
            SetResourceReference(BackgroundProperty,"LinoSurfaceWindow");
            target.BackgroundColor=role.Color;
        }
        else
        {
            var color=SystemParameters.HighContrast?SystemColors.WindowColor:
                IsDarkTheme()?Color.FromRgb(32,32,32):Color.FromRgb(243,243,243);
            var fallback=new SolidColorBrush(color);fallback.Freeze();
            BrowserFrame.Background=fallback;
            SetCurrentValue(BackgroundProperty,fallback);
            target.BackgroundColor=color;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MaterialMargins {public int Left,Right,Top,Bottom;}
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)]out bool enabled);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref MaterialMargins margins);
}
