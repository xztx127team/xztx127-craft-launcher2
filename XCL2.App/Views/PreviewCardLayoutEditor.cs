using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Pointer, touch and keyboard can all reach every card, including an overlapped card.</summary>
internal sealed class PreviewCardLayoutEditor : StackPanel
{
    private readonly PreviewCardBoard _board;
    private readonly bool _compactAppearance;
    private readonly Button _edit = Button();
    private readonly Button _undo = Button();
    private readonly Button _reset = Button();
    private readonly ComboBox _cards = new() { MinWidth = 110, MaxWidth = 240, MinHeight = 32, Margin = new Thickness(0, 0, 6, 5) };
    private readonly ComboBox _action = new() { MinWidth = 80, MaxWidth = 150, MinHeight = 32, Margin = new Thickness(0, 0, 6, 5) };
    private readonly WrapPanel _bar = new();
    private readonly WrapPanel _tools = new();
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 6) };
    private readonly List<(Button Button, string Key, string Zh, string En)> _steps = new();
    private bool _updating;
    private sealed record Choice(FrameworkElement Card, string Name);

    internal PreviewCardLayoutEditor(PreviewCardBoard board, bool compactAppearance = true)
    {
        _board = board;
        _compactAppearance = compactAppearance;
        _bar.Children.Add(_edit);
        _bar.Children.Add(_undo);
        _bar.Children.Add(_reset);
        Children.Add(_bar);
        _tools.Children.Add(_cards);
        _tools.Children.Add(_action);
        AddStep("←", -1, 0, "Left", "左", "Left");
        AddStep("↑", 0, -1, "Up", "上", "Up");
        AddStep("↓", 0, 1, "Down", "下", "Down");
        AddStep("→", 1, 0, "Right", "右", "Right");
        if (_compactAppearance)
            foreach (var button in _bar.Children.OfType<Button>().Concat(_tools.Children.OfType<Button>()))
                button.SetResourceReference(StyleProperty, "SecondaryButton");
        Children.Add(_tools);
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Children.Add(_hint);

        _cards.DisplayMemberPath = nameof(Choice.Name);
        _cards.SelectionChanged += (_, _) =>
        {
            if (!_updating && _cards.SelectedItem is Choice selected)
                _board.SelectCard(selected.Card);
        };
        _action.SelectionChanged += (_, _) => { if (!_updating) RefreshLabels(); };
        _edit.Click += (_, _) => { if (_board.Editing) _board.FinishEdit(); else _board.BeginEdit(); };
        _undo.Click += (_, _) => _board.Undo();
        _reset.Click += (_, _) => _board.ResetDraft();
        Loaded += (_, _) =>
        {
            _board.EditorChanged += Refresh;
            LocalizationService.LanguageChanged += LanguageChanged;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            _board.EditorChanged -= Refresh;
            LocalizationService.LanguageChanged -= LanguageChanged;
        };
    }

    private static Button Button() => new() { MinHeight = 32, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 5) };

    private void AddStep(string glyph, int x, int y, string key, string zh, string en)
    {
        var button = Button();
        button.Content = glyph;
        button.MinWidth = 34;
        button.Click += (_, _) => _board.Step(_board.FlowDirection == FlowDirection.RightToLeft ? -x : x, y, _action.SelectedIndex == 1);
        _steps.Add((button, key, zh, en));
        _tools.Children.Add(button);
    }

    private static string T(string key, string zh, string en) => Loc.T("Str_PreviewLayout_" + key,
        LocalizationService.CurrentLanguageCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? zh : en);

    private void LanguageChanged() => _ = Dispatcher.BeginInvoke(new Action(() => { if (IsLoaded) Refresh(); }));

    private void Refresh()
    {
        _updating = true;
        try
        {
            _edit.Content = _board.Editing ? T("Done", "完成布局", "Done") : T("Edit", "调整卡片布局", "Arrange cards");
            if (_compactAppearance)
            {
                _edit.SetResourceReference(StyleProperty, _board.Editing ? "PrimaryButton" : "SecondaryButton");
                _bar.HorizontalAlignment = _board.Editing ? HorizontalAlignment.Stretch
                    : FlowDirection == FlowDirection.RightToLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            }
            _undo.Content = T("Undo", "撤销", "Undo");
            _undo.IsEnabled = _board.CanUndo;
            _reset.Content = T("Reset", "恢复默认位置和大小", "Reset layout");
            _reset.IsEnabled = _board.CanReset;
            var visibility = _board.Editing ? Visibility.Visible : Visibility.Collapsed;
            _undo.Visibility = _reset.Visibility = _tools.Visibility = _hint.Visibility = visibility;
            if (!_board.Editing) return;
            var choices = _board.Cards().Select(card => new Choice(card, _board.Label(card))).ToArray();
            if (_cards.ItemsSource is not Choice[] existing || !existing.SequenceEqual(choices)) _cards.ItemsSource = choices;
            _cards.SelectedItem = choices.FirstOrDefault(choice => choice.Card == _board.Selected);
            int operation = Math.Max(0, _action.SelectedIndex);
            string[] modes = { T("Move", "移动", "Move"), T("Resize", "调整大小", "Resize") };
            if (_action.ItemsSource is not string[] previous || !previous.SequenceEqual(modes)) _action.ItemsSource = modes;
            _action.SelectedIndex = operation;
            _hint.Text = T("Hint", "拖动卡片移动，拖动右下角调整大小。方向键移动，Shift 加方向键调整大小。松手后自动保存。",
                "Drag a card to move it or drag its lower corner to resize. Use arrow keys to move and Shift + arrows to resize. Changes save on release.");
            RefreshLabels();
        }
        finally { _updating = false; }
    }

    private void RefreshLabels()
    {
        AutomationProperties.SetName(_cards, T("Choose", "选择要调整的卡片", "Choose a card to arrange"));
        AutomationProperties.SetName(_action, T("Action", "布局操作", "Layout action"));
        var operation = _action.SelectedIndex == 1 ? T("Resize", "调整大小", "Resize") : T("Move", "移动", "Move");
        foreach (var entry in _steps)
        {
            string label = operation + " · " + T(entry.Key, entry.Zh, entry.En);
            entry.Button.ToolTip = label;
            AutomationProperties.SetName(entry.Button, label);
        }
    }
}
