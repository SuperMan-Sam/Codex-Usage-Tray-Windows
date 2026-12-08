// ==WindhawkMod==
// @id              codex-usage-taskbar
// @name            CodexUsageTray Taskbar
// @description     Shows CodexUsageTray's Codex/Claude limits and live output speed inside the Windows 11 taskbar
// @description:zh-CN 把 CodexUsageTray 的 Codex/Claude 额度和实时输出速度直接显示在 Windows 11 任务栏里
// @version         1.1.0
// @author          CodexUsageTray
// @include         explorer.exe
// @architecture    x86-64
// @compilerOptions -lole32 -loleaut32 -lruntimeobject -lversion -lwindowscodecs
// @license         GPL-3.0
// ==/WindhawkMod==

// ==WindhawkModReadme==
/*
# CodexUsageTray Taskbar

把 CodexUsageTray 的任务栏额度显示真正放进 Windows 11 任务栏，取代它原来浮在
任务栏上的小窗。位置在任务栏左侧：小组件按钮右边、开始按钮左边的空白处（任务栏
图标居中时）；那里放不下（窗口太多，或任务栏图标靠左对齐）时自动改放到托盘左侧，
有空间了再回到左边。

- 显示什么由 CodexUsageTray 决定：它把行写到
  `%LOCALAPPDATA%\CodexUsageTray\taskbar-mod\state.json`，本模组只负责画。
- 文字和悬停效果跟随任务栏的深色/浅色主题；任务栏位置、自动隐藏、全屏隐藏
  都和任务栏本身一致。
- 单击：在上方弹出 CodexUsageTray 的详情面板；双击：打开主窗口；右键：菜单。
- CodexUsageTray 没在运行时本元素自动隐藏；本模组停用后 CodexUsageTray
  会在几秒内恢复原来的浮动小窗。

只在主显示器的任务栏上显示。

The XAML access (taskbar XAML root, running code on the taskbar thread, re-adding
after the tray rebuilds) follows the "Taskbar Disk Space Label" mod by allelimo
(GPL-3.0), itself based on "Taskbar Countdown Timer" by Richi.
*/
// ==/WindhawkModReadme==

#ifdef GetCurrentTime
#undef GetCurrentTime
#endif

#include <windhawk_utils.h>

#include <wincodec.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cwchar>
#include <functional>
#include <list>
#include <map>
#include <optional>
#include <string>
#include <vector>

#include <winrt/Windows.Data.Json.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Storage.Streams.h>
#include <winrt/Windows.UI.Text.h>
#include <winrt/Windows.UI.Xaml.Automation.h>
#include <winrt/Windows.UI.Xaml.Controls.Primitives.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.UI.Xaml.Input.h>
#include <winrt/Windows.UI.Xaml.Media.Imaging.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.h>

using namespace winrt::Windows::UI::Xaml;
using namespace winrt::Windows::UI::Xaml::Controls;
using namespace winrt::Windows::UI::Xaml::Media;
namespace Json = winrt::Windows::Data::Json;

// -----------------------------------------------------------------------------
// Protocol with CodexUsageTray (Services\TaskbarModBridge.cs)
// -----------------------------------------------------------------------------

static constexpr PCWSTR kAppWindowClass = L"CodexUsageTray.TaskbarWidget";
static constexpr PCWSTR kCommandMessage = L"CodexUsageTray.TaskbarModCommand";
static constexpr PCWSTR kPresenceMutex = L"Local\\CodexUsageTray.TaskbarMod";
static constexpr PCWSTR kElementName = L"CodexUsageTrayTaskbar";
static constexpr int kStateVersion = 1;

enum class Command : WPARAM {
    PresenceChanged = 0,
    Click = 1,
    RightClick = 2,
    DoubleClick = 3,
};

// -----------------------------------------------------------------------------
// Globals (XAML objects belong to the taskbar thread)
// -----------------------------------------------------------------------------

struct UiState {
    Border root{nullptr};
    // Where the element can go: left of Start (over the taskbar's root grid,
    // after the Widgets button), else first in the tray.
    Grid rootGrid{nullptr};
    FrameworkElement repeater{nullptr};
    Panel tray{nullptr};
    bool inTray = false;
    ColumnDefinition trayColumn{nullptr};
    winrt::event_token layoutToken{};
    DispatcherTimer timer{nullptr};
    winrt::event_token timerToken{};
    winrt::event_token pointerEnteredToken{};
    winrt::event_token pointerExitedToken{};
    winrt::event_token pointerPressedToken{};
    winrt::event_token pointerReleasedToken{};
    winrt::event_token pointerCaptureLostToken{};
    winrt::event_token tappedToken{};
    winrt::event_token doubleTappedToken{};
    winrt::event_token rightTappedToken{};
    winrt::event_token themeToken{};
    // One tooltip for the element's life: setting a new one on every update
    // (the speed changes every second) would restart its delay forever.
    ToolTip tooltip{nullptr};
    winrt::hstring tooltipText;
    bool hovered = false;
    bool pressed = false;
};

[[clang::no_destroy]] static UiState g_ui;

// Last state read from the file, rendered again when the theme or size changes.
[[clang::no_destroy]] static std::wstring g_stateText;
static FILETIME g_stateWriteTime{};
static bool g_appRunning = false;

struct CachedIcon {
    FILETIME writeTime{};
    int pixels = 0;
    winrt::Windows::UI::Xaml::Media::ImageSource source{nullptr};
};
[[clang::no_destroy]] static std::map<std::wstring, CachedIcon> g_icons;

static std::atomic<HWND> g_taskbarWnd{nullptr};
static std::atomic_bool g_injected{false};
static std::atomic_bool g_unloading{false};
static std::atomic_bool g_systemTrayModuleHooked{false};
static HANDLE g_presenceMutex = nullptr;

[[clang::no_destroy]] static std::optional<std::list<FrameworkElement::Loaded_revoker>>
    g_loadedRevokers;

static void ApplyIfAvailable();
static void UpdatePlacement();

// -----------------------------------------------------------------------------
// Helpers
// -----------------------------------------------------------------------------

static FrameworkElement FindChildRecursive(
    FrameworkElement element,
    const std::function<bool(FrameworkElement)>& callback,
    int maxDepth = 20) {
    if (!element || maxDepth <= 0) {
        return nullptr;
    }

    int count = VisualTreeHelper::GetChildrenCount(element);
    for (int i = 0; i < count; i++) {
        auto child =
            VisualTreeHelper::GetChild(element, i).try_as<FrameworkElement>();
        if (!child) {
            continue;
        }

        if (callback(child)) {
            return child;
        }

        if (auto found = FindChildRecursive(child, callback, maxDepth - 1)) {
            return found;
        }
    }

    return nullptr;
}

