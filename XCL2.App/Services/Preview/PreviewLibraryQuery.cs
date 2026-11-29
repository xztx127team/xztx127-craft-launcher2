using System.Globalization;
using XCL2.Preview;

namespace XCL2.App.Services.Preview;

internal static class PreviewLibraryQuery
{
    internal static PreviewInstance[] Filter(IEnumerable<PreviewInstance> instances, string? query,
        string? loader, bool descending, bool installedOnly)
    {
        var words = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matching = instances.Where(instance => (!installedOnly || instance.Installed)
            && (string.IsNullOrEmpty(loader) || instance.Loader == loader));
        if (words.Length > 0)
        {
            var compare = CultureInfo.CurrentCulture.CompareInfo;
            const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace
                | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;
            matching = matching.Where(instance =>
            {
                var text = string.Join(" ", instance.Name, instance.Version, instance.Loader);
                return words.All(word => compare.IndexOf(text, word, options) >= 0);
            });
        }
        return (descending ? matching.OrderByDescending(instance => instance.Name, StringComparer.CurrentCultureIgnoreCase)
            : matching.OrderBy(instance => instance.Name, StringComparer.CurrentCultureIgnoreCase))
            .ThenBy(instance => instance.Root, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
