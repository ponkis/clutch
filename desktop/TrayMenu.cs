using System.Runtime.InteropServices;

namespace Clutch;

internal enum TrayMenuCommand : uint
{
    None = 0,
    Open = 1,
    ToggleTurbo = 2,
    Settings = 3,
    Exit = 4,
    InstallUpdate = 5
}

/// <summary>
/// Native Windows shell context menu (CreatePopupMenu / TrackPopupMenuEx)
/// with Windows 10/11 dark &amp; light menu theming and DPI-aware 32-bit PARGB icon rendering.
/// </summary>
internal sealed class TrayMenu : IDisposable
{
    private const uint WM_NULL = 0x0000;

    private const uint MIM_STYLE = 0x00000010;
    private const uint MNS_CHECKORBMP = 0x04000000;

    private const uint MIIM_STATE = 0x00000001;
    private const uint MIIM_ID = 0x00000002;
    private const uint MIIM_FTYPE = 0x00000100;
    private const uint MIIM_STRING = 0x00000040;
    private const uint MIIM_BITMAP = 0x00000080;

    private const uint MFT_STRING = 0x00000000;
    private const uint MFT_SEPARATOR = 0x00000800;

    private const uint MFS_ENABLED = 0x00000000;
    private const uint MFS_UNCHECKED = 0x00000000;
    private const uint MFS_CHECKED = 0x00000008;
    private const uint MFS_DEFAULT = 0x00001000;

    private const uint TPM_LEFTALIGN = 0x0000;
    private const uint TPM_RIGHTALIGN = 0x0008;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_NONOTIFY = 0x0080;
    private const uint TPM_RETURNCMD = 0x0100;