static HWND FindCurrentProcessTaskbarWnd() {
    HWND result = nullptr;
    EnumWindows(
        [](HWND hWnd, LPARAM lParam) -> BOOL {
            DWORD pid = 0;
            WCHAR className[32];
            if (GetWindowThreadProcessId(hWnd, &pid) &&
                pid == GetCurrentProcessId() &&
                GetClassNameW(hWnd, className, ARRAYSIZE(className)) &&
                _wcsicmp(className, L"Shell_TrayWnd") == 0) {
                *reinterpret_cast<HWND*>(lParam) = hWnd;
                return FALSE;
            }
            return TRUE;
        },
        reinterpret_cast<LPARAM>(&result));
    return result;
}

static std::wstring StatePath() {
    WCHAR localAppData[MAX_PATH];
    DWORD length = GetEnvironmentVariableW(L"LOCALAPPDATA", localAppData,
                                           ARRAYSIZE(localAppData));
    if (!length || length >= ARRAYSIZE(localAppData)) {
        return {};
    }

    return std::wstring(localAppData) +
           L"\\CodexUsageTray\\taskbar-mod\\state.json";
}

static bool GetWriteTime(const std::wstring& path, FILETIME* writeTime) {
    WIN32_FILE_ATTRIBUTE_DATA data;
    if (path.empty() ||
        !GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &data)) {
        return false;
    }

    *writeTime = data.ftLastWriteTime;
    return true;
}

static bool SameTime(const FILETIME& a, const FILETIME& b) {
    return a.dwLowDateTime == b.dwLowDateTime &&
           a.dwHighDateTime == b.dwHighDateTime;
}

// The app replaces the file in one step, but open it shared anyway so a write
// never fails because explorer is reading.
static bool ReadUtf8File(const std::wstring& path, std::wstring* text) {
    HANDLE file = CreateFileW(
        path.c_str(), GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
        OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) {
        return false;
    }

    LARGE_INTEGER size{};
    bool ok = GetFileSizeEx(file, &size) && size.QuadPart > 0 &&
              size.QuadPart < 1024 * 1024;
    std::string bytes;
    if (ok) {
        bytes.resize(static_cast<size_t>(size.QuadPart));
        DWORD read = 0;
        ok = ReadFile(file, bytes.data(), static_cast<DWORD>(bytes.size()),
                      &read, nullptr) &&
             read == bytes.size();
    }

    CloseHandle(file);
    if (!ok) {
        return false;
    }

    int chars = MultiByteToWideChar(CP_UTF8, 0, bytes.data(),
                                    static_cast<int>(bytes.size()), nullptr, 0);
    if (chars <= 0) {
        return false;
    }

    text->resize(chars);
    MultiByteToWideChar(CP_UTF8, 0, bytes.data(),
                        static_cast<int>(bytes.size()), text->data(), chars);
    return true;
}

static HWND FindAppWindow() {
    return FindWindowW(kAppWindowClass, nullptr);
}

// -----------------------------------------------------------------------------
// taskbar.dll symbols: the taskbar's XAML root
// -----------------------------------------------------------------------------

using CTaskBand_GetTaskbarHost_t = void*(WINAPI*)(void* pThis, void* result);
static CTaskBand_GetTaskbarHost_t CTaskBand_GetTaskbarHost_Original = nullptr;

using TaskbarHost_FrameHeight_t = int(WINAPI*)(void* pThis);
static TaskbarHost_FrameHeight_t TaskbarHost_FrameHeight_Original = nullptr;

using std__Ref_count_base__Decref_t = void(WINAPI*)(void* pThis);
static std__Ref_count_base__Decref_t std__Ref_count_base__Decref_Original =
    nullptr;

static void* CTaskBand_ITaskListWndSite_vftable = nullptr;

static bool HookTaskbarDllSymbols() {
    HMODULE module =
        LoadLibraryExW(L"taskbar.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!module) {
        Wh_Log(L"ERROR: Could not load taskbar.dll");
        return false;
    }

    WindhawkUtils::SYMBOL_HOOK taskbarDllHooks[] = {
        {{LR"(const CTaskBand::`vftable'{for `ITaskListWndSite'})"},
         &CTaskBand_ITaskListWndSite_vftable},
        {{LR"(public: virtual class std::shared_ptr<class TaskbarHost> __cdecl CTaskBand::GetTaskbarHost(void)const )"},
         &CTaskBand_GetTaskbarHost_Original},
        {{LR"(public: int __cdecl TaskbarHost::FrameHeight(void)const )"},
         &TaskbarHost_FrameHeight_Original},
        {{LR"(public: void __cdecl std::_Ref_count_base::_Decref(void))"},
         &std__Ref_count_base__Decref_Original},
    };

    return WindhawkUtils::HookSymbols(module, taskbarDllHooks,
                                      ARRAYSIZE(taskbarDllHooks));
}

