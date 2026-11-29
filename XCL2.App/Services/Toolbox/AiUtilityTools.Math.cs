using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services;

internal static partial class AiUtilityTools
{
    private static void RegisterMath(AiToolRegistry r)
    {
        r.Add("math_calculate", "utility", "计算仅含数字、科学计数法、括号及 + - * / % ^ 的算术表达式，^ 表示乘方且右结合。", "expression:string", AiToolScope.Pure,
            (c, a, ct) => AiToolResult.Json(new Calculator(Str(a, "expression", 512)).Calculate()));
        r.Add("math_describe", "utility", "汇总一组数的计数、总和、均值、最小值、最大值、中位数及样本标准差。", "values:array", AiToolScope.Pure,
            (c, a, ct) => Describe(Numbers(a, "values")));
        r.Add("math_percentile", "utility", "计算第 p 个百分位数，p 取 0 至 100，在排序后的相邻值间线性插值。", "values:array p:number", AiToolScope.Pure,
            (c, a, ct) => Percentile(a));
        r.Add("math_weighted_mean", "utility", "根据非负权重求加权均值，两个数组等长且至少一个权重大于零。", "values:array weights:array", AiToolScope.Pure,
            (c, a, ct) => WeightedMean(a));
        r.Add("math_moving_average", "utility", "计算等权滑动平均，只返回完整窗口。", "values:array window:int", AiToolScope.Pure,
            (c, a, ct) => MovingAverage(a));
        r.Add("math_linear_fit", "utility", "对成对的 x 和 y 值拟合最小二乘直线，给出斜率、截距和 R²。", "x:array y:array", AiToolScope.Pure,
            (c, a, ct) => LinearFit(a));
        r.Add("math_gcd_lcm", "utility", "计算两个十进制整数字符串（每项最多 256 位）的最大公约数及最小公倍数。", "left:string right:string", AiToolScope.Pure,
            (c, a, ct) => GcdLcm(a));
        r.Add("math_radix_convert", "utility", "将整数字符串从 from_base 转为 to_base，支持 2 至 36 进制及负数。", "value:string from_base:int to_base:int", AiToolScope.Pure,
            (c, a, ct) => ConvertRadix(a));
        r.Add("math_round_increment", "utility", "将数值舍入到指定正步长的倍数，mode 为 nearest（中点远离零）、floor 或 ceil。", "value:number step:number mode?:string", AiToolScope.Pure,
            (c, a, ct) => RoundIncrement(a));
        r.Add("math_percentage_change", "utility", "计算从 previous 到 current 的差值及变化百分比，百分比基数为 previous 的绝对值；零基数时百分比为空。", "previous:number current:number", AiToolScope.Pure,
            (c, a, ct) => PercentChange(a));
        r.Add("math_convert_unit", "utility", "同类换算，可用长度 mm cm m km in ft mi，时间 ms s min h d，存储 B KB MB GB KiB MiB GiB，温度 C F K。单位区分大小写。", "value:number from:string to:string", AiToolScope.Pure,
            (c, a, ct) => ConvertUnit(a));
        r.Add("math_histogram", "utility", "按等宽区间统计数字分布，bins 为 1 至 100，各区间左闭右开且最后一档包含最大值。", "values:array bins:int", AiToolScope.Pure,
            (c, a, ct) => Histogram(a));
    }

    // Fixed arithmetic grammar. Every recursive path passes the explicit depth guard.
    private sealed class Calculator(string expression)
    {
        private int pos;
        private bool Take(char ch)
        {
            while (pos < expression.Length && char.IsWhiteSpace(expression[pos])) pos++;
            if (pos == expression.Length || expression[pos] != ch) return false;
            pos++;
            return true;
        }
        internal double Calculate()
        {
            var result = Sum(0);
            while (pos < expression.Length && char.IsWhiteSpace(expression[pos])) pos++;
            return pos == expression.Length ? result : throw new FormatException($"第 {pos + 1} 个字符无效。");
        }
        private double Sum(int depth)
        {
            var value = Product(depth);
            while (true)
            {
                if (Take('+')) value = Finite(value + Product(depth));
                else if (Take('-')) value = Finite(value - Product(depth));
                else return value;
            }
        }
        private double Product(int depth)
        {
            var value = Unary(depth);
            while (true)
            {
                if (Take('*')) value = Finite(value * Unary(depth));
                else if (Take('/')) value = Finite(value / Unary(depth));
                else if (Take('%')) value = Finite(value % Unary(depth));
                else return value;
            }
        }
        private double Unary(int depth)
        {
            if (depth > 48) throw new FormatException("表达式嵌套过深。");
            if (Take('-')) return -Unary(depth + 1);
            if (Take('+')) return Unary(depth + 1);
            double value;
            if (Take('('))
            {
                value = Sum(depth + 1);
                if (!Take(')')) throw new FormatException("缺少右括号。");
            }
            else value = Literal();
            return Take('^') ? Finite(Math.Pow(value, Unary(depth + 1))) : value;
        }
        private double Literal()
        {
            var start = pos;
            while (pos < expression.Length && char.IsAsciiDigit(expression[pos])) pos++;
            if (pos < expression.Length && expression[pos] == '.')
            {
                pos++;
                while (pos < expression.Length && char.IsAsciiDigit(expression[pos])) pos++;
            }
            if (pos < expression.Length && (expression[pos] == 'e' || expression[pos] == 'E'))
            {
                pos++;
                if (pos < expression.Length && (expression[pos] == '+' || expression[pos] == '-')) pos++;
                while (pos < expression.Length && char.IsAsciiDigit(expression[pos])) pos++;
            }
            if (!double.TryParse(expression.AsSpan(start, pos - start), NumberStyles.Float, Invariant, out var value))
                throw new FormatException($"第 {start + 1} 个字符处需要数字。");
            return Finite(value);
        }
    }

