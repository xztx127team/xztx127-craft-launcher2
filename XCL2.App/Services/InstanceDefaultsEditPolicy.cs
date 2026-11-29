namespace XCL2.App.Services;

/// <summary>Keep independent settings editors from overwriting values they never changed.</summary>
public static class InstanceDefaultsEditPolicy
{
    public static IReadOnlyList<string> ChangedKeys(IReadOnlyDictionary<string,string> opened,
        IReadOnlyDictionary<string,string> draft,IReadOnlyDictionary<string,string> current)
        => draft.Where(pair=>(!opened.TryGetValue(pair.Key,out var original)||original!=pair.Value)
            && (!current.TryGetValue(pair.Key,out var present)||present!=pair.Value)).Select(pair=>pair.Key).ToArray();

    public static bool IsWorldFolderName(string value)
    {
        if(value.Length==0)return true;
        if(value is "." or ".." || value.Any(c=>c<' ' || "<>:\"/\\|?*".Contains(c)) || value.EndsWith('.') || value.EndsWith(' '))return false;
        var stem=value.Split('.')[0].ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") && !(stem.Length==4 && (stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal)) && (stem[3]>='1'&&stem[3]<='9' || stem[3] is '¹' or '²' or '³'));
    }
}
