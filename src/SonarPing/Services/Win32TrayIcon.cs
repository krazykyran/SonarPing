using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SonarPing.Services;

/// <summary>Minimal Shell_NotifyIcon wrapper (no WinForms / H.NotifyIcon).</summary>
internal sealed class Win32TrayIcon : IDisposable
{
    public const int WmTrayCallback = 0x8001; // WM_APP + 1
    public const int WmLButtonUp = 0x0202;
    public const int WmLButtonDblClk = 0x0203;
    public const int WmRButtonUp = 0x0205;
    public const int WmBalloonUserClick = 0x0405; // NIN_BALLOONUSERCLICK

    private const int NimAdd = 0x00000000;
    private const int NimModify = 0x00000001;
    private const int NimDelete = 0x00000002;
    private const int NifMessage = 0x00000001;
    private const int NifIcon = 0x00000002;
    private const int NifTip = 0x00000004;
    private const int NifInfo = 0x00000010;

    private readonly nint _hwnd;
    private readonly nint _icon;
    private bool _added;
    private bool _disposed;

    public Win32TrayIcon(nint hwnd, string tip)
    {
        _hwnd = hwnd;
        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        _icon = File.Exists(icoPath)
            ? LoadImage(nint.Zero, icoPath, 1 /*IMAGE_ICON*/, 0, 0, 0x00000010 | 0x00000040) // LR_LOADFROMFILE | LR_DEFAULTSIZE
            : nint.Zero;

        if (_icon == nint.Zero && !string.IsNullOrEmpty(Environment.ProcessPath))
        {
            _icon = ExtractIcon(nint.Zero, Environment.ProcessPath, 0);
        }

        var data = CreateData(tip);
        _added = Shell_NotifyIcon(NimAdd, ref data);
        if (!_added)
        {
            Debug.WriteLine("Shell_NotifyIcon ADD failed.");
        }
    }

    public void ShowBalloon(string title, string body)
    {
        if (!_added)
        {
            return;
        }

        var data = CreateData("SonarPing");
        data.uFlags |= NifInfo;
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(body, 255);
        data.dwInfoFlags = 0x00000001; // NIIF_INFO
        Shell_NotifyIcon(NimModify, ref data);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_added)
        {
            var data = CreateData(string.Empty);
            Shell_NotifyIcon(NimDelete, ref data);
            _added = false;
        }

        if (_icon != nint.Zero)
        {
            DestroyIcon(_icon);
        }
    }

    private NotifyIconData CreateData(string tip)
    {
        return new NotifyIconData
        {
            cbSize = Marshal.SizeOf<NotifyIconData>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = WmTrayCallback,
            hIcon = _icon,
            szTip = Truncate(tip, 127)
        };
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max];

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadImage(nint hInst, string name, int type, int cx, int cy, int fuLoad);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint ExtractIcon(nint hInst, string lpszExeFileName, int nIconIndex);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint hIcon);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public nint hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public int uVersionOrTimeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }
}
