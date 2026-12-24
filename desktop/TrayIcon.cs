using System.Runtime.InteropServices;

namespace Clutch;

/// <summary>
/// Manages the Clutch Windows system tray icon via Shell_NotifyIconW,
/// including TaskbarCreated recovery and DPI-aware icon loading.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    public const uint CallbackMessage = 0x8201; // WM_APP + 0x201

    private const uint TrayIconId = 1;
    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIM_SETVERSION = 0x00000004;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_SHOWTIP = 0x00000080;
    private const uint NOTIFYICON_VERSION_4 = 4;

    private const uint NIN_SELECT = 0x0400;
    private const uint NIN_KEYSELECT = 0x0401;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONUP = 0x0205;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint LR_DEFAULTSIZE = 0x00000040;
    private const int SM_CXSMICON = 49;
    private const int SM_CYSMICON = 50;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONIDENTIFIER
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public Guid guidItem;
    }

    private readonly nint hwnd;
    private readonly string iconPath;
    private readonly Action onActivate;
    private readonly Action<int, int> onContextMenu;
    private readonly uint taskbarCreatedMsg;
    private nint iconHandle;
    private string currentTooltip = "Clutch";
    private bool visible;
    private bool wantsVisible;
    private bool useVersion4;
    private bool disposed;

    public bool IsVisible => visible;

    public TrayIcon(nint hwnd, string iconPath, Action onActivate, Action<int, int> onContextMenu)
    {
        this.hwnd = hwnd;
        this.iconPath = iconPath;
        this.onActivate = onActivate;
        this.onContextMenu = onContextMenu;
        taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
    }

    public bool Show(string tooltip)
    {
        if (disposed) return false;
        wantsVisible = true;
        currentTooltip = TrayPolicy.TruncateTooltip(tooltip);
        if (visible)
        {
            UpdateTooltip(currentTooltip);
            return true;
        }

        EnsureIconLoaded();
        var data = CreateData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        if (!Shell_NotifyIcon(NIM_ADD, ref data))
            return false;

        var version = CreateData(0);
        version.uTimeoutOrVersion = NOTIFYICON_VERSION_4;
        useVersion4 = Shell_NotifyIcon(NIM_SETVERSION, ref version);
        visible = true;
        return true;
    }

    public void UpdateTooltip(string tooltip)
    {
        if (disposed) return;
        string next = TrayPolicy.TruncateTooltip(tooltip);
        if (string.Equals(next, currentTooltip, StringComparison.Ordinal))
            return;
        currentTooltip = next;
        if (!visible) return;

        var data = CreateData(NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    public void Hide()
    {
        wantsVisible = false;
        if (!visible) return;
        var data = CreateData(0);
        Shell_NotifyIcon(NIM_DELETE, ref data);
        visible = false;
    }

    public bool TryHandleWindowMessage(uint msg, nuint wParam, nint lParam)
    {
        if (disposed) return false;

        if (taskbarCreatedMsg != 0 && msg == taskbarCreatedMsg)
        {
            if (visible || wantsVisible)
                Reinstall();
            return false;
        }

        if (msg != CallbackMessage)
            return false;

        uint evt = useVersion4 ? (uint)((ulong)lParam & 0xFFFF) : (uint)(ulong)lParam;
        if (useVersion4 ? evt is NIN_SELECT or NIN_KEYSELECT : evt == WM_LBUTTONUP)
        {
            onActivate();
        }
        else if (useVersion4 ? evt == WM_CONTEXTMENU : evt == WM_RBUTTONUP)
        {
            var (x, y) = ResolveContextAnchor(wParam);
            onContextMenu(x, y);
        }

        return true;
    }

    private (int X, int Y) ResolveContextAnchor(nuint wParam)
    {
        if (useVersion4)
        {
            var (x, y) = TrayPolicy.UnpackSignedPoint(wParam);
            if (x != 0 || y != 0)
                return (x, y);

            var id = new NOTIFYICONIDENTIFIER
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
                hWnd = hwnd,
                uID = TrayIconId
            };
            if (Shell_NotifyIconGetRect(ref id, out var rect) == 0
                && (rect.Right > rect.Left || rect.Bottom > rect.Top))
            {
                return ((rect.Left + rect.Right) / 2, rect.Top);
            }
        }

        return GetCursorPos(out var pt) ? (pt.X, pt.Y) : (0, 0);
    }

    private void Reinstall()
    {
        visible = false;
        Show(currentTooltip);
    }

    private void EnsureIconLoaded()
    {
        if (iconHandle != 0) return;
        uint dpi = WindowSizing.NormalizeDpi(GetDpiForWindow(hwnd));
        int cx = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
        int cy = GetSystemMetricsForDpi(SM_CYSMICON, dpi);
        if (cx <= 0 || cy <= 0)
            iconHandle = LoadImage(0, iconPath, IMAGE_ICON, 0, 0, LR_LOADFROMFILE | LR_DEFAULTSIZE);
        else
            iconHandle = LoadImage(0, iconPath, IMAGE_ICON, cx, cy, LR_LOADFROMFILE);
    }

    private NOTIFYICONDATAW CreateData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = hwnd,
        uID = TrayIconId,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = iconHandle,
        szTip = currentTooltip,
        szInfo = "",
        szInfoTitle = ""
    };

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Hide();
        if (iconHandle != 0)
        {
            DestroyIcon(iconHandle);
            iconHandle = 0;
        }
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT iconLocation);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", EntryPoint = "LoadImageW", CharSet = CharSet.Unicode)]
    private static extern nint LoadImage(nint hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);
}
