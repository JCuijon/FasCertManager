using System.Runtime.InteropServices;

namespace FasCertManager.App;

/// <summary>Minimal Win32 notification-area icon (WinUI 3 has none built in). Subclasses the main window to receive the icon's messages.</summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint WM_USER = 0x0400, WM_TRAY = WM_USER + 1, WM_NULL = 0, WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    private const uint MF_STRING = 0, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 2, TPM_RETURNCMD = 0x100, TPM_BOTTOMALIGN = 0x20;
    private const uint IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10;
    private const int SM_CXSMICON = 49;

    public record MenuItem(int Id, string Text);

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, UIntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize; public IntPtr hWnd; public uint uID; public uint uFlags; public uint uCallbackMessage; public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags; public Guid guidItem; public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint msg, ref NOTIFYICONDATA data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, UIntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string? text);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hWnd, IntPtr tpm);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint msg, UIntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);

    private readonly IntPtr _hwnd;
    private readonly SubclassProc _proc;          // kept in a field so the GC cannot free the native callback
    private readonly uint _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private IntPtr _hIcon;
    private string _tip;
    private bool _added;
    private List<MenuItem> _menu = new();

    public event Action? Open;                    // left click / double click
    public event Action<int>? MenuCommand;        // id of the chosen menu item

    public TrayIcon(IntPtr hwnd, string iconPath, string tooltip)
    {
        _hwnd = hwnd;
        _tip = tooltip;
        int size = GetSystemMetrics(SM_CXSMICON);
        if (File.Exists(iconPath)) _hIcon = LoadImageW(IntPtr.Zero, iconPath, IMAGE_ICON, size, size, LR_LOADFROMFILE);
        _proc = WndProc;
        SetWindowSubclass(hwnd, _proc, (UIntPtr)1, UIntPtr.Zero);
    }

    public void SetMenu(IEnumerable<MenuItem> items) => _menu = items.ToList();

    public void Show()
    {
        var d = Data();
        _added = Shell_NotifyIconW(NIM_ADD, ref d);
    }

    public void Hide()
    {
        if (!_added) return;
        var d = Data();
        Shell_NotifyIconW(NIM_DELETE, ref d);
        _added = false;
    }

    public void SetTooltip(string tip)
    {
        _tip = tip;
        if (!_added) return;
        var d = Data();
        Shell_NotifyIconW(NIM_MODIFY, ref d);
    }

    private NOTIFYICONDATA Data() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _hwnd, uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP, uCallbackMessage = WM_TRAY, hIcon = _hIcon,
        szTip = _tip.Length > 120 ? _tip[..120] : _tip, szInfo = "", szInfoTitle = "",
    };

    private IntPtr WndProc(IntPtr hWnd, uint msg, UIntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (msg == WM_TRAY)
        {
            uint ev = (uint)(lParam.ToInt64() & 0xFFFF);
            if (ev == WM_LBUTTONUP) Open?.Invoke();
            else if (ev == WM_RBUTTONUP || ev == WM_CONTEXTMENU) ShowMenu();
            return IntPtr.Zero;
        }
        if (msg == _taskbarCreated && _added) { _added = false; Show(); }   // Explorer restarted: put the icon back
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        IntPtr menu = CreatePopupMenu();
        foreach (var m in _menu)
            if (m.Id == 0) AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            else AppendMenuW(menu, MF_STRING, (UIntPtr)(uint)m.Id, m.Text);
        GetCursorPos(out var p);
        SetForegroundWindow(_hwnd);                // required so the menu closes when the user clicks elsewhere
        uint cmd = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_BOTTOMALIGN, p.X, p.Y, _hwnd, IntPtr.Zero);
        PostMessageW(_hwnd, WM_NULL, UIntPtr.Zero, IntPtr.Zero);
        DestroyMenu(menu);
        if (cmd != 0) MenuCommand?.Invoke((int)cmd);
    }

    public void Dispose()
    {
        Hide();
        RemoveWindowSubclass(_hwnd, _proc, (UIntPtr)1);
        if (_hIcon != IntPtr.Zero) { DestroyIcon(_hIcon); _hIcon = IntPtr.Zero; }
    }
}
