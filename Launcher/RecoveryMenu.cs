using System.Runtime.InteropServices;
using System.Text;

namespace ClassDock.Launcher;

/// <summary>恢复菜单里用户做出的选择。</summary>
internal enum RecoveryChoice
{
    NormalLaunch,
    DebugLaunch,
    BlankConfigLaunch,
    OpenLogViewer,
    ExportLogs,
    RestoreBackup,
    ClearTemp,
    ResetSettings,
    ResetAll
}

/// <summary>
/// 恢复菜单：单独注册窗口类的 Win32/GDI 窗口（原生标题栏 + DWM 圆角 + 自绘圆角条目卡片）。
/// 与 NativeDialog 一样不引用 WinUI / WindowsAppSDK，只依赖系统自带的 user32 / gdi32 / dwmapi。
/// <see cref="Show"/> 内部自建窗口与消息循环，窗口关闭后返回用户的选择。
/// </summary>
internal static class RecoveryMenu
{
    private const string WindowClassName = "ClassDock.RecoveryMenu";

    // WS_POPUP | WS_CAPTION | WS_SYSMENU：保留系统标题栏，深色标题栏由 DWM 属性控制
    private const uint WindowStyle = 0x80000000 | 0x00C00000 | 0x00080000;

    private static bool _classRegistered;
    private static WndProcDelegate? _wndProc;
    private static MenuWindow? _active;

    private static string _titleFamily = "Segoe UI";
    private static string _bodyFamily = "Segoe UI";

    /// <summary>菜单条目：标题、副标题、返回值、分组号（分组号变化时插入分隔线）。</summary>
    private static readonly MenuEntry[] Items =
    {
        new("返回 ClassDock", "正常启动主程序", RecoveryChoice.NormalLaunch, 0),
        new("调试模式启动", "记录更详细的启动日志，便于排查问题", RecoveryChoice.DebugLaunch, 0),
        new("空配置启动", "把现有配置留档，按默认设置启动", RecoveryChoice.BlankConfigLaunch, 0),
        new("打开日志查看器", "在应用内查看最近的运行日志", RecoveryChoice.OpenLogViewer, 1),
        new("导出日志", "把全部日志打包为 ZIP 保存到指定位置", RecoveryChoice.ExportLogs, 1),
        new("从备份还原", "用备份包里的配置覆盖当前配置", RecoveryChoice.RestoreBackup, 2),
        new("清理临时文件", "删除日志与缓存，不影响配置与备份", RecoveryChoice.ClearTemp, 3),
        new("重置应用设置", "配置恢复默认，备份与日志保留", RecoveryChoice.ResetSettings, 3),
        new("还原到初始安装状态", "清空全部本地数据（配置、备份、日志）", RecoveryChoice.ResetAll, 3)
    };

