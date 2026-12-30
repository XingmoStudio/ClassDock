using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ClassDock;

/// <summary>
/// --debug-mode 启动成功后生成诊断包：配置与日志复制前统一脱敏，
/// 程序资源保留副本，其余已加载程序集/模块记录为清单，避免打包整份运行时。
/// </summary>
internal static class StartupDiagnostics
{
    private const int MaxTextBytes = 2 * 1024 * 1024;
    private const int MaxAssetBytes = 16 * 1024 * 1024;
    private const string Redacted = "<redacted>";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly Regex WindowsUserPath = new(
        @"(?i)\b([A-Z]:\\Users\\)[^\\/\r\n]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex EmailAddress = new(
        @"\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex SecretAssignment = new(
        @"(?i)\b(password|passwd|pwd|token|secret|api[-_]?key|access[-_]?key|authorization|cookie|credential|connectionstring)\b\s*([:=])\s*(""[^""]*""|'[^']*'|[^\s,;]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SecretArgument = new(
        @"(?i)(--(?:password|token|secret|api[-_]?key|access[-_]?key))(\s+)(?:""[^""]*""|\S+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BearerToken = new(
        @"(?i)\bBearer\s+[A-Z0-9._~+/=-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>生成诊断包；includeSymbols 时把程序目录的 PDB 符号文件一并收进去。</summary>
    public static void Create(DateTime startupSucceededAt, bool includeSymbols = false)
    {
        string? lastError = null;
        foreach (string directory in CandidateOutputDirectories())
        {
            string? partialPath = null;
            try
            {
                Directory.CreateDirectory(directory);
                string path = UniquePackagePath(directory, startupSucceededAt);
                partialPath = path;
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    WritePackage(archive, startupSucceededAt, includeSymbols);
                }

                AppLogger.Other($"调试诊断包已生成：{path}");
                return;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                TryDelete(partialPath);
            }
        }

        AppLogger.Warn($"调试诊断包生成失败：{lastError ?? "没有可写目录"}");
    }

    /// <summary>优先启动器目录；启动器不存在或不可写时退回主程序目录。</summary>
    private static IEnumerable<string> CandidateOutputDirectories()
    {
        var directories = new List<string>();
        if (File.Exists(AppPaths.LauncherPath)
            && Path.GetDirectoryName(AppPaths.LauncherPath) is { Length: > 0 } launcherDirectory)
        {
            directories.Add(launcherDirectory);
        }

        string? processDirectory = Environment.ProcessPath is { } processPath
            ? Path.GetDirectoryName(processPath)
            : null;
        if (string.IsNullOrEmpty(processDirectory)) processDirectory = AppContext.BaseDirectory;
        if (!directories.Contains(processDirectory, StringComparer.OrdinalIgnoreCase))
        {
            directories.Add(processDirectory);
        }
        return directories;
    }

    private static string UniquePackagePath(string directory, DateTime timestamp)
    {
        string stem = $"ClassDock_Diagnostics_{timestamp:yyyyMMdd_HHmmss}";
        string path = Path.Combine(directory, stem + ".zip");
        int index = 2;
        while (File.Exists(path)) path = Path.Combine(directory, $"{stem}_{index++}.zip");
        return path;
    }

