using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
// ── PanelWindow ──
// 面板卡片窗口：由 BarWindow 控制显隐与位置的系统材质圆角卡片。

using WinRT.Interop;

namespace ClassDock;

/// <summary>
/// 面板卡片窗口：云母 / 亚克力材质 + 8px 圆角卡片。
/// 由 BarWindow 控制显隐与位置；失焦关闭由 BarWindow 轮询前台窗口实现。
/// </summary>
public sealed partial class PanelWindow : Window
{
    /// <summary>面板是否处于展开状态。</summary>
    public bool IsOpen { get; set; }

    /// <summary>窗口的原生句柄（HWND），用于前台窗口轮询判定焦点归属。</summary>
    public IntPtr Hwnd { get; }

    /// <summary>点击“批注”入口时触发（由 BarWindow 负责切换到批注界面）。</summary>
    public event Action? AnnotationRequested;

    /// <summary>点击“轻白板”入口时触发（由 BarWindow 负责切换到全屏白板）。</summary>
    public event Action? LightBoardRequested;

    /// <summary>点击截图菜单的“整个屏幕”时触发（由 BarWindow 负责收窗、截屏与保存）。</summary>
    public event Action? FullScreenCaptureRequested;

    /// <summary>点击截图菜单的“矩形截取”时触发（由 BarWindow 负责收窗、截屏与框选画布）。</summary>
    public event Action? RectCaptureRequested;

    /// <summary>点击截图菜单的“自由截取”时触发（由 BarWindow 负责收窗、截屏与套索画布）。</summary>
    public event Action? FreeCaptureRequested;

    /// <summary>面板所在的一侧，决定批注工具栏出现在左还是右。</summary>
    public SidebarSide Side { get; set; } = SidebarSide.Right;

    public PanelWindow()
    {
        InitializeComponent();
        Hwnd = WindowNative.GetWindowHandle(this);

        // 真透明窗口：壁纸透过卡片圆角外侧，XAML 卡片自行绘制 8px 圆角
        DwmGlass.Enable(Hwnd);
        DwmGlass.DisableBorder(Hwnd);

        // 面板跟随统一主题
        AppTheme.Apply(Root);
        AppSettings.SidebarMenuChanged += RefreshMainMenu;
        AppSettings.SidebarOptionsChanged += RefreshMainMenu;
        Closed += (_, _) =>
        {
            AppSettings.SidebarMenuChanged -= RefreshMainMenu;
            AppSettings.SidebarOptionsChanged -= RefreshMainMenu;
            AppTheme.Unapply(Root);
        };

        var presenter = AppWindow.Presenter as OverlappedPresenter;
        presenter?.SetBorderAndTitleBar(false, false);
        if (presenter is not null)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
        }
        AppWindow.IsShownInSwitchers = false;