static XamlRoot GetTaskbarXamlRoot(HWND hTaskbarWnd) {
    if (!CTaskBand_GetTaskbarHost_Original ||
        !TaskbarHost_FrameHeight_Original ||
        !std__Ref_count_base__Decref_Original ||
        !CTaskBand_ITaskListWndSite_vftable) {
        Wh_Log(L"ERROR: Required symbols are missing");
        return nullptr;
    }

    HWND hTaskSwWnd =
        reinterpret_cast<HWND>(GetPropW(hTaskbarWnd, L"TaskbandHWND"));
    if (!hTaskSwWnd) {
        Wh_Log(L"ERROR: TaskbandHWND not found");
        return nullptr;
    }

    void* taskBand = reinterpret_cast<void*>(GetWindowLongPtrW(hTaskSwWnd, 0));
    if (!taskBand) {
        Wh_Log(L"ERROR: CTaskBand object not found");
        return nullptr;
    }

    void* taskBandForSite = taskBand;
    for (int i = 0; *reinterpret_cast<void**>(taskBandForSite) !=
                    CTaskBand_ITaskListWndSite_vftable;
         i++) {
        if (i == 20) {
            Wh_Log(L"ERROR: ITaskListWndSite vftable not found");
            return nullptr;
        }

        taskBandForSite = reinterpret_cast<void**>(taskBandForSite) + 1;
    }

    void* taskbarHostSharedPtr[2]{};
    CTaskBand_GetTaskbarHost_Original(taskBandForSite, taskbarHostSharedPtr);
    if (!taskbarHostSharedPtr[0] || !taskbarHostSharedPtr[1]) {
        if (taskbarHostSharedPtr[1]) {
            std__Ref_count_base__Decref_Original(taskbarHostSharedPtr[1]);
        }

        Wh_Log(L"ERROR: TaskbarHost not obtained");
        return nullptr;
    }

    // TaskbarHost::FrameHeight reads the frame through `this + offset`; take the
    // offset from its first instructions.
    size_t offset = 0x48;
    const BYTE* code =
        reinterpret_cast<const BYTE*>(TaskbarHost_FrameHeight_Original);
    if (code[0] == 0x48 && code[1] == 0x83 && code[2] == 0xEC &&
        code[4] == 0x48 && code[5] == 0x83 && code[6] == 0xC1 &&
        code[7] <= 0x7F) {
        offset = code[7];
    } else {
        Wh_Log(L"Unsupported TaskbarHost::FrameHeight");
        std__Ref_count_base__Decref_Original(taskbarHostSharedPtr[1]);
        return nullptr;
    }

    auto* unknown = *reinterpret_cast<IUnknown**>(
        reinterpret_cast<BYTE*>(taskbarHostSharedPtr[0]) + offset);
    if (!unknown) {
        Wh_Log(L"ERROR: Taskbar XAML object not found");
        std__Ref_count_base__Decref_Original(taskbarHostSharedPtr[1]);
        return nullptr;
    }

    FrameworkElement taskbarElement = nullptr;
    unknown->QueryInterface(winrt::guid_of<FrameworkElement>(),
                            winrt::put_abi(taskbarElement));
    auto result = taskbarElement ? taskbarElement.XamlRoot() : nullptr;
    std__Ref_count_base__Decref_Original(taskbarHostSharedPtr[1]);
    return result;
}

// -----------------------------------------------------------------------------
// Running code on the taskbar's XAML thread
// -----------------------------------------------------------------------------

using RunFromWindowThreadProc_t = void (*)(void*);

static void RunGuarded(RunFromWindowThreadProc_t proc, void* param) {
    try {
        proc(param);
    } catch (...) {
        Wh_Log(L"Taskbar XAML work failed: %08X",
               static_cast<unsigned>(winrt::to_hresult()));
    }
}

static bool RunFromWindowThread(HWND hWnd,
                                RunFromWindowThreadProc_t proc,
                                void* procParam) {
    static const UINT message =
        RegisterWindowMessageW(L"Windhawk_RunFromWindowThread_" WH_MOD_ID);

    struct Param {
        RunFromWindowThreadProc_t proc;
        void* procParam;
    };

    DWORD threadId = GetWindowThreadProcessId(hWnd, nullptr);
    if (!threadId) {
        return false;
    }

    if (threadId == GetCurrentThreadId()) {
        RunGuarded(proc, procParam);
        return true;
    }

    HHOOK hook = SetWindowsHookExW(
        WH_CALLWNDPROC,
        [](int nCode, WPARAM wParam, LPARAM lParam) -> LRESULT {
            if (nCode == HC_ACTION) {
                const CWPSTRUCT* cwp =
                    reinterpret_cast<const CWPSTRUCT*>(lParam);
                if (cwp->message == message) {
                    auto* param = reinterpret_cast<Param*>(cwp->lParam);
                    RunGuarded(param->proc, param->procParam);
                }
            }

            return CallNextHookEx(nullptr, nCode, wParam, lParam);
        },
        nullptr, threadId);
    if (!hook) {
        return false;
    }

    Param param{proc, procParam};
    SendMessageW(hWnd, message, 0, reinterpret_cast<LPARAM>(&param));
    UnhookWindowsHookEx(hook);
    return true;
}

// -----------------------------------------------------------------------------
// Talking to the app
// -----------------------------------------------------------------------------

// Lets the app come to the foreground (for its flyout or menu) and tells it
// which command, with the element's centre x and the taskbar's top edge in
// screen pixels.
static void PostCommand(Command command) {
    HWND app = FindAppWindow();
    if (!app) {
        return;
    }

    static const UINT message = RegisterWindowMessageW(kCommandMessage);
    int x = 0;
    int y = 0;
    if (command != Command::PresenceChanged && g_ui.root) {
        try {
            auto point = g_ui.root.TransformToVisual(nullptr).TransformPoint(
                {static_cast<float>(g_ui.root.ActualWidth() / 2), 0});
            double scale = g_ui.root.XamlRoot()
                               ? g_ui.root.XamlRoot().RasterizationScale()
                               : 1.0;
            RECT taskbar{};
            HWND taskbarWnd = g_taskbarWnd.load();
            if (taskbarWnd && GetWindowRect(taskbarWnd, &taskbar)) {
                x = taskbar.left + static_cast<int>(std::lround(point.X * scale));
                y = taskbar.top;
            }
        } catch (...) {
        }

        DWORD pid = 0;
        if (GetWindowThreadProcessId(app, &pid) && pid) {
            AllowSetForegroundWindow(pid);
        }
    }

    PostMessageW(app, message, static_cast<WPARAM>(command),
                 MAKELPARAM(static_cast<WORD>(static_cast<short>(x)),
                            static_cast<WORD>(static_cast<short>(y))));
}

static void SetPresence(bool present) {
    if (present && !g_presenceMutex) {
        g_presenceMutex = CreateMutexW(nullptr, FALSE, kPresenceMutex);
    } else if (!present && g_presenceMutex) {
        CloseHandle(g_presenceMutex);
        g_presenceMutex = nullptr;
    } else {
        return;
    }

    PostCommand(Command::PresenceChanged);
}

// -----------------------------------------------------------------------------
// Rendering
// -----------------------------------------------------------------------------

static bool IsLightTheme() {
    return g_ui.root && g_ui.root.ActualTheme() == ElementTheme::Light;
}

static SolidColorBrush MakeBrush(uint8_t a, uint8_t r, uint8_t g, uint8_t b) {
    return SolidColorBrush(winrt::Windows::UI::ColorHelper::FromArgb(a, r, g, b));
}