    private static void WritePackage(ZipArchive archive, DateTime startupSucceededAt, bool includeSymbols)
    {
        AddJson(archive, "Startup/startup.json", new
        {
            Product = "ClassDock",
            Version = AppInfo.Version,
            StartupSucceededAt = startupSucceededAt.ToString("O"),
            StartupSucceededAtUtc = startupSucceededAt.ToUniversalTime().ToString("O"),
            OS = Environment.OSVersion.VersionString,
            DotNet = Environment.Version.ToString(),
            ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            CommandLine = SanitizeText(string.Join(' ', Environment.GetCommandLineArgs())),
            ProgramDirectory = SanitizeText(AppContext.BaseDirectory),
            DataDirectory = SanitizeText(AppPaths.DataDir),
            LauncherFound = File.Exists(AppPaths.LauncherPath)
        });

        string runtimeDirectory = Path.Combine(AppPaths.DataDir, "runtime");
        var startupFiles = new (string Role, string Path)[]
        {
            ("config", AppPaths.ConfigFile),
            ("legacy-config", AppPaths.LegacyConfigFile),
            ("app-log", AppLogger.LogPath),
            ("error-log", Path.Combine(AppPaths.LogsDir, "error.log")),
            ("startup-failures", Path.Combine(runtimeDirectory, "startup-failures.txt")),
            ("recovery-marker", Path.Combine(runtimeDirectory, "recovery-ui.marker")),
            ("app-icon", Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico")),
            ("app-icon-image", Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png")),
            ("banner", Path.Combine(AppContext.BaseDirectory, "Assets", "Banner.png"))
        };
        AddJson(archive, "Startup/files.json", startupFiles.Select(item => DescribeFile(item.Role, item.Path)).ToList());
        AddJson(archive, "Startup/managed-assemblies.json", ManagedAssemblies());
        AddJson(archive, "Startup/process-modules.json", ProcessModules());
        AddJson(archive, "Startup/symbols.json", SymbolManifest());
        AddSymbols(archive, includeSymbols);

        TryAddSanitizedText(archive, AppPaths.ConfigFile, "Config/Config.json", json: true);
        TryAddSanitizedText(archive, AppPaths.LegacyConfigFile, "Config/settings.legacy.json", json: true);
        TryAddSanitizedText(archive, AppLogger.LogPath, "Logs/app.log", json: false);
        TryAddSanitizedText(archive, Path.Combine(AppPaths.LogsDir, "error.log"), "Logs/error.log", json: false);
        TryAddSanitizedText(archive, Path.Combine(runtimeDirectory, "startup-failures.txt"),
            "Runtime/startup-failures.txt", json: false);

        foreach (string asset in new[] { "AppIcon.ico", "AppIcon.png", "Banner.png" })
        {
            TryAddAsset(archive, Path.Combine(AppContext.BaseDirectory, "Assets", asset), "Assets/" + asset);
        }
    }

    /// <summary>列出程序目录内各程序集的 PDB 是否就位，缺失项也在清单里标明。</summary>
    private static List<Dictionary<string, object?>> SymbolManifest()
    {
        var result = new List<Dictionary<string, object?>>();
        try
        {
            foreach (string assembly in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
            {
                string pdb = Path.ChangeExtension(assembly, ".pdb");
                var info = new FileInfo(pdb);
                result.Add(new Dictionary<string, object?>
                {
                    ["assembly"] = Path.GetFileName(assembly),
                    ["pdb"] = Path.GetFileName(pdb),
                    ["exists"] = info.Exists,
                    ["size"] = info.Exists ? info.Length : null
                });
            }
        }
        catch (Exception ex)
        {
            result.Add(new Dictionary<string, object?> { ["error"] = ex.GetType().Name });
        }
        return result.OrderBy(item => item["assembly"]?.ToString(), StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>按选项收取 PDB：单个文件不超过 32 MB，避免诊断包失控。</summary>
    private static void AddSymbols(ZipArchive archive, bool includeSymbols)
    {
        if (!includeSymbols) return;
        const long maxSymbolBytes = 32L * 1024 * 1024;
        try
        {
            foreach (string pdb in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.pdb"))
            {
                try
                {
                    if (new FileInfo(pdb).Length > maxSymbolBytes) continue;
                    using var source = new FileStream(pdb, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    using var target = archive.CreateEntry("Symbols/" + Path.GetFileName(pdb),
                        CompressionLevel.Optimal).Open();
                    source.CopyTo(target);
                }
                catch
                {
                    // 单个符号文件被占用时跳过，其余照常打包
                }
            }
        }
        catch
        {
            // 程序目录不可枚举时只保留清单
        }
    }

    private static Dictionary<string, object?> DescribeFile(string role, string path)
    {
        try
        {
            var info = new FileInfo(path);
            return new Dictionary<string, object?>
            {
                ["role"] = role,
                ["path"] = SanitizeText(path),
                ["exists"] = info.Exists,
                ["size"] = info.Exists ? info.Length : null,
                ["lastWriteTimeUtc"] = info.Exists ? info.LastWriteTimeUtc.ToString("O") : null
            };
        }
        catch (Exception ex)
        {
            return new Dictionary<string, object?>
            {
                ["role"] = role,
                ["path"] = SanitizeText(path),
                ["exists"] = false,
                ["error"] = ex.GetType().Name
            };
        }
    }

    private static List<Dictionary<string, object?>> ManagedAssemblies()
    {
        var result = new List<Dictionary<string, object?>>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                result.Add(new Dictionary<string, object?>
                {
                    ["name"] = assembly.GetName().Name,
                    ["version"] = assembly.GetName().Version?.ToString(),
                    ["location"] = assembly.IsDynamic ? null : SanitizeText(assembly.Location)
                });
            }
            catch
            {
                // 单个动态程序集无法读取位置时跳过，不影响整份清单。
            }
        }
        return result.OrderBy(item => item["name"]?.ToString(), StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<Dictionary<string, object?>> ProcessModules()
    {
        var result = new List<Dictionary<string, object?>>();
        try
        {
            using var process = Process.GetCurrentProcess();
            foreach (ProcessModule module in process.Modules)
            {
                try
                {
                    result.Add(new Dictionary<string, object?>
                    {
                        ["name"] = module.ModuleName,
                        ["path"] = SanitizeText(module.FileName)
                    });
                }
                catch
                {
                    // 系统模块可能拒绝读取详情，忽略单项。
                }
            }
        }
        catch (Exception ex)
        {
            result.Add(new Dictionary<string, object?> { ["error"] = ex.GetType().Name });
        }
        return result.OrderBy(item => item["name"]?.ToString(), StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void TryAddSanitizedText(ZipArchive archive, string path, string entryName, bool json)
    {
        try
        {
            if (!File.Exists(path)) return;
            string text = ReadTextWithLimit(path);
            if (json) text = SanitizeJson(text);
            else text = SanitizeText(text);
            AddText(archive, entryName, text);
        }
        catch (Exception ex)
        {
            AddText(archive, entryName + ".error.txt", $"读取失败：{ex.GetType().Name}");
        }
    }

    private static string ReadTextWithLimit(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        bool truncated = stream.Length > MaxTextBytes;
        if (truncated) stream.Seek(-MaxTextBytes, SeekOrigin.End);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string text = reader.ReadToEnd();
        if (!truncated) return text;

        int firstNewLine = text.IndexOf('\n');
        if (firstNewLine >= 0) text = text[(firstNewLine + 1)..];
        return "[文件较大，仅保留末尾 2 MB]\r\n" + text;
    }

    private static void TryAddAsset(ZipArchive archive, string path, string entryName)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > MaxAssetBytes) return;
            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var target = archive.CreateEntry(entryName, CompressionLevel.Optimal).Open();
            source.CopyTo(target);
        }
        catch
        {
            // 资源副本失败不影响配置和日志进入诊断包。
        }
    }

    private static void AddJson(ZipArchive archive, string entryName, object value)
        => AddText(archive, entryName, JsonSerializer.Serialize(value, JsonOptions));

    private static void AddText(ZipArchive archive, string entryName, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(entryName, CompressionLevel.Optimal).Open(),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(text);
    }

    /// <summary>JSON 按键名递归脱敏，再清理字符串值中的用户路径、邮箱与令牌。</summary>
    private static string SanitizeJson(string text)
    {
        try
        {
            var node = JsonNode.Parse(text);
            if (node is null) return SanitizeText(text);
            return SanitizeJsonNode(node)?.ToJsonString(JsonOptions) ?? SanitizeText(text);
        }
        catch (JsonException)
        {
            return SanitizeText(text);
        }
    }

    private static JsonNode? SanitizeJsonNode(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var property in obj.ToList())
            {
                obj[property.Key] = IsSensitiveName(property.Key) ? Redacted : SanitizeJsonNode(property.Value);
            }
            return obj;
        }
        if (node is JsonArray array)
        {
            for (int i = 0; i < array.Count; i++) array[i] = SanitizeJsonNode(array[i]);
            return array;
        }
        if (node is JsonValue value && value.TryGetValue<string>(out string? text))
        {
            return JsonValue.Create(SanitizeText(text));
        }
        return node;
    }

    private static bool IsSensitiveName(string name)
    {
        string key = Regex.Replace(name, "[^A-Za-z0-9]", "").ToLowerInvariant();
        return key.Contains("password") || key.Contains("passwd") || key == "pwd"
            || key.Contains("token") || key.Contains("secret") || key.Contains("credential")
            || key.Contains("cookie") || key.Contains("authorization") || key == "auth"
            || key.Contains("apikey") || key.Contains("accesskey") || key.Contains("privatekey")
            || key.Contains("connectionstring");
    }

    private static string SanitizeText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        string result = WindowsUserPath.Replace(text, "$1<User>");
        result = EmailAddress.Replace(result, "<email>");
        result = SecretAssignment.Replace(result, "$1$2" + Redacted);
        result = SecretArgument.Replace(result, "$1$2" + Redacted);
        result = BearerToken.Replace(result, "Bearer " + Redacted);
        return result;
    }

    private static void TryDelete(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 清理半成品失败不影响主程序。
        }
    }
}
