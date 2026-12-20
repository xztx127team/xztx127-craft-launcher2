using System.Collections.Frozen;
using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Markup;
using System.Windows;

namespace XCL2.App.Services;

public static partial class LocalizationService
{
    /// <summary>一种受支持的启动器界面语言：Code 是 BCP-47 风格的语言代码（同时也是
    /// Lang.&lt;Code&gt;.xaml 文件名的一部分），NativeName 是"用该语言自己书写"的显示名
    /// （语言选择弹窗按该展示，不做二次翻译——参照 Windows/主流系统的通行做法，
    /// 用户找自己母语时认的是母语拼写本身，不是当前界面语言翻译过的名字）。</summary>
    public sealed record LanguageOption(string Code, string NativeName, bool IsOnlineBeta = false, string? TranslationCode = null, bool Downloadable = false)
    {
        public string CultureTag => GetCultureTag(Code);
        public string OnlineTranslationCode => TranslationCode ?? Code.Split('-')[0];
    }

    /// <summary>
    /// 受支持的语言列表，顺序即语言选择弹窗里的显示顺序。
    /// 内置离线语言的资源位于 Resources/Lang/；Downloadable 项使用配置目录内的独立语言包。
    /// IsOnlineBeta=true 的额外语言不捆绑语言包，首次选择需要明确同意联网；
    /// 离线语言绝不会走在线翻译服务。
    /// </summary>
    public static readonly LanguageOption[] SupportedLanguages =
    {
        new("zh-Hans", "简体中文"),
        new("zh-yy", "简体中文（音译）"),
        new("zh-microsoft", "简体中文（Microsoft）"),
        new("zh-Hant", "繁體中文"),
        new("yue-Hant", "粵語（繁體）"),
        new("bo-CN", "བོད་ཡིག"),
        new("zh-wy", "中文（文言）"),
        new("en-US", "English (United States)"),
        new("en-GB", "English (United Kingdom)"),
        new("de-DE", "Deutsch (Deutschland)"),
        new("fr-FR", "Français (France)"),
        new("it-IT", "Italiano (Italia)"),
        new("sv-SE", "Svenska (Sverige)"),
        new("ja-JP", "日本語（日本）"),
        new("ko-KR", "한국어(대한민국)"),
        // 新增一批欧洲/拉美/东南亚语言。排序沿用本列表既有的思路：中文族 → 英语族 →
        // 其余拉丁字母语言 → 西里尔字母 → CJK。这几种放在欧洲语言那一段的后面，
        // 不插到 ja/ko 前面，避免改动已有条目的相对位置（老用户按位置记忆的肌肉记忆会失效）。
        new("es-ES", "Español (España)"),
        new("es-419", "Español (Latinoamérica)"),
        new("pt-PT", "Português (Portugal)"),
        new("pt-BR", "Português (Brasil)"),
        new("pl-PL", "Polski"),
        new("tr-TR", "Türkçe"),
        // 本次新增第二批欧洲语言 + 印地语：跟上面 es/pt/pl/tr 一样是拉丁字母语言，紧跟着放在
        // 同一段里；印地语（天城文）单独放这一小段最后，不搀进拉丁字母那几个中间，
        // 理由跟 ar-SA 放最后一致——自成一套文字系统，且目前项目未对它做 FlowDirection/
        // 字体覆盖之外的排版适配（天城文是从左到右书写，不需要 RTL，但连字/组合字符渲染
        // 依赖系统字体，Windows 默认字体基本都带，一般不需要额外处理）。
        new("nl-NL", "Nederlands"),
        new("cs-CZ", "Čeština"),
        new("hu-HU", "Magyar"),
        new("ro-RO", "Română"),
        new("da-DK", "Dansk"),
        new("nb-NO", "Norsk bokmål"),
        new("fi-FI", "Suomi"),
        new("hi-IN", "हिन्दी"),
        new("id-ID", "Bahasa Indonesia"),
        new("ms-MY", "Bahasa Melayu"),
        new("fil-PH", "Filipino"),
        new("ru-RU", "Русский"),

        new("uk-UA", "Українська"),
        new("vi-VN", "Tiếng Việt", Downloadable: true),
        new("th-TH", "ไทย", Downloadable: true),
        new("ar-SA", "العربية", Downloadable: true),
        new("bg-BG", "Български", Downloadable: true),
        new("ca-ES", "Català", Downloadable: true),
        new("ca-ES-valencia", "Valencià", IsOnlineBeta: true, TranslationCode: "cat_valencia"),
        new("el-GR", "Ελληνικά", Downloadable: true),
        new("et-EE", "Eesti", Downloadable: true),
        new("he-IL", "עברית", Downloadable: true),
        new("hr-HR", "Hrvatski", Downloadable: true),
        new("lt-LT", "Lietuvių", Downloadable: true),
        new("lv-LV", "Latviešu", Downloadable: true),
        new("sk-SK", "Slovenčina", Downloadable: true),
        new("sl-SI", "Slovenščina", Downloadable: true),
        new("sr-Cyrl-RS", "Српски (ћирилица)", Downloadable: true),
        new("bn-BD", "বাংলা", Downloadable: true),
        new("fa-IR", "فارسی", Downloadable: true),
        new("ta-IN", "தமிழ்", Downloadable: true),
        new("sq-AL", "Shqip", Downloadable: true),
        new("sw-KE", "Kiswahili", Downloadable: true),
        new("af-ZA", "Afrikaans", Downloadable: true),
        new("ast-ES", "Asturianu", Downloadable: true),
        new("be-BY", "Беларуская", Downloadable: true),
        new("eo", "Esperanto", Downloadable: true),
        new("eu-ES", "Euskara", Downloadable: true),
        new("gl-ES", "Galego", Downloadable: true),
        new("gu-IN", "ગુજરાતી", Downloadable: true),
        new("hy-AM", "Հայերեն", Downloadable: true),
        new("is-IS", "Íslenska", Downloadable: true),
        new("ka-GE", "ქართული", Downloadable: true),
        new("mk-MK", "Македонски", Downloadable: true),
        new("mr-IN", "मराठी", Downloadable: true),
        new("nn-NO", "Norsk nynorsk", Downloadable: true),
        new("oc-FR", "Occitan", Downloadable: true),
        new("ur-PK", "اردو", Downloadable: true),
        new("pa-IN", "ਪੰਜਾਬੀ", Downloadable: true),
        new("ne-NP", "नेपाली", Downloadable: true),
        new("kn-IN", "ಕನ್ನಡ", Downloadable: true),
        new("ml-IN", "മലയാളം", Downloadable: true),
        new("te-IN", "తెలుగు", Downloadable: true),
        new("or-IN", "ଓଡ଼ିଆ", Downloadable: true),
        new("as-IN", "অসমীয়া", Downloadable: true),
        new("sd-Arab-PK", "سنڌي", Downloadable: true),
        new("si-LK", "සිංහල", Downloadable: true),
        new("my-MM", "မြန်မာဘာသာ", Downloadable: true),
        new("km-KH", "ភាសាខ្មែរ", Downloadable: true),
        new("lo-LA", "ພາສາລາວ", Downloadable: true),
        new("az-Latn-AZ", "Azərbaycanca", Downloadable: true),
        new("kk-KZ", "Қазақша", Downloadable: true),
        new("uz-Latn-UZ", "Oʻzbekcha", Downloadable: true),
        new("mn-MN", "Монгол", Downloadable: true),
        new("cy-GB", "Cymraeg", Downloadable: true),
        new("ga-IE", "Gaeilge", Downloadable: true),
        new("mt-MT", "Malti", Downloadable: true),
        new("am-ET", "አማርኛ", Downloadable: true),
        // 16 additional UI locales: translated common controls/navigation with English fallback for unreviewed strings.
        new("bs-BA", "Bosanski", Downloadable: true),
        new("lb-LU", "Lëtzebuergesch", Downloadable: true),
        new("fy-NL", "Frysk", Downloadable: true),
        new("ha-NG", "Hausa", Downloadable: true),
        new("yo-NG", "Yorùbá", Downloadable: true),
        new("ig-NG", "Igbo", Downloadable: true),
        new("zu-ZA", "isiZulu", Downloadable: true),
        new("xh-ZA", "isiXhosa", Downloadable: true),
        new("so-SO", "Soomaali", Downloadable: true),
        new("mi-NZ", "Te reo Māori", Downloadable: true),
        new("haw-US", "ʻŌlelo Hawaiʻi", Downloadable: true),
        new("jv-ID", "Basa Jawa", Downloadable: true),
        new("su-ID", "Basa Sunda", Downloadable: true),
        new("ceb-PH", "Binisaya / Cebuano", Downloadable: true),
        new("ku-Latn-TR", "Kurdî (Kurmancî)", Downloadable: true),
        new("tg-Cyrl-TJ", "Тоҷикӣ", Downloadable: true),
        // First 50 opt-in online beta locales: no bundled translated catalogues.
        // They use an English offline fallback and cache only public UI string templates.
        new("ak-GH", "Akan", IsOnlineBeta: true, TranslationCode: "ak"),
        new("ay-BO", "Aymar aru", IsOnlineBeta: true, TranslationCode: "ay"),
        new("bm-ML", "Bamanankan", IsOnlineBeta: true, TranslationCode: "bm"),
        new("br-FR", "Brezhoneg", IsOnlineBeta: true, TranslationCode: "br"),
        new("co-FR", "Corsu", IsOnlineBeta: true, TranslationCode: "co"),
        new("dv-MV", "ދިވެހި", IsOnlineBeta: true, TranslationCode: "dv"),
        new("doi-IN", "डोगरी", IsOnlineBeta: true, TranslationCode: "doi"),
        new("ee-GH", "Eʋegbe", IsOnlineBeta: true, TranslationCode: "ee"),
        new("gn-PY", "Avañe'ẽ", IsOnlineBeta: true, TranslationCode: "gn"),
        new("ht-HT", "Kreyòl ayisyen", IsOnlineBeta: true, TranslationCode: "ht"),
        new("hmn-Latn", "Hmoob", IsOnlineBeta: true, TranslationCode: "hmn"),
        new("ilo-PH", "Ilokano", IsOnlineBeta: true, TranslationCode: "ilo"),
        new("kr-NG", "Kanuri", IsOnlineBeta: true, TranslationCode: "kr"),
        new("ky-KG", "Кыргызча", IsOnlineBeta: true, TranslationCode: "ky"),
        new("la", "Latina", IsOnlineBeta: true, TranslationCode: "la"),
        new("lg-UG", "Luganda", IsOnlineBeta: true, TranslationCode: "lg"),
        new("ln-CD", "Lingála", IsOnlineBeta: true, TranslationCode: "ln"),
        new("lus-IN", "Mizo ṭawng", IsOnlineBeta: true, TranslationCode: "lus"),
        new("mai-IN", "मैथिली", IsOnlineBeta: true, TranslationCode: "mai"),
        new("mg-MG", "Malagasy", IsOnlineBeta: true, TranslationCode: "mg"),
        new("mni-Mtei-IN", "ꯃꯤꯇꯩꯂꯣꯟ", IsOnlineBeta: true, TranslationCode: "mni-Mtei"),
        new("nso-ZA", "Sepedi", IsOnlineBeta: true, TranslationCode: "nso"),
        new("ny-MW", "Chichewa", IsOnlineBeta: true, TranslationCode: "ny"),
        new("om-ET", "Afaan Oromoo", IsOnlineBeta: true, TranslationCode: "om"),
        new("ps-AF", "پښتو", IsOnlineBeta: true, TranslationCode: "ps"),
        new("qu-PE", "Runasimi", IsOnlineBeta: true, TranslationCode: "qu"),
        new("rn-BI", "Ikirundi", IsOnlineBeta: true, TranslationCode: "rn"),
        new("rw-RW", "Ikinyarwanda", IsOnlineBeta: true, TranslationCode: "rw"),
        new("sa-IN", "संस्कृतम्", IsOnlineBeta: true, TranslationCode: "sa"),
        new("sm-WS", "Gagana Samoa", IsOnlineBeta: true, TranslationCode: "sm"),
        new("sn-ZW", "chiShona", IsOnlineBeta: true, TranslationCode: "sn"),
        new("st-ZA", "Sesotho", IsOnlineBeta: true, TranslationCode: "st"),
        new("ti-ET", "ትግርኛ", IsOnlineBeta: true, TranslationCode: "ti"),
        new("tk-TM", "Türkmençe", IsOnlineBeta: true, TranslationCode: "tk"),
        new("ts-ZA", "itsonga", IsOnlineBeta: true, TranslationCode: "ts"),
        new("tt-RU", "Татарча", IsOnlineBeta: true, TranslationCode: "tt"),
        new("ug-CN", "ئۇيغۇرچە", IsOnlineBeta: true, TranslationCode: "ug"),
        new("wo-SN", "Wolof", IsOnlineBeta: true, TranslationCode: "wo"),
        new("yi", "ייִדיש", IsOnlineBeta: true, TranslationCode: "yi"),
        new("yua-MX", "Maaya t'aan", IsOnlineBeta: true, TranslationCode: "yua"),
        new("ba-RU", "Башҡортса", IsOnlineBeta: true, TranslationCode: "ba"),
        new("bho-IN", "भोजपुरी", IsOnlineBeta: true, TranslationCode: "bho"),
        new("fo-FO", "Føroyskt", IsOnlineBeta: true, TranslationCode: "fo"),
        new("pap-CW", "Papiamentu", IsOnlineBeta: true, TranslationCode: "pap"),
        new("gd-GB", "Gàidhlig", IsOnlineBeta: true, TranslationCode: "gd"),
        new("kl-GL", "Kalaallisut", IsOnlineBeta: true, TranslationCode: "kl"),
        new("sat-Olck-IN", "ᱥᱟᱱᱛᱟᱲᱤ", IsOnlineBeta: true, TranslationCode: "sat"),
        new("se-NO", "Davvisámegiella", IsOnlineBeta: true, TranslationCode: "se"),
        new("tiv-NG", "Tiv", IsOnlineBeta: true, TranslationCode: "tiv"),
        new("tpi-PG", "Tok Pisin", IsOnlineBeta: true, TranslationCode: "tpi"),
        // 50 further opt-in locales. Codes: https://docs.cloud.google.com/translate/docs/languages
        // The selection probe checks the requested target before changing the active locale.
        new("ab-GE", "Аҧсшәа", IsOnlineBeta: true, TranslationCode: "ab"),
        new("ace-ID", "Bahsa Acèh", IsOnlineBeta: true, TranslationCode: "ace"),
        new("ach-UG", "Acholi", IsOnlineBeta: true, TranslationCode: "ach"),
        new("alz-UG", "Alur", IsOnlineBeta: true, TranslationCode: "alz"),
        new("awa-IN", "अवधी", IsOnlineBeta: true, TranslationCode: "awa"),
        new("ban-ID", "Basa Bali", IsOnlineBeta: true, TranslationCode: "ban"),
        new("btx-ID", "Cakap Karo", IsOnlineBeta: true, TranslationCode: "btx"),
        new("bts-ID", "Sahap Simalungun", IsOnlineBeta: true, TranslationCode: "bts"),
        new("bbc-ID", "Hata Batak Toba", IsOnlineBeta: true, TranslationCode: "bbc"),
        new("bem-ZM", "Ichibemba", IsOnlineBeta: true, TranslationCode: "bem"),
        new("bew-ID", "Bahasa Betawi", IsOnlineBeta: true, TranslationCode: "bew"),
        new("bik-PH", "Bikol", IsOnlineBeta: true, TranslationCode: "bik"),
        new("bua-RU", "Буряад хэлэн", IsOnlineBeta: true, TranslationCode: "bua"),
        new("cv-RU", "Чӑвашла", IsOnlineBeta: true, TranslationCode: "cv"),
        new("crh-UA", "Qırımtatarca", IsOnlineBeta: true, TranslationCode: "crh"),
        new("din-SS", "Thuɔŋjäŋ", IsOnlineBeta: true, TranslationCode: "din"),
        new("dov-ZW", "Dombe", IsOnlineBeta: true, TranslationCode: "dov"),
        new("dz-BT", "རྫོང་ཁ", IsOnlineBeta: true, TranslationCode: "dz"),
        new("fj-FJ", "Vosa Vakaviti", IsOnlineBeta: true, TranslationCode: "fj"),
        new("ff-SN", "Fulfulde", IsOnlineBeta: true, TranslationCode: "ff"),
        new("gaa-GH", "Gã", IsOnlineBeta: true, TranslationCode: "gaa"),
        new("cnh-MM", "Lai ṭong", IsOnlineBeta: true, TranslationCode: "cnh"),
        new("hil-PH", "Hiligaynon", IsOnlineBeta: true, TranslationCode: "hil"),
        new("hrx-BR", "Hunsrik", IsOnlineBeta: true, TranslationCode: "hrx"),
        new("pam-PH", "Kapampangan", IsOnlineBeta: true, TranslationCode: "pam"),
        new("cgg-UG", "Rukiga", IsOnlineBeta: true, TranslationCode: "cgg"),
        new("ktu-CD", "Kituba", IsOnlineBeta: true, TranslationCode: "ktu"),
        new("gom-IN", "कोंकणी", IsOnlineBeta: true, TranslationCode: "gom"),
        new("kri-SL", "Krio", IsOnlineBeta: true, TranslationCode: "kri"),
        new("ckb-IQ", "کوردیی ناوەندی", IsOnlineBeta: true, TranslationCode: "ckb"),
        new("ltg-LV", "Latgalīšu", IsOnlineBeta: true, TranslationCode: "ltg"),
        new("lij-IT", "Ligure", IsOnlineBeta: true, TranslationCode: "lij"),
        new("li-NL", "Limburgs", IsOnlineBeta: true, TranslationCode: "li"),
        new("lmo-IT", "Lombard", IsOnlineBeta: true, TranslationCode: "lmo"),
        new("luo-KE", "Dholuo", IsOnlineBeta: true, TranslationCode: "luo"),
        new("mak-ID", "Basa Mangkasara", IsOnlineBeta: true, TranslationCode: "mak"),
        new("chm-RU", "Олык марий", IsOnlineBeta: true, TranslationCode: "chm"),
        new("min-ID", "Baso Minangkabau", IsOnlineBeta: true, TranslationCode: "min"),
        new("nr-ZA", "isiNdebele", IsOnlineBeta: true, TranslationCode: "nr"),
        new("new-NP", "नेपाल भाषा", IsOnlineBeta: true, TranslationCode: "new"),
        new("nus-SS", "Thok Naath", IsOnlineBeta: true, TranslationCode: "nus"),
        new("pag-PH", "Pangasinan", IsOnlineBeta: true, TranslationCode: "pag"),
        new("rom", "Romani čhib", IsOnlineBeta: true, TranslationCode: "rom"),
        new("sg-CF", "Sängö", IsOnlineBeta: true, TranslationCode: "sg"),
        new("crs-SC", "Kreol Seselwa", IsOnlineBeta: true, TranslationCode: "crs"),
        new("shn-MM", "လိၵ်ႈတႆး", IsOnlineBeta: true, TranslationCode: "shn"),
        new("scn-IT", "Sicilianu", IsOnlineBeta: true, TranslationCode: "scn"),
        new("szl-PL", "Ślōnskŏ gŏdka", IsOnlineBeta: true, TranslationCode: "szl"),
        new("ss-SZ", "SiSwati", IsOnlineBeta: true, TranslationCode: "ss"),
        new("tet-TL", "Tetun", IsOnlineBeta: true, TranslationCode: "tet"),
    };

