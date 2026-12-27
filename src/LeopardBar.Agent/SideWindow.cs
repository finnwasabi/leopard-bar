using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LeopardBar.Core.Side;
using LeopardBar.Core.Settings;
using LeopardBar.Render;
using LeopardBar.Sources.Side;
using SkiaSharp;

namespace LeopardBar.Agent;

/// <summary>
/// The side column window: borderless, topmost, click-through, never focused, not in the taskbar or Alt+Tab. It sits on
/// one edge of the one screen whose size matches <see cref="SideColumnSettings"/> and is drawn with Skia into a DIB shown through <c>UpdateLayeredWindow</c>.
/// Runs its own thread and message loop; a 1 s timer redraws when the minute or the feed changes and looks for the
/// screen again every 5 s (and on WM_DISPLAYCHANGE), hiding the window while the screen is missing.
/// </summary>
internal sealed unsafe partial class SideWindow : IDisposable
{
    private const uint WmClose = 0x0010, WmDestroy = 0x0002, WmTimer = 0x0113, WmDisplayChange = 0x007E, WmApp = 0x8000;
    private const uint WmRedraw = WmApp + 10;
    private const uint WsPopup = 0x80000000;
    private const uint WsExTopmost = 0x8, WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExLayered = 0x80000, WsExNoActivate = 0x8000000;
    private const int SwHide = 0, SwShowNoActivate = 4;
    private const uint SwpNoActivate = 0x10, SwpNoMove = 0x2, SwpNoSize = 0x1;
    private static readonly nint HwndTopmost = -1;
    private static readonly nint DpiPerMonitorV2 = -4;

    private static SideWindow? _instance;
    private readonly SideColumnSettings _settings;
    private readonly SideFeed _feed;
    private readonly Action<string> _log;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new(false);
    private SideColumnPage? _page;
    private nint _hwnd;
    private nint _memDc;
    private nint _dib;
    private nint _oldBitmap;
    private void* _bits;
    private SKSurface? _surface;
    private Rect _rect;
    private bool _shown;
    private int _drawnVersion = -1;
    private long _drawnMinute = -1;
    private int _ticks;
    private bool _missingLogged;

    public SideWindow(SideColumnSettings settings, SideFeed feed, Action<string> log)
    {
        _settings = settings;
        _feed = feed;
        _log = log;
        _thread = new Thread(Run) { IsBackground = true, Name = "side-window", Priority = ThreadPriority.BelowNormal };
    }

    public void Start()
    {
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
        _feed.Changed += () =>
        {
            if (_hwnd != 0)
            {
                _ = PostMessageW(_hwnd, WmRedraw, 0, 0);
            }
        };
    }

    public void Dispose()
    {
        if (_hwnd != 0)
        {
            _ = PostMessageW(_hwnd, WmClose, 0, 0);
            _thread.Join(TimeSpan.FromSeconds(2));
        }

        _ready.Dispose();
    }

