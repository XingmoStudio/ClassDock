using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Win32;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
// ── App ──
// 应用入口、设置持久化与崩溃处理策略。

using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;

namespace ClassDock;

/// <summary>崩溃发生时的处理方式（设置 → 通用 → 基本）。</summary>
public enum CrashBehavior
{
    SilentExit,
    ShowError,
    SilentRestart,
    /// <summary>不提示也不退出，完全忽略错误（风险极高）。</summary>
    Ignore
}

/// <summary>界面动画级别。</summary>
public enum AnimationLevel
{
    Standard,
    None
}

/// <summary>批注交互模式。</summary>
public enum AnnotationInteractionMode
{
    /// <summary>桌面交互模式：鼠标/触控笔绘制，手指默认不落笔以免误触；
    /// 开启「多指绘图」后手指也可同时绘制，但只提供较简单的多指能力。</summary>
    Desktop,
    /// <summary>大屏触摸模式：手指触控也可以直接绘制（适合触摸大屏）。</summary>
    Touch
}

/// <summary>批注采样率：决定笔迹采样点之间的最小间距。</summary>
public enum AnnotationSampleRate
{
    High,
    Default,
    Low
}

/// <summary>批注浮动菜单栏的排列方向。</summary>
public enum AnnotationToolbarOrientation
{
    /// <summary>纵向：默认贴屏幕侧边居中。</summary>
    Vertical,
    /// <summary>横向：默认贴屏幕底部居中。</summary>
    Horizontal
}

/// <summary>窗口材质：云母 / 亚克力。</summary>
public enum WindowMaterialMode
{
    Mica,
    Acrylic
}

/// <summary>侧边栏菜单的显示方式：列表 / 手机启动器。</summary>
public enum SidebarDisplayMode
{
    List,
    PhoneLauncher
}

/// <summary>侧边栏所在的屏幕一侧。</summary>
public enum SidebarSide
{
    Right,
    Left
}

/// <summary>侧边栏主菜单项的 id、标题与图标。</summary>
public static class SidebarItemIds
{
    public const string Annotation = "annotation";
    public const string Screenshot = "screenshot";
    public const string LightBoard = "lightboard";

    public static readonly IReadOnlyList<string> All = new[] { Annotation, Screenshot, LightBoard };

    public static string GetTitle(string id) => id switch
    {
        Screenshot => "屏幕截图",
        LightBoard => "轻白板",
        _ => "批注"
    };

    public static string GetIcon(string id) => id switch
    {
        Screenshot => "ScreenCut",
        LightBoard => "Whiteboard",
        _ => "Signature"
    };

    /// <summary>功能说明：用于「功能库」对话框中的卡片描述。</summary>
    public static string GetDescription(string id) => id switch
    {
        Screenshot => "打开截图菜单，选择区域截图、窗口截图等方式。",
        LightBoard => "轻量白板，随手书写与整理板书思路。",
        _ => "进入全屏批注，用画笔在屏幕上直接标注。"
    };
}

/// <summary>应用级设置的持久化，存于程序目录下的 data\Config.json（不可写时回退到用户数据目录）。</summary>
internal static class AppSettings
{
    /// <summary>配置文件路径（供备份/重置功能使用）。</summary>
    public static string SettingsFilePath => AppPaths.ConfigFile;

    /// <summary>默认同调试版本旧的弹窗行为。</summary>
    public static CrashBehavior CrashBehavior { get; set; } = CrashBehavior.ShowError;

    /// <summary>是否允许多开实例；开启后重复启动不再弹出提示。</summary>
    public static bool AllowMultiInstance { get; set; }

    /// <summary>应用明暗主题：跟随系统 / 明亮 / 黑暗。</summary>
    public static AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;

    /// <summary>强调色来源：系统 / 自定义。</summary>
    public static AccentSourceMode AccentSource { get; set; } = AccentSourceMode.System;

    /// <summary>自定义强调色（ARGB 整数）；仅在强调色来源为自定义时生效。</summary>
    public static int CustomAccentArgb { get; set; } = unchecked((int)0xFF0078D4);

    /// <summary>界面动画级别。</summary>
    public static AnimationLevel AnimationLevel { get; set; } = AnimationLevel.Standard;

    /// <summary>是否允许按住侧边栏上下拖动调整位置。</summary>
    public static bool BarVerticalDragEnabled { get; set; }

    /// <summary>窗口材质发生变化时触发（设置窗口与侧边栏面板据此即时切换）。</summary>
    public static event Action? WindowMaterialChanged;

    private static WindowMaterialMode _windowMaterial = WindowMaterialMode.Mica;

    /// <summary>窗口材质：设置窗口与侧边栏展开面板使用的系统材质。</summary>
    public static WindowMaterialMode WindowMaterial
    {
        get => _windowMaterial;
        set
        {
            if (_windowMaterial == value) return;
            _windowMaterial = value;
            WindowMaterialChanged?.Invoke();
        }
    }

    /// <summary>侧边栏相关选项（显示方式、菜单项、双侧显示）发生变化时触发。</summary>
    public static event Action? SidebarOptionsChanged;

    private static SidebarDisplayMode _sidebarDisplayMode = SidebarDisplayMode.List;

    /// <summary>侧边栏菜单的显示方式。</summary>
    public static SidebarDisplayMode SidebarDisplay
    {
        get => _sidebarDisplayMode;
        set
        {
            if (_sidebarDisplayMode == value) return;
            _sidebarDisplayMode = value;
            SidebarOptionsChanged?.Invoke();
        }
    }

    private static bool _sidebarBothSides;

    /// <summary>是否在屏幕左右两侧都显示侧边栏（同一时间只有一侧可唤起菜单）。</summary>
    public static bool SidebarBothSides
    {
        get => _sidebarBothSides;
        set
        {
            if (_sidebarBothSides == value) return;
            _sidebarBothSides = value;
            SidebarOptionsChanged?.Invoke();
        }
    }

    /// <summary>两侧侧边栏的垂直位置是否同步调整。</summary>
    public static bool SidebarSyncVerticalPositions { get; set; } = true;

    /// <summary>左右任一側边栏垂直位置保存后触发，用于同步另一侧。</summary>
    public static event Action? SidebarVerticalPositionChanged;

    /// <summary>通知两侧侧边栏同步垂直位置。</summary>
    public static void NotifySidebarVerticalPositionChanged()
        => SidebarVerticalPositionChanged?.Invoke();

    private static int _sidebarLauncherColumns = 3;

    /// <summary>手机启动器样式每行的图标数量（1-6）。</summary>
    public static int SidebarLauncherColumns
    {
        get => _sidebarLauncherColumns;
        set
        {
            int next = Math.Clamp(value, 1, 6);
            if (_sidebarLauncherColumns == next) return;
            _sidebarLauncherColumns = next;
            SidebarOptionsChanged?.Invoke();
        }
    }

    /// <summary>侧边栏菜单项（按顺序保存 id，可在设置中排序、删除与恢复）。</summary>
    public static List<string> SidebarMenuItems { get; } = new()
    {
        SidebarItemIds.Annotation, SidebarItemIds.Screenshot, SidebarItemIds.LightBoard
    };

