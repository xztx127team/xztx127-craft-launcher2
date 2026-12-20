using System.ComponentModel;
using System.Windows;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class IncompleteInstallsDialog : OverlayDialogControl
{
    public sealed class RepairRow : INotifyPropertyChanged
    {
        public required string Id { get; init; }
        public bool Queued { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        public void MarkQueued()
        {
            Queued = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Queued)));
        }
    }

    private readonly Action<string> _enqueueRepair;
    public bool AnyInstalled { get; private set; }

    public IncompleteInstallsDialog(IReadOnlyList<GameVersion> versions, Action<string> enqueueRepair)
    {
        InitializeComponent();
        _enqueueRepair = enqueueRepair;
        Heading.Text = Loc.F("Str_Legacy_ca30da028785c780", "未完成的安装 ({0})", versions.Count);
        Instances.ItemsSource = versions.Select(version => new RepairRow { Id = version.Id }).ToArray();
    }

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RepairRow { Queued: false } row }) return;
        _enqueueRepair(row.Id);
        AnyInstalled = true;
        row.MarkQueued();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseWith(AnyInstalled);
}