    private void Run()
    {
        try
        {
            // Physical pixels on every monitor, so the screen size test and the window match the real panel.
            _ = SetThreadDpiAwarenessContext(DpiPerMonitorV2);
            _instance = this;
            _page = new SideColumnPage();
            nint hInstance = GetModuleHandleW(null);
            fixed (char* className = "LeopardBarSideColumn")
            {
                var wc = new WndClassExW { Size = (uint)sizeof(WndClassExW), WndProc = &WndProc, Instance = hInstance, ClassName = className };
                // 1410: the class is still there from the window before a settings change.
                if (RegisterClassExW(&wc) == 0 && Marshal.GetLastPInvokeError() != 1410)
                {
                    _log($"side column: RegisterClassExW failed with {Marshal.GetLastPInvokeError()}");
                    return;
                }

                fixed (char* title = "Leopard Bar side column")
                {
                    _hwnd = CreateWindowExW(WsExLayered | WsExTransparent | WsExToolWindow | WsExTopmost | WsExNoActivate, className, title, WsPopup,
                        0, 0, 1, 1, 0, 0, hInstance, 0);
                }
            }

            if (_hwnd == 0)
            {
                _log($"side column: CreateWindowExW failed with {Marshal.GetLastPInvokeError()}");
                return;
            }

            _ = SetTimer(_hwnd, 1, 1000, 0);
            _ready.Set();
            Tick(force: true);
            Msg msg;
            while (GetMessageW(&msg, 0, 0, 0) > 0)
            {
                _ = TranslateMessage(&msg);
                _ = DispatchMessageW(&msg);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log("side column: stopped after an error: " + ex);
        }
        finally
        {
            _ready.Set();
            FreeSurface();
            _page?.Dispose();
            _instance = null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        SideWindow? self = _instance;
        try
        {
            if (self is not null)
            {
                switch (msg)
                {
                    case WmTimer:
                        self.Tick(force: false);
                        return 0;
                    case WmRedraw:
                        self.Draw();
                        return 0;
                    case WmDisplayChange:
                        self.Tick(force: true);
                        return 0;
                    case WmClose:
                        _ = KillTimer(hwnd, 1);
                        _ = DestroyWindow(hwnd);
                        return 0;
                    case WmDestroy:
                        PostQuitMessage(0);
                        return 0;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // An exception must not leave an UnmanagedCallersOnly method: that is a fail fast.
            self?._log("side column: " + ex.Message);
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void Tick(bool force)
    {
        if (force || ++_ticks % 5 == 0)
        {
            Place();
        }

        long minute = DateTimeOffset.Now.ToUnixTimeSeconds() / 60;
        if (minute != _drawnMinute || _feed.State.Version != _drawnVersion)
        {
            Draw();
        }
    }

    /// <summary>Finds the screen, moves or hides the window.</summary>
    private void Place()
    {
        Rect? screen = FindScreen(_settings.ScreenWidth, _settings.ScreenHeight);
        if (screen is not { } m)
        {
            if (_shown)
            {
                _ = ShowWindow(_hwnd, SwHide);
                _shown = false;
            }

            if (!_missingLogged)
            {
                _log($"side column: no single {_settings.ScreenWidth}x{_settings.ScreenHeight} screen, hidden");
                _missingLogged = true;
            }

            return;
        }

        var target = _settings.Edge == "left"
            ? new Rect { L = m.L, T = m.T, R = m.L + _settings.Width, B = m.B }
            : new Rect { L = m.R - _settings.Width, T = m.T, R = m.R, B = m.B };
        if (target != _rect || _surface is null)
        {
            _rect = target;
            CreateSurface(target.R - target.L, target.B - target.T);
            _log($"side column: on screen at {m.L},{m.T}, window {target.L},{target.T} {target.R - target.L}x{target.B - target.T}");
            _drawnVersion = -1;
            Draw();
        }

        if (!_shown)
        {
            _ = ShowWindow(_hwnd, SwShowNoActivate);
            _ = SetWindowPos(_hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoActivate | SwpNoMove | SwpNoSize);
            _shown = true;
            _missingLogged = false;
        }
    }

    private void Draw()
    {
        if (_surface is null || _page is null)
        {
            return;
        }

        SideState state = _feed.State;
        DateTimeOffset now = DateTimeOffset.Now;
        int w = _rect.R - _rect.L, h = _rect.B - _rect.T;
        _page.Draw(_surface.Canvas, w, h, state, now);
        _surface.Flush();
        _ = GdiFlush();

        var dst = new PointI { X = _rect.L, Y = _rect.T };
        var size = new SizeI { Cx = w, Cy = h };
        var src = new PointI();
        var blend = new BlendFunction { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 }; // AC_SRC_OVER, AC_SRC_ALPHA
        nint screenDc = GetDC(0);
        bool ok = UpdateLayeredWindow(_hwnd, screenDc, &dst, &size, _memDc, &src, 0, &blend, 2 /* ULW_ALPHA */);
        _ = ReleaseDC(0, screenDc);
        if (!ok)
        {
            _log($"side column: UpdateLayeredWindow failed with {Marshal.GetLastPInvokeError()}");
        }

        _drawnVersion = state.Version;
        _drawnMinute = now.ToUnixTimeSeconds() / 60;
    }

    private void CreateSurface(int w, int h)
    {
        FreeSurface();
        var bmi = new BitmapInfoHeader { Size = (uint)sizeof(BitmapInfoHeader), Width = w, Height = -h, Planes = 1, BitCount = 32 };
        nint screenDc = GetDC(0);
        _memDc = CreateCompatibleDC(screenDc);
        void* bits;
        _dib = CreateDIBSection(screenDc, &bmi, 0, &bits, 0, 0);
        _ = ReleaseDC(0, screenDc);
        if (_dib == 0 || _memDc == 0)
        {
            throw new InvalidOperationException($"CreateDIBSection failed with {Marshal.GetLastPInvokeError()}.");
        }

        _bits = bits;
        _oldBitmap = SelectObject(_memDc, _dib);
        // A top-down 32 bpp DIB is BGRA in memory; UpdateLayeredWindow wants it premultiplied.
        _surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul), (nint)_bits, w * 4)
            ?? throw new InvalidOperationException("Skia could not wrap the DIB.");
    }

    private void FreeSurface()
    {
        _surface?.Dispose();
        _surface = null;
        if (_memDc != 0)
        {
            _ = SelectObject(_memDc, _oldBitmap);
            _ = DeleteDC(_memDc);
            _memDc = 0;
        }

        if (_dib != 0)
        {
            _ = DeleteObject(_dib);
            _dib = 0;
        }
    }

    /// <summary>The only monitor with this exact size, asked fresh (no cached screen list).</summary>
    private static Rect? FindScreen(int width, int height)
    {
        var hits = new List<Rect>();
        var handle = GCHandle.Alloc(hits);
        try
        {
            _ = EnumDisplayMonitors(0, 0, &MonitorCallback, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        List<Rect> match = [.. hits.Where(r => r.R - r.L == width && r.B - r.T == height)];
        return match.Count == 1 ? match[0] : null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int MonitorCallback(nint monitor, nint dc, Rect* rect, nint data)
    {
        var list = (List<Rect>)GCHandle.FromIntPtr(data).Target!;
        var info = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
        if (GetMonitorInfoW(monitor, &info))
        {
            list.Add(info.Monitor);
        }

        return 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct Rect
    {
        public int L;
        public int T;
        public int R;
        public int B;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointI
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeI
    {
        public int Cx;
        public int Cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WndClassExW
    {
        public uint Size;
        public uint Style;
        public delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint> WndProc;
        public int ClsExtra;
        public int WndExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public char* MenuName;
        public char* ClassName;
        public nint IconSmall;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public PointI Pt;
        public uint Private;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);

    [LibraryImport("user32.dll")]
    private static partial nint SetThreadDpiAwarenessContext(nint context);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(WndClassExW* wc);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint CreateWindowExW(uint exStyle, char* className, char* windowName, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial void PostQuitMessage(int exitCode);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(Msg* msg, nint hwnd, uint min, uint max);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TranslateMessage(Msg* msg);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(Msg* msg);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial nuint SetTimer(nint hwnd, nuint id, uint elapse, nint proc);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool KillTimer(nint hwnd, nuint id);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int cmd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateLayeredWindow(nint hwnd, nint dstDc, PointI* dst, SizeI* size, nint srcDc, PointI* src, uint key, BlendFunction* blend, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint hwnd, nint dc);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayMonitors(nint dc, nint clip, delegate* unmanaged[Stdcall]<nint, nint, Rect*, nint, int> callback, nint data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, MonitorInfo* info);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint dc);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial nint CreateDIBSection(nint dc, BitmapInfoHeader* info, uint usage, void** bits, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint dc, nint obj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint dc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint obj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GdiFlush();
}
