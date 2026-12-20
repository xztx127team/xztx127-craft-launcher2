using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>
/// Before switching to an online beta locale, obtain an explicit
/// Yes/No agreement. Yes selects the locale AND starts its automatic online translation;
/// there is no separate manual translation switch. No leaves the existing locale intact.
/// </summary>
internal sealed class OnlineBetaLanguageNoticeDialog : OverlayDialogControl
{
    internal static bool HasEnabledCandidate(LocalizationService.LanguageOption language) =>
        Candidates(language).Any();

    private static OnlineTranslationProvider[] Candidates(LocalizationService.LanguageOption language) =>
        OnlineTranslationProviderSettings.Read().Where(provider => provider.Enabled &&
            (language.OnlineTranslationCode != "cat_valencia" ||
                provider.Kind is OnlineTranslationProviderKind.Apertium or OnlineTranslationProviderKind.LibreTranslate)).ToArray();

    public OnlineBetaLanguageNoticeDialog(LocalizationService.LanguageOption language)
    {
        Width = 545;
        if (Application.Current.MainWindow is Window owner)
            OverlayViewportSizing.Observe(this, owner, size => { Width = Math.Min(545, size.Width); MaxHeight = size.Height; });
        var content = new StackPanel { Margin = new Thickness(24) };
        content.Children.Add(new TextBlock
        {
            Text = LocalizationService.GetString("Str_Lang_BetaNoticeTitle"), TextWrapping = TextWrapping.Wrap, FontSize = 21, FontWeight = FontWeights.SemiBold
        });
        content.Children.Add(new TextBlock
        {
            Text = string.Format(LocalizationService.GetString("Str_Lang_BetaNoticeSelected"), language.NativeName), FontSize = 15,
            Margin = new Thickness(0, 14, 0, 8), TextWrapping = TextWrapping.Wrap
        });
        var noServices = Loc.T("Str_Lang_AnonymousNoServices",
            "当前未启用在线翻译服务。请点击“翻译服务”，查看适用范围和限额后启用所需服务。当前语言会保留。");
        var networkNote = new TextBlock
        {
            FontSize = 14, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        };
        networkNote.SetResourceReference(TextBlock.ForegroundProperty, "WarningTextBrush");
        content.Children.Add(networkNote);
        var quotaNote = new TextBlock
        {
            Text = Loc.T("Str_Lang_AnonymousMyMemoryConsent", "MyMemory 匿名额度为每日 5,000 字符，共享 IP 可能提前耗尽。界面补译最多使用本地 24 小时预算中的 3,000 字符，为手动简介与搜索保留额度；本地余额不保证服务仍可用，耗尽即暂停。"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        };
        content.Children.Add(quotaNote);
        if (language.OnlineTranslationCode == "cat_valencia")
            content.Children.Add(new TextBlock
            {
                Text = Loc.T("Str_Lang_AnonymousValencianHint", "Valencià 是独立的实验语言变体。请主动在“翻译服务”中启用 Apertium；新服务默认关闭。自己的 LibreTranslate 实例也必须明确提供这一变体，普通 Català 翻译不能代替。"),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
            });
        content.Children.Add(new TextBlock
        {
            Text = Loc.T("Str_Lang_AnonymousProbeSample", "本次实际测试发送的固定英文句子：") + "\n" + OnlineBetaUiTranslation.ProbeSample,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });
        content.Children.Add(new TextBlock
        {
            Text = LocalizationService.GetString("Str_Lang_AnonymousConsentBody"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 22)
        });
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var services = new Button
        {
            Content = Loc.T("Str_Lang_AnonymousSettings", "翻译服务…"), Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 12, 0), Style = (Style)FindResource("SecondaryButton")
        };
        var cancel = new Button
        {
            Content = LocalizationService.GetString("Str_Lang_BetaNoticeCancel"), MinWidth = 80, Padding = new Thickness(16, 8, 16, 8),
            IsCancel = false, Style = (Style)FindResource("SecondaryButton")
        };
        cancel.Click += (_, _) => CloseWith(false);
        var accept = new Button
        {
            Content = LocalizationService.GetString("Str_Lang_BetaNoticeConfirm"), MinWidth = 160, Padding = new Thickness(16, 8, 16, 8),
            // Enter in the language picker must never approve the agreement.
            IsDefault = false, Margin = new Thickness(12, 0, 0, 0),
            Style = (Style)FindResource("PrimaryButton")
        };
        void RefreshServices()
        {
            var enabled = Candidates(language);
            accept.IsEnabled = enabled.Length > 0;
            networkNote.Text = enabled.Length == 0
                ? language.OnlineTranslationCode == "cat_valencia"
                    ? Loc.T("Str_Lang_AnonymousValencianDisabled", "尚未启用可提供 Valencià 的服务。点击下方“翻译服务”，主动启用 Apertium 后即可继续；现在不会发送测试请求。")
                    : noServices
                : Loc.F("Str_Lang_AnonymousNetworkNotice",
                    "本次测试和后台界面翻译按顺序尝试以下已启用且支持目标语言的服务：\n{0}\n只向所选服务发送内置英文界面文本。服务不可用、额度用尽或不支持目标语言时，会保留现有界面和缓存。",
                    string.Join("\n", enabled.Select(provider => OnlineTranslationProvidersDialog.ProviderName(provider) + " — " + provider.Endpoint)));
            quotaNote.Visibility = enabled.Any(provider => provider.Kind == OnlineTranslationProviderKind.MyMemory)
                ? Visibility.Visible : Visibility.Collapsed;
        }
        services.Click += async (_, _) =>
        {
            services.IsEnabled = false;
            try
            {
                await OverlayDialogService.ShowModalAsync(new OnlineTranslationProvidersDialog());
                if (OverlayDialogService.IsOpen(this)) RefreshServices();
            }
            finally { services.IsEnabled = true; }
        };
        accept.Click += (_, _) => { RefreshServices(); if (accept.IsEnabled) CloseWith(true); };
        RefreshServices();
        buttons.Children.Add(services);
        buttons.Children.Add(cancel);
        buttons.Children.Add(accept);
        content.Children.Add(buttons);
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = content
        };
    }
}
