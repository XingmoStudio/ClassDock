namespace ClassDock;

/// <summary>调试模式的启动选项：恢复界面里多选，转成启动参数交给新进程执行。</summary>
public sealed class DebugStartupOptions
{
    /// <summary>诊断包输出（配置/日志/清单打包为 ZIP）。</summary>
    public const string DiagnosticsArgument = "--debug-diagnostics";

    /// <summary>把日志实时输出到 shell 控制台。</summary>
    public const string ShellLogArgument = "--debug-shell-log";

    /// <summary>把程序目录里的 PDB 符号文件一并收进诊断包。</summary>
    public const string SymbolsArgument = "--debug-symbols";

    /// <summary>选项已在界面上询问过，新进程不再重复弹窗。</summary>
    public const string ChosenArgument = "--debug-options-chosen";

    public bool Diagnostics { get; init; }

    public bool ShellLog { get; init; }

    public bool FetchSymbols { get; init; }

    public bool Any => Diagnostics || ShellLog || FetchSymbols;

    /// <summary>转成启动参数；无论是否勾选都会带上「已询问」标记。</summary>
    public IEnumerable<string> ToArguments()
    {
        yield return ChosenArgument;
        if (Diagnostics) yield return DiagnosticsArgument;
        if (ShellLog) yield return ShellLogArgument;
        if (FetchSymbols) yield return SymbolsArgument;
    }

    public static DebugStartupOptions FromCommandLine(IReadOnlyList<string> args) => new()
    {
        Diagnostics = args.Contains(DiagnosticsArgument),
        ShellLog = args.Contains(ShellLogArgument),
        FetchSymbols = args.Contains(SymbolsArgument)
    };

    /// <summary>启动参数里是否已经带有询问结果。</summary>
    public static bool OptionsChosen(IReadOnlyList<string> args) => args.Contains(ChosenArgument);

    /// <summary>日志里展示的选项摘要。</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (Diagnostics) parts.Add("诊断包");
        if (ShellLog) parts.Add("Shell 日志");
        if (FetchSymbols) parts.Add("PDB 符号");
        return parts.Count == 0 ? "无附加选项（仅详细日志）" : string.Join("、", parts);
    }
}
