namespace XCL2.App.Services;

/// <summary>Describe only version ordering that can be established without guessing vendor suffixes.</summary>
internal static class ComponentChangeDescription
{
    internal static string NormalizeVersion(string loader, string minecraft, string? version)
    {
        var value = version?.Trim() ?? "";
        return loader == "Forge" && value.StartsWith(minecraft + "-", StringComparison.Ordinal)
            ? value[(minecraft.Length + 1)..] : value;
    }

    internal static string Describe(string currentMinecraft, string currentLoader, string? currentVersion,
        string targetMinecraft, string targetLoader, string? targetVersion, bool hasComponents, bool composite)
    {
        if (currentMinecraft != targetMinecraft) return "迁移游戏版本";
        if (targetLoader == "Vanilla") return hasComponents ? (composite ? "移除全部启动组件" : "移除组件") : "重新安装原版";
        if (!hasComponents) return "添加组件";
        if (composite || currentLoader != targetLoader) return "更换组件";
        var current = NormalizeVersion(currentLoader, currentMinecraft, currentVersion);
        var target = NormalizeVersion(targetLoader, targetMinecraft, targetVersion);
        if (target.Length == 0) return "选择组件版本";
        if (current == target) return "重新安装组件";
        var comparison = CompareNumeric(target, current);
        return comparison is < 0 ? "降级组件" : comparison is > 0 ? "更新组件" : "切换组件版本";
    }

    private static int? CompareNumeric(string left, string right)
    {
        var a = left.Split('.'); var b = right.Split('.');
        if (a.Any(p => p.Length == 0 || !p.All(char.IsAsciiDigit)) ||
            b.Any(p => p.Length == 0 || !p.All(char.IsAsciiDigit))) return null;
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            // Compare arbitrarily long numeric segments without overflow or lexical 9 > 10 bugs.
            var x = (i < a.Length ? a[i] : "0").TrimStart('0');
            var y = (i < b.Length ? b[i] : "0").TrimStart('0');
            var result = x.Length.CompareTo(y.Length);
            if (result == 0) result = string.CompareOrdinal(x, y);
            if (result != 0) return result;
        }
        return 0;
    }
}