    public const string DefaultLanguageCode = "zh-Hans";

    private static string GetCultureTag(string code) => code is "zh-yy" or "zh-microsoft" or "zh-wy" ? "zh-Hans" : code;

    /// <summary>当前生效的语言代码。默认简体中文；ApplyForCurrentState 会同步更新该值。</summary>
    public static string CurrentLanguageCode { get; private set; } = DefaultLanguageCode;
    internal static bool CurrentPackMissing { get; private set; }

    /// <summary>语言切换完成后触发（在窗口刷新之后）。code-behind 里如果自己缓存过某个
    /// 字符串资源的值（没有用 DynamicResource 绑定，而是手动 GetString 取了一次），
    /// 应该订阅该事件、在回调里重新取值刷新自己缓存的那份。</summary>
    public static event Action? LanguageChanged;

    static LocalizationService()
    {
        // Windows created after the initial language application must inherit the same typography and direction.
        OnlineTranslationProviderSettings.SettingsChanged += OnOnlineTranslationSettingsChanged;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window window) ApplyWindowLocale(window, CultureInfo.CurrentUICulture);
            }));
    }

    private static void ApplyWindowLocale(Window window, CultureInfo culture)
    {
        window.Language = XmlLanguage.GetLanguage(culture.Name);
        if (window is Views.MainWindow || !WindowTreatmentPolicy.IsExempt(window))
            window.FlowDirection = culture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }

    /// <summary>兜底语言：任何语言缺 key 时都用英文补（见 Apply 里的回退链）。\n    /// 选英文而不是中文，是为了让非中文用户在遇到未翻译条目时至少能读懂。</summary>
    private const string FallbackLanguageCode = "en-US";

    private static IReadOnlyDictionary<string, string> _activeStrings =
        FrozenDictionary<string, string>.Empty;

    private static IReadOnlyDictionary<string, string> _activeBaseStrings = FrozenDictionary<string, string>.Empty;
    private static ResourceDictionary? _activeLanguageDictionary;
    private static IReadOnlyDictionary<string, string>? _builtInSourceStrings;

    /// <summary>Worker-safe trusted templates for validating imported/downloaded translations.</summary>
    public static async Task<IReadOnlyDictionary<string, string>> GetBuiltInSourceStringsSnapshotAsync(
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _builtInSourceStrings) is { } existing) return existing;
        var chinese = await LocalizationJsonCatalog.ReadBuiltInSnapshotAsync(DefaultLanguageCode, cancellation).ConfigureAwait(false);
        var english = await LocalizationJsonCatalog.ReadBuiltInSnapshotAsync(FallbackLanguageCode, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var combined = new Dictionary<string, string>(chinese, StringComparer.Ordinal);
        foreach (var pair in english) combined[pair.Key] = pair.Value;
        var snapshot = combined.ToFrozenDictionary(StringComparer.Ordinal);
        return Interlocked.CompareExchange(ref _builtInSourceStrings, snapshot, null) ?? snapshot;
    }

    private static ResourceDictionary LoadLanguageDictionary(string code)
    {
        // Materialize every string before attaching the dictionary. The runtime never
        // publishes private catalogue metadata or a half-populated ResourceDictionary.
        var dictionary = new ResourceDictionary();
        foreach (var pair in LocalizationJsonCatalog.ReadBuiltInSnapshot(code))
            dictionary[pair.Key] = pair.Value;
        return dictionary;
    }

    /// <summary>Immutable lookup shared by UI and worker threads; it never touches WPF objects.</summary>
    public static bool TryGetString(string key, out string value)
        => Volatile.Read(ref _activeStrings).TryGetValue(key, out value!);


    /// <summary>
    /// 根据配置里持久化的语言代码应用界面语言。传入非法/不支持的代码时兜底为简体中文，
    /// 不让配置文件被手改坏了之后直接崩溃或者显示成一堆资源键找不到的占位符。
    /// </summary>
    private static long _languageApplyVersion;

    public static void ApplyForCurrentState(string? persistedLanguageCode)
    {
        Interlocked.Increment(ref _languageApplyVersion);
        CancelUnconsentedOnlineTranslation();
        var requested = persistedLanguageCode?.Trim();
        var language = Array.Find(SupportedLanguages,
            option => string.Equals(option.Code, requested, StringComparison.OrdinalIgnoreCase));
        Apply(language?.Code ?? DefaultLanguageCode);
    }

    /// <summary>Prepare language files away from the UI; only publish the current request.</summary>
    public static async Task ApplyForCurrentStateAsync(string? persistedLanguageCode,
        CancellationToken cancellation = default)
    {
        var version = Interlocked.Increment(ref _languageApplyVersion);
        CancelUnconsentedOnlineTranslation();
        var selected = Array.Find(SupportedLanguages, option => string.Equals(option.Code,
            persistedLanguageCode?.Trim(), StringComparison.OrdinalIgnoreCase));
        var code = selected?.Code ?? DefaultLanguageCode;
        IReadOnlyDictionary<string, string>? downloaded = null;
        Exception? preparationError = null;
        foreach (var builtIn in new[] { DefaultLanguageCode, FallbackLanguageCode,
                     selected is { Downloadable: false, IsOnlineBeta: false } ? code : FallbackLanguageCode }.Distinct())
        {
            cancellation.ThrowIfCancellationRequested();
            try { await LocalizationJsonCatalog.ReadBuiltInSnapshotAsync(builtIn, cancellation).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
            catch (Exception error) { ErrorPresenter.LogFallback($"Prepare built-in language ({builtIn})", error); }
        }
        if (selected?.Downloadable == true)
        {
            try { downloaded = await Task.Run(() => DownloadedLanguagePacks.ReadLocal(code), cancellation).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
            catch (Exception error) { preparationError = error; }
        }
        cancellation.ThrowIfCancellationRequested();
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        await dispatcher.InvokeAsync(() =>
        {
            if (version != Volatile.Read(ref _languageApplyVersion) || cancellation.IsCancellationRequested) return;
            Apply(code, downloaded, preparationError);
        }, System.Windows.Threading.DispatcherPriority.Background, cancellation);
    }

    private static void Apply(string code, IReadOnlyDictionary<string, string>? preparedOptional = null,
        Exception? preparationError = null)
    {
        var app = Application.Current;
        if (app == null || app.Dispatcher.HasShutdownStarted) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.Invoke(() => Apply(code, preparedOptional, preparationError));
            return;
        }
        // Selecting the same bundled locale may retry translation, but must not
        // reparse all fallback resources or rebuild every visible page.
        if (code == CurrentLanguageCode && _activeLanguageDictionary is { } existing &&
            app.Resources.MergedDictionaries.Contains(existing) &&
            !SupportedLanguages.Any(language => language.Code == code && language.Downloadable))
        {
            StartOrCancelBetaTranslation(code, existing);
            return;
        }
        ResourceDictionary newDict;
        var optional = Array.Find(SupportedLanguages, language => language.Code == code)?.Downloadable == true;
        var missing = false;
        try
        {
            if (optional)
            {
                if (preparationError != null)
                    throw new InvalidDataException($"Unable to prepare language pack: {code}", preparationError);
                newDict = new ResourceDictionary();
                foreach (var (key, value) in preparedOptional ?? DownloadedLanguagePacks.ReadLocal(code))
                    newDict[key] = value;
            }
            else newDict = LoadLanguageDictionary(IsOnlineBeta(code) ? FallbackLanguageCode : code);
        }
        catch (Exception ex) when (optional)
        {
            // Preserve an existing user's saved selection when upgrading from a build
            // where this pack was bundled. Start in English and recover it in background.
            ErrorPresenter.LogFallback($"Load saved offline language pack ({code})", ex);
            newDict = new ResourceDictionary();
            missing = true;
        }
        catch (Exception ex)
        {
            ErrorPresenter.LogFallback($"Load built-in language ({code})", ex);
            var failures = new List<Exception> { ex };
            ResourceDictionary? fallback = null;
            foreach (var candidate in new[] { DefaultLanguageCode, FallbackLanguageCode })
            {
                if (candidate == code) continue;
                try
                {
                    fallback = LoadLanguageDictionary(candidate);
                    code = candidate;
                    break;
                }
                catch (Exception fallbackError)
                {
                    failures.Add(fallbackError);
                    ErrorPresenter.LogFallback($"Load built-in language fallback ({candidate})", fallbackError);
                }
            }
            if (fallback == null)
            {
                // A failed language switch must not discard the last usable interface.
                // On first startup there is no previous snapshot: report the actual
                // resource failures together rather than leaking the fallback exception.
                if (Volatile.Read(ref _activeStrings).Count > 0) return;
                throw new InvalidDataException("无法加载启动器内置中英文语言资源。请完整解压或重新安装启动器。",
                    new AggregateException(failures));
            }
            newDict = fallback;
        }

        if (!IsOnlineBeta(code)) DebugValidateKeys(newDict, code);

        if (code != DefaultLanguageCode)
        {
            try
            {
                var mergedDict = new ResourceDictionary();

                void Overlay(string langCode)
                {
                    try
                    {
                        foreach (var pair in LocalizationJsonCatalog.ReadBuiltInSnapshot(langCode))
                            mergedDict[pair.Key] = pair.Value;
                    }
                    catch (Exception ex) { ErrorPresenter.LogFallback($"Load language fallback ({langCode})", ex); }
                }

                // 回退链自下而上：英文打底 → （仅中文变体额外铺简体中文）→ 目标语言覆盖。
                //
                // 为什么用英文而不是中文打底：一个德国/日本/瑞典用户碰到还没翻译的条目，
                // 看到英文至少能猜出该按钮干什么；看到中文完全无从下手。
                // 繁体/粤语是例外——它们跟简体的重合度远高于英文，所以在英文之上
                // 再铺一层简体，未翻条目显示简体中文比显示英文更贴近这批用户的习惯。
                // Chinese also supplies any keys not yet present in the English baseline.
                Overlay(DefaultLanguageCode);
                Overlay(FallbackLanguageCode);                                  // 1. 英文优先
                if (code is "zh-Hant" or "yue-Hant" or "zh-microsoft" or "zh-wy" or "zh-yy") Overlay(DefaultLanguageCode); // 2. 中文变体额外铺简体
                foreach (var key in newDict.Keys)
                {
                    var value = newDict[key];
                    if (optional && mergedDict[key] is string original && value is string translated
                        && (original.Contains('{') || original.Contains('}') || translated.Contains('{') || translated.Contains('}'))
                        && !OnlineBetaUiTranslation.Validate(original, translated))
                        continue;
                    mergedDict[key] = value;
                }

                newDict = mergedDict;
            }
            catch
            {
                // 整个回退链构建失败就用原样的目标语言字典，不影响主流程。
            }
        }

        var merged = Application.Current.Resources.MergedDictionaries;

        // 找到当前已经挂载的语言字典（通过给它一个约定的 x:Key 标记来识别，见下方
        // "__XCL2_LangDictMarker__" 用法）并整份替换掉；第一次调用时(启动时)集合里
        // 还没有语言字典，直接添加。
        var oldIndex = -1;
        for (var i = 0; i < merged.Count; i++)
        {
            if (merged[i].Contains(LangDictMarkerKey))
            {
                oldIndex = i;
                break;
            }
        }

        var snapshot = newDict.Keys.OfType<string>()
            .Where(key => newDict[key] is string)
            .ToFrozenDictionary(key => key, key => (string)newDict[key], StringComparer.Ordinal);
        Volatile.Write(ref _activeStrings, snapshot);
        Volatile.Write(ref _activeBaseStrings, snapshot);
        _activeLanguageDictionary = newDict;

        newDict[LangDictMarkerKey] = code; // 标记 + 顺便记录当前是哪个语言，供上面下次查找

        if (oldIndex >= 0) merged[oldIndex] = newDict;
        else merged.Add(newDict);

        CurrentLanguageCode = code;
        CurrentPackMissing = missing;
        var cultureCode = GetCultureTag(code);
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureCode);
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            foreach (Window window in Application.Current.Windows)
                ApplyWindowLocale(window, culture);
        }
        catch (CultureNotFoundException)
        {
            var fallbackCulture = CultureInfo.GetCultureInfo(FallbackLanguageCode);
            CultureInfo.CurrentUICulture = fallbackCulture;
            CultureInfo.DefaultThreadCurrentUICulture = fallbackCulture;
            foreach (Window window in Application.Current.Windows) ApplyWindowLocale(window, fallbackCulture);
        }


        // Replacing the language dictionary already invalidates DynamicResource strings,
        // including references in sealed styles. A theme/visual-tree reset here recreates
        // controls, touches DWM and can discard in-progress input without changing text.

        // One stale page must not prevent the status area and the remaining windows from refreshing.
        if (LanguageChanged is { } changed)
            foreach (Action handler in changed.GetInvocationList())
                try { handler(); }
                catch (Exception ex) { ErrorPresenter.LogFallback("Refresh localized interface", ex); }

        // Never contact an online translator for a bundled offline locale. Switching away
        // from a beta locale cancels any pending translations before starting another.
        StartOrCancelBetaTranslation(code, newDict);
        DownloadedLanguagePacks.SetActive(optional ? code : null, missing, () => ApplyForCurrentStateAsync(code), Application.Current.Dispatcher);
    }

    private const string LangDictMarkerKey = "__XCL2_LangDictMarker__";

    /// <summary>
    /// 运行时按 key 查询当前语言的字符串，给 code-behind 里需要拼接文案（不是单纯 XAML
    /// 静态绑定）的场景用。找不到 key 时返回 key 本身（方便一眼看出漏翻译，而不是显示
    /// 空字符串让人以为文案本来就是空的）。
    /// </summary>
    public static string GetString(string key)
    {
        return TryGetString(key, out var value) ? value : key;
    }

    /// <summary>
    /// Debug 模式下的开发期校验：拿新加载的语言字典跟简体中文（基准/权威 key 集合）比对，
    /// 缺失的 key 打印到输出窗口，帮助在开发阶段就发现漏翻译，而不是等用户切换语言后
    /// 才发现某处显示成英文 fallback 或者资源键名本身。Release 构建不做该校验（避免
    /// 正式发布版本承担额外的启动开销），所以生产环境里静默 fallback 到 zh-Hans 兜底值，
    /// 不会抛异常影响用户使用。
    /// </summary>
    [Conditional("DEBUG")]
    private static void DebugValidateKeys(ResourceDictionary dict, string code)
    {
        if (code == DefaultLanguageCode) return; // 基准语言自己不用跟自己比

        ResourceDictionary baseline;
        try
        {
            baseline = LoadLanguageDictionary(DefaultLanguageCode);
        }
        catch
        {
            return; // 基准语言都加载不出来，跳过这次校验（Apply 里对基准语言加载失败已经会直接抛出）
        }

        var missing = 0;
        foreach (var key in baseline.Keys)
        {
            if (key is string k && k != LangDictMarkerKey && !dict.Contains(k)) missing++;
        }

        if (missing > 0)
        {
            var total = baseline.Count;
            Debug.WriteLine(
                $"[LocalizationService] 语言 '{code}' 覆盖 {total - missing}/{total} 条，" +
                $"缺 {missing} 条（运行时会自动回退到 {FallbackLanguageCode}）。");
        }
    }
}
