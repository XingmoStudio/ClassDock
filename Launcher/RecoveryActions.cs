using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace ClassDock.Launcher;

/// <summary>
/// 恢复菜单各动作的实现：目录约定与主程序 AppPaths 一致
/// （&lt;数据目录&gt;\Config.json、\logs\、\Backup\）。
/// 确认框走系统 MessageBoxW，所有结果与失败原因统一用 NativeDialog 提示。
/// </summary>
internal static class RecoveryActions
{
    private const string ConfigFileName = "Config.json";
    private const string LogsDirName = "logs";
    private const string BackupDirName = "Backup";

    /// <summary>数据目录：&lt;根&gt;\data 存在就用它，否则回退 %LOCALAPPDATA%\ClassDock，都没有时仍返回 &lt;根&gt;\data。</summary>
    public static string ResolveDataDir(string root)
    {
        string portable = Path.Combine(root, "data");
        if (Directory.Exists(portable)) return portable;

        string local = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClassDock");
        return Directory.Exists(local) ? local : portable;
    }

    /// <summary>把 logs 目录整体打包成 ZIP，保存位置由用户在系统保存对话框里选择。</summary>
    public static void ExportLogs(string root)
    {
        try
        {
            string logs = Path.Combine(ResolveDataDir(root), LogsDirName);
            if (!Directory.Exists(logs)
                || !Directory.EnumerateFiles(logs, "*", SearchOption.AllDirectories).Any())
            {
                NativeDialog.ShowInfo("当前没有可导出的日志。", "导出日志");
                return;
            }

            string? target = PickSaveFile(ResolveDataDir(root), $"ClassDock_Logs_{DateTime.Now:yyyyMMdd_HHmmss}.zip");
            if (target is null) return; // 用户取消

            if (File.Exists(target)) File.Delete(target);
            ZipFile.CreateFromDirectory(logs, target, CompressionLevel.Optimal, false);
            NativeDialog.ShowInfo($"日志已导出到：\r\n{target}", "导出日志");
        }
        catch (Exception ex)
        {
            NativeDialog.ShowError($"导出日志失败：\r\n{ex.Message}", "导出日志");
        }
    }