        RefreshMainMenu();
    }

    /// <summary>由 BarWindow 在度量完成后调用（隐藏状态下预设尺寸与位置）。</summary>
    public void Configure(int widthPx, int heightPx, int topPx, int closedXpx)
    {
        AppWindow.MoveAndResize(new RectInt32(closedXpx, topPx, widthPx, heightPx));
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => SettingsWindow.ShowOrActivate();

    /// <summary>切回主菜单（面板重新展开时也会调用，保证每次打开都从主菜单开始）。</summary>
    public void ShowMainMenu()
    {
        RefreshMainMenu();
        MainMenuScroll.Visibility = Visibility.Visible;
        ScreenshotMenuScroll.Visibility = Visibility.Collapsed;
        SettingsButton.Visibility = Visibility.Visible;
        BackButton.Visibility = Visibility.Collapsed;
    }

    private void ShowScreenshotMenu()
    {
        MainMenuScroll.Visibility = Visibility.Collapsed;
        ScreenshotMenuScroll.Visibility = Visibility.Visible;
        SettingsButton.Visibility = Visibility.Collapsed;
        BackButton.Visibility = Visibility.Visible;
    }

    private void OnScreenshotBackClick(object sender, RoutedEventArgs e) => ShowMainMenu();

    /// <summary>“整个屏幕”截图：交给 BarWindow 统一收窗后截屏。</summary>
    private void OnCaptureFullScreenClick(object sender, RoutedEventArgs e) => FullScreenCaptureRequested?.Invoke();

    /// <summary>“矩形截取”：交给 BarWindow 统一收窗后截屏并打开框选画布。</summary>
    private void OnCaptureRectClick(object sender, RoutedEventArgs e) => RectCaptureRequested?.Invoke();

    /// <summary>“自由截取”：交给 BarWindow 统一收窗后截屏并打开套索画布。</summary>
    private void OnCaptureFreeClick(object sender, RoutedEventArgs e) => FreeCaptureRequested?.Invoke();

    // ── 主菜单动态构建：按设置中的顺序与显示方式生成 ──

    /// <summary>按当前设置重建主菜单（列表 / 手机启动器）。</summary>
    public void RefreshMainMenu()
    {
        if (MainMenuPanel is null) return;
        MainMenuPanel.Children.Clear();

        var ids = AppSettings.SidebarMenuItems.Where(SidebarItemIds.All.Contains).ToList();
        if (AppSettings.SidebarDisplay == SidebarDisplayMode.PhoneLauncher)
        {
            MainMenuPanel.Children.Add(BuildLauncher(ids));
            return;
        }

        foreach (var id in ids)
        {
            MainMenuPanel.Children.Add(BuildListItem(id));
        }
    }

    /// <summary>列表模式的一行：图标 + 文字，整行可点。</summary>
    private Button BuildListItem(string id)
    {
        var button = new Button
        {
            Height = 44,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 0, 12, 0)
        };
        button.Click += (_, _) => InvokeItem(id);

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = CreateIcon(id, 18);
        var text = new TextBlock
        {
            Text = AppSettings.GetSidebarMenuTitle(id),
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(text, 1);

        grid.Children.Add(icon);
        grid.Children.Add(text);
        button.Content = grid;
        return button;
    }

    /// <summary>手机启动器模式：按设置的每行数量生成等宽图标磁贴（最多 6 列）。</summary>
    private Grid BuildLauncher(System.Collections.Generic.IReadOnlyList<string> ids)
    {
        int columns = Math.Clamp(AppSettings.SidebarLauncherColumns, 1, 6);
        double iconSize = columns >= 5 ? 18 : columns == 4 ? 20 : 24;
        double textSize = columns >= 5 ? 11 : 12;

        var grid = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
        for (int i = 0; i < columns; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (int i = 0; i < ids.Count; i++)
        {
            if (i % columns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var button = new Button
            {
                Height = 64,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(2, 6, 2, 6)
            };
            var id = ids[i];
            button.Click += (_, _) => InvokeItem(id);

            var stack = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            var icon = CreateIcon(id, iconSize);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            var text = new TextBlock
            {
                Text = AppSettings.GetSidebarMenuTitle(id),
                FontSize = textSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 96
            };
            stack.Children.Add(icon);
            stack.Children.Add(text);
            button.Content = stack;

            Grid.SetColumn(button, i % columns);
            Grid.SetRow(button, i / columns);
            grid.Children.Add(button);
        }

        return grid;
    }

    private FluentIcons.WinUI.SymbolIcon CreateIcon(string id, double fontSize) => new()
    {
        IconVariant = FluentIcons.Common.IconVariant.Regular,
        Symbol = Enum.Parse<FluentIcons.Common.Symbol>(SidebarItemIds.GetIcon(id)),
        FontSize = fontSize,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = AppTheme.AccentBrush
    };

    private void InvokeItem(string id)
    {
        if (id == SidebarItemIds.Screenshot)
        {
            ShowScreenshotMenu();
            return;
        }
        if (id == SidebarItemIds.LightBoard)
        {
            LightBoardRequested?.Invoke();
            return;
        }
        AnnotationRequested?.Invoke();
    }

}
