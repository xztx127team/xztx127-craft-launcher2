using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class CommandLineHelpWindow : Window
{
    private readonly string _helpText;
    private static readonly FontFamily CommandFont = new("Consolas, Microsoft YaHei UI, Microsoft JhengHei UI");

    public CommandLineHelpWindow(string helpText)
    {
        try
        {
            var config = new ConfigService();
            config.Load();
            var cfg = config.Config;
            ThemeService.ApplyForCurrentState(false, cfg.UiSkin,
                cfg.FollowSystemTheme ? ThemeService.GetSystemIsDarkMode() : cfg.IsDarkMode, cfg.CustomAccentColor);
        }
        catch { ThemeService.ApplyForCurrentState(false, ThemeService.SkinWhite, false); }
        InitializeComponent();
        SourceInitialized += (_, _) => WindowChromeService.ApplyTitleBarTheme(this, ThemeService.CurrentIsDarkMode);
        TextEditContextMenuService.Initialize();
        _helpText = helpText;
        // This window also runs before the launcher has loaded its language dictionaries.
        Title = Loc.T("Str_Legacy_25dbdf40bb6aabbc", "XCL2 命令行帮助");
        Heading.Text = Loc.T("Str_Legacy_0ac978e76def8ac3", "XCL2 启动器 命令行参数说明");
        CopyAllBtn.Content = Loc.T("Str_Legacy_d086470d0e46ac5c", "复制全部");
        CloseBtn.Content = Loc.T("Str_Common_Close", "关闭");
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        SearchBox.TextChanged += (_, _) => Filter();
        Filter();
        Loaded += (_, _) => SearchBox.Focus();
        PreviewKeyDown += (_, e) => {
            if (e.Key == System.Windows.Input.Key.F && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
            { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        };
    }

    private void Filter()
    {
        var query = SearchBox.Text.Trim();
        var lines = _helpText.Split('\n').Where(line => !string.IsNullOrWhiteSpace(line) &&
            line.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        MatchCount.Text = query.Length == 0 ? "Ctrl + F" : $"匹配 {lines.Length} 行";
        HelpBody.Document = FormatHelp(lines.Length == 0 ? "没有匹配项，试试 --play 或 内存" : string.Join("\n", lines));
        HelpBody.ScrollToHome();
    }

    private static FlowDocument FormatHelp(string text)
    {
        var document = new FlowDocument
        {
            PagePadding = new Thickness(18, 8, 18, 16),
            Foreground = (Brush)Application.Current.FindResource("TextPrimaryBrush"),
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI, Microsoft JhengHei UI"),
            FontSize = 14
        };
        foreach (string source in text.Split('\n'))
        {
            string line = source.Trim();
            if (line.Length == 0) continue;
            bool isCommand = line.StartsWith('-') || line.StartsWith("XCL2.exe ", StringComparison.OrdinalIgnoreCase);
            int split = isCommand ? line.IndexOf("  ", StringComparison.Ordinal) : -1;
            var paragraph = new Paragraph { Margin = new Thickness(0, 2, 0, 5) };
            if (isCommand)
            {
                paragraph.Padding = new Thickness(12, 8, 12, 8);
                paragraph.Background = (Brush)Application.Current.FindResource("InputBackgroundBrush");
                paragraph.LineHeight = 22;
            }
            if (split >= 0)
            {
                paragraph.Inlines.Add(new Run(line[..split]) { FontFamily = CommandFont, Foreground = (Brush)Application.Current.FindResource("AccentBrush"), FontWeight = FontWeights.SemiBold });
                paragraph.Inlines.Add(new LineBreak());
                paragraph.Inlines.Add(new Run(line[split..].TrimStart()));
            }
            else
            {
                paragraph.Inlines.Add(new Run(line));
                if (isCommand) paragraph.FontFamily = CommandFont;
                else if (line.EndsWith('：') || line.EndsWith(':'))
                {
                    paragraph.FontSize = 17;
                    paragraph.FontWeight = FontWeights.SemiBold;
                    paragraph.Margin = new Thickness(0, 10, 0, 4);
                }
            }
            document.Blocks.Add(paragraph);
        }
        return document;
    }

    private void CopyAll_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_helpText);
            CopyAllBtn.Content = Loc.T("Str_Legacy_f338042afed2d49f", "已复制 ✓");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            HelpBody.Focus();
            HelpBody.SelectAll();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