// The same levels as the floating widget, with darker shades that stay
// readable on a light taskbar.
static SolidColorBrush ToneBrush(std::wstring_view tone, bool light) {
    if (tone == L"good") {
        return light ? MakeBrush(255, 21, 128, 61) : MakeBrush(255, 74, 222, 128);
    }
    if (tone == L"warning") {
        return light ? MakeBrush(255, 180, 83, 9) : MakeBrush(255, 251, 191, 36);
    }
    if (tone == L"critical") {
        return light ? MakeBrush(255, 220, 38, 38) : MakeBrush(255, 248, 113, 113);
    }
    if (tone == L"speed") {
        return light ? MakeBrush(255, 37, 99, 235) : MakeBrush(255, 125, 180, 255);
    }
    return light ? MakeBrush(255, 100, 100, 100) : MakeBrush(255, 160, 160, 160);
}

// Hover and pressed fills of the taskbar's own buttons (SubtleFillColor*).
static void ApplyBackground() {
    if (!g_ui.root) {
        return;
    }

    bool light = IsLightTheme();
    if (g_ui.pressed) {
        g_ui.root.Background(light ? MakeBrush(0x06, 0, 0, 0)
                                   : MakeBrush(0x0A, 255, 255, 255));
    } else if (g_ui.hovered) {
        g_ui.root.Background(light ? MakeBrush(0x09, 0, 0, 0)
                                   : MakeBrush(0x0F, 255, 255, 255));
    } else {
        // Transparent, not null, so the whole element takes the pointer.
        g_ui.root.Background(MakeBrush(0, 0, 0, 0));
    }
}

// Premultiplied BGRA pixels of a PNG scaled to `pixels` square, via WIC.
static bool DecodeIcon(const std::wstring& path,
                       int pixels,
                       std::vector<uint8_t>* bgra) {
    static const GUID kClsidWicImagingFactory = {
        0xcacaf262, 0x9370, 0x4615, {0xa1, 0x3b, 0x9f, 0x55, 0x39, 0xda, 0x4c, 0x0a}};
    static const GUID kPixelFormat32bppPBGRA = {
        0x6fddc324, 0x4e03, 0x4bfe, {0xb1, 0x85, 0x3d, 0x77, 0x76, 0x8d, 0xc9, 0x10}};

    winrt::com_ptr<IWICImagingFactory> factory;
    winrt::com_ptr<IWICBitmapDecoder> decoder;
    winrt::com_ptr<IWICBitmapFrameDecode> frame;
    winrt::com_ptr<IWICBitmapScaler> scaler;
    winrt::com_ptr<IWICFormatConverter> converter;
    if (FAILED(CoCreateInstance(kClsidWicImagingFactory, nullptr,
                                CLSCTX_INPROC_SERVER,
                                __uuidof(IWICImagingFactory),
                                factory.put_void())) ||
        FAILED(factory->CreateDecoderFromFilename(
            path.c_str(), nullptr, GENERIC_READ,
            WICDecodeMetadataCacheOnDemand, decoder.put())) ||
        FAILED(decoder->GetFrame(0, frame.put())) ||
        FAILED(factory->CreateBitmapScaler(scaler.put())) ||
        // WICBitmapInterpolationModeHighQualityCubic (Windows 10+), missing
        // from the MinGW headers.
        FAILED(scaler->Initialize(frame.get(), pixels, pixels,
                                  static_cast<WICBitmapInterpolationMode>(4))) ||
        FAILED(factory->CreateFormatConverter(converter.put())) ||
        FAILED(converter->Initialize(scaler.get(), kPixelFormat32bppPBGRA,
                                     WICBitmapDitherTypeNone, nullptr, 0,
                                     WICBitmapPaletteTypeCustom))) {
        return false;
    }

    bgra->resize(static_cast<size_t>(pixels) * pixels * 4);
    return SUCCEEDED(converter->CopyPixels(
        nullptr, pixels * 4, static_cast<UINT>(bgra->size()), bgra->data()));
}

// The WriteableBitmap pixel buffer (robuffer.h's IBufferByteAccess).
struct IconBufferByteAccess : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE Buffer(BYTE** value) = 0;
};
static const GUID kIidBufferByteAccess = {
    0x905a0fef, 0xbc53, 0x11df, {0x8c, 0x49, 0x00, 0x1e, 0x4f, 0xc6, 0x86, 0xda}};

static ImageSource LoadAppIcon(const std::wstring& path, int pixels) {
    FILETIME writeTime{};
    if (!GetWriteTime(path, &writeTime)) {
        return nullptr;
    }

    auto& cached = g_icons[path];
    if (cached.source && cached.pixels == pixels &&
        SameTime(cached.writeTime, writeTime)) {
        return cached.source;
    }

    std::vector<uint8_t> bgra;
    if (!DecodeIcon(path, pixels, &bgra)) {
        Wh_Log(L"Could not decode icon %s", path.c_str());
        return nullptr;
    }

    Imaging::WriteableBitmap bitmap(pixels, pixels);
    auto buffer = bitmap.PixelBuffer();
    winrt::com_ptr<IconBufferByteAccess> access;
    BYTE* destination = nullptr;
    if (FAILED(winrt::get_unknown(buffer)->QueryInterface(
            kIidBufferByteAccess, access.put_void())) ||
        FAILED(access->Buffer(&destination)) || !destination ||
        buffer.Capacity() < bgra.size()) {
        return nullptr;
    }

    memcpy(destination, bgra.data(), bgra.size());
    buffer.Length(static_cast<uint32_t>(bgra.size()));
    bitmap.Invalidate();

    cached = {writeTime, pixels, bitmap};
    return bitmap;
}

static TextBlock MakeText(const winrt::hstring& text,
                          double fontSize,
                          double lineHeight) {
    TextBlock block;
    block.Text(text);
    block.FontSize(fontSize);
    block.FontWeight(winrt::Windows::UI::Text::FontWeights::SemiBold());
    block.LineHeight(lineHeight);
    block.LineStackingStrategy(LineStackingStrategy::BlockLineHeight);
    block.TextLineBounds(TextLineBounds::Full);
    block.TextWrapping(TextWrapping::NoWrap);
    block.VerticalAlignment(VerticalAlignment::Center);
    block.IsHitTestVisible(false);
    return block;
}

// The taskbar's height in DIPs: the tray frame's when laid out, else the
// island's.
static double TaskbarHeight() {
    if (auto parent = VisualTreeHelper::GetParent(g_ui.root)
                          .try_as<FrameworkElement>()) {
        if (parent.ActualHeight() > 0) {
            return parent.ActualHeight();
        }
    }

    if (auto xamlRoot = g_ui.root.XamlRoot()) {
        if (xamlRoot.Size().Height > 0) {
            return xamlRoot.Size().Height;
        }
    }

    return 48;
}

