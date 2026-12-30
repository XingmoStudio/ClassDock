using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.Foundation;
using PathShape = Microsoft.UI.Xaml.Shapes.Path;

namespace ClassDock;

/// <summary>
/// 设置窗口：顶栏与三个系统窗口按键合并（内容延伸进标题栏），
/// 顶栏右端仅显示版本号；左侧导航（关于 / 主页 / 通用 / 小工具 / 调试 + 关闭软件）+ 右侧内容页。
/// 由 PanelWindow 齿轮按钮打开。
/// </summary>
public sealed partial class SettingsWindow : Window
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);

    /// <summary>当前打开的设置窗口：只允许存在一个，重复打开时激活已有窗口。</summary>
    private static SettingsWindow? _instance;

    /// <summary>打开设置窗口；已有实例时恢复并置前，避免同时开出多个设置页。</summary>
    /// <param name="openHome">true 时强制切到设置主页（托盘菜单入口）。</param>
    public static void ShowOrActivate(bool openHome = false)
    {
        if (_instance is not null)
        {
            // 最小化状态下先还原，否则 Activate 只会闪一下任务栏
            if (_instance.AppWindow.Presenter is OverlappedPresenter
                { State: OverlappedPresenterState.Minimized } presenter)
            {
                presenter.Restore();
            }
            if (openHome) _instance.ShowPage("home");
            _instance.Activate();
            return;
        }

        var window = new SettingsWindow(openHome);
        _instance = window;
        window.Closed += (_, _) => _instance = null;
        window.Activate();
    }

    private bool _loadingSettings;      // 加载设置中，屏蔽 Checked 回调以避免误触保存
    private bool _loadingAppearance;    // 加载外观设置中，屏蔽主题控件的 SelectionChanged
    private bool _loadingSidebar;       // 加载侧边栏设置中，屏蔽显示方式等回调

    private ColorPicker? _accentPicker;
    private Flyout? _accentFlyout;

    // 版本号连点解锁调试页：7 次点击，间隔超过 1.5 秒重新计数
    private int _versionTapCount;
    private DateTime _lastVersionTap;

    // 最近一次统计到的占用数据（主题切换时用同样的数据重绘环状图）
    private List<(string Label, long Size)> _storageParts = [];

    // 主页欢迎语打字机：只用一个计时器，重复进入主页时先停再重启
    private readonly DispatcherTimer _greetingTimer = new();
    private string _homeGreeting = string.Empty;
    private int _greetingIndex;

    public SettingsWindow(bool openHome = false)
    {
        InitializeComponent();
        App.ApplyWindowIcon(AppWindow);

        // 拖动排序期间由固定容器捕获指针，移动列表行不会触发捕获丢失
        SidebarItemsPanel.PointerMoved += OnSidebarItemDragMoved;
        SidebarItemsPanel.PointerReleased += OnSidebarItemDragReleased;
        SidebarItemsPanel.PointerCaptureLost += OnSidebarItemDragCaptureLost;

        // 接入统一主题：明暗与强调色由 AppTheme 统一下发，窗口根元素跟随切换
        AppTheme.Apply(Root);
        AppTheme.Changed += OnAppThemeChanged;
        AppSettings.WindowMaterialChanged += OnWindowMaterialChanged;
        Closed += (_, _) =>
        {
            _greetingTimer.Stop();
            AppTheme.Changed -= OnAppThemeChanged;
            AppSettings.WindowMaterialChanged -= OnWindowMaterialChanged;
            AppTheme.Unapply(Root);
        };
        _greetingTimer.Tick += OnGreetingTick;

        // 标题栏合并：AppTitleBar 作为拖拽区，右上角三个按键由系统绘制
        // 必须先开启内容延伸，之后才能调整标题栏按键配色与高度
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        // 窗口材质：云母 / 亚克力，由设置页选择并即时切换
        AppTheme.ApplyWindowMaterial(this);
        OnAppThemeChanged(null, EventArgs.Empty);

        // 居中显示（保持默认可调/可最大化，确保“最大化/还原”可用）
        // 尺寸按 DPI 换算成物理像素，避免高缩放下窗口内容被挤小
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        double scale = GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0) scale = 1;
        int width = (int)(900 * scale), height = (int)(700 * scale);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        var workArea = Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea;
        AppWindow.Move(new Windows.Graphics.PointInt32(
            workArea.X + (workArea.Width - width) / 2,
            workArea.Y + (workArea.Height - height) / 2));

        // 默认页：托盘入口或勾选“打开设置时默认打开此页”时落在主页，否则保持“关于 ClassDock”
        if (openHome || AppSettings.OpenHomeByDefault)
        {
            ShowPage("home");
            NavView.SelectedItem = NavHome;
        }
        else
        {
            ShowPage("about");
            NavView.SelectedItem = NavAbout;
        }

        // 调试页默认隐藏，解锁且启用后才出现在侧边栏
        NavDebug.Visibility = (AppSettings.DebugUnlocked && AppSettings.DebugEnabled)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplyNavPaneState(open: true);
        DebugEnabledSwitch.IsOn = AppSettings.DebugEnabled;
        ShuffleRecommendedSettings();
        ShuffleHomeFeatureCards();

        LoadCrashBehavior();
        LoadAppearanceSettings();
        LoadSidebarSettings();
        LoadBasicSettings();
        LoadAnnotationSettings();
        LoadHomeSettings();
        LoadEnvironmentInfo();
        AllowMultiInstanceSwitch.IsOn = AppSettings.AllowMultiInstance;

        // 手动触发事件：填充可用事件列表与自动建议
        EventListView.ItemsSource = DebugEvents.All;
        EventNameBox.ItemsSource = DebugEvents.All.Select(e => e.Name).ToList();
    }

    /// <summary>系统标题栏按键配色：透明底，前景随明暗主题；顶栏行高 48 DIP 同步加高。</summary>
    private void ApplyTitleBarColors()
    {
        var tb = AppWindow.TitleBar;
        bool dark = AppTheme.IsDark;
        tb.BackgroundColor = Colors.Transparent;
        tb.ForegroundColor = Colors.Transparent;
        tb.InactiveBackgroundColor = Colors.Transparent;
        tb.InactiveForegroundColor = Colors.Transparent;
        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        tb.ButtonForegroundColor = dark ? Colors.White : Color.FromArgb(230, 0, 0, 0);
        tb.ButtonInactiveForegroundColor = dark
            ? Color.FromArgb(128, 255, 255, 255)
            : Color.FromArgb(128, 0, 0, 0);
        tb.ButtonHoverBackgroundColor = dark
            ? Color.FromArgb(26, 255, 255, 255)
            : Color.FromArgb(26, 0, 0, 0);
        tb.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
        tb.ButtonPressedBackgroundColor = dark
            ? Color.FromArgb(51, 255, 255, 255)
            : Color.FromArgb(13, 0, 0, 0);
        tb.ButtonPressedForegroundColor = dark ? Colors.White : Colors.Black;
    }

    /// <summary>窗口材质切换：立即重新套用系统材质。</summary>
    private void OnWindowMaterialChanged() => AppTheme.ApplyWindowMaterial(this);

    /// <summary>主题或强调色变化：同步标题栏与强调色预览。</summary>
    private void OnAppThemeChanged(object? sender, EventArgs e)
    {
        ApplyTitleBarColors();
        UpdateAccentVisuals();
        UpdateHomeBannerFade();
        if (_accentPicker is not null) _accentPicker.RequestedTheme = AppTheme.CurrentElementTheme;
        if (_storageParts.Count > 0)
        {
            BuildStorageRing();
            BuildStorageLegend();
        }
    }

    /// <summary>「允许多开实例」开关：即时生效并持久化；开启后重复启动不再提示。</summary>
    private void OnAllowMultiInstanceToggled(object sender, RoutedEventArgs e)
    {
        AppSettings.AllowMultiInstance = AllowMultiInstanceSwitch.IsOn;
        AppSettings.Save();
    }

    /// <summary>「启用测试与调试页」开关：关闭后隐藏侧边栏入口，需版本号连点重新启用。</summary>
    private void OnDebugEnabledToggled(object sender, RoutedEventArgs e)
    {
        AppSettings.DebugEnabled = DebugEnabledSwitch.IsOn;
        AppSettings.Save();
        NavDebug.Visibility = DebugEnabledSwitch.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (!DebugEnabledSwitch.IsOn)
        {
            // 正在调试页时切走，避免停留在已关闭的页面
            ShowPage("about");
            NavView.SelectedItem = NavAbout;
        }
    }

    /// <summary>打开独立的日志查看器。</summary>
    private void OnViewLogsClick(object sender, RoutedEventArgs e)
    {
        var viewer = new LogViewerWindow();
        viewer.Activate();
    }

    /// <summary>导出日志：与查看器中的「导出」一致，另存 app.log 到用户指定位置。</summary>
    private async void OnExportLogsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"ClassDock-{DateTime.Now:yyyyMMdd-HHmmss}.log"
            };
            picker.FileTypeChoices.Add("日志文件", new List<string> { ".log", ".txt" });
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            if (File.Exists(AppLogger.LogPath))
            {
                var bytes = await File.ReadAllBytesAsync(AppLogger.LogPath);
                await File.WriteAllBytesAsync(file.Path, bytes);
            }
            else
            {
                await File.WriteAllTextAsync(file.Path, string.Empty);
            }

            await ShowMessageAsync("导出完成", $"日志已保存到：\n{file.Path}");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"导出日志失败：{ex.Message}");
            await ShowMessageAsync("导出失败", ex.Message);
        }
    }

    // ── 手动触发事件 ──

    /// <summary>输入事件名称时，实时显示匹配事件的说明。</summary>
    private void OnEventNameChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        var name = sender.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            EventHintText.Text = string.Empty;
            return;
        }

        if (DebugEvents.TryGet(name, out var info))
        {
            string danger = info.IsDangerous ? "【危险】" : string.Empty;
            EventHintText.Text = $"{danger}{info.Category} · {info.Description}";
        }
        else
        {
            EventHintText.Text = "未找到匹配的事件，可在下方列表或仓库 Wiki 中查询名称。";
        }
    }

    /// <summary>触发事件按钮点击。</summary>
    private async void OnEventTriggerClick(object sender, RoutedEventArgs e)
        => await TriggerEventAsync();

    /// <summary>AutoSuggestBox 提交（回车）时同样触发事件。</summary>
    private async void OnEventQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        => await TriggerEventAsync();

    /// <summary>触发事件：先二次确认（含风险提示），再执行并展示结果。</summary>
    private async Task TriggerEventAsync()
    {
        var name = EventNameBox.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            await ShowMessageAsync("请输入事件名称", "在输入框中键入要触发的事件名称后再点击「触发」。");
            return;
        }

        if (!DebugEvents.TryGet(name, out var info))
        {
            await ShowMessageAsync("未找到事件",
                $"不存在名为「{name}」的事件。\n\n可用事件见下方列表，或前往仓库 Wiki 查询：\nhttps://github.com/XingmoStudio/ClassDock/wiki");
            return;
        }

        // 二次确认：明确告知直接运行可能造成意想不到的结果，仅适用于复现测试
        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = AppTheme.CurrentElementTheme,
            Title = "触发事件？",
            PrimaryButtonText = "运行",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            Content = new StackPanel { Spacing = 8 }
        };
        ((StackPanel)confirm.Content).Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = $"事件：{info.Name}"
        });
        ((StackPanel)confirm.Content).Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xE6, 0xA2, 0x3C)),
            Text = info.Description
        });
        if (info.IsDangerous)
        {
            ((StackPanel)confirm.Content).Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xC4, 0x2B, 0x1C)),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Text = "此操作属于高风险事件，可能导致数据丢失或应用异常。"
            });
        }
        ((StackPanel)confirm.Content).Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xE6, 0xA2, 0x3C)),
            Text = "直接运行可能造成意想不到的结果，仅适用于复现测试。"
        });

        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        try
        {
            EventTriggerButton.IsEnabled = false;
            var result = await DebugEvents.InvokeAsync(name);
            if (!string.IsNullOrEmpty(result))
                await ShowMessageAsync("事件已触发", result);
        }
        catch (KeyNotFoundException)
        {
            await ShowMessageAsync("未找到事件", $"不存在名为「{name}」的事件。");
        }
        catch (Exception ex)
        {
            // app.throw 等事件会主动抛出，这里展示异常信息但不视为崩溃
            AppLogger.Warn($"调试事件 {name} 执行时抛出异常：{ex.Message}");
            await ShowMessageAsync("事件执行异常", ex.Message);
        }
        finally
        {
            EventTriggerButton.IsEnabled = true;
        }
    }

    /// <summary>导航选择变化：按菜单项 Tag 切换右侧内容页（分组项 Tag 指向组内第一页）。</summary>
    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item) return;
        ShowPage(item.Tag as string ?? "blank");
    }

    /// <summary>展开时把控件宽度设回展开长度。仅靠列宽自适应时，
    /// NavigationView 收起后仍按展开长度占位，右侧会留出一条空白。</summary>
    private void OnNavPaneOpening(NavigationView sender, object args)
    {
        sender.Width = sender.OpenPaneLength;
        ApplyNavPaneState(open: true);
    }

    /// <summary>收起后收缩为纯图标宽度。</summary>
    private void OnNavPaneClosed(NavigationView sender, object args)
    {
        sender.Width = sender.CompactPaneLength;
        ApplyNavPaneState(open: false);
    }

    /// <summary>收起态：底部“关闭软件”只留图标，同时隐藏信息徽标，避免遮住选项图标。</summary>
    private void ApplyNavPaneState(bool open)
    {
        ExitText.Visibility = open ? Visibility.Visible : Visibility.Collapsed;

        foreach (var item in EnumerateNavItems(NavView.MenuItems))
        {
            if (item.InfoBadge is not null)
                item.InfoBadge.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>递归枚举菜单项（含分组内的子项）。</summary>
    private static IEnumerable<NavigationViewItem> EnumerateNavItems(IEnumerable<object> items)
    {
        foreach (var entry in items)
        {
            if (entry is not NavigationViewItem item) continue;
            yield return item;
            foreach (var child in EnumerateNavItems(item.MenuItems)) yield return child;
        }
    }

    /// <summary>切换右侧内容页；未开放页面统一使用占位页。</summary>
    private void ShowPage(string tag)
    {
        AboutPage.Visibility = tag == "about" ? Visibility.Visible : Visibility.Collapsed;
        AppearancePage.Visibility = tag == "appearance" ? Visibility.Visible : Visibility.Collapsed;
        SidebarPage.Visibility = tag == "sidebar" ? Visibility.Visible : Visibility.Collapsed;
        BasicPage.Visibility = tag == "basic" ? Visibility.Visible : Visibility.Collapsed;
        LocationPage.Visibility = tag == "location" ? Visibility.Visible : Visibility.Collapsed;
        StoragePage.Visibility = tag == "storage" ? Visibility.Visible : Visibility.Collapsed;
        ShortcutsPage.Visibility = tag == "shortcuts" ? Visibility.Visible : Visibility.Collapsed;
        AnnotationPage.Visibility = tag == "annotation" ? Visibility.Visible : Visibility.Collapsed;
        DebugPage.Visibility = tag == "debug" ? Visibility.Visible : Visibility.Collapsed;
        HomePage.Visibility = tag == "home" ? Visibility.Visible : Visibility.Collapsed;
        PlaceholderPage.Visibility = tag is "security" or "music"
            or "timer" or "quicklaunch" or "secrandom" or "classisland" or "actions"
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (tag == "storage")
        {
            LoadBackupSettings();
            _ = RefreshStorageUsageAsync();
        }
        if (tag == "home")
        {
            EnsureHomeBannerLoaded();
            StartGreetingTyping();
        }
        else
        {
            StopGreetingTyping();
        }
    }

    /// <summary>从 AppSettings 读取崩溃处理策略并同步到下拉框。</summary>
    private void LoadCrashBehavior()
    {
        _loadingSettings = true;
        CrashBehaviorCombo.SelectedIndex = AppSettings.CrashBehavior switch
        {
            CrashBehavior.SilentExit => 0,
            CrashBehavior.SilentRestart => 2,
            CrashBehavior.Ignore => 3,
            _ => 1
        };
        _loadingSettings = false;
    }

    /// <summary>基本页：开机自启状态以注册表为准。</summary>
    private void LoadBasicSettings()
    {
        _loadingSettings = true;
        AutoStartSwitch.IsOn = AppSettings.IsAutoStartEnabled();
        _loadingSettings = false;
    }

    /// <summary>关于页的「运行环境」：计算机名、当前账户、Windows 版本与 .NET 运行时版本。</summary>
    private void LoadEnvironmentInfo()
    {
        EnvMachineNameText.Text = Environment.MachineName;
        EnvUserAccountText.Text = $@"{Environment.UserDomainName}\{Environment.UserName}";
        EnvWindowsVersionText.Text = GetWindowsVersionText();
        EnvDotNetVersionText.Text = RuntimeInformation.FrameworkDescription;
    }

    /// <summary>Windows 名称 + 功能更新版本 + 内部版本号，例如「Windows 11 23H2（22631.4890）」。</summary>
    private static string GetWindowsVersionText()
    {
        var version = Environment.OSVersion.Version;
        string name = version.Build >= 22000 ? "Windows 11" : "Windows 10";

        string display = string.Empty;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            display = key?.GetValue("DisplayVersion") as string ?? string.Empty;
        }
        catch
        {
            // 读不到功能更新版本时只显示主版本与内部版本号
        }

        string label = string.IsNullOrEmpty(display) ? name : $"{name} {display}";
        return $"{label}（{version.Build}.{version.Revision}）";
    }

    /// <summary>批注页：交互模式、笔色记忆、采样率与两个实验项。</summary>
    private void LoadAnnotationSettings()
    {
        _loadingSettings = true;
        InteractionModeCombo.SelectedIndex = AppSettings.InteractionMode == AnnotationInteractionMode.Touch ? 1 : 0;
        ToolbarOrientationCombo.SelectedIndex = AppSettings.ToolbarOrientation == AnnotationToolbarOrientation.Horizontal ? 1 : 0;
        RememberPenColorSwitch.IsOn = AppSettings.RememberPenColor;
        SampleRateCombo.SelectedIndex = AppSettings.SampleRate switch
        {
            AnnotationSampleRate.High => 0,
            AnnotationSampleRate.Low => 2,
            _ => 1
        };
        MultiTouchSwitch.IsOn = AppSettings.MultiTouchDrawing;
        PalmRejectionCombo.SelectedIndex = AppSettings.PalmRejectionThreshold switch
        {
            <= 0 => 0,      // 关闭
            <= 38 => 1,     // 严格
            <= 55 => 2,     // 标准
            _ => 3          // 宽松
        };
        PenTaperSwitch.IsOn = AppSettings.PenTaperCorrection;
        SpeedEraserSwitch.IsOn = AppSettings.SpeedEraser;

        FunctionDomainXMinBox.Value = AppSettings.FunctionDomainXMin;
        FunctionDomainXMaxBox.Value = AppSettings.FunctionDomainXMax;
        FunctionDomainYMinBox.Value = AppSettings.FunctionDomainYMin;
        FunctionDomainYMaxBox.Value = AppSettings.FunctionDomainYMax;
        FunctionDomainError.Visibility = Visibility.Collapsed;

        _loadingAppearance = true;
        AnimationLevelCombo.SelectedIndex = AppSettings.AnimationLevel == AnimationLevel.None ? 1 : 0;
        _loadingAppearance = false;
        _loadingSettings = false;
    }

    /// <summary>「软件开机自启」：写入/移除 HKCU Run 项，失败时回读注册表实际状态。</summary>
    private void OnAutoStartToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        AppSettings.SetAutoStart(AutoStartSwitch.IsOn);
        bool actual = AppSettings.IsAutoStartEnabled();
        if (actual != AutoStartSwitch.IsOn)
        {
            _loadingSettings = true;
            AutoStartSwitch.IsOn = actual;
            _loadingSettings = false;
        }
    }

    /// <summary>动画级别下拉：写入设置后立即对后续动画生效。</summary>
    private void OnAnimationLevelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingAppearance) return;
        AppSettings.AnimationLevel = (AnimationLevelCombo.SelectedItem as ComboBoxItem)?.Tag as string == "None"
            ? AnimationLevel.None
            : AnimationLevel.Standard;
        AppSettings.Save();
    }

    /// <summary>允许拖动侧边栏：保存开关，在下次按下时生效。</summary>
    private void OnBarVerticalDragToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingAppearance) return;
        AppSettings.BarVerticalDragEnabled = BarVerticalDragSwitch.IsOn;
        AppSettings.Save();
    }

    /// <summary>窗口材质下拉：立即切换设置窗口与侧边栏面板的系统材质。</summary>
    private void OnWindowMaterialSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingAppearance) return;
        AppSettings.WindowMaterial = (WindowMaterialCombo.SelectedItem as ComboBoxItem)?.Tag as string == "Acrylic"
            ? WindowMaterialMode.Acrylic
            : WindowMaterialMode.Mica;
        AppSettings.Save();
    }

    /// <summary>侧边栏显示方式下拉：列表 / 手机启动器。</summary>
    private void OnSidebarDisplayChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSidebar) return;
        AppSettings.SidebarDisplay = (SidebarDisplayCombo.SelectedItem as ComboBoxItem)?.Tag as string == "PhoneLauncher"
            ? SidebarDisplayMode.PhoneLauncher
            : SidebarDisplayMode.List;
        AppSettings.Save();
        UpdateLauncherColumnsVisibility();
    }

    /// <summary>是否在屏幕两侧都显示侧边栏。</summary>
    private void OnSidebarBothSidesToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSidebar) return;
        AppSettings.SidebarBothSides = SidebarBothSidesSwitch.IsOn;
        AppSettings.Save();
    }

    /// <summary>是否同步两侧侧边栏的垂直位置。</summary>
    private void OnSidebarSyncVerticalToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSidebar) return;
        AppSettings.SidebarSyncVerticalPositions = SidebarSyncVerticalSwitch.IsOn;
        AppSettings.Save();
        AppSettings.NotifySidebarVerticalPositionChanged();
    }

    /// <summary>手机启动器每行图标数。</summary>
    private void OnLauncherColumnsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSidebar) return;
        AppSettings.SidebarLauncherColumns = LauncherColumnsCombo.SelectedIndex + 1;
        AppSettings.Save();
    }

    /// <summary>恢复默认菜单项。</summary>
    private void OnSidebarResetItemsClick(object sender, RoutedEventArgs e)
    {
        AppSettings.ResetSidebarMenuItems();
        AppSettings.Save();
        RebuildSidebarItemRows();
    }

    /// <summary>按当前设置初始化侧边栏页控件。</summary>
    private void LoadSidebarSettings()
    {
        _loadingSidebar = true;
        SidebarDisplayCombo.SelectedIndex = AppSettings.SidebarDisplay == SidebarDisplayMode.PhoneLauncher ? 1 : 0;
        SidebarBothSidesSwitch.IsOn = AppSettings.SidebarBothSides;
        SidebarSyncVerticalSwitch.IsOn = AppSettings.SidebarSyncVerticalPositions;
        LauncherColumnsCombo.SelectedIndex = Math.Clamp(AppSettings.SidebarLauncherColumns, 1, 6) - 1;
        _loadingSidebar = false;
        UpdateLauncherColumnsVisibility();
        RebuildSidebarItemRows();
    }

    /// <summary>「每行图标数」只对手机启动器样式有意义，列表模式下隐藏。</summary>
    private void UpdateLauncherColumnsVisibility()
    {
        if (LauncherColumnsCard is null) return;
        LauncherColumnsCard.Visibility = AppSettings.SidebarDisplay == SidebarDisplayMode.PhoneLauncher
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private const double SidebarItemRowHeight = 36;
    private const double SidebarItemRowGap = 2;

    // 拖动排序过程中的临时顺序与当前所在位置（null 表示未在拖动）
    private List<string>? _sidebarDragOrder;
    private int _sidebarDragIndex = -1;

    /// <summary>重建菜单项列表：拖拽手柄 + 图标 + 名称 + 重命名 / 删除。</summary>
    private void RebuildSidebarItemRows()
    {
        if (SidebarItemsPanel is null) return;
        SidebarItemsPanel.Children.Clear();
        _sidebarDragOrder = null;
        _sidebarDragIndex = -1;

        var ids = AppSettings.SidebarMenuItems.ToList();
        if (ids.Count == 0)
        {
            SidebarItemsPanel.Children.Add(new TextBlock
            {
                Text = "菜单中还没有功能，点击下方「添加新选项」从功能库中添加。",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            });
        }

        for (int i = 0; i < ids.Count; i++)
        {
            SidebarItemsPanel.Children.Add(BuildSidebarItemRow(ids[i], i));
        }
    }

    /// <summary>一行菜单项：左侧拖拽手柄，右侧重命名与删除图标。</summary>
    private Grid BuildSidebarItemRow(string id, int index)
    {
        var grid = new Grid { ColumnSpacing = 6, Height = SidebarItemRowHeight };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 拖拽手柄：按住并上下拖动即可调整顺序
        var handle = new Border
        {
            Width = 26,
            Background = TransparentBrush,
            Opacity = 0.6,
            Child = new FluentIcons.WinUI.SymbolIcon
            {
                IconVariant = FluentIcons.Common.IconVariant.Regular,
                Symbol = FluentIcons.Common.Symbol.ReOrderDotsVertical,
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        ToolTipService.SetToolTip(handle, "拖动调整顺序");
        handle.PointerPressed += (_, e) => BeginSidebarItemDrag(index, e);

        var icon = new FluentIcons.WinUI.SymbolIcon
        {
            IconVariant = FluentIcons.Common.IconVariant.Regular,
            Symbol = Enum.Parse<FluentIcons.Common.Symbol>(SidebarItemIds.GetIcon(id)),
            FontSize = 16,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(icon, 1);

        var title = new TextBlock
        {
            Text = AppSettings.GetSidebarMenuTitle(id),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(title, 2);

        var rename = CreateRowIconButton("Edit", "重命名", () => _ = RenameSidebarItemAsync(id));
        Grid.SetColumn(rename, 3);

        var remove = CreateRowIconButton(
            "Delete", "删除", () => RemoveSidebarItem(id),
            new SolidColorBrush(Color.FromArgb(0xFF, 0xC4, 0x2B, 0x1C)));
        Grid.SetColumn(remove, 4);

        grid.Children.Add(handle);
        grid.Children.Add(icon);
        grid.Children.Add(title);
        grid.Children.Add(rename);
        grid.Children.Add(remove);
        return grid;
    }

    /// <summary>行内只显示图标的操作按钮。</summary>
    private static Button CreateRowIconButton(string symbol, string tooltip, Action onClick, Brush? foreground = null)
    {
        var icon = new FluentIcons.WinUI.SymbolIcon
        {
            IconVariant = FluentIcons.Common.IconVariant.Regular,
            Symbol = Enum.Parse<FluentIcons.Common.Symbol>(symbol),
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (foreground is not null) icon.Foreground = foreground;

        var button = new Button
        {
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            Background = TransparentBrush,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
            Content = icon
        };
        ToolTipService.SetToolTip(button, tooltip);
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>按下拖拽手柄：记录起始顺序，并由列表容器捕获指针。</summary>
    private void BeginSidebarItemDrag(int index, PointerRoutedEventArgs e)
    {
        _sidebarDragOrder = AppSettings.SidebarMenuItems.ToList();
        _sidebarDragIndex = index;
        SidebarItemsPanel.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    /// <summary>拖动过程中按指针位置直接调换行，松手前就能看到结果。</summary>
    private void OnSidebarItemDragMoved(object sender, PointerRoutedEventArgs e)
    {
        var order = _sidebarDragOrder;
        if (order is null || _sidebarDragIndex < 0) return;
        double pitch = SidebarItemRowHeight + SidebarItemRowGap;
        double y = e.GetCurrentPoint(SidebarItemsPanel).Position.Y;
        int target = (int)Math.Round((y - SidebarItemRowHeight / 2) / pitch);
        target = Math.Clamp(target, 0, order.Count - 1);
        if (target == _sidebarDragIndex) return;

        int index = _sidebarDragIndex;
        var child = SidebarItemsPanel.Children[index];
        SidebarItemsPanel.Children.RemoveAt(index);
        SidebarItemsPanel.Children.Insert(target, child);

        string id = order[index];
        order.RemoveAt(index);
        order.Insert(target, id);
        _sidebarDragIndex = target;
    }

    /// <summary>松手：把拖动后的顺序写入设置。</summary>
    private void OnSidebarItemDragReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_sidebarDragOrder is null) return;
        var order = _sidebarDragOrder;
        _sidebarDragOrder = null;
        _sidebarDragIndex = -1;
        (sender as UIElement)?.ReleasePointerCapture(e.Pointer);

        AppSettings.SetSidebarMenuItems(order);
        AppSettings.Save();
        RebuildSidebarItemRows();
    }

    /// <summary>指针捕获丢失：放弃本次拖动并还原列表。</summary>
    private void OnSidebarItemDragCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_sidebarDragOrder is null) return;
        _sidebarDragOrder = null;
        _sidebarDragIndex = -1;
        RebuildSidebarItemRows();
    }

    /// <summary>删除菜单项（直接从列表移除，需要时再从功能库加回）。</summary>
    private void RemoveSidebarItem(string id)
    {
        var ids = AppSettings.SidebarMenuItems.Where(x => x != id).ToList();
        AppSettings.SetSidebarMenuItems(ids);
        AppSettings.Save();
        RebuildSidebarItemRows();
    }

    /// <summary>把菜单项添加到列表末尾。</summary>
    private void AddSidebarItem(string id)
    {
        if (AppSettings.SidebarMenuItems.Contains(id)) return;
        AppSettings.SetSidebarMenuItems(AppSettings.SidebarMenuItems.Append(id));
        AppSettings.Save();
        RebuildSidebarItemRows();
    }

    /// <summary>「添加新选项」：打开功能库对话框挑选功能。</summary>
    private async void OnSidebarAddItemClick(object sender, RoutedEventArgs e)
        => await ShowFeatureLibraryDialogAsync();

    /// <summary>功能库对话框：图标 + 标题 + 说明的卡片网格，选中后点「添加」加入菜单。</summary>
    private async Task ShowFeatureLibraryDialogAsync()
    {
        var available = SidebarItemIds.All.Where(x => !AppSettings.SidebarMenuItems.Contains(x)).ToList();
        if (available.Count == 0)
        {
            await new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "功能库",
                Content = "所有功能都已加入菜单。",
                CloseButtonText = "关闭"
            }.ShowAsync();
            return;
        }

        var normalStroke = new SolidColorBrush(AppTheme.IsDark
            ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x18, 0x00, 0x00, 0x00));

        const int columns = 3;
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int c = 0; c < columns; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (int r = 0; r < (available.Count + columns - 1) / columns; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        var cards = new List<(string Id, Button Card)>();
        for (int i = 0; i < available.Count; i++)
        {
            var card = CreateFeatureLibraryCard(available[i], normalStroke);
            cards.Add((available[i], card));
            Grid.SetColumn(card, i % columns);
            Grid.SetRow(card, i / columns);
            grid.Children.Add(card);
        }

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(new ScrollViewer
        {
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = grid
        });
        body.Children.Add(new TextBlock
        {
            Text = "选择要添加的功能，添加后会出现在菜单列表末尾。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7
        });

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "功能库",
            Content = body,
            PrimaryButtonText = "添加",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false
        };
        dialog.Resources["ContentDialogMaxWidth"] = 760d;

        string? selected = null;
        foreach (var (id, card) in cards)
        {
            card.Click += (_, _) =>
            {
                selected = id;
                foreach (var (otherId, other) in cards)
                {
                    other.BorderBrush = otherId == id ? AppTheme.AccentBrush : normalStroke;
                }
                dialog.IsPrimaryButtonEnabled = true;
            };
        }

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && selected is not null) AddSidebarItem(selected);
    }

    /// <summary>功能库中的一张功能卡片（图标 + 标题 + 说明）。</summary>
    private static Button CreateFeatureLibraryCard(string id, Brush stroke)
    {
        var content = new Grid { ColumnSpacing = 10 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = new FluentIcons.WinUI.SymbolIcon
        {
            IconVariant = FluentIcons.Common.IconVariant.Regular,
            Symbol = Enum.Parse<FluentIcons.Common.Symbol>(SidebarItemIds.GetIcon(id)),
            FontSize = 18,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0)
        };

        var texts = new StackPanel { Spacing = 2 };
        texts.Children.Add(new TextBlock
        {
            Text = SidebarItemIds.GetTitle(id),
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        texts.Children.Add(new TextBlock
        {
            Text = SidebarItemIds.GetDescription(id),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7
        });
        Grid.SetColumn(texts, 1);

        content.Children.Add(icon);
        content.Children.Add(texts);

        return new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = stroke,
            Background = new SolidColorBrush(Colors.Transparent),
            Content = content
        };
    }

    /// <summary>重命名菜单项（留空或选择「恢复默认」则清除自定义名称）。</summary>
    private async Task RenameSidebarItemAsync(string id)
    {
        var box = new TextBox
        {
            Text = AppSettings.GetSidebarMenuTitle(id),
            PlaceholderText = SidebarItemIds.GetTitle(id)
        };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "重命名菜单项",
            Content = box,
            PrimaryButtonText = "保存",
            SecondaryButtonText = "恢复默认",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary) AppSettings.SetSidebarMenuTitle(id, box.Text);
        else if (result == ContentDialogResult.Secondary) AppSettings.SetSidebarMenuTitle(id, null);
        else return;

        AppSettings.Save();
        RebuildSidebarItemRows();
    }

    private void OnInteractionModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings) return;
        AppSettings.InteractionMode = (InteractionModeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "Touch"
            ? AnnotationInteractionMode.Touch
            : AnnotationInteractionMode.Desktop;
        AppSettings.Save();
    }

    private void OnRememberPenColorToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        AppSettings.RememberPenColor = RememberPenColorSwitch.IsOn;
        AppSettings.Save();
    }

    /// <summary>批注菜单栏方向：纵向 / 横向，下次进入批注生效。</summary>
    private void OnToolbarOrientationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings) return;
        AppSettings.ToolbarOrientation = (ToolbarOrientationCombo.SelectedItem as ComboBoxItem)?.Tag as string == "Horizontal"
            ? AnnotationToolbarOrientation.Horizontal
            : AnnotationToolbarOrientation.Vertical;
        AppSettings.Save();
    }

    private void OnSampleRateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings) return;
        AppSettings.SampleRate = ((SampleRateCombo.SelectedItem as ComboBoxItem)?.Tag as string) switch
        {
            "High" => AnnotationSampleRate.High,
            "Low" => AnnotationSampleRate.Low,
            _ => AnnotationSampleRate.Default
        };
        AppSettings.Save();
    }

    private void OnMultiTouchToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        AppSettings.MultiTouchDrawing = MultiTouchSwitch.IsOn;
        AppSettings.Save();
    }

    private void OnPalmRejectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings) return;
        AppSettings.PalmRejectionThreshold = ((PalmRejectionCombo.SelectedItem as ComboBoxItem)?.Tag as string) switch
        {
            "0" => 0,
            "35" => 35,
            "65" => 65,
            _ => 45
        };
        AppSettings.Save();
    }

    private void OnPenTaperToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        AppSettings.PenTaperCorrection = PenTaperSwitch.IsOn;
        AppSettings.Save();
    }

    private void OnSpeedEraserToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        AppSettings.SpeedEraser = SpeedEraserSwitch.IsOn;
        AppSettings.Save();
    }

    /// <summary>函数定义域允许的绝对值上限：超出 [-1000, +1000] 的输入会报警并回退到边界值。</summary>
    private const double FunctionDomainLimit = 1000;

    /// <summary>回写 NumberBox 时置位，避免再次触发校验。</summary>
    private bool _syncingDomainBoxes;

    /// <summary>函数定义域（轻白板）：校验范围与大小关系后写入配置，函数绘制取样直接读取。</summary>
    private void OnFunctionDomainChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loadingSettings || _syncingDomainBoxes) return;

        double xMin = FunctionDomainXMinBox.Value;
        double xMax = FunctionDomainXMaxBox.Value;
        double yMin = FunctionDomainYMinBox.Value;
        double yMax = FunctionDomainYMaxBox.Value;

        if (double.IsNaN(xMin) || double.IsNaN(xMax) || double.IsNaN(yMin) || double.IsNaN(yMax))
        {
            ShowFunctionDomainError("定义域需要填写数字，留空无效。");
            return;
        }

        // 越界报警：先把输入框回退到最近的边界值，避免非法值进入配置
        if (IsDomainOutOfRange(xMin) || IsDomainOutOfRange(xMax)
            || IsDomainOutOfRange(yMin) || IsDomainOutOfRange(yMax))
        {
            ShowFunctionDomainError("定义域不能超过 [-1000, +1000]，已回退到边界值。");
            _syncingDomainBoxes = true;
            FunctionDomainXMinBox.Value = Math.Clamp(xMin, -FunctionDomainLimit, FunctionDomainLimit);
            FunctionDomainXMaxBox.Value = Math.Clamp(xMax, -FunctionDomainLimit, FunctionDomainLimit);
            FunctionDomainYMinBox.Value = Math.Clamp(yMin, -FunctionDomainLimit, FunctionDomainLimit);
            FunctionDomainYMaxBox.Value = Math.Clamp(yMax, -FunctionDomainLimit, FunctionDomainLimit);
            _syncingDomainBoxes = false;
            xMin = FunctionDomainXMinBox.Value;
            xMax = FunctionDomainXMaxBox.Value;
            yMin = FunctionDomainYMinBox.Value;
            yMax = FunctionDomainYMaxBox.Value;
        }

        if (xMin >= xMax || yMin >= yMax)
        {
            ShowFunctionDomainError("定义域的最小值需要小于最大值。");
            return;
        }

        FunctionDomainError.Visibility = Visibility.Collapsed;
        AppSettings.FunctionDomainXMin = xMin;
        AppSettings.FunctionDomainXMax = xMax;
        AppSettings.FunctionDomainYMin = yMin;
        AppSettings.FunctionDomainYMax = yMax;
        AppSettings.Save();
    }

    private static bool IsDomainOutOfRange(double value)
        => value < -FunctionDomainLimit || value > FunctionDomainLimit;

    private void ShowFunctionDomainError(string message)
    {
        FunctionDomainError.Text = message;
        FunctionDomainError.Visibility = Visibility.Visible;
    }

    /// <summary>按当前设置初始化外观页的主题控件。</summary>
    private void LoadAppearanceSettings()
    {
        _loadingAppearance = true;
        ThemeModeCombo.SelectedIndex = AppSettings.ThemeMode switch
        {
            AppThemeMode.Light => 1,
            AppThemeMode.Dark => 2,
            _ => 0
        };
        AccentSourceCombo.SelectedIndex = AppSettings.AccentSource == AccentSourceMode.Custom ? 1 : 0;
        CustomAccentRow.Visibility = AppSettings.AccentSource == AccentSourceMode.Custom
            ? Visibility.Visible
            : Visibility.Collapsed;
        BarVerticalDragSwitch.IsOn = AppSettings.BarVerticalDragEnabled;
        WindowMaterialCombo.SelectedIndex = AppSettings.WindowMaterial == WindowMaterialMode.Acrylic ? 1 : 0;
        _loadingAppearance = false;
        UpdateAccentVisuals();
    }

    /// <summary>刷新强调色预览色块与十六进制文本。</summary>
    private void UpdateAccentVisuals()
    {
        if (AccentSwatch is null) return;
        var color = AppTheme.AccentColor;
        AccentSwatch.Background = new SolidColorBrush(color);
        AccentHexText.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    /// <summary>应用主题下拉：跟随系统 / 明亮 / 黑暗，立即生效并持久化。</summary>
    private void OnThemeModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingAppearance) return;
        AppTheme.SetMode(ThemeModeCombo.SelectedIndex switch
        {
            1 => AppThemeMode.Light,
            2 => AppThemeMode.Dark,
            _ => AppThemeMode.System
        });
    }

    /// <summary>主题色来源下拉：系统 / 自定义；自定义时展开强调色参数。</summary>
    private void OnAccentSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingAppearance) return;
        var source = AccentSourceCombo.SelectedIndex == 1
            ? AccentSourceMode.Custom
            : AccentSourceMode.System;
        CustomAccentRow.Visibility = source == AccentSourceMode.Custom
            ? Visibility.Visible
            : Visibility.Collapsed;
        AppTheme.SetAccentSource(source);
    }

    /// <summary>强调色按钮：弹出由代码创建的圆环选色器（XAML 内联 Flyout/ColorPicker 会让编译器静默崩溃）。</summary>
    private void OnAccentColorClick(object sender, RoutedEventArgs e)
    {
        EnsureAccentPicker();
        _accentPicker!.Color = AppTheme.CustomAccent;
        _accentFlyout!.ShowAt(AccentColorButton);
        // 模板首次应用后才吃 ColorSpectrumShape，打开后再赋一次确保是圆环
        DispatcherQueue.TryEnqueue(() => _accentPicker!.ColorSpectrumShape = ColorSpectrumShape.Ring);
    }

    /// <summary>按需创建强调色选色器与承载它的 Flyout。</summary>
    private void EnsureAccentPicker()
    {
        if (_accentFlyout is not null) return;

        _accentPicker = new ColorPicker
        {
            Width = 384,
            Height = 384,
            MinWidth = 0,
            MinHeight = 0,
            IsAlphaEnabled = false,
            IsColorChannelTextInputVisible = false,
            IsColorPreviewVisible = false,
            IsColorSliderVisible = false,
            IsHexInputVisible = false,
            IsMoreButtonVisible = false,
            ColorSpectrumShape = ColorSpectrumShape.Ring,
            RequestedTheme = AppTheme.CurrentElementTheme
        };
        _accentPicker.ColorChanged += OnAccentColorChanged;

        _accentFlyout = new Flyout
        {
            Placement = FlyoutPlacementMode.Bottom,
            Content = new Viewbox { Width = 220, Height = 220, Child = _accentPicker }
        };
    }

    /// <summary>选色器颜色变化：写入统一主题服务并持久化。</summary>
    private void OnAccentColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_loadingAppearance) return;
        AppTheme.SetCustomAccent(args.NewColor);
        UpdateAccentVisuals();
    }

    private async void OnCrashBehaviorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings) return;

        var behavior = ((CrashBehaviorCombo.SelectedItem as ComboBoxItem)?.Tag as string) switch
        {
            "SilentExit" => CrashBehavior.SilentExit,
            "SilentRestart" => CrashBehavior.SilentRestart,
            "Ignore" => CrashBehavior.Ignore,
            _ => CrashBehavior.ShowError
        };

        if (behavior == CrashBehavior.Ignore)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                RequestedTheme = AppTheme.CurrentElementTheme,
                Title = "确认选择「不处理」？",
                PrimaryButtonText = "确认选择",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                Content = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = "选择后，应用发生任何错误时都不会提示、也不会退出，错误将被完全忽略。"
                        + "\n\n此选项风险性极高：应用可能在已损坏的状态下继续运行，导致功能异常、数据错误或其他无法预料的行为，且不会有任何反馈，问题将难以排查。"
                        + "\n\n确定要这样处理错误吗？"
                }
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                // 取消：还原为当前生效的处理方式
                LoadCrashBehavior();
                return;
            }
        }

        AppSettings.CrashBehavior = behavior;
        AppSettings.Save();
    }

    /// <summary>主动抛出未处理异常，验证崩溃处理方式是否按预期生效。</summary>
    private void OnThrowTestErrorClick(object sender, RoutedEventArgs e)
    {
        var message = CrashTestInput.Text.Trim();
        if (message.Length == 0) message = "这是一条主动抛出的测试错误。";
        throw new InvalidOperationException(message);
    }

    // ── 配置与存储 ──

    /// <summary>按类型统计占用：程序文件、备份、批注记忆、白板空间、插件、行动脚本、其他。</summary>
    private async Task RefreshStorageUsageAsync()
    {
        string dataDir = AppPaths.DataDir;
        string programDir = AppPaths.Root;

        var result = await Task.Run(() =>
        {
            // 程序文件：根目录（启动器所在目录）除 data 之外的全部文件
            long program = DirectorySize(programDir, dataDir);

            long backup = DirectorySize(AppPaths.BackupDir);
            long annotation = DirectorySize(AppPaths.AnnotationMemoriesDir);
            long whiteboard = DirectorySize(AppPaths.WhiteboardSpacesDir);
            long plugins = DirectorySize(AppPaths.PluginsDir);
            long actions = DirectorySize(AppPaths.ActionsDir);

            // 其他：整个 data 目录扣掉上面已经单独统计过的部分
            long dataTotal = DirectorySize(dataDir);
            long other = Math.Max(0, dataTotal - backup - annotation - whiteboard - plugins - actions);

            var files = new List<(string Name, long Size)>();
            try
            {
                foreach (var file in new DirectoryInfo(dataDir).EnumerateFiles())
                    files.Add((file.Name, file.Length));
            }
            catch
            {
                // data 目录不存在或不可读时忽略
            }

            return (program, backup, annotation, whiteboard, plugins, actions, other, files);
        });

        StorageTotalText.Text = FormatSize(result.program + result.backup + result.annotation
            + result.whiteboard + result.plugins + result.actions + result.other);
        _storageParts =
        [
            ("程序文件", result.program),
            ("备份", result.backup),
            ("批注记忆（.chlr）", result.annotation),
            ("白板空间（.cws）", result.whiteboard),
            ("插件", result.plugins),
            ("行动脚本", result.actions),
            ("其他", result.other)
        ];
        BuildStorageRing();
        BuildStorageLegend();

        StorageFilesText.Text = result.files.Count == 0
            ? "data 目录为空。"
            : "data 目录文件：" + string.Join("，", result.files.Select(f => $"{f.Name}（{FormatSize(f.Size)}）"));
    }

    /// <summary>递归统计目录大小；excludeDirs 中的目录会跳过。</summary>
    private static long DirectorySize(string path, params string[] excludeDirs)
    {
        if (!Directory.Exists(path)) return 0;
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly))
            {
                total += FileSize(file);
            }

            foreach (var dir in Directory.EnumerateDirectories(path))
            {
                if (excludeDirs.Any(exclude => IsSamePath(dir, exclude))) continue;
                total += DirectorySize(dir);
            }
        }
        catch
        {
            // 目录遍历失败时返回已累计的部分
        }
        return total;
    }

    /// <summary>单个文件的字节数，读不到时按 0 计。</summary>
    private static long FileSize(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch
        {
            return 0;
        }
    }

    private static bool IsSamePath(string a, string b) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>把字节数格式化为易读单位。</summary>
    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    /// <summary>环状图配色：首段用应用强调色，其余按序向对比色混合出不同深浅，保证七类可区分。</summary>
    private static Color RingColor(int index)
    {
        if (index <= 0) return AppTheme.AccentColor;
        var toward = AppTheme.IsDark ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFF, 0x00, 0x00, 0x00);
        double amount = index switch
        {
            1 => 0.22,
            2 => 0.36,
            3 => 0.50,
            4 => 0.63,
            5 => 0.75,
            _ => 0.87
        };
        return BlendColor(AppTheme.AccentColor, toward, amount);
    }

    private static Color BlendColor(Color from, Color to, double amount)
    {
        static byte Mix(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);
        return Color.FromArgb(0xFF, Mix(from.R, to.R, amount), Mix(from.G, to.G, amount), Mix(from.B, to.B, amount));
    }

    /// <summary>绘制占用环状图：每类数据一段圆弧，类与类之间留 2° 缝隙。</summary>
    private void BuildStorageRing()
    {
        StorageRingCanvas.Children.Clear();
        const double size = 180, thickness = 16;
        double radius = (size - thickness) / 2 - 4;
        var center = new Point(size / 2, size / 2);

        // 背景轨道
        var track = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = radius * 2,
            Height = radius * 2,
            StrokeThickness = thickness,
            Stroke = new SolidColorBrush(Color.FromArgb(
                AppTheme.IsDark ? (byte)0x1F : (byte)0x14, 0x00, 0x00, 0x00))
        };
        Canvas.SetLeft(track, center.X - radius);
        Canvas.SetTop(track, center.Y - radius);
        StorageRingCanvas.Children.Add(track);

        long total = _storageParts.Sum(p => p.Size);
        if (total <= 0) return;

        int visibleParts = _storageParts.Count(p => p.Size > 0);
        double start = 0;
        for (int i = 0; i < _storageParts.Count; i++)
        {
            var part = _storageParts[i];
            if (part.Size <= 0) continue;

            double sweep = part.Size / (double)total * 360.0;
            var color = RingColor(i);
            if (visibleParts == 1)
            {
                // 单类独占：整圈用 Ellipse，避免 360° 圆弧起点终点重合退化
                var ring = new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = radius * 2,
                    Height = radius * 2,
                    StrokeThickness = thickness,
                    Stroke = new SolidColorBrush(color)
                };
                Canvas.SetLeft(ring, center.X - radius);
                Canvas.SetTop(ring, center.Y - radius);
                StorageRingCanvas.Children.Add(ring);
                break;
            }

            StorageRingCanvas.Children.Add(
                CreateArc(center, radius, start, Math.Max(sweep - 2, 0.5), color, thickness));
            start += sweep;
        }
    }

    /// <summary>生成一段圆弧（0° 在 12 点方向，顺时针）。</summary>
    private static PathShape CreateArc(
        Point center, double radius, double startDeg, double sweepDeg, Color color, double thickness)
    {
        double startRad = (startDeg - 90) * Math.PI / 180;
        double endRad = (startDeg + sweepDeg - 90) * Math.PI / 180;
        var figure = new PathFigure
        {
            StartPoint = new Point(
                center.X + radius * Math.Cos(startRad),
                center.Y + radius * Math.Sin(startRad))
        };
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(
                center.X + radius * Math.Cos(endRad),
                center.Y + radius * Math.Sin(endRad)),
            Size = new Size(radius, radius),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = sweepDeg > 180
        });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return new PathShape
        {
            Data = geometry,
            Stroke = new SolidColorBrush(color),
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Flat,
            StrokeEndLineCap = PenLineCap.Flat
        };
    }

    /// <summary>环状图右侧图例：色点 + 名称 + 占用大小。</summary>
    private void BuildStorageLegend()
    {
        StorageLegend.Children.Clear();
        for (int i = 0; i < _storageParts.Count; i++)
        {
            var part = _storageParts[i];
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(5),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(RingColor(i))
            };
            var label = new TextBlock
            {
                Text = part.Label,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center
            };
            var size = new TextBlock
            {
                Text = FormatSize(part.Size),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(AppTheme.IsDark
                    ? Color.FromArgb(0xFF, 0xB3, 0xB3, 0xB3)
                    : Color.FromArgb(0xFF, 0x60, 0x60, 0x60))
            };

            Grid.SetColumn(label, 1);
            Grid.SetColumn(size, 2);
            row.Children.Add(dot);
            row.Children.Add(label);
            row.Children.Add(size);
            StorageLegend.Children.Add(row);
        }
    }

    /// <summary>周期备份开关。</summary>
    private void OnAutoBackupToggled(object sender, RoutedEventArgs e)
    {
        AppSettings.AutoBackupEnabled = AutoBackupSwitch.IsOn;
        AppSettings.Save();
        UpdateBackupInputsEnabled();
    }

    /// <summary>自动备份间隔（天）变化。</summary>
    private void OnBackupIntervalChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (double.IsNaN(args.NewValue)) return;
        AppSettings.AutoBackupIntervalDays = (int)Math.Clamp(args.NewValue, 1, 365);
        AppSettings.Save();
    }

    /// <summary>自动备份保留上限（份）变化。</summary>
    private void OnBackupKeepChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (double.IsNaN(args.NewValue)) return;
        AppSettings.AutoBackupKeepCount = (int)Math.Clamp(args.NewValue, 0, 100);
        AppSettings.Save();
    }

    /// <summary>立即创建一份手动备份 ZIP。</summary>
    private async void OnBackupNowClick(object sender, RoutedEventArgs e)
    {
        bool ok = BackupService.Create(manual: true);
        UpdateLastBackupText();
        await ShowMessageAsync(
            ok ? "备份完成" : "备份失败",
            ok ? $"备份包已保存到：\n{AppPaths.BackupDir}" : "详情见日志。");
    }

    /// <summary>恢复模式入口：关闭主程序，并让根目录启动器打开恢复菜单。</summary>
    private void OnRestartRecoveryClick(object sender, RoutedEventArgs e) => App.RestartToRecovery();

    /// <summary>载入备份页设置。</summary>
    private void LoadBackupSettings()
    {
        AutoBackupSwitch.IsOn = AppSettings.AutoBackupEnabled;
        BackupIntervalBox.Value = AppSettings.AutoBackupIntervalDays;
        BackupKeepBox.Value = AppSettings.AutoBackupKeepCount;
        UpdateBackupInputsEnabled();
        UpdateLastBackupText();
    }

    /// <summary>关闭周期备份时灰掉间隔与保留上限。</summary>
    private void UpdateBackupInputsEnabled()
    {
        bool on = AutoBackupSwitch.IsOn;
        BackupIntervalBox.IsEnabled = on;
        BackupKeepBox.IsEnabled = on;
    }

    private void UpdateLastBackupText() =>
        LastBackupText.Text = AppSettings.LastBackupTime is { } time
            ? time.ToString("yyyy-MM-dd HH:mm")
            : "尚无备份";

    /// <summary>通用消息对话框。</summary>
    private async Task ShowMessageAsync(string title, string content)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = AppTheme.CurrentElementTheme,
            Title = title,
            CloseButtonText = "好",
            Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = content }
        };
        await dialog.ShowAsync();
    }

    /// <summary>连续点击关于页版本号 7 次：首次解锁「测试与调试」，已解锁但被关闭时重新启用。</summary>
    private async void OnAboutVersionTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (AppSettings.DebugUnlocked && AppSettings.DebugEnabled) return;

        var now = DateTime.UtcNow;
        _versionTapCount = (now - _lastVersionTap).TotalSeconds <= 1.5 ? _versionTapCount + 1 : 1;
        _lastVersionTap = now;
        if (_versionTapCount < 7) return;
        _versionTapCount = 0;

        // 已解锁但被关闭：直接重新启用，无需再次确认风险
        if (AppSettings.DebugUnlocked)
        {
            AppSettings.DebugEnabled = true;
            AppSettings.Save();
            DebugEnabledSwitch.IsOn = true;
            NavDebug.Visibility = Visibility.Visible;
            await ShowMessageAsync("已重新启用", "「测试与调试」已恢复显示。");
            return;
        }

        var input = new TextBox
        {
            Width = 320,
            PlaceholderText = "我已知晓其风险",
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "「测试与调试」包含会导致应用主动崩溃、允许重复启动等高风险操作，仅用于开发与排障。"
                + "\n\n如确认继续，请在下方输入「我已知晓其风险」。"
        });
        content.Children.Add(input);

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = AppTheme.CurrentElementTheme,
            Title = "解锁测试与调试？",
            PrimaryButtonText = "解锁",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            Content = content
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        if (input.Text.Trim() != "我已知晓其风险")
        {
            await ShowMessageAsync("输入不正确", "需要完整输入「我已知晓其风险」才能解锁。");
            return;
        }

        AppSettings.DebugUnlocked = true;
        AppSettings.Save();
        NavDebug.Visibility = Visibility.Visible;
        await ShowMessageAsync("已解锁", "「测试与调试」已添加到侧边栏最下方。");
    }

    private void OnNavExitClick(object sender, RoutedEventArgs e)
    {
        // 结束整个 ClassDock 进程（含白条、面板等所有窗口）
        Environment.Exit(0);
    }

    // ── 主页 ──

    /// <summary>项目仓库地址（主页 STAR 按钮与关于页共用同一地址）。</summary>
    private const string RepositoryUrl = "https://github.com/XingmoStudio/ClassDock";

    /// <summary>主页 Banner 的在线图源（返回图片流，比例不固定）。</summary>
    private const string SpotlightUrl = "https://api.qzink.me/spotlight?orientation=landscape";

    /// <summary>Banner 诊断日志：追加写入 data\logs\homebanner.log。</summary>
    private static readonly string HomeBannerLogPath = Path.Combine(AppPaths.LogsDir, "homebanner.log");

    private bool _homeBannerRequested;   // Banner 只请求一次

    private static void LogHomeBanner(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(HomeBannerLogPath)!);
            File.AppendAllText(HomeBannerLogPath,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // 日志写入失败不影响界面
        }
    }

    /// <summary>填充问候语、版本行与复选框状态。</summary>
    private void LoadHomeSettings()
    {
        _homeGreeting = $"你好，{Environment.UserName}";
        // 占位块始终是完整文本，保证打字过程不改变布局尺寸
        HomeGreetingMeasure.Text = _homeGreeting;
        HomeGreetingText.Text = _homeGreeting;
        HomeVersionText.Text = $"欢迎使用 {AppInfo.Version} 版本";

        _loadingSettings = true;
        HomeDefaultPageCheck.IsChecked = AppSettings.OpenHomeByDefault;
        _loadingSettings = false;

        if (HomePage.Visibility == Visibility.Visible) StartGreetingTyping();
    }

    /// <summary>进入主页时播放打字机：先停掉上一次，避免重复进入叠加计时器。</summary>
    private void StartGreetingTyping()
    {
        _greetingTimer.Stop();
        if (string.IsNullOrEmpty(_homeGreeting)) return;

        if (AppSettings.AnimationLevel == AnimationLevel.None)
        {
            HomeGreetingText.Text = _homeGreeting;
            return;
        }

        _greetingIndex = 0;
        HomeGreetingText.Text = string.Empty;
        _greetingTimer.Interval = TimeSpan.FromMilliseconds(40);
        _greetingTimer.Start();
    }

    /// <summary>停止打字机；离开主页或窗口关闭时调用，避免对已隐藏的页面继续回调。</summary>
    private void StopGreetingTyping() => _greetingTimer.Stop();

    private void OnGreetingTick(object? sender, object e)
    {
        if (_greetingIndex >= _homeGreeting.Length)
        {
            _greetingTimer.Stop();
            return;
        }

        _greetingIndex++;
        HomeGreetingText.Text = _homeGreeting[.._greetingIndex];
        if (_greetingIndex >= _homeGreeting.Length) _greetingTimer.Stop();
    }

    /// <summary>Banner 底部渐变：从透明过渡到当前主题的页面底色，避免硬边。</summary>
    private void UpdateHomeBannerFade()
    {
        // 直接从根元素的主题底色取色，深浅主题切换后重新生成
        var pageColor = (Root.Background as SolidColorBrush)?.Color ?? Colors.Transparent;
        var gradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        gradient.GradientStops.Add(new GradientStop { Offset = 0, Color = Colors.Transparent });
        gradient.GradientStops.Add(new GradientStop { Offset = 1, Color = pageColor });
        HomeBannerFade.Fill = gradient;
    }

    /// <summary>首次进入主页时异步拉取 Banner；失败时保留下层本地 Assets/Banner.png。</summary>
    private void EnsureHomeBannerLoaded()
    {
        if (_homeBannerRequested)
        {
            LogHomeBanner("enter home: banner request already made, skip");
            return;
        }

        _homeBannerRequested = true;
        LogHomeBanner($"enter home: start banner request, url={SpotlightUrl}");
        _ = LoadHomeBannerAsync();
    }

    /// <summary>在线 Banner：先取响应头记录状态，正文给 60 秒预算（该 CDN 下完 2MB 实测 13~27 秒），失败保留本地回退图。</summary>
    private async Task LoadHomeBannerAsync()
    {
        int statusCode = 0;
        string? mediaType = null;
        Uri? finalUri = null;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            LogHomeBanner("request: sending GET");
            var started = Stopwatch.StartNew();
            using var response = await client.GetAsync(
                SpotlightUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token);

            // 记录取证信息：API 会 302 到 res.public.onecdn.static.microsoft，且图片常被标成 text/plain
            statusCode = (int)response.StatusCode;
            finalUri = response.RequestMessage?.RequestUri;
            mediaType = response.Content.Headers.ContentType?.MediaType;
            LogHomeBanner($"response: status={statusCode} mime={mediaType ?? "(none)"} " +
                          $"contentLength={response.Content.Headers.ContentLength} finalUri={finalUri} " +
                          $"headersIn={started.ElapsedMilliseconds}ms");
            response.EnsureSuccessStatusCode();

            var bytes = await response.Content.ReadAsByteArrayAsync(cts.Token);
            LogHomeBanner($"body: {bytes.Length} bytes in {started.ElapsedMilliseconds}ms");
            using var memory = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(memory.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            memory.Seek(0);

            // 只有真正解码成功才替换；非图片数据会在这里抛异常并走回退
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(memory);
            LogHomeBanner($"decode: OK, size={bitmap.PixelWidth}x{bitmap.PixelHeight}, total={started.ElapsedMilliseconds}ms");
            HomeBannerRemote.Source = bitmap;
            LogHomeBanner($"assign: HomeBannerRemote.Source set, opacity={HomeBannerRemote.Opacity}, " +
                          $"actual={HomeBannerRemote.ActualWidth}x{HomeBannerRemote.ActualHeight}");

            // BitmapImage 已在本方法内解码完成，直接触发淡入；不依赖 ImageOpened（该事件可能不触发）
            BeginHomeBannerFade();
        }
        catch (Exception ex)
        {
            // 网络异常 / 超时 / 非图片：保留下层本地回退图，并把失败原因写进日志
            LogHomeBanner($"FAILED: status={statusCode} mime={mediaType ?? "(none)"} uri={finalUri}{Environment.NewLine}{ex}");
        }
    }

    /// <summary>本地回退图加载完成：确认它自己是否真的能显示。</summary>
    private void OnHomeBannerFallbackOpened(object sender, RoutedEventArgs e)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "Assets", "Banner.png");
        LogHomeBanner($"fallback: ImageOpened, actual={HomeBannerFallback.ActualWidth}x{HomeBannerFallback.ActualHeight}, " +
                      $"fileExists={File.Exists(file)}");
    }

    private void OnHomeBannerFallbackFailed(object sender, ExceptionRoutedEventArgs e)
    {
        LogHomeBanner($"fallback: ImageFailed, error={e.ErrorMessage}");
    }

    /// <summary>Banner 区域布局尺寸：用于判断“图没显示”是否属于布局/被遮挡问题。</summary>
    private void OnHomeBannerHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        LogHomeBanner($"layout: host={e.NewSize.Width}x{e.NewSize.Height}, " +
                      $"fallback={HomeBannerFallback.ActualWidth}x{HomeBannerFallback.ActualHeight}, " +
                      $"remote={HomeBannerRemote.ActualWidth}x{HomeBannerRemote.ActualHeight}, " +
                      $"homeVisible={HomePage.Visibility}");
    }

    /// <summary>在线 Banner 解码完成后淡入，覆盖本地回退图（以解码完成为准，ImageOpened 仅作补充）。</summary>
    private void OnHomeBannerImageOpened(object sender, RoutedEventArgs e)
    {
        LogHomeBanner("remote: ImageOpened");
        BeginHomeBannerFade();
    }

    private void OnHomeBannerRemoteFailed(object sender, ExceptionRoutedEventArgs e)
    {
        LogHomeBanner($"remote: ImageFailed, error={e.ErrorMessage}");
    }

    private bool _homeBannerFaded;

    /// <summary>淡入只执行一次；动画级别为「无」时直接显示。</summary>
    private void BeginHomeBannerFade()
    {
        if (_homeBannerFaded) return;

        var image = HomeBannerRemote;
        LogHomeBanner($"fade begin: opacityBefore={image.Opacity}, " +
                      $"actual={image.ActualWidth}x{image.ActualHeight}, animLevel={AppSettings.AnimationLevel}");

        if (AppSettings.AnimationLevel == AnimationLevel.None)
        {
            _homeBannerFaded = true;
            image.Opacity = 1;
            LogHomeBanner("fade: instant (animation disabled)");
            return;
        }

        var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = image.Opacity,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(450),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase
            {
                EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut
            }
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, image);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, "Opacity");

        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Completed += (_, _) =>
        {
            image.Opacity = 1;
            LogHomeBanner("fade: completed, opacity=1");
        };

        try
        {
            _homeBannerFaded = true;
            storyboard.Begin();
            LogHomeBanner("fade: storyboard started");
        }
        catch (Exception ex)
        {
            image.Opacity = 1;
            LogHomeBanner($"fade: storyboard FAILED, forced opacity=1: {ex.Message}");
        }
    }

    /// <summary>STAR 按钮：交给系统默认浏览器打开仓库地址，不在应用内嵌网页。</summary>
    private async void OnHomeStarClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(RepositoryUrl));
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("无法打开浏览器", ex.Message);
        }
    }

    /// <summary>功能卡：整卡点击跳到对应设置页，并同步侧边栏选中态。</summary>
    private void OnHomeFeatureCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag }) NavigateToPage(tag);
    }

    /// <summary>推荐设置条目：整行点击跳到对应设置页。</summary>
    private void OnHomeSettingRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag }) NavigateToPage(tag);
    }

    /// <summary>推荐设置每次打开窗口随机抽取三条展示，其余收起。</summary>
    private void ShuffleRecommendedSettings()
    {
        var buttons = HomeRecommendedList.Children.OfType<Button>().ToList();
        if (buttons.Count <= 3) return;

        foreach (var button in buttons) button.Visibility = Visibility.Visible;
        foreach (var button in buttons.OrderBy(_ => Random.Shared.Next()).Skip(3))
        {
            button.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>「当前版本的功能」同样随机抽取三张卡片，并重排到第一行的三列。</summary>
    private void ShuffleHomeFeatureCards()
    {
        var cards = HomeFeatureCardGrid.Children.OfType<Button>().ToList();
        if (cards.Count <= 3) return;

        var chosen = cards.OrderBy(_ => Random.Shared.Next()).Take(3).ToList();
        foreach (var card in cards)
        {
            bool visible = chosen.Contains(card);
            card.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) continue;

            int column = chosen.IndexOf(card);
            Grid.SetRow(card, 0);
            Grid.SetColumn(card, column);
        }
    }

    /// <summary>按导航 Tag 跳转：优先命中二级项，展开所在分组并同步左侧选中态。</summary>
    private void NavigateToPage(string tag)
    {
        var items = EnumerateNavItems(NavView.MenuItems);
        var target = items.FirstOrDefault(item => item.Tag as string == tag && item.MenuItems.Count == 0)
                     ?? items.FirstOrDefault(item => item.Tag as string == tag);

        ShowPage(tag);
        if (target is null) return;

        if (target.Parent is NavigationViewItem parent) parent.IsExpanded = true;
        NavView.SelectedItem = target;
    }

    /// <summary>“打开设置时默认打开此页”：持久化到 settings.json，下次打开设置窗口时生效。</summary>
    private void OnHomeDefaultPageChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        AppSettings.OpenHomeByDefault = HomeDefaultPageCheck.IsChecked == true;
        AppSettings.Save();
    }

    // ── 第三方库滑出面板 ──

    private bool _librariesOpen;        // 面板是否正在显示

    /// <summary>点击侧边栏“第三方库”：滑出面板。</summary>
    private void OnLibrariesClick(object sender, RoutedEventArgs e)
    {
        if (_librariesOpen) return;
        _librariesOpen = true;

        LibrariesPanel.Visibility = Visibility.Visible;
        LibrariesBackdrop.Visibility = Visibility.Visible;

        AnimatePanelX(from: 320, to: 0, ms: 220, completed: null);
    }

    /// <summary>点击面板右上角关闭或遮罩：收起面板。</summary>
    private void CloseLibrariesPanel()
    {
        if (!_librariesOpen) return;
        _librariesOpen = false;

        AnimatePanelX(from: 0, to: 320, ms: 200, completed: () =>
        {
            LibrariesPanel.Visibility = Visibility.Collapsed;
            LibrariesBackdrop.Visibility = Visibility.Collapsed;
        });
    }

    /// <summary>第三方库面板水平位移动画（收起时 EaseIn、展开时 EaseOut）。</summary>
    private void AnimatePanelX(double from, double to, double ms, Action? completed)
    {
        if (AppSettings.AnimationLevel == AnimationLevel.None)
        {
            LibrariesPanelTransform.X = to;
            completed?.Invoke();
            return;
        }

        var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromMilliseconds(ms),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase
            {
                EasingMode = to > from
                    ? Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn
                    : Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut
            }
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, LibrariesPanelTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "X");

        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        sb.Children.Add(anim);
        if (completed is not null)
        {
            sb.Completed += (_, _) => completed();
        }
        sb.Begin();
    }

    private void OnLibrariesCloseClick(object sender, RoutedEventArgs e) => CloseLibrariesPanel();

    private void OnLibrariesBackdropTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        => CloseLibrariesPanel();
}
