// Independent Windows.UI.Composition geometry alternative. Not the
// capture-based WPF WebView2CompositionControl: the native browser attaches
// its own visual tree directly to the desktop composition target.
#include <windows.h>
#include <DispatcherQueue.h>
#include <windows.ui.composition.interop.h>
#include <winrt/Windows.Foundation.Numerics.h>
#include <winrt/Windows.System.h>
#include <winrt/Windows.UI.Composition.h>
#include <winrt/Windows.UI.Composition.Desktop.h>
#include <memory>
#include <new>

using namespace winrt;
using namespace Windows::UI::Composition;
using namespace Windows::UI::Composition::Desktop;
using namespace Windows::System;

struct WinRtState
{
    DispatcherQueueController queue{nullptr};
    Compositor compositor{nullptr};
    DesktopWindowTarget target{nullptr};
    ContainerVisual root{nullptr};
    ContainerVisual clipping{nullptr};
    ContainerVisual browser{nullptr};
    CompositionRoundedRectangleGeometry geometry{nullptr};
    CompositionGeometricClip clip{nullptr};
};

extern "C" __declspec(dllexport) HRESULT CreateWinRtCompositionTarget(
    HWND hwnd,BOOL flattened,WinRtState** state,IUnknown** browserVisual) noexcept
{
    if(!hwnd||!state||!browserVisual)return E_INVALIDARG;
    *state=nullptr;*browserVisual=nullptr;
    DWORD pid=0;
    if(!GetWindowThreadProcessId(hwnd,&pid)||pid!=GetCurrentProcessId())return E_ACCESSDENIED;
    try
    {
        auto s=std::make_unique<WinRtState>();
        if(!DispatcherQueue::GetForCurrentThread())
        {
            DispatcherQueueOptions options{sizeof(DispatcherQueueOptions),DQTYPE_THREAD_CURRENT,DQTAT_COM_STA};
            check_hresult(CreateDispatcherQueueController(options,
                reinterpret_cast<ABI::Windows::System::IDispatcherQueueController**>(put_abi(s->queue))));
        }
        s->compositor=Compositor();
        auto interop=s->compositor.as<ABI::Windows::UI::Composition::Desktop::ICompositorDesktopInterop>();
        check_hresult(interop->CreateDesktopWindowTarget(hwnd,TRUE,
            reinterpret_cast<ABI::Windows::UI::Composition::Desktop::IDesktopWindowTarget**>(put_abi(s->target))));
        s->root=s->compositor.CreateContainerVisual();
        // LayerVisual is compositor-native flattening of descendants, not a
        // screenshot/readback or WPF image. Its extra intermediate layer may
        // nevertheless have media/DRM/performance tradeoffs; probe only.
        s->clipping=flattened?s->compositor.CreateLayerVisual().as<ContainerVisual>():s->compositor.CreateContainerVisual();
        s->browser=s->compositor.CreateContainerVisual();
        s->root.Children().InsertAtTop(s->clipping);
        s->clipping.Children().InsertAtTop(s->browser);
        // A true visual geometry clip, not an ordinary binary HWND region.
        s->root.Clip(s->compositor.CreateInsetClip());
        s->geometry=s->compositor.CreateRoundedRectangleGeometry();
        s->clip=s->compositor.CreateGeometricClip(s->geometry);
        s->clipping.Clip(s->clip);
        s->target.Root(s->root);
        *browserVisual=reinterpret_cast<IUnknown*>(get_abi(s->browser));
        (*browserVisual)->AddRef();
        *state=s.release();
        return S_OK;
    }
    catch(...){return to_hresult();}
}

extern "C" __declspec(dllexport) HRESULT UpdateWinRtCompositionTarget(
    WinRtState* s,float left,float top,float width,float height,float radius,BOOL soft,BOOL squareTop) noexcept
{
    if(!s||width<=0||height<=0||radius<0||radius*2>width||radius*2>height)
        return E_INVALIDARG;
    try
    {
        auto mode=soft?CompositionBorderMode::Soft:CompositionBorderMode::Hard;
        s->root.Offset({left,top,0});
        s->root.Size({width,height});
        s->clipping.Size({width,height});
        s->browser.Size({width,height});
        s->root.BorderMode(mode);
        s->clipping.BorderMode(mode);
        s->browser.BorderMode(mode);
        // For a Find-bar junction extend the rounded geometry above viewport,
        // then the root's inset clip trims it at y=0. Bottom corners remain round.
        s->geometry.Offset({0,squareTop?-radius:0.f});
        s->geometry.Size({width,height+(squareTop?radius:0.f)});
        s->geometry.CornerRadius({radius,radius});
        return S_OK;
    }
    catch(...){return to_hresult();}
}

extern "C" __declspec(dllexport) void DestroyWinRtCompositionTarget(WinRtState* s) noexcept
{
    if(!s)return;
    try
    {
        s->target.Root(nullptr);
        s->root.Children().RemoveAll();
        s->clipping.Children().RemoveAll();
        s->clipping.Clip(nullptr);
    }
    catch(...){}
    // The queue belongs to this standalone test thread if we created it;
    // do not synchronously wait for shutdown while its UI dispatcher runs.
    delete s;
}