// A lead column (app icon, or a name when the icon is unavailable), then
// right-aligned columns that line up across rows. A spanning row (the speed)
// uses all the columns after the lead.
static void Render() {
    if (!g_ui.root) {
        return;
    }

    Json::JsonObject state{nullptr};
    if (g_stateText.empty() || !Json::JsonObject::TryParse(g_stateText, state) ||
        static_cast<int>(state.GetNamedNumber(L"version", 0)) != kStateVersion) {
        g_ui.root.Visibility(Visibility::Collapsed);
        return;
    }

    auto rows = state.GetNamedArray(L"rows", Json::JsonArray());
    uint32_t rowCount = rows.Size();
    if (rowCount == 0 || !g_appRunning) {
        g_ui.root.Visibility(Visibility::Collapsed);
        return;
    }

    auto icons = state.GetNamedObject(L"icons", Json::JsonObject());
    bool light = IsLightTheme();
    double scale = g_ui.root.XamlRoot() ? g_ui.root.XamlRoot().RasterizationScale()
                                        : 1.0;

    // Fit the rows into the taskbar: the preferred size, smaller when there
    // are more rows than fit.
    double height = TaskbarHeight();
    // The element is 8 DIPs shorter than the taskbar, like its buttons; keep 2 DIPs inside it.
    double pitch = (height - 10) / rowCount;
    double minimum = state.GetNamedNumber(L"minFontSize", 7);
    double maximum = state.GetNamedNumber(L"maxFontSize", 28);
    double fontSize = std::clamp(
        std::min(state.GetNamedNumber(L"fontSize", 11), pitch / 1.15), minimum,
        maximum);
    double lineHeight = std::min(pitch, fontSize * 1.3);
    double iconSize = std::min(lineHeight, fontSize * 1.25);
    double gap = std::round(fontSize * 0.45);

    uint32_t columns = 1;
    for (uint32_t i = 0; i < rowCount; i++) {
        auto row = rows.GetObjectAt(i);
        if (!row.GetNamedBoolean(L"span", false)) {
            columns = std::max(columns,
                               row.GetNamedArray(L"cells", Json::JsonArray()).Size());
        }
    }

    Grid grid;
    grid.VerticalAlignment(VerticalAlignment::Center);
    grid.ColumnSpacing(gap);
    for (uint32_t c = 0; c <= columns; c++) {
        ColumnDefinition column;
        column.Width(GridLengthHelper::Auto());
        grid.ColumnDefinitions().Append(column);
    }

    for (uint32_t r = 0; r < rowCount; r++) {
        auto row = rows.GetObjectAt(r);
        RowDefinition definition;
        definition.Height(GridLengthHelper::FromPixels(lineHeight));
        grid.RowDefinitions().Append(definition);

        FrameworkElement lead{nullptr};
        auto client = row.GetNamedString(L"icon", L"");
        auto iconPath = client.empty() ? winrt::hstring{}
                                       : icons.GetNamedString(client, L"");
        if (!iconPath.empty()) {
            int pixels = std::max(
                8, static_cast<int>(std::lround(iconSize * scale)));
            if (auto source = LoadAppIcon(std::wstring(iconPath), pixels)) {
                Image image;
                image.Source(source);
                image.Width(iconSize);
                image.Height(iconSize);
                image.Stretch(Stretch::Uniform);
                image.VerticalAlignment(VerticalAlignment::Center);
                image.IsHitTestVisible(false);
                lead = image;
            }
        }

        if (!lead) {
            auto text = MakeText(row.GetNamedString(L"lead", L""), fontSize,
                                 lineHeight);
            text.Opacity(0.8);
            lead = text;
        }

        Grid::SetRow(lead, r);
        Grid::SetColumn(lead, 0);
        grid.Children().Append(lead);

        auto cells = row.GetNamedArray(L"cells", Json::JsonArray());
        bool span = row.GetNamedBoolean(L"span", false);
        for (uint32_t c = 0; c < cells.Size(); c++) {
            auto cell = cells.GetObjectAt(c);
            auto text = MakeText(cell.GetNamedString(L"text", L""), fontSize,
                                 lineHeight);
            text.Foreground(
                ToneBrush(cell.GetNamedString(L"tone", L"muted"), light));
            text.HorizontalAlignment(HorizontalAlignment::Right);
            text.TextAlignment(TextAlignment::Right);
            Grid::SetRow(text, r);
            Grid::SetColumn(text, c + 1);
            if (span) {
                Grid::SetColumnSpan(text, columns);
            }
            grid.Children().Append(text);
            if (span) {
                break;
            }
        }
    }

    g_ui.root.Child(grid);
    g_ui.root.Height(std::max(24.0, height - 8));

    auto tooltip = state.GetNamedString(L"tooltip", L"");
    if (tooltip != g_ui.tooltipText) {
        g_ui.tooltipText = tooltip;
        g_ui.tooltip.Content(winrt::box_value(tooltip));
        winrt::Windows::UI::Xaml::Automation::AutomationProperties::SetName(
            g_ui.root, tooltip);
    }

    ApplyBackground();
    g_ui.root.Visibility(Visibility::Visible);
}

// Once a second: is the app running, and has it written something new?
static void Poll() {
    if (g_unloading.load() || !g_ui.root) {
        return;
    }

    bool appRunning = FindAppWindow() != nullptr;
    bool changed = appRunning != g_appRunning;
    g_appRunning = appRunning;

    FILETIME writeTime{};
    std::wstring path = StatePath();
    if (appRunning && GetWriteTime(path, &writeTime) &&
        !SameTime(writeTime, g_stateWriteTime)) {
        std::wstring text;
        if (ReadUtf8File(path, &text)) {
            g_stateWriteTime = writeTime;
            if (text != g_stateText) {
                g_stateText = std::move(text);
                changed = true;
            }
        }
    }

    if (changed) {
        Render();
    }

    UpdatePlacement();
}

// -----------------------------------------------------------------------------
// Adding and removing the element (taskbar thread)
// -----------------------------------------------------------------------------

