using System.Globalization;

namespace ClassDock;

/// <summary>函数公式：用 SharpMath 做输入合法性检查，再编译成可求值的委托供自由绘制。</summary>
internal static class FunctionFormula
{
    /// <summary>当前生效的函数，几何图形里的「函数图像」取样时读它。</summary>
    public static Func<double, double>? Sampler { get; private set; }

    public static string CurrentText { get; private set; } = "sin(x)";

    /// <summary>检查输入并编译；成功时同时更新 <see cref="Sampler"/>。</summary>
    public static bool TryApply(string text, out string error)
    {
        error = "";
        string formula = (text ?? "").Trim();
        if (formula.Length == 0)
        {
            error = "请输入函数表达式，例如 sin(x) + x^2";
            return false;
        }
        if (formula.StartsWith("y=", StringComparison.OrdinalIgnoreCase)) formula = formula[2..].Trim();
        if (formula.StartsWith("f(x)=", StringComparison.OrdinalIgnoreCase)) formula = formula[5..].Trim();

        // SharpMath（CSharpMath）先做一次 LaTeX 语法检查，括号/上下标不合法会直接报错
        try
        {
            var (mathList, parseError) = CSharpMath.Atom.LaTeXParser.MathListFromLaTeX(formula);
            if (!string.IsNullOrEmpty(parseError))
            {
                error = $"公式格式不合法：{parseError}";
                return false;
            }
            if (mathList is null || mathList.Count == 0)
            {
                error = "公式无法解析";
                return false;
            }
        }
        catch (Exception ex)
        {
            error = $"公式格式不合法：{ex.Message}";
            return false;
        }

        if (!ExpressionCompiler.TryCompile(formula, out var function, out string detail))
        {
            error = detail;
            return false;
        }
        Sampler = function;
        CurrentText = formula;
        return true;
    }

    /// <summary>只读当前公式（用于重绘已有图形）。</summary>
    public static double Evaluate(double x) => Sampler?.Invoke(x) ?? double.NaN;
}

/// <summary>极简表达式编译器：支持 + - * / ^、括号、常见函数与常数，输出 x → y 的委托。</summary>
internal static class ExpressionCompiler
{
    private static readonly string[] FunctionNames =
    [
        "asin", "acos", "atan", "sinh", "cosh", "tanh", "sin", "cos", "tan", "cot",
        "sqrt", "abs", "exp", "ln", "lg", "log", "floor", "ceil", "round"
    ];