    private const int SM_MENUDROPALIGNMENT = 40;
    private const int SM_CXSMICON = 49;
    private const int SM_CYSMICON = 50;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;
    private const uint DI_NORMAL = 0x0003;

    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const int MDT_EFFECTIVE_DPI = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MENUINFO
    {
        public uint cbSize;
        public uint fMask;
        public uint dwStyle;
        public uint cyMax;
        public nint hbrBack;
        public uint dwContextHelpID;
        public nuint dwMenuData;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MENUITEMINFOW
    {
        public uint cbSize;
        public uint fMask;
        public uint fType;
        public uint fState;
        public uint wID;
        public nint hSubMenu;
        public nint hbmpChecked;
        public nint hbmpUnchecked;
        public nuint dwItemData;
        public string? dwTypeData;
        public uint cch;
        public nint hbmpItem;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public int fIcon;
        public int xHotspot;
        public int yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    private readonly nint hwnd;
    private readonly string iconPath;
    private nint cachedIconBitmap;
    private uint cachedIconDpi;
    private bool disposed;

    public TrayMenu(nint hwnd, string iconPath)
    {
        this.hwnd = hwnd;
        this.iconPath = iconPath;
    }

    public static void ApplyNativeTheme(nint hwnd, string? themePreference)
    {
        var mode = TrayPolicy.ResolveMenuThemeMode(themePreference);
        try
        {
            SetPreferredAppMode((int)mode);
            AllowDarkModeForWindow(hwnd, mode != NativeMenuThemeMode.ForceLight);
            FlushMenuThemes();
        }
        catch (EntryPointNotFoundException) { }
        catch (DllNotFoundException) { }
    }

    public TrayMenuCommand Show(
        int anchorX,
        int anchorY,
        string? themePreference,
        bool turboEnabled,
        string? readyUpdateVersion = null)
    {
        if (disposed) return TrayMenuCommand.None;

        ApplyNativeTheme(hwnd, themePreference);

        nint hMenu = CreatePopupMenu();
        if (hMenu == 0) return TrayMenuCommand.None;

        try
        {
            var menuInfo = new MENUINFO
            {
                cbSize = (uint)Marshal.SizeOf<MENUINFO>(),
                fMask = MIM_STYLE,
                dwStyle = MNS_CHECKORBMP
            };
            SetMenuInfo(hMenu, ref menuInfo);

            uint dpi = GetDpiForScreenPoint(anchorX, anchorY);
            nint iconBitmap = EnsureIconBitmap(dpi);

            uint pos = 0;
            InsertItem(
                hMenu,
                pos++,
                TrayMenuCommand.Open,
                Loc.Get("HeroShareNearby"),
                MFS_ENABLED | MFS_DEFAULT,
                iconBitmap);
            InsertSeparator(hMenu, pos++);
            if (!string.IsNullOrWhiteSpace(readyUpdateVersion))
            {
                InsertItem(
                    hMenu,
                    pos++,
                    TrayMenuCommand.InstallUpdate,
                    Loc.Get("TrayInstallUpdate", readyUpdateVersion),
                    MFS_ENABLED);
                InsertSeparator(hMenu, pos++);
            }
            InsertItem(
                hMenu,
                pos++,
                TrayMenuCommand.ToggleTurbo,
                Loc.Get("TurboModeTitle"),
                MFS_ENABLED | (turboEnabled ? MFS_CHECKED : MFS_UNCHECKED));
            InsertItem(
                hMenu,
                pos++,
                TrayMenuCommand.Settings,
                Loc.Get("Settings"),
                MFS_ENABLED);
            InsertSeparator(hMenu, pos++);
            InsertItem(
                hMenu,
                pos,
                TrayMenuCommand.Exit,
                Loc.Get("Exit"),
                MFS_ENABLED);

            SetForegroundWindow(hwnd);
            uint align = GetSystemMetrics(SM_MENUDROPALIGNMENT) != 0 ? TPM_RIGHTALIGN : TPM_LEFTALIGN;
            uint flags = align | TPM_RIGHTBUTTON | TPM_NONOTIFY | TPM_RETURNCMD;
            uint selected = TrackPopupMenuEx(hMenu, flags, anchorX, anchorY, hwnd, 0);
            PostMessage(hwnd, WM_NULL, 0, 0);

            return Enum.IsDefined(typeof(TrayMenuCommand), selected)
                ? (TrayMenuCommand)selected
                : TrayMenuCommand.None;
        }
        finally
        {
            DestroyMenu(hMenu);
        }
    }

    private static void InsertItem(
        nint hMenu,
        uint position,
        TrayMenuCommand id,
        string label,
        uint state,
        nint hbmpItem = 0)
    {
        uint mask = MIIM_ID | MIIM_FTYPE | MIIM_STRING | MIIM_STATE;
        if (hbmpItem != 0)
            mask |= MIIM_BITMAP;

        var item = new MENUITEMINFOW
        {
            cbSize = (uint)Marshal.SizeOf<MENUITEMINFOW>(),
            fMask = mask,
            fType = MFT_STRING,
            fState = state,
            wID = (uint)id,
            dwTypeData = label,
            hbmpItem = hbmpItem
        };
        InsertMenuItem(hMenu, position, true, ref item);
    }

    private static void InsertSeparator(nint hMenu, uint position)
    {
        var item = new MENUITEMINFOW
        {
            cbSize = (uint)Marshal.SizeOf<MENUITEMINFOW>(),
            fMask = MIIM_FTYPE,
            fType = MFT_SEPARATOR
        };
        InsertMenuItem(hMenu, position, true, ref item);
    }

    private nint EnsureIconBitmap(uint dpi)
    {
        uint normalizedDpi = WindowSizing.NormalizeDpi(dpi);
        if (cachedIconBitmap != 0 && cachedIconDpi == normalizedDpi)
            return cachedIconBitmap;

        if (cachedIconBitmap != 0)
        {
            DeleteObject(cachedIconBitmap);
            cachedIconBitmap = 0;
        }

        cachedIconBitmap = CreatePremultipliedIconBitmap(iconPath, normalizedDpi);
        cachedIconDpi = cachedIconBitmap != 0 ? normalizedDpi : 0;
        return cachedIconBitmap;
    }

    private static nint CreatePremultipliedIconBitmap(string path, uint dpi)
    {
        int cx = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
        int cy = GetSystemMetricsForDpi(SM_CYSMICON, dpi);
        if (cx <= 0 || cy <= 0)
        {
            cx = 16;
            cy = 16;
        }

        nint hIcon = LoadImage(0, path, IMAGE_ICON, cx, cy, LR_LOADFROMFILE);
        if (hIcon == 0)
            return 0;

        nint screenDc = 0;
        nint memDc = 0;
        nint hDib = 0;
        nint colorBmp = 0;
        nint maskBmp = 0;
        try
        {
            screenDc = GetDC(0);
            if (screenDc == 0) return 0;

            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = cx,
                biHeight = -cy,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BI_RGB
            };

            hDib = CreateDIBSection(screenDc, ref bmi, DIB_RGB_COLORS, out nint dibBits, 0, 0);
            if (hDib == 0 || dibBits == 0)
                return 0;

            int byteCount = cx * cy * 4;
            byte[] pixels = new byte[byteCount];

            if (GetIconInfo(hIcon, out var iconInfo))
            {
                colorBmp = iconInfo.hbmColor;
                maskBmp = iconInfo.hbmMask;
            }

            bool converted = false;
            if (colorBmp != 0)
            {
                var readHeader = bmi;
                if (GetDIBits(screenDc, colorBmp, 0, (uint)cy, pixels, ref readHeader, DIB_RGB_COLORS) > 0
                    && TrayPolicy.PremultiplyBgra(pixels))
                {
                    Marshal.Copy(pixels, 0, dibBits, byteCount);
                    converted = true;
                }
            }

            if (!converted)
            {
                memDc = CreateCompatibleDC(screenDc);
                if (memDc != 0)
                {
                    nint prev = SelectObject(memDc, hDib);
                    DrawIconEx(memDc, 0, 0, hIcon, cx, cy, 0, 0, DI_NORMAL);
                    SelectObject(memDc, prev);
                    converted = true;
                }
            }

            if (!converted)
            {
                DeleteObject(hDib);
                hDib = 0;
            }

            nint result = hDib;
            hDib = 0;
            return result;
        }
        finally
        {
            if (hDib != 0) DeleteObject(hDib);
            if (memDc != 0) DeleteDC(memDc);
            if (screenDc != 0) ReleaseDC(0, screenDc);
            if (colorBmp != 0) DeleteObject(colorBmp);
            if (maskBmp != 0) DeleteObject(maskBmp);
            DestroyIcon(hIcon);
        }
    }

    private uint GetDpiForScreenPoint(int x, int y)
    {
        nint monitor = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        if (monitor != 0 && GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
            return dpiX;
        return WindowSizing.NormalizeDpi(GetDpiForWindow(hwnd));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (cachedIconBitmap != 0)
        {
            DeleteObject(cachedIconBitmap);
            cachedIconBitmap = 0;
        }
        cachedIconDpi = 0;
    }

    [DllImport("uxtheme.dll", EntryPoint = "#133", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowDarkModeForWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool allow);

    [DllImport("uxtheme.dll", EntryPoint = "#135", SetLastError = true)]
    private static extern int SetPreferredAppMode(int preferredAppMode);

    [DllImport("uxtheme.dll", EntryPoint = "#136", SetLastError = true)]
    private static extern void FlushMenuThemes();

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint hMenu);

    [DllImport("user32.dll")]
    private static extern bool SetMenuInfo(nint hMenu, ref MENUINFO lpcmi);

    [DllImport("user32.dll", EntryPoint = "InsertMenuItemW", CharSet = CharSet.Unicode)]
    private static extern bool InsertMenuItem(nint hMenu, uint item, [MarshalAs(UnmanagedType.Bool)] bool fByPosition, ref MENUITEMINFOW lpmi);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(nint hMenu, uint uFlags, int x, int y, nint hwnd, nint lptpm);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(POINT pt, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", EntryPoint = "LoadImageW", CharSet = CharSet.Unicode)]
    private static extern nint LoadImage(nint hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(nint hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(nint hdc, int xLeft, int yTop, nint hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, nint hbrFlickerFreeDraw, uint diFlags);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hwnd, nint hdc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint ho);

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint hdc, ref BITMAPINFOHEADER pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(nint hdc, nint hbm, uint start, uint cLines, [Out] byte[] lpvBits, ref BITMAPINFOHEADER lpbmi, uint usage);
}