// Takes the element out of whichever panel holds it (and the tray grid's
// extra column, when it was there).
static void DetachFromParent() {
    auto& root = g_ui.root;
    auto parentElement =
        VisualTreeHelper::GetParent(root).try_as<FrameworkElement>();
    if (auto parent = parentElement.try_as<Panel>()) {
        auto children = parent.Children();
        uint32_t index = 0;
        if (children.IndexOf(root, index)) {
            children.RemoveAt(index);
        }

        auto parentGrid = parentElement.try_as<Grid>();
        uint32_t columnIndex = 0;
        if (parentGrid && g_ui.trayColumn &&
            parentGrid.ColumnDefinitions().IndexOf(g_ui.trayColumn,
                                                   columnIndex)) {
            for (uint32_t i = 0; i < children.Size(); i++) {
                auto child = children.GetAt(i).try_as<FrameworkElement>();
                if (!child) {
                    continue;
                }

                int current = Grid::GetColumn(child);
                if (current > static_cast<int>(columnIndex)) {
                    Grid::SetColumn(child, current - 1);
                }
            }

            parentGrid.ColumnDefinitions().RemoveAt(columnIndex);
        }
    }

    g_ui.trayColumn = nullptr;
}

// First in the tray: the taskbar lays out around it.
static bool AttachToTray() {
    auto& root = g_ui.root;
    auto tray = g_ui.tray;
    if (!tray) {
        return false;
    }

    root.HorizontalAlignment(HorizontalAlignment::Stretch);
    root.Margin(Thickness{2, 0, 2, 0});
    Canvas::SetZIndex(root, 0);
    auto children = tray.Children();
    if (winrt::get_class_name(tray) == L"Windows.UI.Xaml.Controls.StackPanel") {
        children.InsertAt(0, root);
    } else if (auto trayGrid = tray.try_as<Grid>()) {
        g_ui.trayColumn = ColumnDefinition();
        g_ui.trayColumn.Width(GridLengthHelper::Auto());
        trayGrid.ColumnDefinitions().InsertAt(0, g_ui.trayColumn);
        for (uint32_t i = 0; i < children.Size(); i++) {
            if (auto child = children.GetAt(i).try_as<FrameworkElement>()) {
                Grid::SetColumn(child, Grid::GetColumn(child) + 1);
            }
        }

        Grid::SetColumn(root, 0);
        children.InsertAt(0, root);
    } else {
        Wh_Log(L"ERROR: Unsupported SystemTrayFrameGrid class: %s",
               winrt::get_class_name(tray).c_str());
        return false;
    }

    g_ui.inTray = true;
    return true;
}

// Over the taskbar's root grid, at its left; UpdateLeftPosition moves it to
// the gap after the Widgets button.
static void AttachLeft() {
    auto& root = g_ui.root;
    auto grid = g_ui.rootGrid;
    root.HorizontalAlignment(HorizontalAlignment::Left);
    Grid::SetColumn(root, 0);
    Grid::SetRow(root, 0);
    Grid::SetColumnSpan(
        root, std::max(1, static_cast<int>(grid.ColumnDefinitions().Size())));
    Grid::SetRowSpan(
        root, std::max(1, static_cast<int>(grid.RowDefinitions().Size())));
    Canvas::SetZIndex(root, 1000);
    grid.Children().Append(root);
    g_ui.inTray = false;
}

static FrameworkElement FindTaskbarButton(PCWSTR automationId) {
    if (!g_ui.repeater) {
        return nullptr;
    }

    int count = VisualTreeHelper::GetChildrenCount(g_ui.repeater);
    for (int i = 0; i < count; i++) {
        auto child = VisualTreeHelper::GetChild(g_ui.repeater, i)
                         .try_as<FrameworkElement>();
        if (child && child.Visibility() == Visibility::Visible &&
            winrt::Windows::UI::Xaml::Automation::AutomationProperties::
                    GetAutomationId(child) == automationId) {
            return child;
        }
    }

    return nullptr;
}

// The free span, in the root grid's DIPs, between the Widgets button (or the
// taskbar's left edge) and Start. False when Start is not found or is at the
// far left (left-aligned taskbar icons).
static bool ComputeLeftGap(double* left, double* right) {
    if (!g_ui.rootGrid) {
        return false;
    }

    auto start = FindTaskbarButton(L"StartButton");
    if (!start || start.ActualWidth() <= 0) {
        return false;
    }

    double startLeft =
        start.TransformToVisual(g_ui.rootGrid).TransformPoint({0, 0}).X;
    double gapLeft = 0;
    if (auto widgets = FindTaskbarButton(L"WidgetsButton")) {
        double widgetsLeft =
            widgets.TransformToVisual(g_ui.rootGrid).TransformPoint({0, 0}).X;
        if (widgetsLeft < startLeft) {
            gapLeft = widgetsLeft + widgets.ActualWidth();
        }
    }

    *left = gapLeft + 4;
    *right = startLeft - 4;
    return *right > *left;
}

// After each layout pass, while left of Start: follow the Widgets button.
// Only the margin changes here, so the layout settles.
static void UpdateLeftPosition() {
    if (!g_ui.root || g_ui.inTray) {
        return;
    }

    double left = 0;
    double right = 0;
    if (!ComputeLeftGap(&left, &right)) {
        return;
    }

    Thickness margin = g_ui.root.Margin();
    if (std::fabs(margin.Left - left) > 0.5 || margin.Right != 0) {
        g_ui.root.Margin(Thickness{left, 0, 0, 0});
    }
}

// Once a second: left of Start when it fits there, else the tray. Moving back
// needs 16 DIPs to spare, so a borderline width does not flip every second.
static void UpdatePlacement() {
    if (!g_ui.root || g_ui.root.Visibility() != Visibility::Visible ||
        !g_ui.rootGrid) {
        return;
    }

    double width = g_ui.root.ActualWidth();
    if (width <= 0) {
        return;
    }

    double left = 0;
    double right = 0;
    bool gap = ComputeLeftGap(&left, &right);
    double needed = width + (g_ui.inTray ? 16 : 0);
    bool fits = gap && right - left >= needed;
    if (fits && g_ui.inTray) {
        DetachFromParent();
        AttachLeft();
        UpdateLeftPosition();
        Wh_Log(L"Moved left of Start");
    } else if (!fits && !g_ui.inTray && g_ui.tray) {
        DetachFromParent();
        if (AttachToTray()) {
            Wh_Log(L"No room left of Start; moved to the tray");
        } else {
            AttachLeft();
        }
    }
}

