using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class PreviewStyleDialog : OverlayDialogControl
{
    private PreviewStyleDialog(MainWindow owner, bool enteringPreview)
    {
        var available = OverlayViewportSizing.GetAvailable(owner, this);
        Width = Math.Min(760, available.Width);
        Height = Math.Min(720, available.Height);
        MaxHeight = Height;
        UseLayoutRounding = true;
        var layout = new Grid { Margin = new Thickness(20) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_728b8d7e449b7552", "新界面预览 · 风格与混搭"), FontSize = 21, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) };
        layout.Children.Add(title);
        var editor = new PreviewStyleEditor(owner.ConfigService.Config.PreviewStyle, owner.ConfigService.Config.PreviewStyleProfiles);
        var scroll = new ScrollViewer { Content = editor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 8, 0), PanningMode = PanningMode.VerticalOnly };
        Grid.SetRow(scroll, 1); layout.Children.Add(scroll);
        var footer = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 12, 0, 0), Margin = new Thickness(0, 12, 0, 0) };
        footer.SetResourceReference(Border.BorderBrushProperty, "DividerBrush"); Grid.SetRow(footer, 2); layout.Children.Add(footer);
        var footerBody = new StackPanel();
        footer.Child = new ScrollViewer { Content = footerBody, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly };
        var state = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_cde8d09422e78b65", "保存后应用；取消会丢弃本次风格草稿。"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) };
        state.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush"); footerBody.Children.Add(state);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = XCL2.App.Services.Loc.T("Str_Common_Cancel", "取消"), Padding = new Thickness(15, 8, 15, 8), MinHeight = 36, Margin = new Thickness(0, 0, 8, 4) };
        cancel.Click += (_, _) => CloseWith(false);
        var apply = new Button { Content = enteringPreview ? XCL2.App.Services.Loc.T("Str_Legacy_d606b4ea24d779df", "使用此风格并进入") : XCL2.App.Services.Loc.T("Str_Legacy_f30644c9086c8338", "保存并应用"), Padding = new Thickness(15, 8, 15, 8), MinHeight = 36, Margin = new Thickness(0, 0, 0, 4), IsDefault = true, IsEnabled = enteringPreview || editor.HasChanges };
        apply.SetResourceReference(StyleProperty, "PrimaryButton");
        apply.Click += (_, _) => { if (!editor.HasChanges || Save(owner, editor)) CloseWith(true); };
        editor.DraftChanged += () =>
        {
            apply.IsEnabled = enteringPreview || editor.HasChanges;
            state.Text = editor.HasChanges ? Loc.T("Str_Legacy_3beb28969c5545cb", "有未保存的风格调整。")
                : Loc.T("Str_Legacy_27886398413e476f", "使用当前保存的风格，也可以继续微调。");
        };
        actions.Children.Add(cancel); actions.Children.Add(apply); footerBody.Children.Add(actions);
        Content = layout;
        OverlayViewportSizing.Observe(this, owner, viewport =>
        {
            Width = Math.Min(760, viewport.Width);
            Height = Math.Min(720, viewport.Height);
            MaxHeight = Height;
            bool compact = viewport.Height < 320;
            layout.Margin = new Thickness(compact ? 12 : 20);
            title.FontSize = compact ? 17 : 21;
            title.Visibility = viewport.Height < 220 ? Visibility.Collapsed : Visibility.Visible;
            title.Margin = new Thickness(0, 0, 0, compact ? 6 : 14);
            state.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            footer.Padding = new Thickness(0, compact ? 6 : 12, 0, 0);
            footer.Margin = new Thickness(0, compact ? 6 : 12, 0, 0);
            footer.MaxHeight = Math.Max(1, viewport.Height * .4);
        });
    }

    internal static bool Show(MainWindow owner, bool enteringPreview = false) => new PreviewStyleDialog(owner, enteringPreview).ShowDialog() == true;

    internal static Expander CreateSettingsExpander(MainWindow owner, Action<PreviewStyleEditor>? attachEditor = null)
    {
        var section = new Expander { Header = new TextBlock { Text = XCL2.App.Services.Loc.T("Str_Legacy_728b8d7e449b7552", "新界面预览 · 风格与混搭"), TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 8, 0, 16) };
        var body = new StackPanel { Margin = new Thickness(12, 12, 12, 4) };
        PreviewStyleEditor? editor = null;
        var state = new TextBlock { Text = Loc.T("Str_Preview_SettingsSaveHint", "风格调整会随“保存设置”或自动保存一起保存；也可只点“保存风格”。"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
        var apply = new Button { Content = XCL2.App.Services.Loc.T("Str_Legacy_d3850a1b3b48e123", "保存风格"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(13, 8, 13, 8), MinHeight = 36, Margin = new Thickness(0, 12, 0, 4), IsEnabled = false };
        section.Expanded += (_, args) =>
        {
            if (!ReferenceEquals(args.OriginalSource, section)) return;
            if (editor == null)
            {
                editor = new PreviewStyleEditor(owner.ConfigService.Config.PreviewStyle, owner.ConfigService.Config.PreviewStyleProfiles);
                editor.DraftChanged += () =>
                {
                    var changed = editor.HasChanges;
                    apply.IsEnabled = changed;
                    state.Text = changed ? Loc.T("Str_Legacy_3beb28969c5545cb", "有未保存的风格调整。")
                        : Loc.T("Str_Legacy_336a9794e90b9d1e", "风格已保存。");
                };
                attachEditor?.Invoke(editor);
                body.Children.Insert(0, editor);
            }
            else if (!editor.HasChanges) editor.Reload(owner.ConfigService.Config.PreviewStyle, owner.ConfigService.Config.PreviewStyleProfiles);
        };
        apply.Click += (_, _) =>
        {
            if (editor != null && Save(owner, editor)) ToastService.ShowInfo(owner.IsNativePreviewOpen ? XCL2.App.Services.Loc.T("Str_Legacy_d9f54b5d73752a53", "预览风格已应用。") : XCL2.App.Services.Loc.T("Str_Legacy_eb4b9e3b903bfc7a", "风格已保存，进入新界面预览后生效。"));
        };
        body.Children.Add(state); body.Children.Add(apply);
        var workspace = new Button
        {
            Content = Loc.T("Str_Preview_OpenLibrary", "打开实例库"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(13, 8, 13, 8),
            MinHeight = 36,
            Margin = new Thickness(0, 4, 0, 4)
        };
        workspace.Click += (_, _) =>
        {
            // SettingsPage owns the ordinary save/discard/cancel navigation path,
            // including other pending controls and automatic-save preferences.
            if (attachEditor != null) { owner.OpenPreviewWorkspace(); return; }
            if (editor is { HasChanges: true })
            {
                var choice = MessageBoxDialog.ShowThreeChoice(
                    Loc.T("Str_Legacy_3beb28969c5545cb", "有未保存的风格调整。"),
                    Loc.T("Str_Legacy_728b8d7e449b7552", "新界面预览 · 风格与混搭"),
                    Loc.T("Str_Legacy_478e3226abd8292e", "重新编辑"),
                    Loc.T("Str_Legacy_fe17a5615a9c651a", "放弃改动"),
                    Loc.T("Str_Legacy_d3850a1b3b48e123", "保存风格"));
                if (choice == XclMessageResult.Cancel || (choice == XclMessageResult.Yes && !Save(owner, editor))) return;
            }
            owner.OpenPreviewWorkspace();
        };
        body.Children.Add(workspace);
        section.Content = body;
        return section;
    }

    private static bool Save(MainWindow owner, PreviewStyleEditor editor)
    {
        var previous = owner.ConfigService.Config.PreviewStyle;
        var previousProfiles = owner.ConfigService.Config.PreviewStyleProfiles;
        try
        {
            owner.ConfigService.Config.PreviewStyle = editor.Draft;
            owner.ConfigService.Config.PreviewStyleProfiles = editor.ExportProfiles(previousProfiles);
            owner.ConfigService.Save();
        }
        catch (Exception ex)
        {
            owner.ConfigService.Config.PreviewStyle = previous;
            owner.ConfigService.Config.PreviewStyleProfiles = previousProfiles;
            MessageBoxDialog.ShowError(XCL2.App.Services.Loc.F("Str_Legacy_f8bef6839296adf1", "保存预览风格失败：{0}", (ex.Message))); return false;
        }
        try
        {
            editor.AcceptSaved();
            editor.Reload(owner.ConfigService.Config.PreviewStyle, owner.ConfigService.Config.PreviewStyleProfiles);
        }
        catch (Exception ex)
        {
            ErrorPresenter.ShowFriendlyError(
                Loc.T("Str_Legacy_b2c836b01207b301", "设置已保存，但应用部分效果时失败。请查看错误报告，必要时重启启动器。"),
                ex.ToString(), Loc.T("Str_Legacy_1377c65ee464a002", "设置保存"));
        }
        return true;
    }
}
