using System.Diagnostics;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("windows")]

namespace ClassDock.Launcher;

/// <summary>
/// 根目录启动器：只负责挑选最新的 App-{版本号} 目录并拉起 ClassDock.Desktop.exe，
/// 自身不加载 WinUI、不常驻（主程序退出后立即结束，并原样返回其退出码）。
/// </summary>
internal static class Program
{
    private const string DesktopExeName = "ClassDock.Desktop.exe";
    private const string VersionDirPrefix = "App-";

    /// <summary>恢复模式：由启动器消费，不会原样转发给主程序。</summary>
    private const string RecoveryArgument = "--recovery";

    /// <summary>等待主程序把恢复界面显示出来的上限；超时即视为恢复界面不可用。</summary>
    private const int RecoveryUiTimeoutMilliseconds = 25000;

    /// <summary>主程序运行超过该时长仍未退出，就算启动成功并清零失败计数。</summary>
    private const int StartupProbeMilliseconds = 20000;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            string root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            string? appDir = FindLatestAppDirectory(root);
            if (appDir is null)
            {
                NativeDialog.ShowError(
                    "未找到可用的程序目录。\r\n\r\n" +
                    $"请确认 ClassDock.exe 与 {VersionDirPrefix}<版本号> 目录位于同一文件夹，" +
                    $"且该目录内存在 {DesktopExeName}。");
                return 2;
            }

            // --recovery 由启动器消费，其余参数原样转发给主程序
            var forwarded = new List<string>();
            bool recovery = false;
            foreach (var arg in args)
            {
                if (string.Equals(arg, RecoveryArgument, StringComparison.OrdinalIgnoreCase)) recovery = true;
                else forwarded.Add(arg);
            }

            // 连续启动失败达到阈值：下次点开启动器先问一句，避免用户一直点开又闪退
            if (!recovery
                && StartupFailureTracker.GetFailureCount(root) >= StartupFailureTracker.FailureThreshold
                && RecoveryActions.Confirm(
                    $"ClassDock 最近连续 {StartupFailureTracker.FailureThreshold} 次启动失败。\r\n\r\n" +
                    "是否以恢复模式启动？",
                    "启动失败"))
            {
                recovery = true;
            }

            if (recovery)
            {
                // 优先用主程序内置的 WinUI 恢复界面；主程序连界面都起不来时退回启动器自带菜单
                if (TryRecoveryUi(root, appDir, forwarded, out int recoveryExitCode)) return recoveryExitCode;
                ShowNativeRecoveryMenu(root, forwarded);
            }

