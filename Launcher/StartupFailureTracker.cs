namespace ClassDock.Launcher;

/// <summary>
/// 启动失败计数与恢复界面标记，两者都放在 &lt;数据目录&gt;\runtime：
///   startup-failures.txt   连续启动失败次数，达到阈值后下次启动先询问是否进入恢复模式
///   recovery-ui.marker     主程序成功显示 WinUI 恢复界面时写入，启动器据此判断是否需要回退到原生菜单
/// 目录约定与主程序 AppPaths / RecoveryWindow 保持一致。
/// </summary>
internal static class StartupFailureTracker
{
    /// <summary>连续失败达到该次数后，下次点开启动器先询问是否进入恢复模式。</summary>
    public const int FailureThreshold = 5;

    private const string RuntimeDirName = "runtime";
    private const string FailureFileName = "startup-failures.txt";
    private const string RecoveryMarkerName = "recovery-ui.marker";

    /// <summary>恢复界面标记文件的候选路径；启动器在拉起主程序前把两边都清掉。</summary>
    /// <remarks>主程序的数据目录可能是 &lt;根&gt;\data，也可能因为安装位置只读而回退到 %LOCALAPPDATA%\ClassDock。</remarks>
    private static IEnumerable<string> RecoveryMarkerPaths(string root) => new[]
    {
        Path.Combine(root, "data", RuntimeDirName, RecoveryMarkerName),
        Path.Combine(LocalDataDir, RuntimeDirName, RecoveryMarkerName)
    };

    /// <summary>恢复界面标记是否已经出现。</summary>
    public static bool RecoveryMarkerExists(string root) => RecoveryMarkerPaths(root).Any(File.Exists);

    /// <summary>读取连续失败次数；文件缺失或损坏一律按 0 处理。</summary>
    public static int GetFailureCount(string root)
    {
        try
        {
            string path = FailureFilePath(root);
            return File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out int count)
                ? Math.Max(0, count)
                : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>记录一次启动失败。</summary>
    public static void RecordFailure(string root) => WriteCount(root, GetFailureCount(root) + 1);

    /// <summary>启动成功（运行时间足够长或正常退出）后清零。</summary>
    public static void Reset(string root) => WriteCount(root, 0);

    /// <summary>清理上一次的恢复界面标记。</summary>
    public static void ClearRecoveryMarker(string root)
    {
        foreach (string path in RecoveryMarkerPaths(root))
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // 删不掉只影响一次回退判断，不影响启动
            }
        }
    }

    private static string LocalDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClassDock");

    private static string RuntimeDir(string root) => Path.Combine(RecoveryActions.ResolveDataDir(root), RuntimeDirName);

    private static string FailureFilePath(string root) => Path.Combine(RuntimeDir(root), FailureFileName);

    private static void WriteCount(string root, int count)
    {
        try
        {
            Directory.CreateDirectory(RuntimeDir(root));

            // 计数值只增不减到阈值，避免失败次数无限膨胀
            int value = Math.Clamp(count, 0, FailureThreshold);
            File.WriteAllText(FailureFilePath(root), value.ToString());
        }
        catch
        {
            // 计数写不进去时恢复提问自然失效，但不应该阻断启动
        }
    }
}