    /// <summary>侧边栏菜单项发生增删改或排序时触发。</summary>
    public static event Action? SidebarMenuChanged;

    /// <summary>用给定顺序替换菜单项（会过滤非法 id 并去重）。</summary>
    public static void SetSidebarMenuItems(IEnumerable<string> ids)
    {
        var next = ids.Where(SidebarItemIds.All.Contains).Distinct().ToList();
        if (next.SequenceEqual(SidebarMenuItems)) return;
        SidebarMenuItems.Clear();
        SidebarMenuItems.AddRange(next);
        SidebarMenuChanged?.Invoke();
    }

    /// <summary>侧边栏菜单项的自定义名称（未设置时使用默认名称）。</summary>
    public static Dictionary<string, string> SidebarMenuTitles { get; } = new();

    /// <summary>取菜单项显示名：优先自定义名称。</summary>
    public static string GetSidebarMenuTitle(string id)
        => SidebarMenuTitles.TryGetValue(id, out var title) && !string.IsNullOrWhiteSpace(title)
            ? title
            : SidebarItemIds.GetTitle(id);

    /// <summary>设置菜单项自定义名称；空名称表示恢复默认。</summary>
    public static void SetSidebarMenuTitle(string id, string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            if (!SidebarMenuTitles.Remove(id)) return;
        }
        else
        {
            title = title.Trim();
            if (SidebarMenuTitles.TryGetValue(id, out var old) && old == title) return;
            SidebarMenuTitles[id] = title;
        }
        SidebarMenuChanged?.Invoke();
    }

    /// <summary>恢复默认菜单顺序。</summary>
    public static void ResetSidebarMenuItems()
        => SetSidebarMenuItems(new[]
        {
            SidebarItemIds.Annotation, SidebarItemIds.Screenshot, SidebarItemIds.LightBoard
        });

    /// <summary>「轻白板」是否已随版本升级补入菜单（只补一次，之后删除不再加回）。</summary>
    private static bool SidebarMenuLightBoardAdded { get; set; }

    /// <summary>侧边栏在屏幕可移动行程中的垂直位置比例（0=顶部，1=底部）。</summary>
    public static double BarVerticalRatio { get; set; } = 0.5;

    /// <summary>左侧侧边栏的垂直位置比例（与右侧相互独立）。</summary>
    public static double BarVerticalRatioLeft { get; set; } = 0.5;

    /// <summary>批注交互模式。</summary>
    public static AnnotationInteractionMode InteractionMode { get; set; } = AnnotationInteractionMode.Desktop;

    /// <summary>批注浮动菜单栏方向（横向/纵向），进入批注时生效。</summary>
    public static AnnotationToolbarOrientation ToolbarOrientation { get; set; } = AnnotationToolbarOrientation.Vertical;

    /// <summary>是否记住退出前的画笔颜色。</summary>
    public static bool RememberPenColor { get; set; } = true;

    /// <summary>上次使用的画笔颜色（ARGB 整数）。</summary>
    public static int LastPenColorArgb { get; set; } = unchecked((int)0xFFE81123);

    /// <summary>批注采样率。</summary>
    public static AnnotationSampleRate SampleRate { get; set; } = AnnotationSampleRate.Default;

    /// <summary>多指绘图（实验）：多根手指可同时各画一条笔迹。</summary>
    public static bool MultiTouchDrawing { get; set; }

    /// <summary>掌压过滤阈值（DIP）：触点最大边长超过该值视为手掌并忽略，0 表示关闭。</summary>
    public static double PalmRejectionThreshold { get; set; } = 45;

    /// <summary>抬笔时笔锋修正：软笔收笔时做平滑与出锋。</summary>
    public static bool PenTaperCorrection { get; set; } = true;

    /// <summary>笔速橡皮（实验）：移动越快橡皮半径越大（有上下限）。</summary>
    public static bool SpeedEraser { get; set; }

    /// <summary>函数定义域：x 最小值（绝对值上限 1000）。</summary>
    public static double FunctionDomainXMin { get; set; } = -10;

    /// <summary>函数定义域：x 最大值（绝对值上限 1000）。</summary>
    public static double FunctionDomainXMax { get; set; } = 10;

    /// <summary>函数定义域：y 最小值（绝对值上限 1000）。</summary>
    public static double FunctionDomainYMin { get; set; } = -6;

    /// <summary>函数定义域：y 最大值（绝对值上限 1000）。</summary>
    public static double FunctionDomainYMax { get; set; } = 6;

#if CLASSDOCK_DEBUG
    private const bool DebugFeaturesEnabledByDefault = true;
#else
    private const bool DebugFeaturesEnabledByDefault = false;