            return LaunchMain(root, appDir, forwarded);
        }
        catch (Exception ex)
        {
            NativeDialog.ShowError($"启动失败：\r\n{ex.Message}");
            StartupFailureTracker.RecordFailure(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
            return 1;
        }
    }

    /// <summary>在根目录下查找 App-* 目录，按版本号数值比较（0.1.10 &gt; 0.1.9），取最新且含主程序的那一个。</summary>
    private static string? FindLatestAppDirectory(string root)
    {
        try
        {
            return Directory.EnumerateDirectories(root, VersionDirPrefix + "*", SearchOption.TopDirectoryOnly)
                .Select(dir => (Dir: dir, Version: ParseVersion(Path.GetFileName(dir))))
                .Where(item => item.Version is not null
                               && File.Exists(Path.Combine(item.Dir, DesktopExeName)))
                .OrderByDescending(item => item.Version)
                .Select(item => item.Dir)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>从目录名解析版本号；无法解析（如带预览后缀）的目录直接忽略。</summary>
    private static Version? ParseVersion(string directoryName) =>
        directoryName.StartsWith(VersionDirPrefix, StringComparison.OrdinalIgnoreCase)
        && Version.TryParse(directoryName[VersionDirPrefix.Length..], out var version)
            ? version
            : null;

    /// <summary>组装主程序启动参数；工作目录必须切到版本目录，主程序才能找到同级的运行库与资源。</summary>
    private static ProcessStartInfo CreateStartInfo(string appDir)
    {
        return new ProcessStartInfo(Path.Combine(appDir, DesktopExeName))
        {
            WorkingDirectory = appDir,
            UseShellExecute = false,
            CreateNoWindow = true
        };
    }

    /// <summary>
    /// 用主程序自带的 WinUI 恢复界面：等它写出 recovery-ui.marker 再一直等到退出。
    /// 进程提前退出或标记超时未出现都返回 false，由调用方回退到启动器原生菜单。
    /// </summary>
    private static bool TryRecoveryUi(string root, string appDir, List<string> forwarded, out int exitCode)
    {
        exitCode = 0;
        StartupFailureTracker.ClearRecoveryMarker(root);

        var startInfo = CreateStartInfo(appDir);
        foreach (var arg in forwarded) startInfo.ArgumentList.Add(arg);
        startInfo.ArgumentList.Add(RecoveryArgument);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null) return false;

            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < RecoveryUiTimeoutMilliseconds)
            {
                if (StartupFailureTracker.RecoveryMarkerExists(root) || process.HasExited) break;
                Thread.Sleep(150);
            }

            if (!StartupFailureTracker.RecoveryMarkerExists(root))
            {
                // 恢复界面没出来：结束残留进程后交给原生菜单
                if (!process.HasExited)
                {
                    try
                    {
                        process.Kill();
                    }
                    catch
                    {
                        // 已经自行退出时忽略
                    }
                }
                return false;
            }

            // 恢复界面已经交给用户：与正常启动一样等它退出，并带回退出码
            process.WaitForExit();
            exitCode = process.ExitCode;
            StartupFailureTracker.Reset(root);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 启动器自带的原生恢复菜单（主程序起不来时的兜底）。
    /// 会按用户选择往 <paramref name="forwarded"/> 追加启动开关，返回后由调用方正常拉起主程序。
    /// </summary>
    private static void ShowNativeRecoveryMenu(string root, List<string> forwarded)
    {
        while (true)
        {
            RecoveryChoice choice = RecoveryMenu.Show(root);
            if (choice == RecoveryChoice.ExportLogs)
            {
                RecoveryActions.ExportLogs(root);
                continue;
            }
            if (choice == RecoveryChoice.RestoreBackup)
            {
                RecoveryActions.RestoreBackup(root);
                continue;
            }
            if (choice == RecoveryChoice.ClearTemp)
            {
                RecoveryActions.ClearTemp(root);
                continue;
            }
            if (choice == RecoveryChoice.ResetSettings)
            {
                RecoveryActions.ResetSettings(root);
                continue;
            }
            if (choice == RecoveryChoice.ResetAll)
            {
                RecoveryActions.ResetAll(root);
                continue;
            }

            // 其余三项都是「启动主程序」，只是多加一个开关
            if (choice == RecoveryChoice.DebugLaunch) forwarded.Add("--debug-mode");
            else if (choice == RecoveryChoice.BlankConfigLaunch) forwarded.Add("--blank-config");
            else if (choice == RecoveryChoice.OpenLogViewer) forwarded.Add("--open-log-viewer");
            return;
        }
    }

    /// <summary>拉起主程序并按其退出码返回；提前异常退出会计入连续启动失败次数。</summary>
    private static int LaunchMain(string root, string appDir, List<string> forwarded)
    {
        var startInfo = CreateStartInfo(appDir);
        foreach (var arg in forwarded) startInfo.ArgumentList.Add(arg);

        StartupSplash.Show();
        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                StartupFailureTracker.RecordFailure(root);
                NativeDialog.ShowError($"无法启动主程序：\r\n{startInfo.FileName}");
                return 3;
            }

            // 运行时间超过阈值即视为启动成功；在此之前退出按退出码判断成败
            if (!process.WaitForExit(StartupProbeMilliseconds))
            {
                StartupFailureTracker.Reset(root);
                process.WaitForExit();
                return process.ExitCode;
            }

            if (process.ExitCode == 0) StartupFailureTracker.Reset(root);
            else StartupFailureTracker.RecordFailure(root);
            return process.ExitCode;
        }
        finally
        {
            StartupSplash.Close();
        }
    }
}
