using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Settled paragraphs keep their visual identity while the unfinished passage grows.</summary>
public sealed class AiStreamingMarkdownView : StackPanel
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(AiStreamingMarkdownView),
        new PropertyMetadata("", (sender, e) => ((AiStreamingMarkdownView)sender).Update(
            e.OldValue as string ?? "", e.NewValue as string ?? "")));

    private readonly StackPanel _settled = new();
    private readonly TextBox _tail = new()
    {
        IsReadOnly = true, IsUndoEnabled = false, IsTabStop = false, AcceptsReturn = true,
        BorderThickness = new Thickness(0), Background = Brushes.Transparent,
        Padding = new Thickness(0), FontSize = 13, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly TextBlock _language = new()
    {
        FontSize = 11, Margin = new Thickness(8, 5, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        Visibility = Visibility.Collapsed
    };
    private int _committed;
    private int _scanFrom;
    private int _lineStart;
    private int _fenceStart;
    private int _codeStart;
    private char _fenceMarker;
    private int _fenceWidth;
    private string _fenceLanguage = "";
    private bool _showingCode;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public AiStreamingMarkdownView()
    {
        _tail.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        _language.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Children.Add(_settled);
        Children.Add(_language);
        Children.Add(_tail);
        AiTextSelectionMenu.Attach(_tail, () => _tail.SelectedText, _tail.SelectAll);
    }

    private void Update(string previous, string text)
    {
        // Providers can replace the cumulative response (or virtualization can reuse this
        // viewer for a different turn). Discard stale blocks on that path.
        if (!text.StartsWith(previous, StringComparison.Ordinal))
        {
            _settled.Children.Clear();
            _scanFrom = _lineStart = _committed = _codeStart = _fenceWidth = 0;
            _fenceLanguage = "";
        }
        int stableEnd = _committed;
        while (_scanFrom < text.Length)
        {
            var offset = text.AsSpan(_scanFrom).IndexOfAny('\n', '\r');
            if (offset < 0)
            {
                _scanFrom = text.Length;
                break;
            }
            int end = _scanFrom + offset;
            // A carriage return at the snapshot edge may be half of an upcoming CRLF.
            if (text[end] == '\r' && end == text.Length - 1) { _scanFrom = end; break; }
            int next = text[end] == '\r' && text[end + 1] == '\n' ? end + 2 : end + 1;
            var line = text[_lineStart..end];
            if (_fenceWidth > 0)
            {
                if (AiMarkdownCodeText.IsClosingFence(line, _fenceMarker, _fenceWidth))
                {
                    _fenceWidth = 0;
                    stableEnd = next;
                }
            }
            else if (AiMarkdownCodeText.TryOpeningFence(line, out var marker, out var width, out var language))
            {
                stableEnd = _lineStart;
                _fenceStart = _lineStart;
                _codeStart = next;
                _fenceMarker = marker;
                _fenceWidth = width;
                _fenceLanguage = language;
            }
            else if (string.IsNullOrWhiteSpace(line)) stableEnd = next;
            _lineStart = _scanFrom = next;
        }

        // Batch all completed blocks from this update into one document. Limit the number
        // of editors on very fragmented streams. The tail still shows all remaining text.
        if (stableEnd > _committed && _settled.Children.Count < 96)
        {
            var complete = text[_committed..stableEnd];
            if (!string.IsNullOrWhiteSpace(complete))
                _settled.Children.Add(new MarkdownViewer { Markdown = complete });
            _committed = stableEnd;
        }
        bool code = _fenceWidth > 0 && _committed == _fenceStart;
        if (_showingCode != code)
        {
            _showingCode = code;
            _tail.MaxHeight = code ? 340 : double.PositiveInfinity;
            _tail.VerticalScrollBarVisibility = code ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            _tail.TextWrapping = code ? TextWrapping.NoWrap : TextWrapping.Wrap;
            _tail.HorizontalScrollBarVisibility = code ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            _tail.Padding = code ? new Thickness(8, 6, 8, 6) : new Thickness(0);
            if (code)
            {
                _tail.FontFamily = new FontFamily("Consolas");
                _tail.SetResourceReference(Control.BackgroundProperty, "SideBrush");
            }
            else
            {
                _tail.ClearValue(Control.FontFamilyProperty);
                _tail.Background = Brushes.Transparent;
            }
        }
        _language.Text = code ? _fenceLanguage : "";
        _language.Visibility = _language.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _tail.Text = text[(code ? _codeStart : _committed)..];
        _tail.Visibility = _tail.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