    private static AiToolResult Describe(double[] values)
    {
        double mean = 0, m2 = 0, sum = 0;
        for (int i = 0; i < values.Length; i++)
        {
            sum = Finite(sum + values[i]);
            var delta = values[i] - mean;
            mean += delta / (i + 1);
            m2 += delta * (values[i] - mean);
        }
        Array.Sort(values);
        return AiToolResult.Json(new { count = values.Length, sum, min = values[0], max = values[^1],
            mean = Finite(mean), median = Interpolate(values, 50),
            sample_sd = values.Length == 1 ? (double?)null : Finite(Math.Sqrt(Math.Max(m2, 0) / (values.Length - 1))) });
    }

    private static double Interpolate(double[] sorted, double percent)
    {
        double position = (sorted.Length - 1) * percent / 100;
        int low = (int)position, high = (int)Math.Ceiling(position);
        var fraction = position - low;
        return Finite(sorted[low] * (1 - fraction) + sorted[high] * fraction);
    }

    private static AiToolResult Percentile(JsonElement a)
    {
        var values = Numbers(a, "values");
        var p = Number(a, "p");
        if (p < 0 || p > 100) throw new ArgumentException("p 取值范围为 0 至 100。");
        Array.Sort(values);
        return AiToolResult.Json(Interpolate(values, p));
    }

    private static AiToolResult WeightedMean(JsonElement a)
    {
        var values = Numbers(a, "values");
        var weights = Numbers(a, "weights");
        if (weights.Length != values.Length || weights.Any(w => w < 0) || weights.Max() == 0)
            throw new ArgumentException("权重数组必须等长、非负并至少包含一个正值。");
        var scale = weights.Max();
        var total = weights.Sum(w => w / scale);
        var result = values.Select((v, i) => v * ((weights[i] / scale) / total)).Sum();
        return AiToolResult.Json(Finite(result));
    }

    private static AiToolResult MovingAverage(JsonElement a)
    {
        var values = Numbers(a, "values");
        var window = IntIn(a, "window", 1, values.Length);
        var means = new double[values.Length - window + 1];
        double sum = 0;
        for (var i = 0; i < values.Length; i++)
        {
            if (i >= window) sum -= values[i - window] / window;
            sum = Finite(sum + values[i] / window);
            if (i + 1 >= window) means[i + 1 - window] = sum;
        }
        return AiToolResult.Json(means);
    }

    private static AiToolResult LinearFit(JsonElement a)
    {
        var x = Numbers(a, "x");
        var y = Numbers(a, "y");
        if (x.Length < 2 || x.Length != y.Length) throw new ArgumentException("x、y 需等长，且至少包含两个观测值。");
        var xMean = Finite(x.Average());
        var yMean = Finite(y.Average());
        double xx = 0, xy = 0, yy = 0;
        for (var i = 0; i < x.Length; i++)
        {
            double dx = x[i] - xMean, dy = y[i] - yMean;
            xx = Finite(xx + dx * dx);
            xy = Finite(xy + dx * dy);
            yy = Finite(yy + dy * dy);
        }
        if (xx == 0) throw new ArgumentException("x 值必须存在变化。");
        var slope = Finite(xy / xx);
        return AiToolResult.Json(new { slope, intercept = Finite(yMean - slope * xMean),
            r_squared = yy == 0 ? (double?)null : Math.Clamp(Finite(Math.Pow(xy / Math.Sqrt(xx) / Math.Sqrt(yy), 2)), 0, 1) });
    }