#endif

    /// <summary>测试与调试页是否已解锁；Debug 构建默认解锁，其他构建可通过版本号连点解锁。</summary>
    public static bool DebugUnlocked { get; set; } = DebugFeaturesEnabledByDefault;

    /// <summary>测试与调试页是否启用；Debug 构建默认开启，Release 构建默认关闭。</summary>
    public static bool DebugEnabled { get; set; } = DebugFeaturesEnabledByDefault;

    /// <summary>打开设置窗口时是否默认落在主页。</summary>
    public static bool OpenHomeByDefault { get; set; }

    /// <summary>是否启用周期自动备份。</summary>
    public static bool AutoBackupEnabled { get; set; }

    /// <summary>自动备份的间隔天数（两次自动备份之间至少相隔的天数）。</summary>
    public static int AutoBackupIntervalDays { get; set; } = 7;

    /// <summary>自动备份保留上限（份）；0 表示不限制。</summary>
    public static int AutoBackupKeepCount { get; set; } = 16;

    /// <summary>上次成功备份的时间；从未备份时为空。</summary>
    public static DateTime? LastBackupTime { get; set; }

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "ClassDock";

    /// <summary>开机自启状态以注册表为准（不写入 Config.json）。</summary>
    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(RunValueName) is string value && value.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>写入/移除 HKCU Run 项实现开机自启。</summary>
    public static void SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (key is null) return;
            if (enabled)
            {
                // 优先指向根目录启动器：升级到新的 App-{版本号} 后自启路径依然有效
                var exe = File.Exists(AppPaths.LauncherPath) ? AppPaths.LauncherPath : Environment.ProcessPath;
                if (exe is null) return;
                key.SetValue(RunValueName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // 无权限或被策略拦截时静默失败，开关状态以注册表实际值为准
        }
    }

    static AppSettings()
    {
        // 先解析目录并完成旧配置迁移，再读取
        AppPaths.Initialize();
        Load();
    }

    /// <summary>从磁盘重新读取配置文件，覆盖当前内存中的设置。仅供调试/测试触发使用。</summary>
    public static void Reload() => Load();

    private static void Load()
    {
        bool migrated = false;
        try
        {
            if (!File.Exists(AppPaths.ConfigFile)) return;
            var model = JsonSerializer.Deserialize<Model>(File.ReadAllText(AppPaths.ConfigFile));
            if (model is not null)
            {
                CrashBehavior = model.CrashBehavior;
                AllowMultiInstance = model.AllowMultiInstance;
                ThemeMode = Enum.IsDefined(model.ThemeMode) ? model.ThemeMode : AppThemeMode.System;
                AccentSource = Enum.IsDefined(model.AccentSource) ? model.AccentSource : AccentSourceMode.System;
                // 强制不透明，避免历史/手改数据带来透明强调色
                CustomAccentArgb = unchecked(model.CustomAccentArgb | (int)0xFF000000);
                AnimationLevel = Enum.IsDefined(model.AnimationLevel) ? model.AnimationLevel : AnimationLevel.Standard;
                BarVerticalDragEnabled = model.BarVerticalDragEnabled;
                WindowMaterial = Enum.IsDefined(model.WindowMaterial) ? model.WindowMaterial : WindowMaterialMode.Mica;
                SidebarDisplay = Enum.IsDefined(model.SidebarDisplay) ? model.SidebarDisplay : SidebarDisplayMode.List;
                SidebarBothSides = model.SidebarBothSides;
                SidebarSyncVerticalPositions = model.SidebarSyncVerticalPositions;
                SidebarLauncherColumns = model.SidebarLauncherColumns is >= 1 and <= 6 ? model.SidebarLauncherColumns : 3;
                if (model.SidebarMenuItems is { Length: > 0 })
                {
                    SetSidebarMenuItems(model.SidebarMenuItems);
                }
                // 旧配置升级：一次性把「轻白板」补进菜单，之后用户删除不会再被加回
                if (!model.SidebarMenuLightBoardAdded)
                {
                    SidebarMenuLightBoardAdded = true;
                    if (!SidebarMenuItems.Contains(SidebarItemIds.LightBoard))
                    {
                        SetSidebarMenuItems(SidebarMenuItems.Append(SidebarItemIds.LightBoard).ToArray());
                    }
                    migrated = true;
                }
                SidebarMenuTitles.Clear();
                if (model.SidebarMenuTitles is not null)
                {
                    foreach (var pair in model.SidebarMenuTitles)
                    {
                        if (SidebarItemIds.All.Contains(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                        {
                            SidebarMenuTitles[pair.Key] = pair.Value;
                        }
                    }
                }
                BarVerticalRatio = double.IsFinite(model.BarVerticalRatio)
                    ? Math.Clamp(model.BarVerticalRatio, 0, 1)
                    : 0.5;
                BarVerticalRatioLeft = double.IsFinite(model.BarVerticalRatioLeft)
                    ? Math.Clamp(model.BarVerticalRatioLeft, 0, 1)
                    : 0.5;
                InteractionMode = Enum.IsDefined(model.InteractionMode) ? model.InteractionMode : AnnotationInteractionMode.Desktop;
                ToolbarOrientation = Enum.IsDefined(model.ToolbarOrientation)
                    ? model.ToolbarOrientation
                    : AnnotationToolbarOrientation.Vertical;
                RememberPenColor = model.RememberPenColor;
                LastPenColorArgb = unchecked(model.LastPenColorArgb | (int)0xFF000000);
                SampleRate = Enum.IsDefined(model.SampleRate) ? model.SampleRate : AnnotationSampleRate.Default;
                MultiTouchDrawing = model.MultiTouchDrawing;
                PalmRejectionThreshold = model.PalmRejectionThreshold is >= 0 and <= 200
                    ? model.PalmRejectionThreshold
                    : 45;
                PenTaperCorrection = model.PenTaperCorrection;
                SpeedEraser = model.SpeedEraser;
                // 函数定义域：读入时同样限制在 [-1000, 1000] 且保证最小值小于最大值
                FunctionDomainXMin = ClampDomainValue(model.FunctionDomainXMin, -10);
                FunctionDomainXMax = ClampDomainValue(model.FunctionDomainXMax, 10);
                FunctionDomainYMin = ClampDomainValue(model.FunctionDomainYMin, -6);
                FunctionDomainYMax = ClampDomainValue(model.FunctionDomainYMax, 6);
                if (FunctionDomainXMin >= FunctionDomainXMax)
                {
                    FunctionDomainXMin = -10;
                    FunctionDomainXMax = 10;
                }
                if (FunctionDomainYMin >= FunctionDomainYMax)
                {
                    FunctionDomainYMin = -6;
                    FunctionDomainYMax = 6;
                }
                DebugUnlocked = model.DebugUnlocked;
                DebugEnabled = model.DebugEnabled;
                OpenHomeByDefault = model.OpenHomeByDefault;
                AutoBackupEnabled = model.AutoBackupEnabled;
                AutoBackupIntervalDays = model.AutoBackupIntervalDays is >= 1 and <= 365
                    ? model.AutoBackupIntervalDays
                    : 7;
                AutoBackupKeepCount = model.AutoBackupKeepCount is >= 0 and <= 100
                    ? model.AutoBackupKeepCount
                    : 16;
                LastBackupTime = model.LastBackupTime;
            }
        }
        catch
        {
            // 配置损坏时回落到默认值，不阻塞启动
        }
        if (migrated) Save();
    }

    /// <summary>把函数定义域限制在 [-1000, 1000]，非法值回落到默认值。</summary>
    private static double ClampDomainValue(double value, double fallback)
        => double.IsFinite(value) ? Math.Clamp(value, -1000, 1000) : fallback;

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AppPaths.ConfigFile)!);
            File.WriteAllText(
                AppPaths.ConfigFile,
                JsonSerializer.Serialize(new Model
                {
                    CrashBehavior = CrashBehavior,
                    AllowMultiInstance = AllowMultiInstance,
                    ThemeMode = ThemeMode,
                    AccentSource = AccentSource,
                    CustomAccentArgb = CustomAccentArgb,
                    AnimationLevel = AnimationLevel,
                    BarVerticalDragEnabled = BarVerticalDragEnabled,
                    WindowMaterial = WindowMaterial,
                    SidebarDisplay = SidebarDisplay,
                    SidebarBothSides = SidebarBothSides,
                    SidebarSyncVerticalPositions = SidebarSyncVerticalPositions,
                    SidebarLauncherColumns = SidebarLauncherColumns,
                    SidebarMenuItems = SidebarMenuItems.ToArray(),
                    SidebarMenuTitles = SidebarMenuTitles.Count > 0 ? new Dictionary<string, string>(SidebarMenuTitles) : null,
                    SidebarMenuLightBoardAdded = SidebarMenuLightBoardAdded,
                    BarVerticalRatio = BarVerticalRatio,
                    BarVerticalRatioLeft = BarVerticalRatioLeft,
                    InteractionMode = InteractionMode,
                    ToolbarOrientation = ToolbarOrientation,
                    RememberPenColor = RememberPenColor,
                    LastPenColorArgb = LastPenColorArgb,
                    SampleRate = SampleRate,
                    MultiTouchDrawing = MultiTouchDrawing,
                    PalmRejectionThreshold = PalmRejectionThreshold,
                    PenTaperCorrection = PenTaperCorrection,
                    SpeedEraser = SpeedEraser,
                    FunctionDomainXMin = FunctionDomainXMin,
                    FunctionDomainXMax = FunctionDomainXMax,
                    FunctionDomainYMin = FunctionDomainYMin,
                    FunctionDomainYMax = FunctionDomainYMax,
                    DebugUnlocked = DebugUnlocked,
                    DebugEnabled = DebugEnabled,
                    OpenHomeByDefault = OpenHomeByDefault,
                    AutoBackupEnabled = AutoBackupEnabled,
                    AutoBackupIntervalDays = AutoBackupIntervalDays,
                    AutoBackupKeepCount = AutoBackupKeepCount,
                    LastBackupTime = LastBackupTime
                }));
        }
        catch
        {
            // 保存失败不影响当前会话
        }
    }

    private sealed class Model
    {
        public CrashBehavior CrashBehavior { get; set; } = CrashBehavior.ShowError;
        public bool AllowMultiInstance { get; set; }
        public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;
        public AccentSourceMode AccentSource { get; set; } = AccentSourceMode.System;
        public int CustomAccentArgb { get; set; } = unchecked((int)0xFF0078D4);
        public AnimationLevel AnimationLevel { get; set; } = AnimationLevel.Standard;
        public bool BarVerticalDragEnabled { get; set; }
        public WindowMaterialMode WindowMaterial { get; set; } = WindowMaterialMode.Mica;
        public SidebarDisplayMode SidebarDisplay { get; set; } = SidebarDisplayMode.List;
        public bool SidebarBothSides { get; set; }
        public bool SidebarSyncVerticalPositions { get; set; } = true;
        public int SidebarLauncherColumns { get; set; } = 3;
        public string[]? SidebarMenuItems { get; set; }
        public Dictionary<string, string>? SidebarMenuTitles { get; set; }
        public bool SidebarMenuLightBoardAdded { get; set; }
        public double BarVerticalRatio { get; set; } = 0.5;
        public double BarVerticalRatioLeft { get; set; } = 0.5;
        public AnnotationInteractionMode InteractionMode { get; set; } = AnnotationInteractionMode.Desktop;
        public AnnotationToolbarOrientation ToolbarOrientation { get; set; } = AnnotationToolbarOrientation.Vertical;
        public bool RememberPenColor { get; set; } = true;
        public int LastPenColorArgb { get; set; } = unchecked((int)0xFFE81123);
        public AnnotationSampleRate SampleRate { get; set; } = AnnotationSampleRate.Default;
        public bool MultiTouchDrawing { get; set; }
        public double PalmRejectionThreshold { get; set; } = 45;
        public bool PenTaperCorrection { get; set; } = true;
        public bool SpeedEraser { get; set; }
        public double FunctionDomainXMin { get; set; } = -10;
        public double FunctionDomainXMax { get; set; } = 10;
        public double FunctionDomainYMin { get; set; } = -6;
        public double FunctionDomainYMax { get; set; } = 6;
        public bool DebugUnlocked { get; set; } = DebugFeaturesEnabledByDefault;
        public bool DebugEnabled { get; set; } = DebugFeaturesEnabledByDefault;
        public bool OpenHomeByDefault { get; set; }
        public bool AutoBackupEnabled { get; set; }
        public int AutoBackupIntervalDays { get; set; } = 7;
        public int AutoBackupKeepCount { get; set; } = 16;
        public DateTime? LastBackupTime { get; set; }
    }
}

