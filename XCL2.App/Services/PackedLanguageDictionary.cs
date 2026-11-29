using System.IO;
using System.Windows;
using System.Windows.Markup;

namespace XCL2.App.Services;

/// <summary>The small BAML at each original language URI loads its own dictionary entries on demand.</summary>
public sealed class PackedLanguageDictionary : ResourceDictionary
{
    private string _languageCode = "";

    public string LanguageCode
    {
        get => _languageCode;
        set
        {
            if (_languageCode == value) return;
            using var content = LocalizationJsonCatalog.OpenBuiltIn(typeof(PackedLanguageDictionary).Assembly,
                $"Lang.{value}.xaml") ?? throw new InvalidDataException($"Missing language dictionary: {value}.");
            if (XamlReader.Load(content) is not ResourceDictionary source)
                throw new InvalidDataException($"Invalid language dictionary: {value}.");

            Clear();
            foreach (var key in source.Keys) Add(key, source[key]);
            _languageCode = value;
        }
    }
}