    private static AiToolResult GcdLcm(JsonElement a)
    {
        BigInteger Parse(string key) => BigInteger.Abs(BigInteger.Parse(Nonempty(a, key, 256), NumberStyles.AllowLeadingSign, Invariant));
        var left = Parse("left");
        var right = Parse("right");
        var gcd = BigInteger.GreatestCommonDivisor(left, right);
        var lcm = gcd.IsZero ? BigInteger.Zero : left / gcd * right;
        return AiToolResult.Json(new { gcd = gcd.ToString(Invariant), lcm = lcm.ToString(Invariant) });
    }

    private static AiToolResult ConvertRadix(JsonElement a)
    {
        const string digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var input = Nonempty(a, "value", 512).ToUpperInvariant();
        int from = IntIn(a, "from_base", 2, 36), to = IntIn(a, "to_base", 2, 36);
        bool negative = input[0] == '-';
        var start = negative || input[0] == '+' ? 1 : 0;
        if (start == input.Length) throw new FormatException("需要至少一个数字。");
        var number = BigInteger.Zero;
        foreach (var ch in input.AsSpan(start))
        {
            int digit = digits.IndexOf(ch);
            if (digit < 0 || digit >= from) throw new FormatException("输入含有超出原进制的数字。");
            number = number * from + digit;
        }
        var output = new StringBuilder();
        do
        {
            number = BigInteger.DivRem(number, to, out var rem);
            output.Append(digits[(int)rem]);
        } while (!number.IsZero);
        if (negative && (output.Length != 1 || output[0] != '0')) output.Append('-');
        return AiToolResult.Text(new string(output.ToString().Reverse().ToArray()));
    }

    private static AiToolResult RoundIncrement(JsonElement a)
    {
        // Decimal arithmetic preserves user-entered decimal grid boundaries such as 1.005 / 0.01.
        var value = a.GetProperty("value").GetDecimal();
        var step = a.GetProperty("step").GetDecimal();
        if (step <= 0) throw new ArgumentException("step 必须为正数。");
        var scaled = value / step;
        var multiple = Choice(a, "mode", "nearest") switch
        {
            "nearest" => Math.Round(scaled, MidpointRounding.AwayFromZero),
            "floor" => Math.Floor(scaled), "ceil" => Math.Ceiling(scaled),
            _ => throw new ArgumentException("未知舍入模式。")
        };
        return AiToolResult.Json(multiple * step);
    }

    private static AiToolResult PercentChange(JsonElement a)
    {
        double from = Number(a, "previous"), to = Number(a, "current");
        var difference = Finite(to - from);
        return AiToolResult.Json(new { difference, percent = from == 0 ? (double?)null : Finite(difference / Math.Abs(from) * 100) });
    }

    private static (int Family, double Factor, double Offset) Unit(string unit) => unit switch
    {
        "mm" => (1, .001, 0), "cm" => (1, .01, 0), "m" => (1, 1, 0), "km" => (1, 1000, 0),
        "in" => (1, .0254, 0), "ft" => (1, .3048, 0), "mi" => (1, 1609.344, 0),
        "ms" => (2, .001, 0), "s" => (2, 1, 0), "min" => (2, 60, 0), "h" => (2, 3600, 0), "d" => (2, 86400, 0),
        "B" => (3, 1, 0), "KB" => (3, 1e3, 0), "MB" => (3, 1e6, 0), "GB" => (3, 1e9, 0),
        "KiB" => (3, 1024, 0), "MiB" => (3, 1048576, 0), "GiB" => (3, 1073741824, 0),
        "C" => (4, 1, 0), "F" => (4, 5.0 / 9, -32.0 * 5 / 9), "K" => (4, 1, -273.15),
        _ => throw new ArgumentException("不支持的单位：" + unit)
    };

    private static AiToolResult ConvertUnit(JsonElement a)
    {
        var from = Unit(Nonempty(a, "from", 8));
        var to = Unit(Nonempty(a, "to", 8));
        if (from.Family != to.Family) throw new ArgumentException("无法在不同维度之间换算。");
        return AiToolResult.Json(Finite((Number(a, "value") * from.Factor + (from.Offset - to.Offset)) / to.Factor));
    }

    private static AiToolResult Histogram(JsonElement a)
    {
        var values = Numbers(a, "values");
        var bins = IntIn(a, "bins", 1, 100);
        double min = values.Min(), max = values.Max();
        if (min == max) return AiToolResult.Json(new[] { new { low = min, high = max, count = values.Length } });
        var width = Finite((max - min) / bins);
        if (width == 0) throw new ArithmeticException("分档宽度太小。");
        var counts = new int[bins];
        foreach (var value in values) counts[Math.Clamp((int)((value - min) / width), 0, bins - 1)]++;
        return AiToolResult.Json(counts.Select((count, i) => new { low = min + width * i,
            high = i + 1 == bins ? max : min + width * (i + 1), count }));
    }
}
