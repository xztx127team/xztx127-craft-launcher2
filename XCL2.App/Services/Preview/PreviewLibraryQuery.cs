using System.Globalization;
using XCL2.Preview;

namespace XCL2.App.Services.Preview;

/// <summary>Immutable search index shared by filter jobs for one directory scan.</summary>
internal sealed class PreviewLibraryQuery
{
    private sealed record Row(PreviewInstance Instance, string SearchText, string HiddenKey);
    private readonly Row[] _ascending;
    private readonly Row[] _descending;
    private readonly CompareInfo _compare;

    private PreviewLibraryQuery(Row[] ascending, Row[] descending, CompareInfo compare, string[] loaders)
        => (_ascending, _descending, _compare, Loaders) = (ascending, descending, compare, loaders);

    internal static PreviewLibraryQuery Empty { get; } =
        new([], [], CultureInfo.InvariantCulture.CompareInfo, []);

    internal string[] Loaders { get; }

    internal static PreviewLibraryQuery Create(IEnumerable<PreviewInstance> instances, CultureInfo culture, CancellationToken token)
    {
        var rows = new List<Row>();
        foreach (var instance in instances)
        {
            token.ThrowIfCancellationRequested();
            rows.Add(new(instance, string.Join(" ", instance.Name, instance.Version, instance.Loader),
                InstanceDeletionService.BuildKey(instance.Root, instance.Name)));
        }
        var comparer = StringComparer.Create(culture, ignoreCase: true);
        var loaders = rows.Select(row => row.Instance.Loader).Distinct(comparer).OrderBy(name => name, comparer).ToArray();
        // Keep root ordering stable for identically named instances in either direction.
        var ascending = rows.OrderBy(row => row.Instance.Name, comparer)
            .ThenBy(row => row.Instance.Root, StringComparer.OrdinalIgnoreCase).ToArray();
        token.ThrowIfCancellationRequested();
        var descending = rows.OrderByDescending(row => row.Instance.Name, comparer)
            .ThenBy(row => row.Instance.Root, StringComparer.OrdinalIgnoreCase).ToArray();
        return new(ascending, descending, culture.CompareInfo, loaders);
    }

    internal PreviewInstance[] Filter(string query, string? loader, bool descending,
        bool installedOnly, string[] hiddenKeys, CancellationToken token)
    {
        var hidden = hiddenKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace |
            CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;
        var matches = new List<PreviewInstance>();
        foreach (var row in descending ? _descending : _ascending)
        {
            token.ThrowIfCancellationRequested();
            if (installedOnly && !row.Instance.Installed || loader != null && row.Instance.Loader != loader ||
                hidden.Contains(row.HiddenKey)) continue;
            if (words.Length == 0 || words.All(word => _compare.IndexOf(row.SearchText, word, options) >= 0))
                matches.Add(row.Instance);
        }
        return matches.ToArray();
    }
}
