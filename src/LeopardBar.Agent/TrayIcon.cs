using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LeopardBar.Agent;

/// <summary>
/// Notification area icon with a small menu (status, pause, quit), on a hidden window that owns the message loop.
/// Plain Win32 through LibraryImport so it works under NativeAOT. The icon is re-added when Explorer restarts.
/// </summary>
internal sealed unsafe partial class TrayIcon : IDisposable
{
    private const uint WmApp = 0x8000;
    private const uint WmTray = WmApp + 1;
    private const uint WmStatus = WmApp + 2;
    private const uint WmClose = 0x0010;
    private const uint WmEndSession = 0x0016;
    private const uint WmDestroy = 0x0002;
    private const uint WmCommand = 0x0111;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmLButtonUp = 0x0202;
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2;
    private const uint NifMessage = 1, NifIcon = 2, NifTip = 4;
    private const uint MfString = 0, MfGrayed = 1, MfSeparator = 0x800;
    private const uint TpmRightButton = 2, TpmReturnCmd = 0x100;
    private const int CmdPause = 1, CmdQuit = 2, CmdOpen = 3, CmdUpdate = 4;

    private static TrayIcon? _instance;
    private readonly nint _hwnd;
    private readonly nint _icon;
    private readonly uint _taskbarCreated;
    private string _status = "Starting";

    public TrayIcon()
    {
        _instance = this;
        nint hInstance = GetModuleHandleW(null);
        fixed (char* className = "LeopardBarAgentTray")
        {
            var wc = new WndClassExW
            {
                Size = (uint)sizeof(WndClassExW),
                WndProc = &WndProc,
                Instance = hInstance,
                ClassName = className,
            };
            if (RegisterClassExW(&wc) == 0)
            {
                throw new InvalidOperationException($"RegisterClassExW failed with {Marshal.GetLastPInvokeError()}.");
            }

            _hwnd = CreateWindowExW(0, className, className, 0, 0, 0, 0, 0, 0, 0, hInstance, 0);
        }

        if (_hwnd == 0)
        {
            throw new InvalidOperationException($"CreateWindowExW failed with {Marshal.GetLastPInvokeError()}.");
        }

        // The exe's own icon (ApplicationIcon is embedded as resource 32512), at the tray's small icon size for this DPI.
        _icon = LoadImageW(hInstance, 32512, ImageIcon, GetSystemMetrics(SmCxSmIcon), GetSystemMetrics(SmCySmIcon), 0);
        if (_icon == 0)
        {
            _icon = LoadIconW(0, 32512); // IDI_APPLICATION as a fallback.
        }
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        AddIcon();
    }

    public event Action? PauseClicked;

    /// <summary>Left click on the icon, or "Open Leopard Bar" in the menu.</summary>
    public event Action? OpenClicked;

    public event Action? QuitClicked;

    public event Action? UpdateClicked;

    /// <summary>The version that is downloaded and ready to install, or null.</summary>
    public Func<string?>? ReadyUpdate { get; set; }

    /// <summary>The Windows session is ending (WM_ENDSESSION); runs on the tray thread before the process is ended.</summary>
    public event Action? SessionEnding;

    public Func<bool>? IsPaused { get; set; }

    /// <summary>Updates the tooltip. Safe to call from any thread.</summary>
    public void SetStatus(string status)
    {
        _status = status;
        _ = PostMessageW(_hwnd, WmStatus, 0, 0);
    }

    /// <summary>Runs the message loop until <see cref="Close"/>.</summary>
    public void Run()
    {
        ObjectDisposedException.ThrowIf(_instance != this, this);
        Msg msg;
        while (GetMessageW(&msg, 0, 0, 0) > 0)
        {
            _ = TranslateMessage(&msg);
            _ = DispatchMessageW(&msg);
        }
    }

    /// <summary>Ends the message loop. Safe to call from any thread.</summary>
    public void Close() => _ = PostMessageW(_hwnd, WmClose, 0, 0);

