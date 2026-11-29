using System.Text.Json;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class SettingsPage
{
    private void GlobalInstanceDefaultsSaved(object? sender,EventArgs e)
    {
        if(sender is not GlobalInstanceDefaultsEditor editor)return;
        var cfg=_owner.ConfigService.Config;
        var changed=editor.LastSavedProperties.ToHashSet(StringComparer.Ordinal);
        var controls=new HashSet<string>(StringComparer.Ordinal);
        RunWithoutDirtyTracking(()=>
        {
            void Set(string property,string name,Action apply) { if(!changed.Contains(property))return;apply();controls.Add(name); }
            Set(nameof(AppConfig.SelectedJavaId),nameof(DefaultJavaCombo),()=>DefaultJavaCombo.SelectedItem=DefaultJavaCombo.Items.Cast<JavaListItem>().FirstOrDefault(i=>i.Entry?.Id==cfg.SelectedJavaId) ?? DefaultJavaCombo.Items[0]);
            Set(nameof(AppConfig.EnforceJavaVersionMatch),nameof(EnforceJavaVersionMatchCheck),()=>EnforceJavaVersionMatchCheck.IsChecked=cfg.EnforceJavaVersionMatch);
            Set(nameof(AppConfig.MinMemoryMb),nameof(MinMemBox),()=>MinMemBox.Text=cfg.MinMemoryMb.ToString());
            Set(nameof(AppConfig.MaxMemoryMb),nameof(MaxMemBox),()=>MaxMemBox.Text=cfg.MaxMemoryMb.ToString());
            Set(nameof(AppConfig.EnableMemoryOptimization),nameof(DynamicMemoryCheck),()=>DynamicMemoryCheck.IsChecked=cfg.EnableMemoryOptimization);
            Set(nameof(AppConfig.MemoryAllocationMode),nameof(MemoryAllocationModeCombo),()=>SelectComboByTag(MemoryAllocationModeCombo,cfg.MemoryAllocationMode.ToString()));
            Set(nameof(AppConfig.AdvancedMode),nameof(AdvancedModeCheck),()=>AdvancedModeCheck.IsChecked=cfg.AdvancedMode);
            Set(nameof(AppConfig.UseHighPerformanceGpuForGame),nameof(HighPerformanceGpuLaunchCheck),()=>HighPerformanceGpuLaunchCheck.IsChecked=cfg.UseHighPerformanceGpuForGame);
            Set(nameof(AppConfig.WindowWidth),nameof(WidthBox),()=>WidthBox.Text=cfg.WindowWidth.ToString());
            Set(nameof(AppConfig.WindowHeight),nameof(HeightBox),()=>HeightBox.Text=cfg.WindowHeight.ToString());
            Set(nameof(AppConfig.IsolateVersionsByDefault),nameof(IsolateVersionsCheck),()=>IsolateVersionsCheck.IsChecked=cfg.IsolateVersionsByDefault);
            UpdateAdvancedVisibility();RefreshMemorySettingsPreview();
        });
        if(_uiFingerprintReady)
        {
            var current=BuildSettingsUiFingerprint();
            bool Affected(string line) { var fields=line.Split('|');return fields.Length>1&&controls.Contains(fields[1]); }
            _lastSavedUiFingerprint=string.Join("\n",_lastSavedUiFingerprint.Split('\n').Where(line=>!Affected(line)).Concat(current.Split('\n').Where(Affected)).OrderBy(line=>line,StringComparer.Ordinal));
            _lastPolledFingerprint=current;
            _hasUnsavedChanges=!cfg.SettingsAutoSaveWithoutConfirm&&!string.Equals(current,_lastSavedUiFingerprint,StringComparison.Ordinal);
            if(!_hasUnsavedChanges)ToastService.DismissActionPrompt("settings-dirty");
            SyncUxExternallySavedControls(controls);
        }
        if(_preAutoSaveSnapshotJson!=null)
        {
            var snapshot=JsonSerializer.Deserialize<AppConfig>(_preAutoSaveSnapshotJson);
            if(snapshot!=null)
            {
                foreach(var name in changed) { var property=typeof(AppConfig).GetProperty(name)!;property.SetValue(snapshot,property.GetValue(cfg)); }
                _preAutoSaveSnapshotJson=JsonSerializer.Serialize(snapshot);
            }
        }
    }
}
