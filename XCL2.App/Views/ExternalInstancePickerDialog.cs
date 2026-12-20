using System.Windows;
using XCL2.App.Services;

namespace XCL2.App.Views;

public sealed class ExternalInstanceChoice
{
    public required ExternalInstanceCandidate Candidate { get; init; }
    public bool IsChecked { get; set; }
    public string Problem => Candidate.Problem ?? Loc.T("Str_Legacy_753d889c327b6336", "版本信息不完整");
}

public sealed partial class ExternalInstancePickerDialog : OverlayDialogControl
{
    private readonly List<ExternalInstanceChoice> _choices;
    public IReadOnlyList<ExternalInstanceCandidate> Selected { get; private set; } = Array.Empty<ExternalInstanceCandidate>();

    public ExternalInstancePickerDialog(ExternalInstanceScan scan)
    {
        InitializeComponent();
        var owner = Application.Current?.MainWindow;
        Width = Math.Min(720, Math.Max(340, (owner?.ActualWidth ?? 920) - 100));
        MaxHeight = Math.Max(280, (owner?.ActualHeight ?? 650) - 80);
        _choices = scan.Instances.Select(candidate => new ExternalInstanceChoice { Candidate = candidate }).ToList();
        var first = _choices.FirstOrDefault(choice => choice.Candidate.CanImport);
        if (first != null) first.IsChecked = true;
        Choices.ItemsSource = _choices.Cast<object>().Concat(scan.Warnings.Take(20)).ToList();
        Confirm.IsEnabled = first != null;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        Selected = _choices.Where(choice => choice.IsChecked && choice.Candidate.CanImport)
            .Select(choice => choice.Candidate).ToArray();
        if (Selected.Count > 0) CloseWith(true);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => CloseWith(false);
}
