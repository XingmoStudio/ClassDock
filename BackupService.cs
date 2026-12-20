using System.IO;
using System.IO.Compression;

namespace ClassDock;

/// <summary>
/// 本地备份：把当前配置文件打成一个 ZIP 包放到 data\Backup。
/// 自动备份按保留上限清理最旧的若干份，手动备份不会被自动清理。
/// </summary>
internal static class BackupService
{
    private const string BackupPrefix = "ClassDock_Backup_";
    private const string ManualTag = "Manual_";

    /// <summary>创建一份备份 ZIP；返回是否成功。</summary>
    /// <param name="manual">true 为手动备份，不参与自动清理。</param>
    public static bool Create(bool manual)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.BackupDir);

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string name = manual
                ? $"{BackupPrefix}{ManualTag}{stamp}"
                : $"{BackupPrefix}{stamp}";
            string path = Path.Combine(AppPaths.BackupDir, name + ".zip");

            // 同一秒内重复备份时追加序号，避免覆盖已有备份
            int index = 2;
            while (File.Exists(path))
            {
                path = Path.Combine(AppPaths.BackupDir, $"{name}_{index++}.zip");
            }

            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                if (File.Exists(AppPaths.ConfigFile))
                {
                    archive.CreateEntryFromFile(AppPaths.ConfigFile, "Config.json");
                }
            }

            if (!manual) PruneAutoBackups();

            AppSettings.LastBackupTime = DateTime.Now;
            AppSettings.Save();
            AppLogger.Info($"已创建{(manual ? "手动" : "自动")}备份：{Path.GetFileName(path)}");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
            return false;
        }
    }

    /// <summary>距上次备份已超过间隔时立即自动备份一次。</summary>
    public static void RunIfDue()
    {
        if (!AppSettings.AutoBackupEnabled) return;

        int days = Math.Max(1, AppSettings.AutoBackupIntervalDays);
        if (AppSettings.LastBackupTime is { } last && DateTime.Now - last < TimeSpan.FromDays(days)) return;
        Create(manual: false);
    }

    /// <summary>按保留上限删除最旧的自动备份；0 表示不限制。包名带时间戳，字符串倒序即新旧顺序。</summary>
    private static void PruneAutoBackups()
    {
        int keep = AppSettings.AutoBackupKeepCount;
        if (keep <= 0) return;

        var files = Directory.GetFiles(AppPaths.BackupDir, BackupPrefix + "*.zip");
        var autoBackups = new List<string>();
        foreach (var file in files)
        {
            if (!Path.GetFileName(file).StartsWith(BackupPrefix + ManualTag, StringComparison.Ordinal))
            {
                autoBackups.Add(file);
            }
        }
        autoBackups.Sort(StringComparer.Ordinal);
        autoBackups.Reverse();

        for (int i = keep; i < autoBackups.Count; i++)
        {
            try
            {
                File.Delete(autoBackups[i]);
            }
            catch
            {
                // 单个备份被占用时跳过，下次清理再处理
            }
        }
    }
}
