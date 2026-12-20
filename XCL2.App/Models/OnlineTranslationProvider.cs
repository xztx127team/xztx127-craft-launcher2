using System.Text.Json.Serialization;

namespace XCL2.App.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
// Keep the historical numeric identities when importing older configurations.
internal enum OnlineTranslationProviderKind { GooglePublic = 1, LibreTranslate = 4, MyMemory = 5, Apertium = 6 }

internal sealed class OnlineTranslationProvider
{
    public OnlineTranslationProviderKind Kind { get; set; }
    public bool Enabled { get; set; }
    public string Endpoint { get; set; } = "";
    [JsonIgnore] public string Name => Kind switch
    {
        OnlineTranslationProviderKind.GooglePublic => "Google 公共翻译（非官方接口）",
        OnlineTranslationProviderKind.LibreTranslate => "LibreTranslate / 匿名自托管",
        OnlineTranslationProviderKind.MyMemory => "MyMemory / 匿名少量补译",
        OnlineTranslationProviderKind.Apertium => "Apertium / 有限语言对",
        _ => "未知翻译服务"
    };
    internal OnlineTranslationProvider Clone() => (OnlineTranslationProvider)MemberwiseClone();
}