    /// <summary>打开恢复菜单并阻塞等待用户选择；窗口被直接关闭时按正常启动处理。</summary>
    public static RecoveryChoice Show(string root)
    {
        try
        {
            return ShowCore(root);
        }
        catch (Exception ex)
        {
            // 自绘链路失败不能让用户卡住启动，提示后按正常启动继续；同时落一份日志便于排查
            try
            {
                File.AppendAllText(
                    Path.Combine(Path.GetTempPath(), "ClassDock.RecoveryMenu.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n");
            }
            catch
            {
                // 连日志都写不进去时只保留对话框
            }

            NativeDialog.ShowError($"打开恢复菜单失败：\r\n{ex.Message}");
            return RecoveryChoice.NormalLaunch;
        }
    }

    private static RecoveryChoice ShowCore(string root)
    {
        EnablePerMonitorDpi();
        ResolveFontFamilies();

        bool dark = DialogTheme.IsDarkTheme();
        uint accent = DialogTheme.ResolveAccent(root, out _);
        var palette = DialogTheme.Build(DialogKind.Info, dark, accent);

        GetCursorPos(out POINT cursor);
        uint dpi = GetMonitorDpi(cursor, out RECT work);

        var menu = new MenuWindow(palette, accent);
        _active = menu;
        try
        {
            menu.Run(dpi, work);
            return menu.Choice;
        }
        finally
        {
            _active = null;
        }
    }

    private static void EnablePerMonitorDpi()
    {
        try
        {
            SetProcessDpiAwarenessContext(new IntPtr(-4)); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
        }
        catch
        {
            // 老系统没有该 API 时交给窗口自身按 96 DPI 处理
        }
    }

    /// <summary>优先 Segoe UI Variable，缺失时退回 Segoe UI。</summary>
    private static void ResolveFontFamilies()
    {
        IntPtr hdc = GetDC(IntPtr.Zero);
        try
        {
            if (hdc == IntPtr.Zero) return;
            _titleFamily = PickFamily(hdc, "Segoe UI Variable Display", "Segoe UI");
            _bodyFamily = PickFamily(hdc, "Segoe UI Variable Text", "Segoe UI");
        }
        finally
        {
            if (hdc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    private static string PickFamily(IntPtr hdc, string preferred, string fallback)
    {
        IntPtr font = CreateFontW(-12, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, preferred);
        if (font == IntPtr.Zero) return fallback;

        IntPtr old = SelectObject(hdc, font);
        var buffer = new StringBuilder(64);
        int length = GetTextFaceW(hdc, buffer.Capacity, buffer);
        SelectObject(hdc, old);
        DeleteObject(font);

        return length > 0 && buffer.ToString().Contains(preferred, StringComparison.OrdinalIgnoreCase)
            ? preferred
            : fallback;
    }

    private static uint GetMonitorDpi(POINT cursor, out RECT work)
    {
        IntPtr monitor = MonitorFromPoint(cursor, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        work = GetMonitorInfoW(monitor, ref info)
            ? info.rcWork
            : new RECT { left = 0, top = 0, right = 1920, bottom = 1080 };

        try
        {
            if (GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out uint dpiX, out _) == 0 && dpiX > 0)
            {
                return dpiX;
            }
        }
        catch
        {
            // shcore 不可用时按 96 DPI 处理
        }
        return 96;
    }

    private static void EnsureWindowClass()
    {
        if (_classRegistered) return;

        _wndProc = WndProc;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            style = 0x0001 | 0x0002, // CS_VREDRAW | CS_HREDRAW
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandleW(null),
            hCursor = LoadCursorW(IntPtr.Zero, new IntPtr(32512) /* IDC_ARROW */),
            hbrBackground = IntPtr.Zero, // 背景全部在 WM_PAINT 里画
            lpszClassName = WindowClassName
        };
        RegisterClassExW(ref wc);
        _classRegistered = true;
    }

    private static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            MenuWindow? menu = _active;
            return menu is null
                ? DefWindowProcW(hwnd, msg, wParam, lParam)
                : menu.HandleMessage(hwnd, msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            if (_active is not null) _active.Failure = ex;
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    /// <summary>一条菜单项的数据。</summary>
    private readonly record struct MenuEntry(string Title, string Subtitle, RecoveryChoice Choice, int Group);

    private sealed class MenuWindow
    {
        private readonly DialogPalette _palette;
        private readonly uint _accent;

        private IntPtr _hwnd;
        private int _width;   // 客户区宽
        private int _height;  // 客户区高
        private double _scale = 1;
        private int _pad;
        private int _radius;
        private int _cardHeight;
        private int _groupGap;
        private int _bodyTop;
        private int _headerTitleSize;
        private int _headerSubtitleSize;
        private int _cardTitleSize;
        private int _cardSubtitleSize;
        private int _headerTitleHeight;
        private int _headerSubtitleHeight;
        private int _contentHeight;
        private int _maxScroll;
        private int _scroll;
        private int[] _offsets = Array.Empty<int>();
        private RECT _viewport;
        private int _hover = -1;
        private int _selected;
        private int _pressed = -1;
        private bool _trackingLeave;

        public MenuWindow(DialogPalette palette, uint accent)
        {
            _palette = palette;
            _accent = accent;
        }

        /// <summary>用户的选择；窗口被直接关闭时保持 NormalLaunch。</summary>
        public RecoveryChoice Choice { get; private set; } = RecoveryChoice.NormalLaunch;

        /// <summary>窗口过程里捕获到的异常，消息循环结束后抛出，交给外层提示。</summary>
        public Exception? Failure;

        public void Run(uint dpi, RECT work)
        {
            Layout(dpi, work);
            GetWindowSize(dpi, out int windowWidth, out int windowHeight);

            int x = work.left + Math.Max(0, (work.right - work.left - windowWidth) / 2);
            int y = work.top + Math.Max(0, (work.bottom - work.top - windowHeight) / 2);

            EnsureWindowClass();
            IntPtr instance = GetModuleHandleW(null);
            _hwnd = CreateWindowExW(
                0, WindowClassName, "恢复", WindowStyle,
                x, y, windowWidth, windowHeight,
                IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("创建恢复菜单窗口失败。");

            ApplyDwm();

            ShowWindow(_hwnd, 1 /* SW_SHOWNORMAL */);
            SetForegroundWindow(_hwnd);
            UpdateWindow(_hwnd);

            while (GetMessageW(out MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }

            _hwnd = IntPtr.Zero;
            if (Failure is not null) throw Failure;
        }

        public IntPtr HandleMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            switch (msg)
            {
                case 0x000F: // WM_PAINT
                    OnPaint(hwnd);
                    return IntPtr.Zero;

                case 0x0014: // WM_ERASEBKGND
                    return new IntPtr(1);

                case 0x0002: // WM_DESTROY
                    PostQuitMessage(0);
                    return IntPtr.Zero;

                case 0x0010: // WM_CLOSE
                    DestroyWindow(hwnd);
                    return IntPtr.Zero;

                case 0x0100: // WM_KEYDOWN：上下移动、回车执行、ESC 关闭
                    OnKeyDown(hwnd, (int)wParam.ToInt64());
                    return IntPtr.Zero;

                case 0x0201: // WM_LBUTTONDOWN
                    OnLeftButtonDown(hwnd, lParam);
                    return IntPtr.Zero;

                case 0x0202: // WM_LBUTTONUP
                    OnLeftButtonUp(hwnd, lParam);
                    return IntPtr.Zero;

                case 0x0200: // WM_MOUSEMOVE
                    OnMouseMove(hwnd, lParam);
                    return IntPtr.Zero;

                case 0x020A: // WM_MOUSEWHEEL
                    OnMouseWheel(hwnd, wParam);
                    return IntPtr.Zero;

                case 0x02A3: // WM_MOUSELEAVE
                    _trackingLeave = false;
                    if (_hover >= 0)
                    {
                        _hover = -1;
                        InvalidateWindow(hwnd);
                    }
                    return IntPtr.Zero;

                case 0x0020: // WM_SETCURSOR：悬停在条目上时用小手
                    SetCursor(LoadCursorW(IntPtr.Zero, new IntPtr(_hover >= 0 ? 32649 /* IDC_HAND */ : 32512)));
                    return new IntPtr(1);
            }

            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        private void ApplyDwm()
        {
            // 深色标题栏（20 是新属性号，老版本用 19）
            int dark = _palette.IsDark ? 1 : 0;
            if (DwmSetWindowAttribute(_hwnd, 20, ref dark, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(_hwnd, 19, ref dark, sizeof(int));
            }

            // DWM 圆角；不支持时直接忽略（本窗口是原生标题栏，不额外裁形）
            int corner = 2; // DWMWCP_ROUND
            _ = DwmSetWindowAttribute(_hwnd, 33, ref corner, sizeof(int));
        }

        private void Layout(uint dpi, RECT work)
        {
            _scale = dpi / 96.0;
            _pad = Px(28);
            _radius = Px(8);
            _cardHeight = Px(64);
            _groupGap = Px(14);
            _headerTitleSize = Px(27);    // ≈20pt
            _headerSubtitleSize = Px(16); // ≈12pt
            _cardTitleSize = Px(19);      // ≈14pt
            _cardSubtitleSize = Px(16);   // ≈12pt
            _headerTitleHeight = Px(34);
            _headerSubtitleHeight = Px(22);

            _width = Px(560);
            _bodyTop = _pad + _headerTitleHeight + Px(4) + _headerSubtitleHeight + Px(18);

            // 逐条累加纵向偏移；组与组之间额外留出一段间隔
            _offsets = new int[Items.Length];
            int offset = 0;
            for (int i = 0; i < Items.Length; i++)
            {
                if (i > 0 && Items[i].Group != Items[i - 1].Group) offset += _groupGap;
                _offsets[i] = offset;
                offset += _cardHeight;
            }
            _contentHeight = offset;

            // 内容高于工作区时限制窗口高度，剩余部分靠滚动查看
            int desired = _bodyTop + _contentHeight + _pad;
            int maxHeight = (int)((work.bottom - work.top) * 0.86);
            _height = Math.Max(Px(260), Math.Min(desired, maxHeight));

            _viewport = new RECT
            {
                left = _pad,
                top = _bodyTop,
                right = _width - _pad,
                bottom = _height - _pad
            };

            int viewportHeight = Math.Max(0, _viewport.bottom - _viewport.top);
            _maxScroll = Math.Max(0, _contentHeight - viewportHeight);
            _scroll = Math.Clamp(_scroll, 0, _maxScroll);
        }

        /// <summary>客户区尺寸换算成含标题栏的窗口尺寸（按显示器 DPI 校正）。</summary>
        private void GetWindowSize(uint dpi, out int width, out int height)
        {
            var rect = new RECT { right = _width, bottom = _height };
            bool ok;
            try
            {
                ok = AdjustWindowRectExForDpi(ref rect, WindowStyle, false, 0, dpi);
            }
            catch
            {
                ok = false; // 老系统缺少该 API
            }

            if (!ok)
            {
                rect = new RECT { right = _width, bottom = _height };
                AdjustWindowRectEx(ref rect, WindowStyle, false, 0);
            }

            width = rect.right - rect.left;
            height = rect.bottom - rect.top;
        }

        private void OnPaint(IntPtr hwnd)
        {
            IntPtr hdc = BeginPaint(hwnd, out PAINTSTRUCT ps);
            if (hdc == IntPtr.Zero) return;
            try
            {
                Paint(hdc);
            }
            finally
            {
                EndPaint(hwnd, ref ps);
            }
        }

        private void Paint(IntPtr hdc)
        {
            DialogPalette palette = _palette;

            IntPtr backgroundBrush = CreateSolidBrush(ToColorRef(palette.WindowBackground));
            var full = new RECT { left = 0, top = 0, right = _width, bottom = _height };
            FillRect(hdc, ref full, backgroundBrush);
            DeleteObject(backgroundBrush);

            SetBkMode(hdc, 1 /* TRANSPARENT */);

            // 顶部大标题
            IntPtr headerFont = CreateFontW(-_headerTitleSize, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, _titleFamily);
            IntPtr oldFont = SelectObject(hdc, headerFont);
            SetTextColor(hdc, ToColorRef(PrimaryText));
            var titleRect = new RECT
            {
                left = _pad,
                top = _pad,
                right = _width - _pad,
                bottom = _pad + _headerTitleHeight
            };
            DrawTextW(hdc, "恢复选项", -1, ref titleRect, DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX);
            SelectObject(hdc, oldFont);
            DeleteObject(headerFont);

            // 副标题
            IntPtr subtitleFont = CreateFontW(-_headerSubtitleSize, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, _bodyFamily);
            oldFont = SelectObject(hdc, subtitleFont);
            SetTextColor(hdc, ToColorRef(palette.TextSecondary));
            var subtitleRect = new RECT
            {
                left = _pad,
                top = _pad + _headerTitleHeight + Px(4),
                right = _width - _pad,
                bottom = _pad + _headerTitleHeight + Px(4) + _headerSubtitleHeight
            };
            DrawTextW(hdc, "选择一个操作后继续使用 ClassDock。", -1, ref subtitleRect,
                DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX);
            SelectObject(hdc, oldFont);
            DeleteObject(subtitleFont);

            // 条目区：内容超出时按 _scroll 平移，并裁剪到视口内
            int saved = SaveDC(hdc);
            IntersectClipRect(hdc, _viewport.left, _viewport.top, _viewport.right, _viewport.bottom);
            PaintItems(hdc);
            RestoreDC(hdc, saved);
        }

        private void PaintItems(IntPtr hdc)
        {
            IntPtr titleFont = CreateFontW(-_cardTitleSize, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, _bodyFamily);
            IntPtr subtitleFont = CreateFontW(-_cardSubtitleSize, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, _bodyFamily);
            IntPtr chevronFont = CreateFontW(-Px(20), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, _bodyFamily);
            try
            {
                for (int i = 0; i < Items.Length; i++)
                {
                    int top = _viewport.top + _offsets[i] - _scroll;
                    int bottom = top + _cardHeight;
                    if (bottom < _viewport.top || top > _viewport.bottom) continue; // 视口外不画

                    if (i > 0 && Items[i].Group != Items[i - 1].Group) PaintDivider(hdc, top - _groupGap / 2);
                    PaintCard(hdc, i, top, titleFont, subtitleFont, chevronFont);
                }
            }
            finally
            {
                DeleteObject(titleFont);
                DeleteObject(subtitleFont);
                DeleteObject(chevronFont);
            }
        }

        /// <summary>组间分隔线：次要文字色压到 25% 强度，避免抢视线。</summary>
        private void PaintDivider(IntPtr hdc, int y)
        {
            uint color = Mix(_palette.TextSecondary, _palette.WindowBackground, 0.75);
            IntPtr brush = CreateSolidBrush(ToColorRef(color));
            var rect = new RECT { left = _pad, top = y, right = _width - _pad, bottom = y + Math.Max(1, Px(1)) };
            FillRect(hdc, ref rect, brush);
            DeleteObject(brush);
        }

        private void PaintCard(IntPtr hdc, int index, int top, IntPtr titleFont, IntPtr subtitleFont, IntPtr chevronFont)
        {
            MenuEntry entry = Items[index];
            bool highlighted = index == _hover || index == _selected;
            bool pressed = index == _pressed && index == _hover;

            uint baseColor = _palette.IsDark ? 0xFF2B2B2B : 0xFFFFFFFF;
            uint fill = pressed
                ? Mix(baseColor, _accent, 0.20)
                : highlighted ? Mix(baseColor, _accent, 0.10) : baseColor;
            uint border = Mix(_palette.TextSecondary, baseColor, 0.80);

            var card = new RECT { left = _pad, top = top, right = _width - _pad, bottom = top + _cardHeight };
            int diameter = _radius * 2;

            // 卡片底色（圆角填充）
            IntPtr brush = CreateSolidBrush(ToColorRef(fill));
            IntPtr pen = CreatePen(0, 1, ToColorRef(fill));
            IntPtr previousBrush = SelectObject(hdc, brush);
            IntPtr previousPen = SelectObject(hdc, pen);
            RoundRect(hdc, card.left, card.top, card.right, card.bottom, diameter, diameter);

            // 1px 低对比描边：换成空心画刷只描边
            IntPtr borderPen = CreatePen(0, 1, ToColorRef(border));
            SelectObject(hdc, GetStockObject(5 /* NULL_BRUSH */));
            SelectObject(hdc, borderPen);
            RoundRect(hdc, card.left, card.top, card.right, card.bottom, diameter, diameter);

            SelectObject(hdc, previousBrush);
            SelectObject(hdc, previousPen);
            DeleteObject(borderPen);
            DeleteObject(pen);
            DeleteObject(brush);

            // 标题 + 副标题 + 右侧箭头
            int textLeft = card.left + Px(18);
            int textRight = card.right - Px(40);
            int titleTop = card.top + Px(9);

            IntPtr previousFont = SelectObject(hdc, titleFont);
            SetTextColor(hdc, ToColorRef(PrimaryText));
            var titleRect = new RECT { left = textLeft, top = titleTop, right = textRight, bottom = titleTop + Px(24) };
            DrawTextW(hdc, entry.Title, -1, ref titleRect,
                DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX | DT_END_ELLIPSIS);

            int subtitleTop = titleTop + Px(24) + Px(2);
            SelectObject(hdc, subtitleFont);
            SetTextColor(hdc, ToColorRef(_palette.TextSecondary));
            var subtitleRect = new RECT
            {
                left = textLeft,
                top = subtitleTop,
                right = textRight,
                bottom = subtitleTop + Px(20)
            };
            DrawTextW(hdc, entry.Subtitle, -1, ref subtitleRect,
                DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX | DT_END_ELLIPSIS);

            SelectObject(hdc, chevronFont);
            SetTextColor(hdc, ToColorRef(_palette.TextSecondary));
            var chevronRect = new RECT
            {
                left = card.right - Px(36),
                top = card.top,
                right = card.right - Px(14),
                bottom = card.bottom
            };
            DrawTextW(hdc, "\u203A", -1, ref chevronRect, DT_RIGHT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);

            SelectObject(hdc, previousFont);
        }

        private void OnKeyDown(IntPtr hwnd, int key)
        {
            switch (key)
            {
                case 0x28: // VK_DOWN
                    MoveSelection(hwnd, Math.Min(Items.Length - 1, _selected + 1));
                    return;

                case 0x26: // VK_UP
                    MoveSelection(hwnd, Math.Max(0, _selected - 1));
                    return;

                case 0x0D: // VK_RETURN
                    Execute(_selected);
                    return;

                case 0x1B: // VK_ESCAPE：等同关闭窗口
                    DestroyWindow(hwnd);
                    return;
            }
        }

        private void MoveSelection(IntPtr hwnd, int index)
        {
            if (index == _selected) return;
            _selected = index;
            EnsureVisible(index);
            InvalidateWindow(hwnd);
        }

        /// <summary>用键盘移动选择时，把目标条目滚进视口。</summary>
        private void EnsureVisible(int index)
        {
            int top = _offsets[index] - _scroll;
            int bottom = top + _cardHeight;
            int viewportHeight = _viewport.bottom - _viewport.top;

            if (top < 0)
            {
                _scroll = Math.Max(0, _scroll + top);
            }
            else if (bottom > viewportHeight)
            {
                _scroll = Math.Min(_maxScroll, _scroll + bottom - viewportHeight);
            }
        }

        private void Execute(int index)
        {
            if (index < 0 || index >= Items.Length) return;
            Choice = Items[index].Choice;
            DestroyWindow(_hwnd);
        }

        private void OnLeftButtonDown(IntPtr hwnd, IntPtr lParam)
        {
            int index = HitTest(PointFromLParam(lParam));
            if (index < 0) return;

            _pressed = index;
            SetCapture(hwnd);
            InvalidateWindow(hwnd);
        }

        private void OnLeftButtonUp(IntPtr hwnd, IntPtr lParam)
        {
            if (_pressed < 0) return;

            int pressed = _pressed;
            _pressed = -1;
            ReleaseCapture();
            InvalidateWindow(hwnd);
            if (HitTest(PointFromLParam(lParam)) == pressed) Execute(pressed);
        }

        private void OnMouseMove(IntPtr hwnd, IntPtr lParam)
        {
            if (!_trackingLeave)
            {
                var track = new TRACKMOUSEEVENT
                {
                    cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
                    dwFlags = 0x00000002, // TME_LEAVE
                    hwndTrack = hwnd
                };
                TrackMouseEvent(ref track);
                _trackingLeave = true;
            }

            int hover = HitTest(PointFromLParam(lParam));
            if (hover == _hover) return;
            _hover = hover;
            InvalidateWindow(hwnd);
        }

        private void OnMouseWheel(IntPtr hwnd, IntPtr wParam)
        {
            if (_maxScroll <= 0) return;

            int delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
            if (delta == 0) return;

            int steps = delta / 120;
            if (steps == 0) steps = delta > 0 ? 1 : -1;
            _scroll = Math.Clamp(_scroll - steps * Px(48), 0, _maxScroll);
            InvalidateWindow(hwnd);
        }

        /// <summary>客户区坐标 → 条目序号；不在视口或不在任何卡片上返回 -1。</summary>
        private int HitTest(POINT point)
        {
            if (point.x < _viewport.left || point.x > _viewport.right) return -1;
            if (point.y < _viewport.top || point.y > _viewport.bottom) return -1;

            for (int i = 0; i < Items.Length; i++)
            {
                int top = _viewport.top + _offsets[i] - _scroll;
                if (point.y >= top && point.y < top + _cardHeight) return i;
            }
            return -1;
        }

        private void InvalidateWindow(IntPtr hwnd) => InvalidateRect(hwnd, IntPtr.Zero, false);

        private uint PrimaryText => _palette.IsDark ? 0xFFFFFFFF : 0xFF1A1A1A;

        private int Px(double dip) => (int)Math.Round(dip * _scale);

        private static POINT PointFromLParam(IntPtr lParam)
        {
            int value = lParam.ToInt32();
            return new POINT { x = (short)(value & 0xFFFF), y = (short)((value >> 16) & 0xFFFF) };
        }
    }

    /// <summary>把 <paramref name="color"/> 按比例向 <paramref name="target"/> 混合，用于卡片悬停与描边。</summary>
    private static uint Mix(uint color, uint target, double amount)
    {
        double ratio = Math.Clamp(amount, 0, 1);
        byte r = (byte)Math.Round(((color >> 16) & 0xFF) * (1 - ratio) + ((target >> 16) & 0xFF) * ratio);
        byte g = (byte)Math.Round(((color >> 8) & 0xFF) * (1 - ratio) + ((target >> 8) & 0xFF) * ratio);
        byte b = (byte)Math.Round((color & 0xFF) * (1 - ratio) + (target & 0xFF) * ratio);
        return 0xFF000000 | ((uint)r << 16) | ((uint)g << 8) | b;
    }

    private static uint ToColorRef(uint argb) =>
        ((argb & 0x000000FF) << 16) | (argb & 0x0000FF00) | ((argb >> 16) & 0x000000FF);

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint DT_RIGHT = 0x00000002;
    private const uint DT_VCENTER = 0x00000004;
    private const uint DT_SINGLELINE = 0x00000020;
    private const uint DT_NOPREFIX = 0x00000800;
    private const uint DT_END_ELLIPSIS = 0x00008000;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public int fErase;
        public RECT rcPaint;
        public int fRestore;
        public int fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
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
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int cmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool UpdateWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint filterMin, uint filterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("user32.dll")]
    private static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT paint);

    [DllImport("user32.dll")]
    private static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT paint);

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT evt);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr cursor);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursorW(IntPtr instance, IntPtr cursorName);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll")]
    private static extern bool AdjustWindowRectEx(ref RECT rect, uint style, bool menu, uint exStyle);

    [DllImport("user32.dll")]
    private static extern bool AdjustWindowRectExForDpi(ref RECT rect, uint style, bool menu, uint exStyle, uint dpi);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawTextW(IntPtr hdc, string text, int length, ref RECT rect, uint format);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr hdc, ref RECT rect, IntPtr brush);

    [DllImport("gdi32.dll")]
    private static extern int SaveDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool RestoreDC(IntPtr hdc, int saved);

    [DllImport("gdi32.dll")]
    private static extern int IntersectClipRect(IntPtr hdc, int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int index);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint color);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreatePen(int style, int width, uint color);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern uint SetTextColor(IntPtr hdc, uint color);

    [DllImport("gdi32.dll")]
    private static extern bool RoundRect(IntPtr hdc, int left, int top, int right, int bottom, int width, int height);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetTextFaceW(IntPtr hdc, int count, StringBuilder faceName);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(
        int height, int width, int escapement, int orientation, int weight,
        uint italic, uint underline, uint strikeOut, uint charSet,
        uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string faceName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
