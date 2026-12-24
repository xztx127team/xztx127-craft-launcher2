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
    private readonly HolidayWorkshop _workshop;
    private readonly TextBlock _title = Label(16), _prompt = Label(13), _status = Label(12), _meterText = Label(12);
    private readonly UniformGrid _choices = new();
    private readonly ProgressBar _meter = new() { Minimum = 0, Maximum = 100, Height = 7, Margin = new Thickness(0, 4, 0, 4) };
    private readonly Button _again = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,5,0,0) };
    private readonly DispatcherTimer _pulse;
    private Window? _window;
    private int _moves;
    private readonly TextBlock _score = Label(12);
    private readonly Button _help = new() { Margin = new Thickness(8,5,0,0) };
    private string ScoreKey => $"{_holiday.Id}/0";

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
                if (chooser.SelectedIndex >= 0 && Application.Current.MainWindow is MainWindow window)
                    window.PreviewHoliday(list[chooser.SelectedIndex]);
            };
            var gallery = new DockPanel { Margin = new Thickness(0,6,0,6) };
            DockPanel.SetDock(random, Dock.Right);
            gallery.Children.Add(random); gallery.Children.Add(chooser); Children.Add(gallery);
        }
        _workshop = new HolidayWorkshop(holiday);
        Children.Add(_workshop);
        _title.FontWeight = FontWeights.SemiBold;
        _title.Margin = new Thickness(0,9,0,4);
        Children.Add(_title);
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
        _help.Click += (_,_) =>
        {
            _workshop.ShowGuide();
            _status.Text = _round.Won ? _round.Victory : _round.Prompt;
        };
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
        Render();
        _workshop.Progress(_round,-1);
    }

    internal void ShowGuide() => _workshop.ShowGuide();
    internal void ShowControls() => _workshop.ShowControls();

    private void Restart()
    {
        if (_round is HolidayRound.MidnightLaunch old) old.SetRunning(false);
        _moves = 0;
        _round = HolidayRound.Create(_holiday.Id);
        _workshop.ShowGuide();
        _workshop.Progress(_round,-1);
        Render();
        SyncClock();
    }

    private void Celebrate()
    {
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

    private void Render()
    {
        _title.Text = _round.Title;
        _help.Content = HolidayRound.T("玩法","Rules");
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
            cell.MinHeight = 32;
            cell.FontSize = _holiday.Id == "qixi" ? 23 : 13;
            var name = choice.AccessibleName ?? choice.Text;
            var content = new DockPanel { LastChildFill = true };
            if (choice.Art is { } item)
            {
                var image = HolidayImages.Sprite(item,choice.ArtOnly ? 38 : 24);
                if (!choice.ArtOnly) image.Margin = new Thickness(0,0,4,0);
                content.Children.Add(image);
            }
            if (!choice.ArtOnly)
                content.Children.Add(new TextBlock { Text = choice.Text, TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            cell.Content = content;
            cell.ToolTip = name;
            cell.IsEnabled = !_round.Finished && choice.Enabled;
            AutomationProperties.SetName(cell,choice.AccessibleName ?? choice.Text);
        }
        _again.Content = _round.Finished ? HolidayRound.T("再玩一局","Play again") : HolidayRound.T("重新开局","Restart");
    }

    private void ChoiceClick(object sender, RoutedEventArgs e)
    {
        if (_round.Finished || sender is not Button { Tag:int index }) return;
        int previous = _round.Progress;
        bool launching = _holiday.Id == "national-day" && _choices.Children.Count == 3;
        _round.Pick(index);
        _workshop.Progress(_round,previous,launching ? index : null);
        _moves++;
        if (_round.Won) Celebrate();
        Render();
        SyncClock();
        if (_round.Finished) _again.Focus();
    }
}