public partial class App : Application
{
    /// <summary>静默重启时传给新进程的参数，用于识别“刚因崩溃重启过”。</summary>
    private const string RestartArgument = "--crash-restart";

    /// <summary>恢复模式：交给启动器打开恢复菜单，主程序不会收到这个参数。</summary>
    private const string RecoveryArgument = "--recovery";

    /// <summary>调试模式启动：记录更详细的启动信息。</summary>
    private const string DebugModeArgument = "--debug-mode";

    /// <summary>空配置启动：把现有配置改名留档后按默认配置启动。</summary>
    private const string BlankConfigArgument = "--blank-config";

    /// <summary>启动后直接打开日志查看器。</summary>
    private const string OpenLogViewerArgument = "--open-log-viewer";


    private Window? _barWindow;
    private TrayIcon? _tray;
    private TrayMenuWindow? _trayMenu;
    private bool _sidebarVisible = true;
    private bool _errorDialogOpen;

    /// <summary>恢复窗口需要在托管侧保持引用，否则可能被回收导致窗口关闭。</summary>
    private RecoveryWindow? _recoveryWindow;
    private readonly DateTime _startedAt = DateTime.UtcNow;
    private readonly bool _cameFromCrashRestart;

    /// <summary>初始化应用，注册全局未处理异常回调。</summary>
    public App()
    {
        InitializeComponent();

        _cameFromCrashRestart = Environment.GetCommandLineArgs().Contains(RestartArgument);
        UnhandledException += OnUnhandledException;
    }

    /// <summary>全局未处理异常回调：落盘并根据设置决定退出、重启或忽略。</summary>
    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        LogError(e.Exception);

        if (AppSettings.CrashBehavior == CrashBehavior.Ignore)
        {
            // 不处理：不提示也不退出，仅静默落盘
            return;
        }

        if (AppSettings.CrashBehavior == CrashBehavior.SilentRestart)
        {
            Restart();
            return;
        }

        if (AppSettings.CrashBehavior == CrashBehavior.SilentExit)
        {
            Environment.Exit(1);
            return;
        }

