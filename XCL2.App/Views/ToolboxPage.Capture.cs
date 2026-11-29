using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using XCL2.App.Services;
using XCL2.App.Views.Tools;

namespace XCL2.App.Views;
public partial class ToolboxPage
{
    private void InitializeCaptureTool()
    {
        if (ToolboxTabControl.Items.Count != CaptureToolPolicy.TabIndex)
            throw new InvalidOperationException(XCL2.App.Services.Loc.T("Str_Legacy_ddb67aebca296c63", "截屏录屏的固定工具编号与现有目录不一致。"));
        var tab = new TabItem { Header = XCL2.App.Services.Loc.T("Str_Legacy_48f9487728d3bfed", "截屏录屏") };
        Selector.AddSelectedHandler(tab, (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, tab) && tab.Content == null)
                tab.Content = new CaptureToolPanel(_owner);
        });
        ToolboxTabControl.Items.Add(tab);
    }
}