    public void Dispose()
    {
        var data = NewData();
        _ = Shell_NotifyIconW(NimDelete, &data);
        _instance = null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        TrayIcon? self = _instance;
        if (self is not null)
        {
            if (msg == WmTray && (uint)lParam == WmLButtonUp)
            {
                self.OpenClicked?.Invoke();
                return 0;
            }

            if (msg == WmTray && (uint)lParam == WmRButtonUp)
            {
                self.ShowMenu();
                return 0;
            }

            if (msg == WmStatus)
            {
                self.UpdateTip();
                return 0;
            }

            if (msg == self._taskbarCreated && msg != 0)
            {
                self.AddIcon();
                return 0;
            }

            if (msg == WmClose)
            {
                _ = DestroyWindow(hwnd);
                return 0;
            }

            if (msg == WmEndSession && wParam != 0)
            {
                // Sign out, restart or shut down: Windows ends the process right after this returns, so stop (and CLEAR
                // the panel) here, synchronously, instead of leaving a stale picture until keepalives run out.
                try
                {
                    self.SessionEnding?.Invoke();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // An exception must not leave an UnmanagedCallersOnly method: that is a fail fast.
                }

                return 0;
            }

            if (msg == WmDestroy)
            {
                PostQuitMessage(0);
                return 0;
            }
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void AddIcon()
    {
        var data = NewData();
        data.Flags = NifMessage | NifIcon | NifTip;
        data.CallbackMessage = WmTray;
        data.Icon = _icon;
        SetTip(ref data);
        _ = Shell_NotifyIconW(NimAdd, &data);
    }

    private void UpdateTip()
    {
        var data = NewData();
        data.Flags = NifTip;
        SetTip(ref data);
        _ = Shell_NotifyIconW(NimModify, &data);
    }

    private void SetTip(ref NotifyIconData data)
    {
        string tip = "Leopard Bar: " + _status;
        fixed (char* dst = data.Tip)
        {
            int n = Math.Min(tip.Length, 127);
            tip.AsSpan(0, n).CopyTo(new Span<char>(dst, 128));
            dst[n] = '\0';
        }
    }

    private void ShowMenu()
    {
        nint menu = CreatePopupMenu();
        _ = AppendMenuW(menu, MfString | MfGrayed, 0, "Leopard Bar: " + _status);
        _ = AppendMenuW(menu, MfSeparator, 0, null);
        _ = AppendMenuW(menu, MfString, CmdOpen, "Open Leopard Bar");
        if (ReadyUpdate?.Invoke() is { } version)
        {
            _ = AppendMenuW(menu, MfString, CmdUpdate, "Update to " + version);
        }

        _ = AppendMenuW(menu, MfString, CmdPause, IsPaused?.Invoke() == true ? "Resume streaming" : "Pause streaming");
        _ = AppendMenuW(menu, MfString, CmdQuit, "Quit");
        Point p;
        _ = GetCursorPos(&p);
        _ = SetForegroundWindow(_hwnd);
        int cmd = TrackPopupMenu(menu, TpmRightButton | TpmReturnCmd, p.X, p.Y, 0, _hwnd, 0);
        _ = DestroyMenu(menu);
        if (cmd == CmdOpen)
        {
            OpenClicked?.Invoke();
        }
        else if (cmd == CmdPause)
        {
            PauseClicked?.Invoke();
        }
        else if (cmd == CmdQuit)
        {
            QuitClicked?.Invoke();
        }
        else if (cmd == CmdUpdate)
        {
            UpdateClicked?.Invoke();
        }
    }

    private NotifyIconData NewData() => new() { Size = (uint)sizeof(NotifyIconData), Hwnd = _hwnd, Id = 1 };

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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Hwnd;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public nint Icon;
        public fixed char Tip[128];
        public uint State;
        public uint StateMask;
        public fixed char Info[256];
        public uint TimeoutOrVersion;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Item;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public Point Pt;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);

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

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string name);

    [LibraryImport("user32.dll")]
    private static partial nint LoadIconW(nint instance, nint name);

    private const uint ImageIcon = 1;
    private const int SmCxSmIcon = 49, SmCySmIcon = 50;

    [LibraryImport("user32.dll")]
    private static partial nint LoadImageW(nint instance, nint name, uint type, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Shell_NotifyIconW(uint message, NotifyIconData* data);

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenuW(nint menu, uint flags, nint id, string? text);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint menu);

    [LibraryImport("user32.dll")]
    private static partial int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(Point* point);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);
}
