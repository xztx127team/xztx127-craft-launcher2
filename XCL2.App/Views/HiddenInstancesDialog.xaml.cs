using System.Windows;

namespace XCL2.App.Views;


public partial class HiddenInstancesDialog : OverlayDialogControl
{
    // 保留数据项上的勾选状态，使滚出视口的行可以回收。
    public class HiddenItem
    {
        public string Id { get; set; } = "";
        public bool IsChecked { get; set; }
    }

    private readonly List<HiddenItem> _items;

    /// <summary>点"恢复选中项"关闭后，调用方从这里读取用户勾选的 id 列表。</summary>
    public List<string> UnhiddenIds { get; private set; } = new();

    public HiddenInstancesDialog(IEnumerable<string> hiddenIds)
    {
        InitializeComponent();
        _items = hiddenIds.Select(id => new HiddenItem { Id = id }).ToList();
        HiddenListControl.ItemsSource = _items;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        UnhiddenIds = _items.Where(i => i.IsChecked).Select(i => i.Id).ToList();
        CloseWith(true);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CloseWith(false);
    }
}
