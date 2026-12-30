using System.Collections.ObjectModel;
using System.IO.Compression;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.UI;

namespace ClassDock;

/// <summary>恢复窗口里用户做出的启动选择。</summary>
public enum RecoveryLaunchMode
{
    /// <summary>正常启动主程序。</summary>
    Normal,
    /// <summary>带调试信息启动。</summary>
    Debug,
    /// <summary>空配置启动（重启自身并带 --blank-config）。</summary>
    BlankConfig,
    /// <summary>正常启动并打开日志查看器。</summary>
    OpenLogViewer
}

/// <summary>恢复窗口列表里的一条动作。</summary>
public sealed class RecoveryAction
{
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;
}

/// <summary>
/// 恢复模式主界面：全部使用 WinUI 3 官方默认控件（InfoBar / ListView / ContentDialog），
/// 只有启动、查看日志、还原、清理这几类动作，不加载侧边栏与托盘。
/// </summary>
public sealed partial class RecoveryWindow : Window
{
    private readonly Action<RecoveryLaunchMode, DebugStartupOptions?> _continueWith;
    private readonly ObservableCollection<RecoveryAction> _actions = new();
    private bool _continued;

    public RecoveryWindow(Action<RecoveryLaunchMode, DebugStartupOptions?> continueWith)
    {
        InitializeComponent();
        _continueWith = continueWith;

        App.ApplyWindowIcon(AppWindow);
        AppTheme.Apply(Root);
        Closed += OnClosed;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        ApplyTitleBarColors();

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        double scale = GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0) scale = 1;
        int width = (int)(640 * scale), height = (int)(660 * scale);
        AppWindow.Resize(new SizeInt32(width, height));
        var workArea = DisplayArea.Primary.WorkArea;
        AppWindow.Move(new PointInt32(
            workArea.X + (workArea.Width - width) / 2,
            workArea.Y + (workArea.Height - height) / 2));