    public static bool TryCompile(string text, out Func<double, double>? function, out string error)
    {
        function = null;
        error = "";
        try
        {
            var parser = new Parser(text);
            var node = parser.ParseExpression();
            parser.SkipSpaces();
            if (!parser.AtEnd)
            {
                error = $"无法识别的位置：{text[parser.Position..]}";
                return false;
            }
            function = node;
            return true;
        }
        catch (FormatException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private sealed class Parser(string text)
    {
        private readonly string _text = text.ToLowerInvariant();
        private int _index;

        public int Position => _index;

        public bool AtEnd => _index >= _text.Length;

        public void SkipSpaces()
        {
            while (!AtEnd && char.IsWhiteSpace(_text[_index])) _index++;
        }

        public Func<double, double> ParseExpression()
        {
            var left = ParseTerm();
            while (true)
            {
                SkipSpaces();
                if (AtEnd) return left;
                char c = _text[_index];
                if (c != '+' && c != '-') return left;
                _index++;
                var right = ParseTerm();
                var previous = left;
                left = c == '+'
                    ? x => previous(x) + right(x)
                    : x => previous(x) - right(x);
            }
        }

        private Func<double, double> ParseTerm()
        {
            var left = ParseUnary();
            while (true)
            {
                SkipSpaces();
                if (AtEnd) return left;
                char c = _text[_index];
                if (c != '*' && c != '/')
                {
                    // 支持 2x、3sin(x) 这类省略乘号写法
                    if (char.IsLetter(c) || c == '(' || char.IsDigit(c)) { }
                    else return left;
                    var implicitRight = ParseUnary();
                    var previousImplicit = left;
                    left = x => previousImplicit(x) * implicitRight(x);
                    continue;
                }
                _index++;
                var right = ParseUnary();
                var previous = left;
                left = c == '*'
                    ? x => previous(x) * right(x)
                    : x => previous(x) / right(x);
            }
        }

        private Func<double, double> ParseUnary()
        {
            SkipSpaces();
            if (!AtEnd && _text[_index] == '-')
            {
                _index++;
                var inner = ParseUnary();
                return x => -inner(x);
            }
            if (!AtEnd && _text[_index] == '+')
            {
                _index++;
                return ParseUnary();
            }
            return ParsePower();
        }

        private Func<double, double> ParsePower()
        {
            var baseValue = ParsePrimary();
            SkipSpaces();
            if (AtEnd || _text[_index] != '^') return baseValue;
            _index++;
            var exponent = ParseUnary();
            return x => Math.Pow(baseValue(x), exponent(x));
        }

        private Func<double, double> ParsePrimary()
        {
            SkipSpaces();
            if (AtEnd) throw new FormatException("表达式不完整");

            char c = _text[_index];
            if (c == '(')
            {
                _index++;
                var inner = ParseExpression();
                SkipSpaces();
                if (AtEnd || _text[_index] != ')') throw new FormatException("括号没有闭合");
                _index++;
                return inner;
            }

            if (char.IsDigit(c) || c == '.')
            {
                int start = _index;
                while (!AtEnd && (char.IsDigit(_text[_index]) || _text[_index] == '.')) _index++;
                string number = _text[start.._index];
                if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                    throw new FormatException($"数字不合法：{number}");
                return _ => value;
            }

            if (char.IsLetter(c))
            {
                int start = _index;
                while (!AtEnd && char.IsLetter(_text[_index])) _index++;
                string name = _text[start.._index];

                if (name == "x") return x => x;
                if (name == "pi") return _ => Math.PI;
                if (name == "e") return _ => Math.E;

                // 函数名后面必须紧跟括号（允许 sin x 这种单参数写法）
                SkipSpaces();
                bool isKnown = FunctionNames.Contains(name);
                if (!isKnown && !AtEnd && _text[_index] == '(')
                    throw new FormatException($"不认识的函数：{name}");
                if (!isKnown) throw new FormatException($"不认识的符号：{name}");

                Func<double, double> argument;
                if (!AtEnd && _text[_index] == '(')
                {
                    _index++;
                    argument = ParseExpression();
                    SkipSpaces();
                    if (AtEnd || _text[_index] != ')') throw new FormatException("函数括号没有闭合");
                    _index++;
                }
                else argument = ParsePrimary();

                return name switch
                {
                    "sin" => x => Math.Sin(argument(x)),
                    "cos" => x => Math.Cos(argument(x)),
                    "tan" => x => Math.Tan(argument(x)),
                    "cot" => x => 1 / Math.Tan(argument(x)),
                    "asin" => x => Math.Asin(argument(x)),
                    "acos" => x => Math.Acos(argument(x)),
                    "atan" => x => Math.Atan(argument(x)),
                    "sinh" => x => Math.Sinh(argument(x)),
                    "cosh" => x => Math.Cosh(argument(x)),
                    "tanh" => x => Math.Tanh(argument(x)),
                    "sqrt" => x => Math.Sqrt(argument(x)),
                    "abs" => x => Math.Abs(argument(x)),
                    "exp" => x => Math.Exp(argument(x)),
                    "ln" => x => Math.Log(argument(x)),
                    "lg" or "log" => x => Math.Log10(argument(x)),
                    "floor" => x => Math.Floor(argument(x)),
                    "ceil" => x => Math.Ceiling(argument(x)),
                    _ => x => Math.Round(argument(x))
                };
            }

            throw new FormatException($"无法识别的字符：{c}");
        }
    }
}