        ShowErrorDialog(e.Exception);
    }

    /// <summary>异常落盘，便于事后与自动化复现时读取；同时写入统一分类日志供查看器展示。</summary>
    internal static void LogError(Exception? ex)
    {
        if (ex is null) return;
        AppLogger.Exception(ex);
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            File.AppendAllText(
                Path.Combine(AppPaths.LogsDir, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n");
        }
        catch
        {
            // 记录失败不影响后续处理
        }
    }

    /// <summary>静默重启：启动阶段再次崩溃时直接退出，避免无限重启。</summary>
    private void Restart()
    {
        if (_cameFromCrashRestart && (DateTime.UtcNow - _startedAt).TotalSeconds < 15)
        {
            Environment.Exit(1);
            return;
        }

        try
        {
            var exe = Environment.ProcessPath;
            if (exe is not null)
            {
                Process.Start(new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    ArgumentList = { RestartArgument }
                });
            }
        }
        catch
        {
            // 拉不起来就按静默退出处理
        }

        Environment.Exit(1);
    }

    /// <summary>由调试事件主动触发的重启：拉起新实例后退出当前进程（不经过崩溃循环保护）。</summary>
    internal static void RequestRestart()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is not null)
            {
                Process.Start(new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    ArgumentList = { RestartArgument }
                });
            }
        }
        catch
        {
            // 拉不起来就直接退出
        }

        Environment.Exit(0);
    }

    /// <summary>资源文件完整路径。</summary>
    private static string AssetPath(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Assets", name);

    /// <summary>将应用图标设置到指定窗口（标题栏 / 任务栏 / Alt+Tab）。</summary>
    internal static void ApplyWindowIcon(Microsoft.UI.Windowing.AppWindow appWindow)
    {
        try
        {
            var path = AssetPath("AppIcon.ico");
            if (File.Exists(path)) appWindow.SetIcon(path);
        }
        catch
        {
            // 图标设置失败不影响窗口功能
        }
    }

    /// <summary>崩溃报告窗口：整体 WinUI 3 自绘，颜色跟随应用主题；
    /// 仅提供「退出应用」「重启应用」「复制」三个选项，关闭窗口即退出进程。</summary>
    private void ShowErrorDialog(Exception? ex)
    {
        if (_errorDialogOpen) return;
        _errorDialogOpen = true;

        try
        {
            var detail = ex?.ToString() ?? "未知错误";

            var window = new Window { Title = "ClassDock 崩溃报告" };
            ApplyWindowIcon(window.AppWindow);

            // —— 主题画刷：颜色可变，切换主题时只改 Color 即可整体同步 ——
            var background = new SolidColorBrush();
            var surface = new SolidColorBrush();
            var edge = new SolidColorBrush();
            var textBrush = new SolidColorBrush();
            var secondaryText = new SolidColorBrush();

            // 强调色按钮：用实例级资源覆盖模板配色，悬停/按下时保持强调色系
            static void UseAccentPalette(Button button, SolidColorBrush fill, SolidColorBrush hoverFill,
                SolidColorBrush pressedFill, SolidColorBrush foreground)
            {
                var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                button.Resources["ButtonBackground"] = fill;
                button.Resources["ButtonBackgroundPointerOver"] = hoverFill;
                button.Resources["ButtonBackgroundPressed"] = pressedFill;
                button.Resources["ButtonBackgroundDisabled"] = fill;
                button.Resources["ButtonForeground"] = foreground;
                button.Resources["ButtonForegroundPointerOver"] = foreground;
                button.Resources["ButtonForegroundPressed"] = foreground;
                button.Resources["ButtonForegroundDisabled"] = foreground;
                button.Resources["ButtonBorderBrush"] = transparent;
                button.Resources["ButtonBorderBrushPointerOver"] = transparent;
                button.Resources["ButtonBorderBrushPressed"] = transparent;
            }

            var appIcon = new BitmapImage(new Uri(AssetPath("AppIcon.png")));

            // —— 标题栏：应用图标 + 窗口标题，右侧系统按键由主题配色 ——
            var titleBar = new Grid
            {
                Height = 40,
                Background = background,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Margin = new Thickness(14, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new Image
                            {
                                Width = 16,
                                Height = 16,
                                Source = appIcon
                            },
                            new TextBlock
                            {
                                Text = "ClassDock 崩溃报告",
                                FontSize = 12,
                                Foreground = secondaryText,
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        }
                    }
                }
            };

            // —— 头部：图标 + 大标题 ——
            var header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 14,
                Children =
                {
                    new Image
                    {
                        Width = 46,
                        Height = 46,
                        Source = appIcon
                    },
                    new TextBlock
                    {
                        Text = "ClassDock 发生错误w(ﾟДﾟ)w",
                        FontSize = 26,
                        FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                        Foreground = textBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            };

            var message = new TextBlock
            {
                Margin = new Thickness(0, 16, 0, 0),
                FontSize = 14,
                LineHeight = 22,
                Foreground = textBrush,
                TextWrapping = TextWrapping.Wrap,
                Text = "ClassDock碰到了严重错误从而无法正常运行。您可以保存下方的错误信息并向他人寻求帮助或进一步在日志中排查。如果您认为这是由软件本身的错误所致，请携带日志文件前往本项目仓库中提交 Issues 。"
            };

            // —— 错误信息区：可滚动、可选中 ——
            var errorText = new TextBlock
            {
                Text = detail,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12.5,
                Foreground = textBrush,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            };
            var errorBox = new Border
            {
                Margin = new Thickness(0, 16, 0, 0),
                Background = surface,
                BorderBrush = edge,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Child = new ScrollViewer
                {
                    Padding = new Thickness(14, 12, 14, 12),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = errorText
                }
            };

            // —— 底部操作：退出 / 重启 / 复制 ——
            var exitButton = new Button
            {
                Content = "退出应用",
                Background = AppTheme.AccentBrush,
                Foreground = AppTheme.OnAccentBrush,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(22, 8, 22, 8),
                MinWidth = 104,
                CornerRadius = new CornerRadius(6)
            };
            var restartButton = new Button
            {
                Content = "重启应用",
                Margin = new Thickness(10, 0, 0, 0),
                Background = AppTheme.AccentSoftBrush,
                Foreground = AppTheme.OnAccentBrush,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(22, 8, 22, 8),
                MinWidth = 104,
                CornerRadius = new CornerRadius(6)
            };
            var copyButton = new Button
            {
                Background = surface,
                BorderBrush = edge,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18, 8, 18, 8),
                MinWidth = 96,
                CornerRadius = new CornerRadius(6),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        new FluentIcons.WinUI.SymbolIcon
                        {
                            Symbol = FluentIcons.Common.Symbol.Copy,
                            IconVariant = FluentIcons.Common.IconVariant.Regular,
                            FontSize = 14,
                            Foreground = textBrush
                        },
                        new TextBlock
                        {
                            Text = "复制",
                            Foreground = textBrush
                        }
                    }
                }
            };

            UseAccentPalette(exitButton, AppTheme.AccentBrush, AppTheme.AccentHoverBrush,
                AppTheme.AccentPressedBrush, AppTheme.OnAccentBrush);
            UseAccentPalette(restartButton, AppTheme.AccentSoftBrush, AppTheme.AccentHoverBrush,
                AppTheme.AccentPressedBrush, AppTheme.OnAccentBrush);

            var buttonBar = new Grid
            {
                Margin = new Thickness(28, 18, 28, 20)
            };
            buttonBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            buttonBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            buttonBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftButtons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { exitButton, restartButton }
            };
            buttonBar.Children.Add(leftButtons);
            Grid.SetColumn(copyButton, 2);
            buttonBar.Children.Add(copyButton);

            // —— 主体内容 ——
            var content = new Grid { Margin = new Thickness(28, 8, 28, 0) };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            content.Children.Add(header);
            Grid.SetRow(message, 1);
            content.Children.Add(message);
            Grid.SetRow(errorBox, 2);
            content.Children.Add(errorBox);

            var root = new Grid { Background = background };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.Children.Add(titleBar);
            Grid.SetRow(content, 1);
            root.Children.Add(content);
            Grid.SetRow(buttonBar, 2);
            root.Children.Add(buttonBar);

            // —— 主题应用：明暗取自统一主题服务，强调色按钮使用共享画刷 ——
            void ApplyTheme()
            {
                bool dark = AppTheme.IsDark;
                background.Color = dark
                    ? Microsoft.UI.ColorHelper.FromArgb(255, 32, 32, 32)
                    : Microsoft.UI.ColorHelper.FromArgb(255, 243, 243, 243);
                surface.Color = dark
                    ? Microsoft.UI.ColorHelper.FromArgb(255, 43, 43, 43)
                    : Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255);
                edge.Color = dark
                    ? Microsoft.UI.ColorHelper.FromArgb(0x26, 255, 255, 255)
                    : Microsoft.UI.ColorHelper.FromArgb(0x1A, 0, 0, 0);
                textBrush.Color = dark
                    ? Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255)
                    : Microsoft.UI.ColorHelper.FromArgb(0xE4, 0, 0, 0);
                secondaryText.Color = dark
                    ? Microsoft.UI.ColorHelper.FromArgb(0x99, 255, 255, 255)
                    : Microsoft.UI.ColorHelper.FromArgb(0x73, 0, 0, 0);

                // 系统标题栏按键：透明底，前景随主题
                var titleBarApi = window.AppWindow.TitleBar;
                titleBarApi.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
                titleBarApi.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
                titleBarApi.ButtonForegroundColor = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
                titleBarApi.ButtonInactiveForegroundColor = dark
                    ? Microsoft.UI.ColorHelper.FromArgb(0x99, 255, 255, 255)
                    : Microsoft.UI.ColorHelper.FromArgb(0x99, 0, 0, 0);
                titleBarApi.ButtonHoverBackgroundColor = dark
                    ? Microsoft.UI.ColorHelper.FromArgb(0x1A, 255, 255, 255)
                    : Microsoft.UI.ColorHelper.FromArgb(0x0F, 0, 0, 0);
                titleBarApi.ButtonHoverForegroundColor = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
                titleBarApi.ButtonPressedBackgroundColor = dark
                    ? Microsoft.UI.ColorHelper.FromArgb(0x33, 255, 255, 255)
                    : Microsoft.UI.ColorHelper.FromArgb(0x14, 0, 0, 0);
                titleBarApi.ButtonPressedForegroundColor = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
            }

            window.Content = root;
            AppTheme.Apply(root);
            ApplyTheme();
            AppTheme.Changed += (_, _) => ApplyTheme();
            window.ExtendsContentIntoTitleBar = true;
            window.SetTitleBar(titleBar);

            const int w = 880, h = 620;
            window.AppWindow.Resize(new SizeInt32(w, h));
            var workArea = Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea;
            window.AppWindow.Move(new PointInt32(
                workArea.X + (workArea.Width - w) / 2,
                workArea.Y + (workArea.Height - h) / 2));

            exitButton.Click += (_, _) => Environment.Exit(1);
            restartButton.Click += (_, _) => Restart();
            copyButton.Click += (_, _) =>
            {
                try
                {
                    var package = new DataPackage();
                    package.SetText(detail);
                    Clipboard.SetContent(package);
                }
                catch
                {
                    // 复制失败不影响弹窗其余操作
                }
            };
            // 关闭窗口同样视为退出，避免进程残留在后台
            window.Closed += (_, _) => Environment.Exit(1);

            window.Activate();
        }
        catch
        {
            // 弹窗失败也要保证进程终止
            Environment.Exit(1);
        }
    }

    /// <summary>单实例互斥体名称（当前会话内）。</summary>
    private const string SingleInstanceMutexName = "ClassDock.SingleInstance";

    /// <summary>持有到进程退出，保证互斥体在运行期间不被回收释放。</summary>
    [SuppressMessage("Style", "IDE0052:Remove unread private members", Justification = "互斥体需在进程存活期间保持引用")]
    private Mutex? _instanceMutex;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 目录解析最靠前：建 data 目录、完成旧配置迁移，后续读设置/写日志都依赖它
        AppPaths.Initialize();

        // 恢复模式：先只显示恢复界面，用户选完再决定是否正常启动主程序
        if (Environment.GetCommandLineArgs().Contains(RecoveryArgument))
        {
            ShowRecoveryWindow();
            return;
        }

        StartMainApp();
    }

    /// <summary>正常启动流程。</summary>
    private void StartMainApp()
    {
        // 启动参数：调试模式记录诊断信息，空配置启动先把旧配置改名留档
        ApplyStartupArguments();

        // 主题服务先于任何窗口初始化，保证首个窗口即拿到正确的明暗与强调色
        AppTheme.Initialize();

        // 非打包应用需要显式注册才能弹 Windows Toast
        AppToast.Register();

        AppLogger.Info("应用启动");

        // 周期备份：启动先检查一次，之后每半小时检查是否又到间隔
        BackupService.RunIfDue();
        StartAutoBackupWatch();

        // 托盘图标：侧边栏隐藏后仍能从这里找回
        InitializeTray();

        // 已存在实例且未允许多开时：弹提示并结束本实例；
        // 崩溃静默重启路径跳过提示（旧进程随即退出，互斥体自然释放）
        bool acquired = TryAcquireSingleInstance();
        if (!acquired && !_cameFromCrashRestart && !AppSettings.AllowMultiInstance)
        {
            ShowAlreadyRunningDialog();
            return;
        }

        // 动画级别为「无」：跳过闪屏，直接进入
        if (AppSettings.AnimationLevel == AnimationLevel.None)
        {
            ShowMainWindow();
        }
        else
        {
            // 启动动画：先亮出闪屏，侧边栏就绪后淡出
            var splash = new SplashWindow();
            splash.Activate();
            _ = RunStartupAnimationAsync(splash);
        }

        // 恢复模式的「打开日志查看器」：等主界面出来后把日志查看器一起带起来
        if (Environment.GetCommandLineArgs().Contains(OpenLogViewerArgument))
        {
            Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
                ?.TryEnqueue(() => new LogViewerWindow().Activate());
        }
    }

    /// <summary>启动参数：调试模式补写诊断信息，空配置启动把现有配置改名留档。</summary>
    private static void ApplyStartupArguments()
    {
        var args = Environment.GetCommandLineArgs();

        if (args.Contains(DebugModeArgument))
        {
            var options = DebugStartupOptions.FromCommandLine(args);
            if (options.ShellLog) AppLogger.EnableShellOutput();
            AppLogger.Other($"调试模式启动：{string.Join(' ', args)}");
            AppLogger.Other($"调试选项：{options.Describe()}");
            AppLogger.Other($"程序目录 {AppPaths.Root}；数据目录 {AppPaths.DataDir}；" +
                $"版本 {typeof(App).Assembly.GetName().Version}");
        }

        if (!args.Contains(BlankConfigArgument) || !File.Exists(AppPaths.ConfigFile)) return;

        try
        {
            string archive = Path.Combine(
                AppPaths.DataDir, $"Config.blank-{DateTime.Now:yyyyMMdd_HHmmss}.json");
            File.Move(AppPaths.ConfigFile, archive);
            AppLogger.Other($"空配置启动：原配置已另存为 {Path.GetFileName(archive)}");
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
        }
    }

    /// <summary>
    /// 恢复模式：只创建恢复窗口，不建侧边栏、托盘与单实例互斥体。
    /// 窗口显示成功后会落一个标记文件，启动器据此判断恢复界面可用，不再回退到自带菜单。
    /// </summary>
    private void ShowRecoveryWindow()
    {
        try
        {
            var window = new RecoveryWindow(ContinueFromRecovery);
            _recoveryWindow = window;
            window.Closed += (_, _) => _recoveryWindow = null;
            window.Activate();

            try
            {
                Directory.CreateDirectory(RecoveryRuntimeDir);
                File.WriteAllText(Path.Combine(RecoveryRuntimeDir, "recovery-ui.marker"), DateTime.Now.ToString("O"));
            }
            catch
            {
                // 标记文件写不进去只影响启动器的回退判断，恢复界面本身照常可用
            }
        }
        catch (Exception ex)
        {
            // 恢复界面都起不来：落日志并以非零码退出，让启动器回退到自带的原生恢复菜单
            AppLogger.Exception(ex);
            Environment.Exit(3);
        }
    }

    /// <summary>恢复界面里选完动作后的分支：一律另起进程，不在当前进程里继续启动主界面。</summary>
    /// <remarks>
    /// 恢复窗口关闭后本进程就没有任何窗口了，此时再创建主界面会触发 WinUI 的原生崩溃
    /// （Microsoft.UI.Xaml.dll 访问冲突，表现为闪屏卡住后自动退出），所以统一「拉起新进程 + 退出」。
    /// </remarks>
    private void ContinueFromRecovery(RecoveryLaunchMode mode, DebugStartupOptions? debugOptions)
    {
        switch (mode)
        {
            case RecoveryLaunchMode.Debug:
                // 调试选项随启动参数传给新进程，由新进程按选项生成诊断包或接入 shell
                RestartWithArguments([DebugModeArgument, .. (debugOptions ?? new DebugStartupOptions()).ToArguments()]);
                break;

            case RecoveryLaunchMode.BlankConfig:
                RestartWithArguments(BlankConfigArgument);
                break;

            case RecoveryLaunchMode.OpenLogViewer:
                RestartWithArguments(OpenLogViewerArgument);
                break;

            default:
                RestartWithArguments();
                break;
        }
    }

    /// <summary>以指定参数重新拉起主程序后退出当前进程（启动参数需要在启动阶段生效时用）。</summary>
    private static void RestartWithArguments(params string[] arguments)
    {
        try
        {
            if (Environment.ProcessPath is string exe)
            {
                var startInfo = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    WorkingDirectory = AppContext.BaseDirectory
                };
                foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
                Process.Start(startInfo);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
        }
        Environment.Exit(0);
    }

    /// <summary>恢复模式运行时目录：与启动器的约定位置一致（data\runtime）。</summary>
    private static string RecoveryRuntimeDir => Path.Combine(AppPaths.DataDir, "runtime");

    /// <summary>恢复模式入口：关闭主程序，并以 --recovery 拉起根目录启动器。</summary>
    internal static void RestartToRecovery()
    {
        try
        {
            if (!File.Exists(AppPaths.LauncherPath)) return;

            Process.Start(new ProcessStartInfo(AppPaths.LauncherPath)
            {
                UseShellExecute = false,
                WorkingDirectory = AppPaths.Root,
                ArgumentList = { RecoveryArgument }
            });
        }
        catch (Exception ex)
        {
            // 启动器拉不起来时保持应用运行，避免点了没反应又直接退出
            AppLogger.Exception(ex);
            return;
        }
        Environment.Exit(0);
    }

    private Microsoft.UI.Xaml.DispatcherTimer? _backupWatchTimer;

    /// <summary>每隔半小时检查一次是否到达自动备份间隔；只在启用周期备份时实际执行备份。</summary>
    private void StartAutoBackupWatch()
    {
        if (_backupWatchTimer is not null) return;
        _backupWatchTimer = new Microsoft.UI.Xaml.DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(30)
        };
        _backupWatchTimer.Tick += (_, _) => BackupService.RunIfDue();
        _backupWatchTimer.Start();
    }

    /// <summary>创建托盘图标；右键菜单由 WinUI 3 自绘的浮层窗口呈现。</summary>
    private void InitializeTray()
    {
        _tray = new TrayIcon(ShowTrayMenu);
    }

    /// <summary>在鼠标位置弹出托盘菜单；同一时间只保留一个。</summary>
    private void ShowTrayMenu()
    {
        if (_trayMenu is not null)
        {
            _trayMenu.Close();
            _trayMenu = null;
        }

        var menu = new TrayMenuWindow(
            sidebarVisible: _sidebarVisible,
            openApp: () => SettingsWindow.ShowOrActivate(openHome: true),
            toggleSidebar: () => SetSidebarVisible(!_sidebarVisible),
            openSettings: () => SettingsWindow.ShowOrActivate(),
            restart: RestartApp,
            exit: ExitApp);
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_trayMenu, menu)) _trayMenu = null;
        };
        _trayMenu = menu;
        menu.Activate();
    }

    /// <summary>显示或隐藏两条侧边栏：隐藏时顺带收起已展开的面板。</summary>
    private void SetSidebarVisible(bool visible)
    {
        _sidebarVisible = visible;
        (_barWindow as BarWindow)?.SetHidden(!visible);
        (_leftBarWindow as BarWindow)?.SetHidden(!visible);
    }

    /// <summary>重启应用：复用崩溃重启通道跳过单实例检查，避免旧进程未退出时新进程被拦。</summary>
    private static void RestartApp()
    {
        try
        {
            if (Environment.ProcessPath is string exe)
            {
                Process.Start(new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    ArgumentList = { RestartArgument }
                });
            }
        }
        catch
        {
            // 拉不起来时至少完成退出
        }
        Environment.Exit(0);
    }

    /// <summary>退出应用：先移除托盘图标，避免托盘里留下点击无反应的残影。</summary>
    private void ExitApp()
    {
        _tray?.Dispose();
        _tray = null;
        Environment.Exit(0);
    }

    /// <summary>创建并显示右缘侧边栏，并按设置挂上左侧副栏。</summary>
    private void ShowMainWindow()
    {
        if (_barWindow is not null) return;

        _barWindow = new BarWindow(SidebarSide.Right);
        _barWindow.Activate();
        (_barWindow as BarWindow)?.SetHidden(!_sidebarVisible);

        // 双侧显示：按设置在左侧再挂一条侧边栏
        AppSettings.SidebarOptionsChanged += SyncLeftBar;
        SyncLeftBar();

        // 只有主窗口已经激活才算启动成功；调试诊断在后台打包，不阻塞界面。
        var startupArgs = Environment.GetCommandLineArgs();
        if (startupArgs.Contains(DebugModeArgument))
        {
            if (DebugStartupOptions.OptionsChosen(startupArgs))
            {
                RunDebugStartupOptions(DebugStartupOptions.FromCommandLine(startupArgs));
            }
            else
            {
                // 启动器菜单直接进入调试模式：用独立小窗补问启动选项
                PromptDebugStartupOptions();
            }
        }
    }

    /// <summary>按调试选项执行：诊断包与 PDB 通过打包输出，Shell 日志已在启动阶段接入。</summary>
    private static void RunDebugStartupOptions(DebugStartupOptions options)
    {
        if (!options.Diagnostics && !options.FetchSymbols) return;
        var startupSucceededAt = DateTime.Now;
        _ = Task.Run(() => StartupDiagnostics.Create(startupSucceededAt, options.FetchSymbols));
    }

    /// <summary>弹出独立的调试选项小窗；选完或跳过后再决定是否出包。</summary>
    private async void PromptDebugStartupOptions()
    {
        try
        {
            AppLogger.Other("调试模式：等待选择启动选项");
            var window = new DebugOptionsWindow();
            window.Activate();
            var options = await window.Result;
            if (options is null)
            {
                AppLogger.Other("调试选项：已跳过");
                return;
            }
            if (options.ShellLog) AppLogger.EnableShellOutput();
            AppLogger.Other($"调试选项：{options.Describe()}");
            RunDebugStartupOptions(options);
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
        }
    }

    /// <summary>启动动画：进度条推进的同时创建主窗口，结束后淡出闪屏。
    /// 动画只负责观感，任何异常都要保证主窗口最终可见。</summary>
    private async Task RunStartupAnimationAsync(SplashWindow splash)
    {
        try
        {
            splash.SetStatus("正在加载设置…");
            await splash.AnimateProgressAsync(45, 260);

            splash.SetStatus("正在载入侧边栏…");
            ShowMainWindow();
            await splash.AnimateProgressAsync(100, 320);

            await splash.CloseAnimatedAsync();
        }
        catch
        {
            splash.Close();
            ShowMainWindow();
        }
    }

    private Window? _leftBarWindow;

    /// <summary>按「允许屏幕两侧都显示侧边栏」增删左侧侧边栏。</summary>
    private void SyncLeftBar()
    {
        if (AppSettings.SidebarBothSides && _leftBarWindow is null)
        {
            _leftBarWindow = new BarWindow(SidebarSide.Left);
            _leftBarWindow.Activate();
            (_leftBarWindow as BarWindow)?.SetHidden(!_sidebarVisible);
        }
        else if (!AppSettings.SidebarBothSides && _leftBarWindow is not null)
        {
            _leftBarWindow.Close();
            _leftBarWindow = null;
        }
    }

    /// <summary>尝试持有单实例互斥体；已存在实例时返回 false。互斥体在进程退出时自动释放。</summary>
    private bool TryAcquireSingleInstance()
    {
        try
        {
            var mutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
            if (createdNew)
            {
                _instanceMutex = mutex;
                return true;
            }
            mutex.Dispose();
            return false;
        }
        catch
        {
            // 互斥体异常时不阻塞启动
            return true;
        }
    }

    /// <summary>已存在运行实例时的提示（整体 WinUI 3 窗口）：提示语 + 可点击的「重启软件」选项
    /// （圆形刷新图标 + 蓝色标题 + 灰色说明，无颜色按钮），右下角仅有「我知道了」。</summary>
    private static void ShowAlreadyRunningDialog()
    {
        static SolidColorBrush Brush(byte a, byte r, byte g, byte b) =>
            new(Microsoft.UI.ColorHelper.FromArgb(a, r, g, b));

        try
        {
            var window = new Window { Title = "ClassDock 已在运行" };
            ApplyWindowIcon(window.AppWindow);

            // 「重启软件」选项：圆形刷新图标 + 蓝色加粗标题 + 灰色说明，整行可点击
            var circle = new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(20),
                BorderBrush = Brush(0x33, 0, 0, 0),
                BorderThickness = new Thickness(1.5),
                Child = new FluentIcons.WinUI.SymbolIcon
                {
                    Symbol = FluentIcons.Common.Symbol.ArrowSync,
                    IconVariant = FluentIcons.Common.IconVariant.Regular,
                    FontSize = 16,
                    Foreground = Brush(0xCC, 0, 0, 0)
                }
            };
            var restartText = new StackPanel
            {
                Margin = new Thickness(14, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = "重启软件",
                        FontSize = 14,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(AppTheme.AccentColor)
                    },
                    new TextBlock
                    {
                        Text = "结束正在运行的 ClassDock 实例，然后重新启动软件。",
                        FontSize = 12,
                        Foreground = Brush(0x66, 0, 0, 0),
                        Margin = new Thickness(0, 2, 0, 0)
                    }
                }
            };
            var optionGrid = new Grid();
            optionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            optionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            optionGrid.Children.Add(circle);
            Grid.SetColumn(restartText, 1);
            optionGrid.Children.Add(restartText);

            var restartButton = new Button
            {
                Margin = new Thickness(0, 28, 0, 0),
                Padding = new Thickness(8),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Brush(0x00, 0, 0, 0),
                BorderThickness = new Thickness(0),
                Content = optionGrid
            };

            var okButton = new Button
            {
                Content = "我知道了",
                MinWidth = 120,
                Padding = new Thickness(24, 6, 24, 6),
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 24, 20)
            };

            var body = new StackPanel
            {
                Margin = new Thickness(28, 24, 28, 0),
                Children =
                {
                    new TextBlock
                    {
                        Text = "ClassDock 已经开启，请不要重复打开。",
                        FontSize = 14,
                        TextWrapping = TextWrapping.Wrap
                    },
                    restartButton
                }
            };

            var root = new Grid { Background = Brush(0xFF, 0xF3, 0xF3, 0xF3) };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.Children.Add(body);
            Grid.SetRow(okButton, 1);
            root.Children.Add(okButton);
            window.Content = root;

            const int w = 600, h = 300;
            window.AppWindow.Resize(new SizeInt32(w, h));
            var workArea = Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea;
            window.AppWindow.Move(new PointInt32(
                workArea.X + (workArea.Width - w) / 2,
                workArea.Y + (workArea.Height - h) / 2));
            if (window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            {
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
            }

            // 统一收口：标题栏 X、重启项、「我知道了」都走这里，保证进程必定退出
            bool done = false;
            void Finish(bool restart)
            {
                if (done) return;
                done = true;
                if (restart) RestartExistingInstance();
                window.Close();
                Environment.Exit(0);
            }
            window.Closed += (_, _) => Finish(false);
            restartButton.Click += (_, _) => Finish(true);
            okButton.Click += (_, _) => Finish(false);

            window.Activate();
        }
        catch
        {
            // 弹窗失败时静默退出本实例
            Environment.Exit(0);
        }
    }

    /// <summary>结束正在运行的其他实例并启动一个新实例（用户在重复启动提示中主动选择重启）。</summary>
    private static void RestartExistingInstance()
    {
        try
        {
            var exe = Environment.ProcessPath;
            var current = Process.GetCurrentProcess();
            foreach (var p in Process.GetProcessesByName(current.ProcessName))
            {
                if (p.Id == current.Id) continue;
                try
                {
                    p.Kill();
                    p.WaitForExit(3000);
                }
                catch
                {
                    // 单个进程结束失败不阻塞其余流程
                }
            }
            if (exe is not null)
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false });
            }
        }
        catch
        {
            // 重启失败则直接退出
        }
    }
}
