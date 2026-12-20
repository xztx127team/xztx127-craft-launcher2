using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

internal sealed class HolidayGameCard : StackPanel
{
    private readonly LauncherHoliday _holiday;
    private HolidayRound _round;
    private readonly HolidayIllustration _art = new() { Width = 67, Height = 31 };
    private readonly TextBlock _title = Label(16), _prompt = Label(13), _status = Label(12), _meterText = Label(12);
    private readonly UniformGrid _choices = new();
    private readonly ProgressBar _meter = new() { Minimum = 0, Maximum = 100, Height = 7, Margin = new Thickness(0, 4, 0, 4) };
    private readonly Button _again = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,5,0,0) };
    private readonly DispatcherTimer _pulse;
    private Window? _window;
    private int _mode, _moves;
    private readonly TextBlock _score = Label(12);
    private readonly Button _help = new() { Margin = new Thickness(8,5,0,0) };
    private string ScoreKey => $"{_holiday.Id}/{_mode}";

    internal HolidayGameCard(LauncherHoliday holiday)
    {
        _holiday = holiday;
        _round = HolidayRound.Create(holiday.Id);
        if (App.StartupArgs.HolidayPreview == "all")
        {
            var list = HolidayCalendar.Entries;
            var chooser = new ComboBox { ItemsSource = list.Select(h => h.Name).ToArray(),
                SelectedIndex = Array.IndexOf(list, holiday), Margin = new Thickness(0,0,8,0) };
            AutomationProperties.SetName(chooser, HolidayRound.T("试玩节日","Preview holiday"));
            var random = new Button { Content = HolidayRound.T("随机节日","Shuffle") };
            random.Click += (_,_) => chooser.SelectedIndex = (chooser.SelectedIndex + Random.Shared.Next(1,list.Length)) % list.Length;
            chooser.SelectionChanged += (_,_) =>
            {
                if (chooser.SelectedIndex >= 0 && Window.GetWindow(this) is MainWindow window)
                    window.PreviewHoliday(list[chooser.SelectedIndex]);
            };
            var gallery = new DockPanel { Margin = new Thickness(0,6,0,6) };
            DockPanel.SetDock(random, Dock.Right);
            gallery.Children.Add(random); gallery.Children.Add(chooser); Children.Add(gallery);
        }
        var modes = new ComboBox { ItemsSource = new[] {HolidayRound.T("节日挑战","Holiday challenge"),
            HolidayRound.T("星盘归位 · 滑块","Star slider"), HolidayRound.T("每日星路 · 连线","Daily star trail")},
            SelectedIndex = 0, Margin = new Thickness(0,4,0,8) };
        AutomationProperties.SetName(modes, HolidayRound.T("玩法","Game"));
        modes.SelectionChanged += (_,_) => { _mode = modes.SelectedIndex; Restart(); };
        Children.Add(modes);
        var heading = new DockPanel { Margin = new Thickness(0,0,0,6) };
        var art = new Viewbox { Width=94, Height=45, Stretch=Stretch.Uniform, Child=_art };
        var workshop = new Expander { Header = holiday.Id == "christmas" ? "装扮圣诞树" : "制作节日贺卡", Margin = new Thickness(0,5,0,10), IsExpanded = false };
        var paint = new Button { Content = art, Padding = new Thickness(1), ToolTip = workshop.Header };
        paint.Click += (_,_) => { workshop.IsExpanded = !workshop.IsExpanded; _art.Show(holiday.Id, 5, true, true); };
        DockPanel.SetDock(paint, Dock.Right);
        heading.Children.Add(paint);
        _title.FontWeight = FontWeights.SemiBold;
        _title.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(_title);
        Children.Add(heading);
        workshop.Content = new HolidayWorkshop(holiday);
        Children.Add(workshop);
        Children.Add(_prompt);
        Children.Add(_meter);
        Children.Add(_meterText);
        _choices.Margin = new Thickness(-2,6,-2,3);
        Children.Add(_choices);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        Children.Add(_status);
        _score.Margin = new Thickness(0,3,0,0);
        _score.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Children.Add(_score);
        var actions = new WrapPanel();
        actions.Children.Add(_again);
        _help.Click += (_,_) => _status.Text = _round.Won ? _round.Victory :
            _round is HolidayRound.StarTrail trail ? trail.Hint() : _round.Prompt;
        actions.Children.Add(_help);
        Children.Add(actions);
        _again.Click += (_,_) => Restart();
        _pulse = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(65) };
        _pulse.Tick += (_,_) => UpdateMeter();
        Loaded += (_,_) =>
        {
            _window = Window.GetWindow(this);
            if (_window != null)
            {
                _window.StateChanged += WindowChanged; _window.Activated += WindowChanged; _window.Deactivated += WindowChanged;
            }
            SyncClock();
        };
        Unloaded += (_,_) =>
        {
            if (_window != null)
            {
                _window.StateChanged -= WindowChanged; _window.Activated -= WindowChanged; _window.Deactivated -= WindowChanged;
                _window = null;
            }
            SyncClock();
        };
        IsVisibleChanged += (_,_) => SyncClock();
        Render(false);
    }

    private void Restart()
    {
        if (_round is HolidayRound.MidnightLaunch old) old.SetRunning(false);
        _moves = 0;
        _round = _mode switch
        {
            1 => new HolidayRound.SlidingTiles(),
            2 => new HolidayRound.StarTrail(Array.IndexOf(HolidayCalendar.Entries,_holiday)),
            _ => HolidayRound.Create(_holiday.Id)
        };
        Render(true);
        SyncClock();
    }

    private void Celebrate()
    {
        if (AnimationSettingsService.IsEnabled(AnimationKind.More) && !LauncherVisualEffects.IsActive)
            LauncherVisualEffects.Start(_mode == 2 ? LauncherVisualEffects.Kind.Stars : LauncherVisualEffects.Kind.Confetti,
                duration: TimeSpan.FromSeconds(1.6));
        if (ConfigService.Active is not { } config) return;
        var scores = config.Config.HolidayBestMoves ??= new();
        if (scores.TryGetValue(ScoreKey, out int old) && old <= _moves) return;
        scores[ScoreKey] = _moves;
        try { config.Save(); }
        catch (Exception ex) { LauncherLogService.AppendLine("[Holiday] " + ex.Message); }
    }

    private static TextBlock Label(double size)
    {
        var text = new TextBlock { FontSize=size, TextWrapping=TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return text;
    }

    private void WindowChanged(object? sender, EventArgs e) => SyncClock();

    private void SyncClock()
    {
        bool running = _round is HolidayRound.MidnightLaunch && !_round.Finished &&
            IsVisible && IsLoaded && _window is { IsActive: true } && _window.WindowState != WindowState.Minimized;
        if (_round is HolidayRound.MidnightLaunch launch) launch.SetRunning(running);
        _pulse.IsEnabled = running;
    }

    private void UpdateMeter()
    {
        if (_round is not HolidayRound.MidnightLaunch launch) return;
        _meter.Value = launch.Dial;
        _meterText.Text = HolidayRound.T("指针","Dial") + $"   {launch.Dial}%";
    }

    private void Render(bool animate)
    {
        _title.Text = _round.Title;
        _help.Content = _mode == 2 ? HolidayRound.T("提示","Hint") : HolidayRound.T("玩法","Rules");
        var best = ConfigService.Active?.Config.HolidayBestMoves?.GetValueOrDefault(ScoreKey) ?? 0;
        _score.Text = HolidayRound.T($"本局 {_moves} 步", $"{_moves} moves") +
            (best > 0 ? HolidayRound.T($"    ·    最佳 {best} 步", $"    ·    Best {best}") : "");
        _prompt.Text = _round.Won ? _round.Victory : _round.Prompt;
        _status.Text = (_round.Won ? "✦   " : "") + (_round.Won ? _holiday.Name : _round.Feedback);
        if (!_round.Finished && _round.Goal > 1 && _round is not HolidayRound.MidnightLaunch)
            _status.Text = $"{_round.Progress}/{_round.Goal}   {_status.Text}".TrimEnd();
        var timed = _round is HolidayRound.MidnightLaunch && !_round.Finished;
        _meter.Visibility = _meterText.Visibility = timed ? Visibility.Visible : Visibility.Collapsed;
        if (timed) UpdateMeter();
        var options = _round.Choices;
        _choices.Columns = options.Length == 1 ? 1 : _round.Columns;
        while (_choices.Children.Count > options.Length) _choices.Children.RemoveAt(_choices.Children.Count-1);
        for (int i=0;i<options.Length;i++)
        {
            if (i == _choices.Children.Count)
            {
                var button = new Button { Tag=i, MinHeight=29, Padding=new Thickness(3), Margin=new Thickness(2) };
                button.SetResourceReference(StyleProperty,"SecondaryButton");
                button.Click += ChoiceClick;
                _choices.Children.Add(button);
            }
            var choice = options[i];
            var cell = (Button)_choices.Children[i];
            cell.MinHeight = _mode == 0 ? 31 : 39;
            cell.FontSize = _mode == 0 ? 13 : 17;
            cell.FontWeight = choice.Enabled && _mode != 0 ? FontWeights.SemiBold : FontWeights.Normal;
            cell.SetResourceReference(StyleProperty, _mode != 0 && choice.Enabled && !_round.Finished ? "PrimaryButton" : "SecondaryButton");
            cell.Content = new TextBlock { Text = choice.Text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            cell.IsEnabled = !_round.Finished && choice.Enabled;
            AutomationProperties.SetName(cell,choice.AccessibleName ?? choice.Text);
        }
        _again.Content = _round.Finished ? HolidayRound.T("再玩一局","Play again") : HolidayRound.T("重新开局","Restart");
        _art.Show(_holiday.Id, _round.Won ? 5 : (int)Math.Ceiling(4d*_round.Progress/_round.Goal), animate, _round.Won);
    }

    private void ChoiceClick(object sender, RoutedEventArgs e)
    {
        if (_round.Finished || sender is not Button { Tag:int index }) return;
        _round.Pick(index);
        _moves++;
        if (_round.Won) Celebrate();
        Render(true);
        SyncClock();
        if (_round.Finished) _again.Focus();
    }
}
