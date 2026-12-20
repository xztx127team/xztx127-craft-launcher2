using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private PreviewStyleEditor? _previewStyleEditor;
    private bool _previewStyleIncludedInSave;

    private void InitializePreviewStyleSettings()
    {
        PreviewStyleSettingsHost.Children.Add(PreviewStyleDialog.CreateSettingsExpander(_owner, editor =>
        {
            _previewStyleEditor = editor;
            editor.DraftChanged += PreviewStyleDraftChanged;
        }));
    }

    private void PreviewStyleDraftChanged()
    {
        if (_previewStyleEditor == null) return;
        if (_suppressDirtyTracking || _uxSavingSettings) return;
        if (_previewStyleEditor.HasChanges)
        {
            if (!_previewStyleEditor.IsSynchronizingDraft) OnSettingsEdited();
        }
        else if (_uiFingerprintReady)
        {
            // A local style save/restoration clears only its own pending change.
            // Never mark unrelated controls as saved or trigger a second write.
            _hasUnsavedChanges = !string.Equals(BuildSettingsUiFingerprint(), _lastSavedUiFingerprint, StringComparison.Ordinal);
            if (!_hasUnsavedChanges) ToastService.DismissActionPrompt("settings-dirty");
        }
    }

    private void StagePreviewStyleDraft(AppConfig config)
    {
        _previewStyleIncludedInSave = _previewStyleEditor is { HasChanges: true };
        if (!_previewStyleIncludedInSave) return;
        config.PreviewStyle = _previewStyleEditor!.Draft;
        config.PreviewStyleProfiles = _previewStyleEditor.ExportProfiles(config.PreviewStyleProfiles);
    }

    private void AcceptPreviewStyleDraftSaved()
    {
        if (!_previewStyleIncludedInSave || _previewStyleEditor == null) return;
        _previewStyleIncludedInSave = false;
        RunWithoutDirtyTracking(_previewStyleEditor.AcceptSaved);
    }

    private void DiscardPreviewStyleDraft()
    {
        _previewStyleIncludedInSave = false;
        if (_previewStyleEditor == null) return;
        var config = _owner.ConfigService.Config;
        _previewStyleEditor.Reload(config.PreviewStyle, config.PreviewStyleProfiles);
    }
}