static void ReleaseOwnedXaml() {
    if (g_ui.timer) {
        g_ui.timer.Stop();
        g_ui.timer.Tick(g_ui.timerToken);
        g_ui.timer = nullptr;
    }

    if (g_ui.rootGrid && g_ui.layoutToken) {
        g_ui.rootGrid.LayoutUpdated(g_ui.layoutToken);
    }

    if (!g_ui.root) {
        g_ui = UiState{};
        return;
    }

    auto& root = g_ui.root;
    root.PointerEntered(g_ui.pointerEnteredToken);
    root.PointerExited(g_ui.pointerExitedToken);
    root.PointerPressed(g_ui.pointerPressedToken);
    root.PointerReleased(g_ui.pointerReleasedToken);
    root.PointerCaptureLost(g_ui.pointerCaptureLostToken);
    root.Tapped(g_ui.tappedToken);
    root.DoubleTapped(g_ui.doubleTappedToken);
    root.RightTapped(g_ui.rightTappedToken);
    root.ActualThemeChanged(g_ui.themeToken);
    ToolTipService::SetToolTip(root, nullptr);
    root.Child(nullptr);
    DetachFromParent();

    g_ui = UiState{};
    g_icons.clear();
}

static Border CreateRoot() {
    Border root;
    root.Name(kElementName);
    root.CornerRadius(CornerRadius{4, 4, 4, 4});
    root.Padding(Thickness{6, 0, 6, 0});
    root.Margin(Thickness{2, 0, 2, 0});
    root.VerticalAlignment(VerticalAlignment::Center);
    root.Visibility(Visibility::Collapsed);

    g_ui.tooltip = ToolTip();
    ToolTipService::SetToolTip(root, g_ui.tooltip);
    ToolTipService::SetPlacement(root, Primitives::PlacementMode::Top);

    g_ui.pointerEnteredToken = root.PointerEntered([](auto&&, auto&&) {
        g_ui.hovered = true;
        ApplyBackground();
    });
    g_ui.pointerExitedToken = root.PointerExited([](auto&&, auto&&) {
        g_ui.hovered = false;
        g_ui.pressed = false;
        ApplyBackground();
    });
    g_ui.pointerPressedToken = root.PointerPressed([](auto&&, auto&&) {
        g_ui.pressed = true;
        ApplyBackground();
    });
    g_ui.pointerReleasedToken = root.PointerReleased([](auto&&, auto&&) {
        g_ui.pressed = false;
        ApplyBackground();
    });
    g_ui.pointerCaptureLostToken = root.PointerCaptureLost([](auto&&, auto&&) {
        g_ui.pressed = false;
        ApplyBackground();
    });
    g_ui.tappedToken = root.Tapped(
        [](auto&&, Input::TappedRoutedEventArgs const& args) {
            args.Handled(true);
            PostCommand(Command::Click);
        });
    g_ui.doubleTappedToken = root.DoubleTapped(
        [](auto&&, Input::DoubleTappedRoutedEventArgs const& args) {
            args.Handled(true);
            PostCommand(Command::DoubleClick);
        });
    // Handled, so the taskbar's own menu does not open as well.
    g_ui.rightTappedToken = root.RightTapped(
        [](auto&&, Input::RightTappedRoutedEventArgs const& args) {
            args.Handled(true);
            PostCommand(Command::RightClick);
        });
    g_ui.themeToken = root.ActualThemeChanged([](auto&&, auto&&) { Render(); });
    return root;
}

static void AddElement(void* param) {
    if (g_unloading.load()) {
        return;
    }

    HWND taskbar = reinterpret_cast<HWND>(param);
    auto xamlRoot = GetTaskbarXamlRoot(taskbar);
    if (!xamlRoot) {
        return;
    }

    auto content = xamlRoot.Content().try_as<FrameworkElement>();
    if (!content) {
        return;
    }

    auto tray = FindChildRecursive(content, [](FrameworkElement element) {
        return element.Name() == L"SystemTrayFrameGrid";
    });
    auto panel = tray ? tray.try_as<Panel>() : nullptr;
    if (!panel) {
        Wh_Log(L"ERROR: SystemTrayFrameGrid not found");
        return;
    }

    // Already in this tree (e.g. a second IconView of the same tray).
    if (FindChildRecursive(content, [](FrameworkElement element) {
            return element.Name() == kElementName;
        })) {
        g_taskbarWnd.store(taskbar);
        g_injected.store(true);
        return;
    }

    ReleaseOwnedXaml();
    g_ui.root = CreateRoot();
    g_ui.tray = panel;

    // The taskbar's root grid and its button repeater (Widgets, Start, apps).
    auto frame = FindChildRecursive(
        content,
        [](FrameworkElement element) { return element.Name() == L"TaskbarFrame"; },
        6);
    auto rootGrid =
        frame ? FindChildRecursive(
                    frame,
                    [](FrameworkElement element) { return element.Name() == L"RootGrid"; },
                    2)
                    .try_as<Grid>()
              : nullptr;
    if (rootGrid) {
        g_ui.rootGrid = rootGrid;
        g_ui.repeater = FindChildRecursive(
            rootGrid,
            [](FrameworkElement element) {
                return element.Name() == L"TaskbarFrameRepeater";
            },
            2);
        g_ui.layoutToken =
            rootGrid.LayoutUpdated([](auto&&, auto&&) { UpdateLeftPosition(); });
        AttachLeft();
    } else {
        Wh_Log(L"TaskbarFrame RootGrid not found; using the tray");
        if (!AttachToTray()) {
            ReleaseOwnedXaml();
            return;
        }
    }

    g_ui.timer = DispatcherTimer();
    g_ui.timer.Interval(std::chrono::seconds(1));
    g_ui.timerToken = g_ui.timer.Tick([](auto&&, auto&&) { Poll(); });
    g_ui.timer.Start();

    g_taskbarWnd.store(taskbar);
    g_injected.store(true);

    // Re-read the file for the new element and tell the app to hide its
    // floating widget.
    g_stateWriteTime = {};
    g_stateText.clear();
    g_appRunning = false;
    SetPresence(true);
    Poll();

    Wh_Log(L"Element added to the taskbar");
}

static void RemoveElement(void*) {
    ReleaseOwnedXaml();
    g_loadedRevokers.reset();
    g_injected.store(false);
    SetPresence(false);
}

static void ApplyIfAvailable() {
    if (g_unloading.load()) {
        return;
    }

    HWND taskbar = FindCurrentProcessTaskbarWnd();
    if (!taskbar) {
        return;
    }

    g_taskbarWnd.store(taskbar);
    if (!RunFromWindowThread(taskbar, AddElement, taskbar)) {
        Wh_Log(L"Could not access the taskbar UI thread");
    }
}

