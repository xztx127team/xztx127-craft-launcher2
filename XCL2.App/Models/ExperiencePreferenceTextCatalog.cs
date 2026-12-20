namespace XCL2.App.Models;

internal enum ExperiencePreferenceTextPart { Group, Label, Description, Unit }

/// <summary>Display-only resource metadata. Property names, enum values and source groups remain stable configuration identities.</summary>
internal static class ExperiencePreferenceTextCatalog
{
    private sealed record Keys(string Group, string Label, string Description, string Unit);
    private static readonly IReadOnlyDictionary<string, Keys> Properties = new Dictionary<string, Keys>(StringComparer.Ordinal)
    {
        [nameof(AppConfig.EnableAprilFoolsEasterEggs)] = new("Str_Experience_Group_Fun", "Str_Experience_EnableAprilFoolsEasterEggs_Label", "Str_Experience_EnableAprilFoolsEasterEggs_Description", ""),
        [nameof(AppConfig.AprilFoolsWindowMovement)] = new("Str_Experience_Group_Fun", "Str_Experience_AprilFoolsWindowMovement_Label", "", ""),
        [nameof(AppConfig.AprilFoolsButtonDodge)] = new("Str_Experience_Group_Fun", "Str_Experience_AprilFoolsButtonDodge_Label", "", ""),
        [nameof(AppConfig.AprilFoolsTileMovement)] = new("Str_Experience_Group_Fun", "Str_Experience_AprilFoolsTileMovement_Label", "", ""),
        [nameof(AppConfig.AprilFoolsExternalVideos)] = new("Str_Experience_Group_Fun", "Str_Experience_AprilFoolsExternalVideos_Label", "Str_Experience_AprilFoolsExternalVideos_Description", ""),
        [nameof(AppConfig.AprilFoolsFakeErrors)] = new("Str_Experience_Group_Fun", "Str_Experience_AprilFoolsFakeErrors_Label", "Str_Experience_AprilFoolsFakeErrors_Description", ""),
        [nameof(AppConfig.AprilFoolsLaunchRefusal)] = new("Str_Experience_Group_Fun", "Str_Experience_AprilFoolsLaunchRefusal_Label", "Str_Experience_AprilFoolsLaunchRefusal_Description", ""),
        [nameof(AppConfig.AprilFoolsIntensity)] = new("Str_Experience_Group_Fun", "Str_Experience_AprilFoolsIntensity_Label", "Str_Experience_AprilFoolsIntensity_Description", "Str_Experience_AprilFoolsIntensity_Unit"),
        [nameof(AppConfig.AprilFoolsMoveIntervalMs)] = new("Str_Experience_Group_Fun", "Str_Experience_AprilFoolsMoveIntervalMs_Label", "Str_Experience_AprilFoolsMoveIntervalMs_Description", "Str_Experience_AprilFoolsMoveIntervalMs_Unit"),
        [nameof(AppConfig.AprilFoolsMouseAvoidanceDistance)] = new("Str_Experience_Group_Fun", "Str_Experience_AprilFoolsMouseAvoidanceDistance_Label", "", "Str_Experience_AprilFoolsMouseAvoidanceDistance_Unit"),
        [nameof(AppConfig.AprilFoolsExtraEffects)] = new("Str_Experience_Group_Fun", "Str_Experience_AprilFoolsExtraEffects_Label", "Str_Experience_AprilFoolsExtraEffects_Description", ""),
        [nameof(AppConfig.Ux50LogSmartFollow)] = new("Str_Experience_Group_Logs", "Str_Experience_Ux50LogSmartFollow_Label", "", ""),
        [nameof(AppConfig.Ux50LogCopyLineNumbers)] = new("Str_Experience_Group_Logs", "Str_Experience_Ux50LogCopyLineNumbers_Label", "", ""),
        [nameof(AppConfig.Ux50FullTimeTooltips)] = new("Str_Experience_Group_Logs", "Str_Experience_Ux50FullTimeTooltips_Label", "", ""),
        [nameof(AppConfig.Ux50ExportLocationPreview)] = new("Str_Experience_Group_Logs", "Str_Experience_Ux50ExportLocationPreview_Label", "", ""),
        [nameof(AppConfig.Ux50UniformNumberSpacing)] = new("Str_Experience_Group_Logs", "Str_Experience_Ux50UniformNumberSpacing_Label", "", ""),
        [nameof(AppConfig.Ux50HoldDangerousConfirm)] = new("Str_Experience_Group_Logs", "Str_Experience_Ux50HoldDangerousConfirm_Label", "", ""),
        [nameof(AppConfig.Ux50HoldSystemOperations)] = new("Str_Experience_Group_Logs", "Str_Experience_Ux50HoldSystemOperations_Label", "", ""),
        [nameof(AppConfig.Ux50HoldForceLaunch)] = new("Str_Experience_Group_Logs", "Str_Experience_Ux50HoldForceLaunch_Label", "", ""),
        [nameof(AppConfig.Ux50DownloadRetryCountdown)] = new("Str_Experience_Group_Downloads", "Str_Experience_Ux50DownloadRetryCountdown_Label", "Str_Experience_Ux50DownloadRetryCountdown_Description", ""),
        [nameof(AppConfig.Ux50DownloadStageDetails)] = new("Str_Experience_Group_Downloads", "Str_Experience_Ux50DownloadStageDetails_Label", "", ""),
        [nameof(AppConfig.Ux50DownloadQuietHours)] = new("Str_Experience_Group_Downloads", "Str_Experience_Ux50DownloadQuietHours_Label", "Str_Experience_Ux50DownloadQuietHours_Description", ""),
        [nameof(AppConfig.Ux50DownloadQuietStart)] = new("Str_Experience_Group_Downloads", "Str_Experience_Ux50DownloadQuietStart_Label", "Str_Experience_Ux50DownloadQuietStart_Description", ""),
        [nameof(AppConfig.Ux50DownloadQuietEnd)] = new("Str_Experience_Group_Downloads", "Str_Experience_Ux50DownloadQuietEnd_Label", "Str_Experience_Ux50DownloadQuietEnd_Description", ""),
        [nameof(AppConfig.Ux50DownloadShowOrigin)] = new("Str_Experience_Group_Downloads", "Str_Experience_Ux50DownloadShowOrigin_Label", "", ""),
        [nameof(AppConfig.Ux50DownloadSpeedGraph)] = new("Str_Experience_Group_Downloads", "Str_Experience_Ux50DownloadSpeedGraph_Label", "Str_Experience_Ux50DownloadSpeedGraph_Description", ""),
        [nameof(AppConfig.Ux50InputWhitespaceHint)] = new("Str_Experience_Group_Input", "Str_Experience_Ux50InputWhitespaceHint_Label", "Str_Experience_Ux50InputWhitespaceHint_Description", ""),
        [nameof(AppConfig.Ux50InputFilenameValidation)] = new("Str_Experience_Group_Input", "Str_Experience_Ux50InputFilenameValidation_Label", "", ""),
        [nameof(AppConfig.Ux50InputMemoryUnits)] = new("Str_Experience_Group_Input", "Str_Experience_Ux50InputMemoryUnits_Label", "Str_Experience_Ux50InputMemoryUnits_Description", ""),
        [nameof(AppConfig.Ux50InputPreciseSliders)] = new("Str_Experience_Group_Input", "Str_Experience_Ux50InputPreciseSliders_Label", "", ""),
        [nameof(AppConfig.Ux50InputPathDrop)] = new("Str_Experience_Group_Input", "Str_Experience_Ux50InputPathDrop_Label", "Str_Experience_Ux50InputPathDrop_Description", ""),
        [nameof(AppConfig.Ux50InputRememberPickerDirectory)] = new("Str_Experience_Group_Input", "Str_Experience_Ux50InputRememberPickerDirectory_Label", "Str_Experience_Ux50InputRememberPickerDirectory_Description", ""),
        [nameof(AppConfig.Ux50InputLocalCopyFeedback)] = new("Str_Experience_Group_Input", "Str_Experience_Ux50InputLocalCopyFeedback_Label", "", ""),
        [nameof(AppConfig.Ux50InputEscapeRevert)] = new("Str_Experience_Group_Input", "Str_Experience_Ux50InputEscapeRevert_Label", "Str_Experience_Ux50InputEscapeRevert_Description", ""),
        [nameof(AppConfig.Ux50InputMultilinePastePreview)] = new("Str_Experience_Group_Input", "Str_Experience_Ux50InputMultilinePastePreview_Label", "Str_Experience_Ux50InputMultilinePastePreview_Description", ""),
        [nameof(AppConfig.Ux50InputHoldRevealSecret)] = new("Str_Experience_Group_Privacy", "Str_Experience_Ux50InputHoldRevealSecret_Label", "Str_Experience_Ux50InputHoldRevealSecret_Description", ""),
        [nameof(AppConfig.Ux50ShowSharedGameDirectory)] = new("Str_Experience_Group_Instances", "Str_Experience_Ux50ShowSharedGameDirectory_Label", "Str_Experience_Ux50ShowSharedGameDirectory_Description", ""),
        [nameof(AppConfig.Ux50ShowBackgroundTaskOwnership)] = new("Str_Experience_Group_Instances", "Str_Experience_Ux50ShowBackgroundTaskOwnership_Label", "Str_Experience_Ux50ShowBackgroundTaskOwnership_Description", ""),
        [nameof(AppConfig.Ux50ImportPreview)] = new("Str_Experience_Group_Instances", "Str_Legacy_3590ba2021c1aa83", "Str_Experience_Ux50ImportPreview_Description", ""),
        [nameof(AppConfig.Ux50DisambiguateFolderNames)] = new("Str_Experience_Group_Instances", "Str_Experience_Ux50DisambiguateFolderNames_Label", "", ""),
        [nameof(AppConfig.Ux50RenamePreview)] = new("Str_Experience_Group_Instances", "Str_Experience_Ux50RenamePreview_Label", "", ""),
        [nameof(AppConfig.Ux50BulkModSummary)] = new("Str_Experience_Group_Instances", "Str_Experience_Ux50BulkModSummary_Label", "", ""),
        [nameof(AppConfig.Ux50ShowHiddenModSelections)] = new("Str_Experience_Group_Instances", "Str_Experience_Ux50ShowHiddenModSelections_Label", "", ""),
        [nameof(AppConfig.Ux50ShowCachedModMetadata)] = new("Str_Experience_Group_Instances", "Str_Experience_Ux50ShowCachedModMetadata_Label", "Str_Experience_Ux50ShowCachedModMetadata_Description", ""),
        [nameof(AppConfig.Ux50SearchWaitForComposition)] = new("Str_Experience_Group_Search", "Str_Experience_Ux50SearchWaitForComposition_Label", "", ""),
        [nameof(AppConfig.Ux50SearchMultipleKeywords)] = new("Str_Experience_Group_Search", "Str_Experience_Ux50SearchMultipleKeywords_Label", "", ""),
        [nameof(AppConfig.Ux50SearchHighlight)] = new("Str_Experience_Group_Search", "Str_Experience_Ux50SearchHighlight_Label", "", ""),
        [nameof(AppConfig.Ux50SearchFilterChips)] = new("Str_Experience_Group_Search", "Str_Experience_Ux50SearchFilterChips_Label", "", ""),
        [nameof(AppConfig.Ux50SearchLayeredEscape)] = new("Str_Experience_Group_Search", "Str_Experience_Ux50SearchLayeredEscape_Label", "", ""),
        [nameof(AppConfig.Ux50SearchSavedFilters)] = new("Str_Experience_Group_Search", "Str_Experience_Ux50SearchSavedFilters_Label", "Str_Experience_Ux50SearchSavedFilters_Description", ""),
        [nameof(AppConfig.Ux50SearchHistory)] = new("Str_Experience_Group_Search", "Str_Experience_Ux50SearchHistory_Label", "Str_Experience_Ux50SearchHistory_Description", ""),
        [nameof(AppConfig.Ux50SearchStableSort)] = new("Str_Experience_Group_Search", "Str_Experience_Ux50SearchStableSort_Label", "", ""),
        [nameof(AppConfig.Ux50SearchLoadedCounts)] = new("Str_Experience_Group_Search", "Str_Experience_Ux50SearchLoadedCounts_Label", "", ""),
        [nameof(AppConfig.EnableMiniWorldExperimental)] = new("Str_Experience_Group_Experimental", "Str_Experience_EnableMiniWorldExperimental_Label", "Str_Experience_EnableMiniWorldExperimental_Description", ""),
        [nameof(AppConfig.NetworkDebugEnabled)] = new("Str_Experience_Group_Diagnostics", "Str_Experience_NetworkDebugEnabled_Label", "Str_Experience_NetworkDebugEnabled_Description", ""),
        [nameof(AppConfig.EnableUserExperiencePreviewProgram)] = new("Str_Experience_Group_Updates", "Str_Experience_EnableUserExperiencePreviewProgram_Label", "Str_Experience_EnableUserExperiencePreviewProgram_Description", ""),
        [nameof(AppConfig.EnableAltF4Close)] = new("Str_Experience_Group_Window", "Str_Experience_EnableAltF4Close_Label", "Str_Experience_EnableAltF4Close_Description", ""),
        [nameof(AppConfig.LauncherCloseShortcut)] = new("Str_Experience_Group_Window", "Str_Experience_LauncherCloseShortcut_Label", "Str_Experience_LauncherCloseShortcut_Description", ""),
        [nameof(AppConfig.LauncherForceTopmost)] = new("Str_Experience_Group_Window", "Str_Experience_LauncherForceTopmost_Label", "Str_Experience_LauncherForceTopmost_Description", ""),
        [nameof(AppConfig.PerformanceOverlayForceTopmost)] = new("Str_Experience_Group_Window", "Str_Experience_PerformanceOverlayForceTopmost_Label", "Str_Experience_PerformanceOverlayForceTopmost_Description", ""),
    };

    internal static string KeyFor(string propertyName, ExperiencePreferenceTextPart part)
    {
        if (!Properties.TryGetValue(propertyName, out var keys)) return $"Str_Experience_{propertyName}_{part}";
        return part switch
        {
            ExperiencePreferenceTextPart.Group => keys.Group,
            ExperiencePreferenceTextPart.Label => keys.Label,
            ExperiencePreferenceTextPart.Description => keys.Description,
            ExperiencePreferenceTextPart.Unit => keys.Unit,
            _ => ""
        };
    }

    internal static string EnumKeyFor(string propertyName, string memberName) => $"Str_Experience_{propertyName}_Option_{memberName}";
}
