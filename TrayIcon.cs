using System.IO;
using System.Runtime.InteropServices;

namespace ClassDock;

/// <summary>
/// 任务栏通知区图标：只负责注册图标与识别右键，
/// 菜单本身由 <see cref="TrayMenuWindow"/> 以 WinUI 3 风格绘制。
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int WmApp = 0x8000;
    private const int WmTrayCallback = WmApp + 1;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;

    private const int NifMessage = 0x01;
    private const int NifIcon = 0x02;
    private const int NifTip = 0x04;
    private const int NifShowTip = 0x80;
    private const int NimAdd = 0x00000000;
    private const int NimDelete = 0x00000002;
    private const int NimSetVersion = 0x00000004;

    private const int ImageIcon = 1;
    private const int LrLoadFromFile = 0x0010;
    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;
    private const int IdiApplication = 32512;
    private const int WsExToolWindow = 0x00000080;

    /// <summary>资源管理器重启后需要重新注册图标，系统用这个广播消息通知。</summary>
    private static readonly uint TaskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");

    private readonly WndProcDelegate _wndProc;
    private readonly IntPtr _hwnd;
    private readonly IntPtr _icon;
    private readonly Action _showMenu;

    public TrayIcon(Action showMenu)
    {
        _showMenu = showMenu;

        // 窗口过程委托必须一直持有，GC 回收后原生回调会悬空
        _wndProc = OnWindowMessage;

        var instance = GetModuleHandleW(null);
        var wndClass = new WindowClass
        {
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = instance,
            lpszClassName = "ClassDockTrayWindow"
        };
        RegisterClassW(ref wndClass);

        // 不可见的工具窗口：比消息窗口更适合做托盘宿主，后续弹菜单也方便
        _hwnd = CreateWindowExW(
            WsExToolWindow, wndClass.lpszClassName, "ClassDock", 0, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);

        _icon = LoadTrayIcon();
        AddIcon();
    }

    /// <summary>系统小图标优先取程序自带的 AppIcon.ico，失败时退回默认应用图标。</summary>
    private static IntPtr LoadTrayIcon()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(path))
            {
                int cx = GetSystemMetrics(SmCxSmIcon), cy = GetSystemMetrics(SmCySmIcon);
                var handle = LoadImageW(IntPtr.Zero, path, ImageIcon, cx, cy, LrLoadFromFile);
                if (handle != IntPtr.Zero) return handle;
            }
        }
        catch
        {
            // 图标加载失败不阻塞托盘创建
        }
        return LoadIconW(IntPtr.Zero, new IntPtr(IdiApplication));
    }

    private void AddIcon()
    {
        var data = new NotifyIconData
        {
            cbSize = Marshal.SizeOf<NotifyIconData>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip | NifShowTip,
            uCallbackMessage = WmTrayCallback,
            hIcon = _icon,
            szTip = "ClassDock"
        };
        Shell_NotifyIconW(NimAdd, ref data);

        // 声明使用新版行为，避免系统把图标塞进隐藏区域后点不到
        var version = data;
        version.uVersion = 4;
        Shell_NotifyIconW(NimSetVersion, ref version);
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        // 资源管理器重启后图标会消失，收到广播时补注册
        if (message == TaskbarCreatedMessage)
        {
            AddIcon();
            return IntPtr.Zero;
        }

        if (message == WmTrayCallback)
        {
            int mouseMessage = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMessage is WmRButtonUp or WmContextMenu)
            {
                // 菜单窗口在 UI 线程创建，这里只排队，避免在原生回调里建窗口
                Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
                    ?.TryEnqueue(() => _showMenu());
            }
            return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        var data = new NotifyIconData
        {
            cbSize = Marshal.SizeOf<NotifyIconData>(),
            hWnd = _hwnd,
            uID = 1
        };
        Shell_NotifyIconW(NimDelete, ref data);

        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassW(ref WindowClass windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        int exStyle,
        string className,
        string windowName,
        int style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(
        IntPtr instance, string name, int type, int cx, int cy, int flags);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIconW(IntPtr instance, IntPtr name);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string message);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(int message, ref NotifyIconData data);
}