    /// <summary>从 Backup 目录挑一个 ZIP 包，用包内的 Config.json 覆盖当前配置；失败回滚到还原前的配置。</summary>
    public static void RestoreBackup(string root)
    {
        try
        {
            string dataDir = ResolveDataDir(root);
            string backupDir = Path.Combine(dataDir, BackupDirName);
            if (!Directory.Exists(backupDir) || !Directory.EnumerateFiles(backupDir, "*.zip").Any())
            {
                NativeDialog.ShowInfo("备份目录里没有可用的 ZIP 备份包。", "从备份还原");
                return;
            }

            string? package = PickOpenFile(backupDir);
            if (package is null) return; // 用户取消

            if (!Confirm($"将用备份包里的配置覆盖当前配置。\r\n\r\n{package}", "从备份还原")) return;

            string configFile = Path.Combine(dataDir, ConfigFileName);
            bool hadConfig = File.Exists(configFile);

            // 先把现有配置复制到临时文件，解压失败时用它回滚
            string snapshot = Path.Combine(Path.GetTempPath(), $"ClassDock_Config_{Guid.NewGuid():N}.json");
            if (hadConfig) File.Copy(configFile, snapshot, true);

            try
            {
                if (hadConfig) File.Delete(configFile);

                using var archive = ZipFile.OpenRead(package);
                ZipArchiveEntry? entry = archive.Entries.FirstOrDefault(
                    item => string.Equals(item.Name, ConfigFileName, StringComparison.OrdinalIgnoreCase));
                if (entry is null) throw new InvalidOperationException("备份包里没有 Config.json。");

                entry.ExtractToFile(configFile, true);
            }
            catch (Exception ex)
            {
                // 回滚：恢复还原前的配置，避免只覆盖了一半
                try
                {
                    if (hadConfig) File.Copy(snapshot, configFile, true);
                    else if (File.Exists(configFile)) File.Delete(configFile);
                }
                catch
                {
                    // 回滚也失败时保持现状，交给下面的提示说明
                }

                NativeDialog.ShowError($"还原失败，已尽量回滚到原配置：\r\n{ex.Message}", "从备份还原");
                return;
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

            NativeDialog.ShowInfo("配置已从备份还原，重启 ClassDock 后生效。", "从备份还原");
        }
        catch (Exception ex)
        {
            NativeDialog.ShowError($"从备份还原失败：\r\n{ex.Message}", "从备份还原");
        }
    }

    /// <summary>清空 logs 目录内容与数据目录根下的 *.tmp，配置与备份不受影响。</summary>
    public static void ClearTemp(string root)
    {
        try
        {
            string dataDir = ResolveDataDir(root);
            int removed = 0;

            string logs = Path.Combine(dataDir, LogsDirName);
            if (Directory.Exists(logs))
            {
                foreach (string file in Directory.EnumerateFiles(logs, "*", SearchOption.AllDirectories))
                {
                    if (TryDeleteFile(file)) removed++;
                }
            }

            if (Directory.Exists(dataDir))
            {
                foreach (string file in Directory.EnumerateFiles(dataDir, "*.tmp", SearchOption.TopDirectoryOnly))
                {
                    if (TryDeleteFile(file)) removed++;
                }
            }

            NativeDialog.ShowInfo(
                removed == 0
                    ? "没有需要清理的临时文件。"
                    : $"已清理 {removed} 个文件，配置与备份未受影响。",
                "清理临时文件");
        }
        catch (Exception ex)
        {
            NativeDialog.ShowError($"清理临时文件失败：\r\n{ex.Message}", "清理临时文件");
        }
    }

    /// <summary>删除 Config.json，让主程序下次按默认设置启动。</summary>
    public static void ResetSettings(string root)
    {
        try
        {
            string configFile = Path.Combine(ResolveDataDir(root), ConfigFileName);
            if (!File.Exists(configFile))
            {
                NativeDialog.ShowInfo("当前没有配置文件，无需重置。", "重置应用设置");
                return;
            }

            if (!Confirm("将把配置恢复为默认值，备份与日志会保留。\r\n\r\n确定继续吗？", "重置应用设置")) return;

            File.Delete(configFile);
            NativeDialog.ShowInfo("配置已恢复默认，重启 ClassDock 后生效。", "重置应用设置");
        }
        catch (Exception ex)
        {
            NativeDialog.ShowError($"重置应用设置失败：\r\n{ex.Message}", "重置应用设置");
        }
    }

    /// <summary>删除整个数据目录（配置、备份、日志），二次确认后不可撤销。</summary>
    public static void ResetAll(string root)
    {
        try
        {
            string dataDir = ResolveDataDir(root);
            if (!Directory.Exists(dataDir))
            {
                NativeDialog.ShowInfo("没有需要清除的本地数据。", "还原到初始安装状态");
                return;
            }

            if (!Confirm(
                    "这会删除配置、日志与备份，且无法撤销。\r\n\r\n确定要还原到初始安装状态吗？",
                    "还原到初始安装状态"))
            {
                return;
            }

            if (!Confirm("再次确认：删除后无法恢复，是否继续？", "还原到初始安装状态")) return;

            Directory.Delete(dataDir, true);
            NativeDialog.ShowInfo("本地数据已清空，下次启动将按初始安装状态运行。", "还原到初始安装状态");
        }
        catch (Exception ex)
        {
            NativeDialog.ShowError($"还原到初始安装状态失败：\r\n{ex.Message}", "还原到初始安装状态");
        }
    }

    /// <summary>单文件删除失败（被占用）时跳过，不中断整体清理。</summary>
    private static bool TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>是/否确认框：默认焦点落在「否」，避免误确认破坏性操作。</summary>
    internal static bool Confirm(string message, string title) =>
        MessageBoxW(IntPtr.Zero, message, title, 0x00000004 | 0x00000030 | 0x00000100) == 6;

    /// <summary>保存位置选择；用户取消返回 null。</summary>
    private static string? PickSaveFile(string initialDir, string defaultFileName)
    {
        var buffer = new StringBuilder(4096);
        buffer.Append(defaultFileName);

        var dialog = new OPENFILENAMEW
        {
            lStructSize = (uint)Marshal.SizeOf<OPENFILENAMEW>(),
            lpstrFile = buffer,
            nMaxFile = (uint)buffer.Capacity,
            lpstrFilter = "ZIP 压缩包\0*.zip\0所有文件\0*.*\0\0",
            nFilterIndex = 1,
            lpstrDefExt = "zip",
            lpstrInitialDir = initialDir,
            lpstrTitle = "导出日志",
            // OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR
            Flags = 0x00000002 | 0x00000008 | 0x00080000
        };

        return GetSaveFileNameW(ref dialog) ? buffer.ToString() : null;
    }

    /// <summary>打开备份包选择；用户取消返回 null。</summary>
    private static string? PickOpenFile(string initialDir)
    {
        var buffer = new StringBuilder(4096);

        var dialog = new OPENFILENAMEW
        {
            lStructSize = (uint)Marshal.SizeOf<OPENFILENAMEW>(),
            lpstrFile = buffer,
            nMaxFile = (uint)buffer.Capacity,
            lpstrFilter = "ZIP 压缩包\0*.zip\0所有文件\0*.*\0\0",
            nFilterIndex = 1,
            lpstrDefExt = "zip",
            lpstrInitialDir = initialDir,
            lpstrTitle = "从备份还原",
            // OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR
            Flags = 0x00001000 | 0x00000800 | 0x00080000
        };

        return GetOpenFileNameW(ref dialog) ? buffer.ToString() : null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENFILENAMEW
    {
        public uint lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public string? lpstrFilter;
        public string? lpstrCustomFilter;
        public uint nMaxCustFilter;
        public uint nFilterIndex;
        public StringBuilder? lpstrFile;
        public uint nMaxFile;
        public string? lpstrFileTitle;
        public uint nMaxFileTitle;
        public string? lpstrInitialDir;
        public string? lpstrTitle;
        public uint Flags;
        public ushort nFileOffset;
        public ushort nFileExtension;
        public string? lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public string? lpTemplateName;
        public IntPtr pvReserved;
        public uint dwReserved;
        public uint FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetSaveFileNameW(ref OPENFILENAMEW dialog);

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetOpenFileNameW(ref OPENFILENAMEW dialog);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hwnd, string text, string caption, uint type);
}