        foreach (var action in BuildActions()) _actions.Add(action);
        ActionList.ItemsSource = _actions;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>标题栏透明、按键颜色跟随明暗主题，与其他窗口保持一致。</summary>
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
        tb.ButtonInactiveForegroundColor = dark ? Color.FromArgb(128, 255, 255, 255) : Color.FromArgb(128, 0, 0, 0);
        tb.ButtonHoverBackgroundColor = dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0);
        tb.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
        tb.ButtonPressedBackgroundColor = dark ? Color.FromArgb(51, 255, 255, 255) : Color.FromArgb(13, 0, 0, 0);
        tb.ButtonPressedForegroundColor = dark ? Colors.White : Colors.Black;
    }

    private static IReadOnlyList<RecoveryAction> BuildActions() => new[]
    {
        new RecoveryAction { Id = "normal", Title = "返回 ClassDock", Description = "按正常流程启动主程序" },
        new RecoveryAction { Id = "debug", Title = "调试模式启动", Description = "记录更详细的启动信息，便于排查问题" },
        new RecoveryAction { Id = "blank", Title = "空配置启动", Description = "把现有配置改名留档，按默认设置重新启动" },
        new RecoveryAction { Id = "logs", Title = "打开日志查看器", Description = "启动主程序，并顺带打开应用内的日志查看器" },
        new RecoveryAction { Id = "export", Title = "导出日志", Description = "把 logs 目录打包成 ZIP，保存到指定位置" },
        new RecoveryAction { Id = "restore", Title = "从备份还原", Description = "用备份包里的 Config.json 覆盖当前配置" },
        new RecoveryAction { Id = "clean", Title = "清理临时文件", Description = "删除日志与 *.tmp，不影响配置与备份" },
        new RecoveryAction { Id = "reset-settings", Title = "重置应用设置", Description = "配置恢复默认，备份与日志保留" },
        new RecoveryAction { Id = "reset-all", Title = "还原到初始安装状态", Description = "清空全部本地数据（配置、备份、日志），无法撤销" }
    };

    private async void OnActionItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not RecoveryAction action) return;

        switch (action.Id)
        {
            case "normal":
                Continue(RecoveryLaunchMode.Normal);
                break;
            case "debug":
                await StartDebugAsync();
                break;
            case "blank":
                Continue(RecoveryLaunchMode.BlankConfig);
                break;
            case "logs":
                Continue(RecoveryLaunchMode.OpenLogViewer);
                break;
            case "export":
                await ExportLogsAsync();
                break;
            case "restore":
                await RestoreBackupAsync();
                break;
            case "clean":
                ClearTemp();
                break;
            case "reset-settings":
                await ResetSettingsAsync();
                break;
            case "reset-all":
                await ResetAllAsync();
                break;
        }
    }

    /// <summary>关窗离开恢复模式：先关掉本窗口，再把选择交回 App。</summary>
    private void Continue(RecoveryLaunchMode mode, DebugStartupOptions? debugOptions = null)
    {
        if (_continued) return;
        _continued = true;
        Close();
        RunContinuation(mode, debugOptions);
    }

    /// <summary>调试模式先问收启动选项（可多选），取消则留在恢复界面。</summary>
    private async Task StartDebugAsync()
    {
        var options = await PromptDebugOptionsAsync();
        if (options is null) return;
        Continue(RecoveryLaunchMode.Debug, options);
    }

    /// <summary>调试启动选项：诊断包、Shell 日志、PDB 符号，默认只勾诊断包。</summary>
    private async Task<DebugStartupOptions?> PromptDebugOptionsAsync()
    {
        var diagnostics = new CheckBox { Content = "运行时输出诊断包", IsChecked = true };
        var shellLog = new CheckBox { Content = "使用 Shell 接收日志" };
        var symbols = new CheckBox { Content = "获取 PDB 符号文件调试" };

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = "可多选；不勾选则只记录详细启动日志。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = AppTheme.IsDark
                ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Colors.LightGray)
                : new Microsoft.UI.Xaml.Media.SolidColorBrush(Colors.DimGray)
        });
        panel.Children.Add(diagnostics);
        panel.Children.Add(new TextBlock
        {
            Text = "把配置、日志与清单打包成带时间戳的 ZIP，便于事后排查。",
            Margin = new Thickness(28, -6, 0, 2),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75
        });
        panel.Children.Add(shellLog);
        panel.Children.Add(new TextBlock
        {
            Text = "额外打开控制台窗口，实时输出运行日志。",
            Margin = new Thickness(28, -6, 0, 2),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75
        });
        panel.Children.Add(symbols);
        panel.Children.Add(new TextBlock
        {
            Text = "把程序目录里的 PDB 符号文件一并放进诊断包。",
            Margin = new Thickness(28, -6, 0, 2),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75
        });

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = AppTheme.CurrentElementTheme,
            Title = "调试启动选项",
            Content = panel,
            PrimaryButtonText = "以调试模式启动",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary
        };
        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            // 对话框弹不出来时留在恢复界面，而不是悄悄按调试模式直接启动
            ShowStatus(InfoBarSeverity.Error, "无法显示调试选项", ex.Message);
            return null;
        }
        if (result != ContentDialogResult.Primary) return null;

        return new DebugStartupOptions
        {
            Diagnostics = diagnostics.IsChecked == true,
            ShellLog = shellLog.IsChecked == true,
            FetchSymbols = symbols.IsChecked == true
        };
    }

    /// <summary>直接关闭窗口等同「返回 ClassDock」，避免恢复模式下没有界面也没有进程退出。</summary>
    private void OnClosed(object sender, WindowEventArgs args)
    {
        AppTheme.Unapply(Root);
        if (_continued) return;
        _continued = true;
        RunContinuation(RecoveryLaunchMode.Normal, null);
    }

    /// <summary>排到消息队列里执行，避免在窗口关闭过程中直接创建新窗口。</summary>
    private void RunContinuation(RecoveryLaunchMode mode, DebugStartupOptions? debugOptions = null)
        => DispatcherQueue.TryEnqueue(() => _continueWith(mode, debugOptions));

    /// <summary>顶部 InfoBar 显示本轮操作的结果。</summary>
    private void ShowStatus(InfoBarSeverity severity, string title, string message)
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }

    /// <summary>是/否确认框，默认焦点落在「取消」，破坏性操作不会一键误触。</summary>
    private async Task<bool> ConfirmAsync(string title, string message, string primaryText = "确定")
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = AppTheme.CurrentElementTheme,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primaryText,
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>把 logs 目录整体打包成 ZIP。</summary>
    private async Task ExportLogsAsync()
    {
        try
        {
            if (!Directory.Exists(AppPaths.LogsDir)
                || !Directory.EnumerateFiles(AppPaths.LogsDir, "*", SearchOption.AllDirectories).Any())
            {
                ShowStatus(InfoBarSeverity.Warning, "没有可导出的日志", "logs 目录里还没有任何文件。");
                return;
            }

            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"ClassDock_Logs_{DateTime.Now:yyyyMMdd_HHmmss}"
            };
            picker.FileTypeChoices.Add("ZIP 压缩包", new List<string> { ".zip" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));

            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            // FileSavePicker 会先创建一个空文件，打包前要先删掉
            if (File.Exists(file.Path)) File.Delete(file.Path);
            ZipFile.CreateFromDirectory(AppPaths.LogsDir, file.Path, CompressionLevel.Optimal, false);
            ShowStatus(InfoBarSeverity.Success, "日志已导出", file.Path);
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
            ShowStatus(InfoBarSeverity.Error, "导出日志失败", ex.Message);
        }
    }

    /// <summary>用备份包里的 Config.json 覆盖当前配置；解压失败回滚到还原前的配置。</summary>
    private async Task RestoreBackupAsync()
    {
        try
        {
            if (!Directory.Exists(AppPaths.BackupDir)
                || !Directory.EnumerateFiles(AppPaths.BackupDir, "*.zip").Any())
            {
                ShowStatus(InfoBarSeverity.Warning, "没有可用的备份", "备份目录里还没有 ZIP 备份包。");
                return;
            }

            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".zip");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));

            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            if (!await ConfirmAsync("从备份还原", $"将用备份包里的配置覆盖当前配置。\n\n{file.Name}")) return;

            string configFile = AppPaths.ConfigFile;
            bool hadConfig = File.Exists(configFile);
            string snapshot = Path.Combine(Path.GetTempPath(), $"ClassDock_Config_{Guid.NewGuid():N}.json");
            if (hadConfig) File.Copy(configFile, snapshot, true);

            try
            {
                using var archive = ZipFile.OpenRead(file.Path);
                var entry = archive.Entries.FirstOrDefault(
                    item => string.Equals(item.Name, "Config.json", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("备份包里没有 Config.json。");

                entry.ExtractToFile(configFile, true);
                ShowStatus(InfoBarSeverity.Success, "已从备份还原配置", "重新启动 ClassDock 后生效。");
            }
            catch (Exception ex)
            {
                // 回滚：避免只覆盖了一半导致配置不可用
                try
                {
                    if (hadConfig) File.Copy(snapshot, configFile, true);
                    else if (File.Exists(configFile)) File.Delete(configFile);
                }
                catch
                {
                    // 回滚也失败时保持现状，交给下面的提示说明
                }

                AppLogger.Exception(ex);
                ShowStatus(InfoBarSeverity.Error, "还原失败", ex.Message);
            }
            finally
            {
                try
                {
                    if (File.Exists(snapshot)) File.Delete(snapshot);
                }
                catch
                {
                    // 临时文件删不掉不影响结果
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
            ShowStatus(InfoBarSeverity.Error, "从备份还原失败", ex.Message);
        }
    }

    /// <summary>清空 logs 目录与数据目录根下的 *.tmp，配置与备份不受影响。</summary>
    private void ClearTemp()
    {
        try
        {
            int removed = 0;

            if (Directory.Exists(AppPaths.LogsDir))
            {
                foreach (string path in Directory.EnumerateFiles(AppPaths.LogsDir, "*", SearchOption.AllDirectories))
                {
                    if (TryDeleteFile(path)) removed++;
                }
            }

            if (Directory.Exists(AppPaths.DataDir))
            {
                foreach (string path in Directory.EnumerateFiles(AppPaths.DataDir, "*.tmp", SearchOption.TopDirectoryOnly))
                {
                    if (TryDeleteFile(path)) removed++;
                }
            }

            ShowStatus(
                removed == 0 ? InfoBarSeverity.Informational : InfoBarSeverity.Success,
                "清理临时文件",
                removed == 0 ? "没有需要清理的临时文件。" : $"已清理 {removed} 个文件，配置与备份未受影响。");
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
            ShowStatus(InfoBarSeverity.Error, "清理临时文件失败", ex.Message);
        }
    }

    /// <summary>删除 Config.json，让主程序下次按默认设置启动。</summary>
    private async Task ResetSettingsAsync()
    {
        try
        {
            if (!File.Exists(AppPaths.ConfigFile))
            {
                ShowStatus(InfoBarSeverity.Informational, "无需重置", "当前没有配置文件，已经是默认设置。");
                return;
            }

            if (!await ConfirmAsync("重置应用设置", "将把配置恢复为默认值，备份与日志会保留。\n\n确定继续吗？")) return;

            File.Delete(AppPaths.ConfigFile);
            ShowStatus(InfoBarSeverity.Success, "配置已恢复默认", "重新启动 ClassDock 后生效。");
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
            ShowStatus(InfoBarSeverity.Error, "重置应用设置失败", ex.Message);
        }
    }

    /// <summary>删除整个数据目录（配置、备份、日志），二次确认后不可撤销。</summary>
    private async Task ResetAllAsync()
    {
        try
        {
            if (!Directory.Exists(AppPaths.DataDir))
            {
                ShowStatus(InfoBarSeverity.Informational, "无需清理", "没有需要清除的本地数据。");
                return;
            }

            if (!await ConfirmAsync(
                    "还原到初始安装状态",
                    "这会删除配置、日志与备份，且无法撤销。\n\n确定要还原到初始安装状态吗？",
                    "继续"))
            {
                return;
            }

            if (!await ConfirmAsync("还原到初始安装状态", "再次确认：删除后无法恢复，是否继续？", "删除")) return;

            Directory.Delete(AppPaths.DataDir, true);
            ShowStatus(InfoBarSeverity.Success, "本地数据已清空", "已经还原到初始安装状态，请重新启动 ClassDock。");
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
            ShowStatus(InfoBarSeverity.Error, "还原到初始安装状态失败", ex.Message);
        }
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch
        {
            // 文件被占用时跳过，不中断整体清理
            return false;
        }
    }
}
