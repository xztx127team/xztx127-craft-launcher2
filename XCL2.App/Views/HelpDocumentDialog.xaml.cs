using System.Windows;
using Microsoft.Win32;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class HelpDocumentDialog : OverlayDialogControl
{
    private readonly string _fileName;

    public HelpDocumentDialog(string fileName)
    {
        InitializeComponent();
        _fileName = fileName;
        TitleText.Text = EmbeddedDocumentationService.GetTitle(fileName);
        DocumentViewer.Markdown = EmbeddedDocumentationService.Read(fileName);
    }

    public static void ExportMarkdown(string fileName)
    {
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = XCL2.App.Services.Loc.F("Str_Legacy_85e2ce34cbbd3d91", "导出{0}", (EmbeddedDocumentationService.GetTitle(fileName))),
                FileName = fileName,
                DefaultExt = ".md",
                Filter = XCL2.App.Services.Loc.T("Str_Legacy_4557061fc666989e", "Markdown 文档 (*.md)|*.md"),
                AddExtension = true,
                OverwritePrompt = true
            };
            if (dialog.ShowDialog() != true) return;
            EmbeddedDocumentationService.Export(fileName, dialog.FileName);
            MessageBoxDialog.ShowInfo(XCL2.App.Services.Loc.F("Str_Legacy_c3791b7d3f564624", "文档已导出到：\n{0}", (dialog.FileName)), XCL2.App.Services.Loc.T("Str_Legacy_daf241f2bc6f2383", "帮助文档"));
        }
        catch (Exception ex)
        {
            MessageBoxDialog.ShowWarning(XCL2.App.Services.Loc.F("Str_Legacy_60592c5a41fe0df5", "导出文档失败：\n{0}", (ex.Message)), XCL2.App.Services.Loc.T("Str_Legacy_daf241f2bc6f2383", "帮助文档"));
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e) => ExportMarkdown(_fileName);
    private void Close_Click(object sender, RoutedEventArgs e) => CloseWith(null);
}