// -----------------------------------------------------------------------------
// Re-adding after the tray rebuilds its XAML (IconView constructor)
// -----------------------------------------------------------------------------

using IconView_IconView_t = void*(WINAPI*)(void* pThis);
static IconView_IconView_t IconView_IconView_Original = nullptr;

using LoadLibraryExW_t = HMODULE(WINAPI*)(LPCWSTR, HANDLE, DWORD);
static LoadLibraryExW_t LoadLibraryExW_Original = nullptr;

static VS_FIXEDFILEINFO* GetModuleVersionInfo(HMODULE module) {
    HRSRC resource =
        FindResourceW(module, MAKEINTRESOURCEW(VS_VERSION_INFO), RT_VERSION);
    if (!resource) {
        return nullptr;
    }

    HGLOBAL loaded = LoadResource(module, resource);
    void* data = loaded ? LockResource(loaded) : nullptr;
    void* fixedInfo = nullptr;
    UINT fixedInfoSize = 0;
    if (!data || !VerQueryValueW(data, L"\\", &fixedInfo, &fixedInfoSize) ||
        !fixedInfoSize) {
        return nullptr;
    }

    return static_cast<VS_FIXEDFILEINFO*>(fixedInfo);
}

static HMODULE GetSystemTrayModuleHandle() {
    if (HMODULE module = GetModuleHandleW(L"SystemTray.dll")) {
        return module;
    }

    if (HMODULE module = GetModuleHandleW(L"Taskbar.View.dll")) {
        // Taskbar.View.dll 2604+ no longer contains the SystemTray symbols;
        // those builds load SystemTray.dll instead.
        VS_FIXEDFILEINFO* fixedInfo = GetModuleVersionInfo(module);
        WORD major = fixedInfo ? HIWORD(fixedInfo->dwFileVersionMS) : 0;
        if (major && major < 2604) {
            return module;
        }
    }

    return GetModuleHandleW(L"ExplorerExtensions.dll");
}

static void* WINAPI IconView_IconView_Hook(void* pThis) {
    auto result = IconView_IconView_Original(pThis);
    if (g_unloading.load()) {
        return result;
    }

    try {
        FrameworkElement iconView = nullptr;
        reinterpret_cast<IUnknown**>(pThis)[1]->QueryInterface(
            winrt::guid_of<FrameworkElement>(), winrt::put_abi(iconView));
        if (!iconView || !g_loadedRevokers) {
            return result;
        }

        g_loadedRevokers->emplace_back();
        auto it = std::prev(g_loadedRevokers->end());
        *it = iconView.Loaded(
            winrt::auto_revoke_t{},
            [it](winrt::Windows::Foundation::IInspectable const&,
                 RoutedEventArgs const&) {
                g_loadedRevokers->erase(it);
                if (g_unloading.load()) {
                    return;
                }

                // A new IconView means the tray may have rebuilt its XAML.
                g_injected.store(false);
                ApplyIfAvailable();
            });
    } catch (...) {
        Wh_Log(L"IconView hook failed: %08X",
               static_cast<unsigned>(winrt::to_hresult()));
    }

    return result;
}

static bool HookSystemTraySymbols(HMODULE module) {
    // SystemTray.dll, Taskbar.View.dll, ExplorerExtensions.dll
    WindhawkUtils::SYMBOL_HOOK systemTrayHooks[] = {{
        {LR"(public: __cdecl winrt::SystemTray::implementation::IconView::IconView(void))"},
        &IconView_IconView_Original,
        IconView_IconView_Hook,
    }};

    return WindhawkUtils::HookSymbols(module, systemTrayHooks,
                                      ARRAYSIZE(systemTrayHooks));
}

static void HandleLoadedModuleIfSystemTray(HMODULE module) {
    if (GetSystemTrayModuleHandle() != module) {
        return;
    }

    if (!g_systemTrayModuleHooked.exchange(true)) {
        if (HookSystemTraySymbols(module)) {
            Wh_ApplyHookOperations();
        } else {
            g_systemTrayModuleHooked.store(false);
        }
    }
}

static HMODULE WINAPI LoadLibraryExW_Hook(LPCWSTR fileName,
                                          HANDLE file,
                                          DWORD flags) {
    HMODULE module = LoadLibraryExW_Original(fileName, file, flags);
    if (module) {
        HandleLoadedModuleIfSystemTray(module);
    }

    return module;
}

// -----------------------------------------------------------------------------
// Windhawk
// -----------------------------------------------------------------------------

BOOL Wh_ModInit() {
    Wh_Log(L"CodexUsageTray Taskbar loading");

    g_unloading.store(false);
    g_loadedRevokers.emplace();

    if (!HookTaskbarDllSymbols()) {
        Wh_Log(L"ERROR: Failed to resolve taskbar.dll symbols");
        return FALSE;
    }

    if (HMODULE systemTray = GetSystemTrayModuleHandle()) {
        if (HookSystemTraySymbols(systemTray)) {
            g_systemTrayModuleHooked.store(true);
        }
    } else if (HMODULE kernelbase = GetModuleHandleW(L"kernelbase.dll")) {
        if (auto loadLibraryExW = reinterpret_cast<LoadLibraryExW_t>(
                GetProcAddress(kernelbase, "LoadLibraryExW"))) {
            WindhawkUtils::SetFunctionHook(loadLibraryExW, LoadLibraryExW_Hook,
                                           &LoadLibraryExW_Original);
        }
    }

    return TRUE;
}

void Wh_ModAfterInit() {
    if (HMODULE systemTray = GetSystemTrayModuleHandle()) {
        HandleLoadedModuleIfSystemTray(systemTray);
    }

    ApplyIfAvailable();
}

void Wh_ModBeforeUninit() {
    g_unloading.store(true);
}

void Wh_ModUninit() {
    g_unloading.store(true);

    bool removed = false;
    for (int attempt = 0; attempt < 5 && !removed; attempt++) {
        HWND taskbar = g_taskbarWnd.load();
        if (!taskbar || !IsWindow(taskbar)) {
            taskbar = FindCurrentProcessTaskbarWnd();
        }

        if (taskbar) {
            removed = RunFromWindowThread(taskbar, RemoveElement, nullptr);
        }

        if (!removed) {
            Sleep(50);
        }
    }

    if (!removed) {
        if (g_injected.load()) {
            Wh_Log(L"ERROR: Could not remove the element before unload");
        }

        // Still let the app bring its floating widget back.
        SetPresence(false);
    }

    Wh_Log(L"CodexUsageTray Taskbar unloaded");
}
