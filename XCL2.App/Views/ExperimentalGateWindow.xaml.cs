using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class ExperimentalGateWindow : OverlayDialogControl, IRequiredOverlayDialog
{
    private readonly AgreementReadDelay _reading;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private Window? _host;
    public bool Confirmed { get; private set; }

    public ExperimentalGateWindow() : this(false, TimeProvider.System) { }

    internal static ExperimentalGateWindow CreateTouchTerms() => new(true, TimeProvider.System);

    internal ExperimentalGateWindow(bool touch, TimeProvider clock)
    {
        _reading = new(touch ? AgreementReadDelay.TouchSeconds : AgreementReadDelay.ExperimentalSeconds, clock);
        InitializeComponent();
        if (touch)
        {
            TitleText.SetResourceReference(TextBlock.TextProperty, "Str_TouchTerms_Title");
            ConfirmBtn.SetResourceReference(ContentControl.ContentProperty, "Str_TouchTerms_Accept");
            ExperimentalPanel.Visibility = Visibility.Collapsed;
            TouchTermsPanel.Visibility = Visibility.Visible;
        }
        _timer.Tick += (_, _) => RefreshCountdown();
        Loaded += (_, _) =>
        {
            _host = Window.GetWindow(this);
            if (_host != null)
            {
                _host.StateChanged += HostStateChanged;
                _host.SizeChanged += HostSizeChanged;
                SizeToHost();
            }
            UpdateReading();
        };
        IsVisibleChanged += (_, _) => UpdateReading();
        Unloaded += (_, _) => StopReading();
        OverlayClosed += (_, _) => StopReading();
        RefreshCountdown();
    }

    private void HostSizeChanged(object sender, SizeChangedEventArgs e) => SizeToHost();

    private void SizeToHost()
    {
        if (_host == null) return;
        Width = Math.Clamp(_host.ActualWidth - 64, MinWidth, 580);
        Height = Math.Clamp(_host.ActualHeight - 80, MinHeight, 480);
    }

    private void HostStateChanged(object? sender, EventArgs e) => UpdateReading();

    private void UpdateReading()
    {
        var reading = IsLoaded && IsVisible && _host is { IsVisible: true, WindowState: not WindowState.Minimized };
        _reading.UpdateVisibility(reading);
        if (reading && !_reading.CanAccept) _timer.Start();
        else _timer.Stop();
        RefreshCountdown();
    }

    private void StopReading()
    {
        if (_host != null)
        {
            _host.StateChanged -= HostStateChanged;
            _host.SizeChanged -= HostSizeChanged;
        }
        _host = null;
        _timer.Stop();
        _reading.UpdateVisibility(false);
    }

    private void RefreshCountdown()
    {
        ConfirmBtn.IsEnabled = _reading.CanAccept;
        var text = _reading.CanAccept
            ? Loc.T("Str_Legacy_2ac0f7a14d6f28f1", "现在可以继续了。")
            : Loc.F("Str_Legacy_d104a25cc98bac36", "请等待 {0} 秒...（请趁这段时间看完上面的说明）", _reading.RemainingSeconds);
        if (CountdownText.Text != text) CountdownText.Text = text;
        if (_reading.CanAccept) _timer.Stop();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        UpdateReading();
        if (!_reading.CanAccept) return;
        Confirmed = true;
        CloseWith(true);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => CloseWith(false);
}
