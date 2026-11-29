using System.Globalization;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services;

internal static partial class AiUtilityTools
{
    private const int TextLimit = 32_768;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static void Register(AiToolRegistry r)
    {
        RegisterText(r);
        RegisterCodecs(r);
        RegisterMath(r);
        RegisterTimeAndColor(r);
        RegisterAdvanced(r);
    }

    private static string Str(JsonElement args, string key, int limit = TextLimit)
    {
        var element = args.GetProperty(key);
        if (element.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"{key} 必须是字符串。");
        var value = element.GetString()!;
        if (value.Length > limit)
            throw new ArgumentException($"{key} 最多允许 {limit} 个 UTF-16 代码单元。");
        return value;
    }

    private static string Nonempty(JsonElement args, string key, int limit = TextLimit)
    {
        var value = Str(args, key, limit);
        return value.Length == 0 ? throw new ArgumentException($"{key} 必须非空。") : value;
    }

    private static string Choice(JsonElement args, string key, string fallback)
        => args.TryGetProperty(key, out _) ? Str(args, key, 128).ToLowerInvariant() : fallback;

    private static bool Flag(JsonElement args, string key)
        => args.TryGetProperty(key, out var value) && value.GetBoolean();

    private static int IntIn(JsonElement args, string key, int min, int max, int? fallback = null)
    {
        if (fallback.HasValue && !args.TryGetProperty(key, out _)) return fallback.Value;
        if (!args.GetProperty(key).TryGetInt32(out var value) || value < min || value > max)
            throw new ArgumentException($"{key} 取值范围为 {min} 至 {max}。");
        return value;
    }

    private static double Number(JsonElement args, string key)
        => Finite(args.GetProperty(key).GetDouble());

    private static double Finite(double value) => double.IsFinite(value)
        ? value : throw new ArithmeticException("数值超出有限浮点数范围。");

    private static double[] Numbers(JsonElement args, string key)
    {
        var values = args.GetProperty(key);
        if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() is < 1 or > 4096)
            throw new ArgumentException($"{key} 需要 1 至 4096 个数值。");
        return values.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Number
            ? Finite(v.GetDouble()) : throw new ArgumentException($"{key} 中含有非数值。")).ToArray();
    }

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');
    private static StringComparison Comparison(JsonElement args) => Flag(args, "ignore_case")
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string Bounded(string output)
        => output.Length <= TextLimit ? output : throw new ArgumentException($"结果超出 {TextLimit} 字符，请分段操作。");
}
