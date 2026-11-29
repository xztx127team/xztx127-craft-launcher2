using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class AiAssistantSettingsPanel
{
    private bool _filteringProviders;
    private string? _preferredProviderId;

    private void InitializeProviderCatalog()
    {
        _preferredProviderId = AiProviderCatalog.FindByEndpoint(BaseUrlBox.Text, SelectedApiProtocol)?.Id
            ?? (SelectedApiProtocol == AiApiProtocol.Anthropic ? "compatible-anthropic" : "compatible-openai");
        FilterProviders();
    }

    private void ProviderSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ProviderPresetCombo != null) FilterProviders();
    }

    private void FilterProviders()
    {
        var matches = AiProviderCatalog.Search(ProviderSearchBox.Text);
        _filteringProviders = true;
        try
        {
            ProviderPresetCombo.ItemsSource = matches;
            ProviderPresetCombo.SelectedItem = matches.FirstOrDefault(p => p.Id == _preferredProviderId) ?? matches.FirstOrDefault();
            ProviderCatalogCountText.Text = Loc.F("Str_AiProvider_Count", "{0} / {1} 个供应商 · 目录快照 2026-11-18", matches.Count(p => !p.IsTemplate), AiProviderCatalog.All.Count(p => !p.IsTemplate));
            ProviderNoResultsText.Visibility = matches.All(p => p.IsTemplate) ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _filteringProviders = false; }
        RefreshProviderDetails();
    }

    private void ProviderPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filteringProviders || ProviderDetailsText == null) return;
        RefreshProviderDetails();
        if (_loading || ProviderPresetCombo.SelectedItem is not AiProviderPreset preset) return;
        _preferredProviderId = preset.Id;
        // An uncredentialed form can be populated automatically, including its default URL;
        // selecting a different directory row
        // must not silently retarget already-configured credentials or models.
        if (string.IsNullOrEmpty(ApiKeyBox.Password)
            && string.IsNullOrEmpty(DefaultExtraKeyBox.Password)
            && _defaultExtraKeys.Count == 0 && !_customModels.Any(m => AiModelIds.GetProviderId(m) == "custom"))
            ApplyProviderToPublic(preset);
    }

    private void RefreshProviderDetails()
    {
        if (ProviderPresetCombo.SelectedItem is not AiProviderPreset preset) return;
        ProviderDetailsText.Text = preset.IsTemplate
            ? Loc.F("Str_AiProvider_TemplateHint", "{0}：填写服务商提供的 Base URL 和密钥。", preset.Protocol)
            : $"{preset.GroupLabel} · {preset.Protocol}\n{preset.BaseUrl}";
        ProviderKeyLinkButton.IsEnabled = AiProviderCatalog.IsWebLink(preset.KeyUrl);
        ProviderKeyLinkButton.ToolTip = preset.KeyUrl;
        ProviderCopyLinkButton.IsEnabled = AiProviderCatalog.IsWebLink(preset.KeyUrl);
        ProviderCopyApiButton.IsEnabled = !preset.IsTemplate;
    }

    private void ProviderSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ProviderSearchBox.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter || e.Key == Key.Down)
        {
            ProviderPresetCombo.Focus();
            ProviderPresetCombo.IsDropDownOpen = true;
            e.Handled = true;
        }
    }

    private void ApplyProviderToPublic_Click(object sender, RoutedEventArgs e)
    {
        if (ProviderPresetCombo.SelectedItem is not AiProviderPreset preset) return;
        var changing = !preset.IsTemplate && !string.Equals(BaseUrlBox.Text.Trim().TrimEnd('/'), preset.BaseUrl.TrimEnd('/'), StringComparison.Ordinal);
        if (changing && (!string.IsNullOrEmpty(ApiKeyBox.Password) || !string.IsNullOrEmpty(DefaultExtraKeyBox.Password) || _defaultExtraKeys.Count > 0
            || _customModels.Any(m => AiModelIds.GetProviderId(m) == "custom")))
        {
            ShowSettingsWarning(Loc.T("Str_AiProvider_ExistingEndpoint", "公共接口已关联密钥或模型。请使用“添加为独立接口”，新供应商会使用自己的密钥和模型，不会接收原接口的凭据。"), Loc.T("Str_AiProvider_Title", "模型供应商"));
            return;
        }
        ApplyProviderToPublic(preset);
    }

    private void ApplyProviderToPublic(AiProviderPreset preset)
    {
        using var pause = SuspendAutoSave();
        if (!preset.IsTemplate) BaseUrlBox.Text = preset.BaseUrl;
        ApiProtocolCombo.SelectedValue = preset.Protocol.ToString();
        UseCustomKeyCheck.IsChecked = true;
        CustomModelUseStandaloneCheck.IsChecked = false;
        ModelEndpointCombo.SelectedValue = "custom";
        if (preset.IsTemplate) BaseUrlBox.Focus(); else ApiKeyBox.Focus();
    }

    private void AddProviderEndpoint_Click(object sender, RoutedEventArgs e)
    {
        if (ProviderPresetCombo.SelectedItem is not AiProviderPreset preset) return;
        using var pause = SuspendAutoSave();
        var endpoint = new AiApiEndpoint
        {
            Id = Guid.NewGuid().ToString("N"), Name = preset.Name,
            BaseUrl = preset.BaseUrl, Protocol = preset.Protocol, Enabled = true
        };
        _endpoints.Add(endpoint);
        EndpointsCombo.SelectedItem = endpoint;
        RefreshEndpointChoices(endpoint.Id);
        UseCustomKeyCheck.IsChecked = true;
        if (preset.IsTemplate) EndpointUrlBox.Focus(); else EndpointNewKeyBox.Focus();
    }

    private void ProviderKeyLink_Click(object sender, RoutedEventArgs e)
    {
        if (ProviderPresetCombo.SelectedItem is not AiProviderPreset preset || !AiProviderCatalog.IsWebLink(preset.KeyUrl)) return;
        try { XCL2.App.Services.ExternalLinkService.OpenInBrowser(preset.KeyUrl); }
        catch { ToastService.ShowWarning(Loc.T("Str_AiProvider_OpenFailed", "无法打开浏览器，请复制供应商接入文档地址后重试。") ); }
    }

    private void ProviderCopyApi_Click(object sender, RoutedEventArgs e)
    {
        if (ProviderPresetCombo.SelectedItem is AiProviderPreset { IsTemplate: false } preset) CopyProviderValue(preset.BaseUrl);
    }

    private void ProviderCopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (ProviderPresetCombo.SelectedItem is AiProviderPreset preset && AiProviderCatalog.IsWebLink(preset.KeyUrl))
            CopyProviderValue(preset.KeyUrl);
    }

    private static void CopyProviderValue(string value)
    {
        try { Clipboard.SetText(value); ToastService.ShowSuccess(Loc.T("Str_AiProvider_Copied", "地址已复制。")); }
        catch { ToastService.ShowWarning(Loc.T("Str_AiProvider_CopyFailed", "剪贴板暂时不可用，请稍后重试。")); }
    }
}
