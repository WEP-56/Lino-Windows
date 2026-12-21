// Hosted feasibility probe only: native DirectComposition visual target with a
// real geometric clip. No GDI window region, screen-capture rendering, fake
// mask, or third-party browser code. Windows SDK supplies exact COM ABI.
#include <windows.h>
#include <dcomp.h>
#include <wrl/client.h>
#include <memory>
#include <new>
using Microsoft::WRL::ComPtr;

struct VisualState
{
    ComPtr<IDCompositionDevice> device;
    ComPtr<IDCompositionTarget> target;
    ComPtr<IDCompositionVisual> root;
    ComPtr<IDCompositionVisual> browser;
    ComPtr<IDCompositionRectangleClip> clip;
};

#define CHECK_HR(expr) do { HRESULT result=(expr); if(FAILED(result)) return result; } while(0)

extern "C" __declspec(dllexport) HRESULT CreateCompositionTarget(
    HWND hwnd,VisualState** state,IUnknown** browserVisual)
{
    if(!hwnd||!state||!browserVisual)return E_INVALIDARG;
    *state=nullptr;*browserVisual=nullptr;
    DWORD pid=0;
    if(!GetWindowThreadProcessId(hwnd,&pid)||pid!=GetCurrentProcessId())return E_ACCESSDENIED;
    std::unique_ptr<VisualState> s(new(std::nothrow) VisualState);
    if(!s)return E_OUTOFMEMORY;
    // As in the official WebView2 API sample, the browser creates its own
    // surface tree. This target-only device needs no local surface factory.
    CHECK_HR(DCompositionCreateDevice2(nullptr,IID_PPV_ARGS(s->device.GetAddressOf())));
    CHECK_HR(s->device->CreateTargetForHwnd(hwnd,TRUE,s->target.GetAddressOf()));
    CHECK_HR(s->device->CreateVisual(s->root.GetAddressOf()));
    CHECK_HR(s->device->CreateVisual(s->browser.GetAddressOf()));
    CHECK_HR(s->device->CreateRectangleClip(s->clip.GetAddressOf()));
    CHECK_HR(s->root->AddVisual(s->browser.Get(),TRUE,nullptr));
    CHECK_HR(s->target->SetRoot(s->root.Get()));
    CHECK_HR(s->device->Commit());
    *browserVisual=s->browser.Get();
    (*browserVisual)->AddRef();
    *state=s.release();
    return S_OK;
}

extern "C" __declspec(dllexport) HRESULT UpdateCompositionTarget(
    VisualState* s,float left,float top,float width,float height,float radius,BOOL soft,BOOL squareTop)
{
    if(!s||width<=0||height<=0||radius<0||radius*2>width||radius*2>height)
        return E_INVALIDARG;
    CHECK_HR(s->root->SetOffsetX(left));
    CHECK_HR(s->root->SetOffsetY(top));
    CHECK_HR(s->root->SetBorderMode(soft?DCOMPOSITION_BORDER_MODE_SOFT:DCOMPOSITION_BORDER_MODE_HARD));
    // Microsoft documents linear bitmap interpolation together with SOFT
    // for antialiasing. Set the explicit mode on both host and leaf.
    CHECK_HR(s->browser->SetBorderMode(soft?DCOMPOSITION_BORDER_MODE_SOFT:DCOMPOSITION_BORDER_MODE_HARD));
    CHECK_HR(s->root->SetBitmapInterpolationMode(DCOMPOSITION_BITMAP_INTERPOLATION_MODE_LINEAR));
    CHECK_HR(s->browser->SetBitmapInterpolationMode(DCOMPOSITION_BITMAP_INTERPOLATION_MODE_LINEAR));
    CHECK_HR(s->clip->SetLeft(0.f));
    CHECK_HR(s->clip->SetTop(0.f));
    CHECK_HR(s->clip->SetRight(width));
    CHECK_HR(s->clip->SetBottom(height));
    const float topRadius=squareTop?0.f:radius;
    CHECK_HR(s->clip->SetTopLeftRadiusX(topRadius));
    CHECK_HR(s->clip->SetTopLeftRadiusY(topRadius));
    CHECK_HR(s->clip->SetTopRightRadiusX(topRadius));
    CHECK_HR(s->clip->SetTopRightRadiusY(topRadius));
    CHECK_HR(s->clip->SetBottomLeftRadiusX(radius));
    CHECK_HR(s->clip->SetBottomLeftRadiusY(radius));
    CHECK_HR(s->clip->SetBottomRightRadiusX(radius));
    CHECK_HR(s->clip->SetBottomRightRadiusY(radius));
    CHECK_HR(s->root->SetClip(s->clip.Get()));
    return s->device->Commit();
}

extern "C" __declspec(dllexport) void DestroyCompositionTarget(VisualState* s)
{
    if(!s)return;
    s->target->SetRoot(nullptr);
    s->device->Commit();
    delete s;
}
