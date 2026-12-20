using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using XCL2.App.Views;
using Prank = XCL2.App.Services.AprilFoolsService.Effect;

namespace XCL2.App.Services;

// Lives below modal dialogs. No global input grabs, simulated system prompts or interaction with game files.
internal sealed class AprilArcade : Border
{
    private static AprilArcade? current;
    private readonly Prank game;
    private readonly MainWindow owner;
    private readonly DispatcherTimer pulse = new();
    private readonly TextBlock prompt = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2,6,2,10) };
    private readonly UniformGrid board = new() { Columns = 3 };
    private readonly Button again = new() { Content = "重新挑战", Margin = new Thickness(2,6,4,0) };
    private readonly List<Button> cells = new();
    private int[] sequence = Array.Empty<int>();
    private int frame, answer, moves, parcel, difficulty;
    private bool playing;

    internal static void Sync(MainWindow owner)
    {
        var selected = AprilFoolsService.ActiveEffects & AprilFoolsService.ExtraEffects;
        if (current?.game == selected && current.owner == owner)
        {
            current.Speed();
            if (current.difficulty != Level) current.Restart();
            return;
        }
        Close();
        if (selected == Prank.None) return;
        current = new AprilArcade(owner, selected);
        Grid.SetRowSpan(current, Math.Max(1,owner.AppBodyGrid.RowDefinitions.Count));
        Grid.SetColumnSpan(current, Math.Max(1,owner.AppBodyGrid.ColumnDefinitions.Count));
        Panel.SetZIndex(current, 5);
        owner.AppBodyGrid.Children.Add(current);
        current.Restart();
    }

    internal static void Close()
    {
        if (current == null) return;
        current.pulse.Stop();
        current.owner.AppBodyGrid.Children.Remove(current);
        current = null;
    }

    private static int Level => 3 + (int)Math.Round(4 * AprilFoolsUi.Intensity);
    private void Speed() => pulse.Interval = TimeSpan.FromMilliseconds(200 + AprilFoolsUi.Interval * 2 + (1 - AprilFoolsUi.Intensity) * 260);

    private AprilArcade(MainWindow host, Prank kind)
    {
        owner = host; game = kind;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        MaxWidth = 340; Padding = new Thickness(16); CornerRadius = new CornerRadius(16); BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "PopupSurfaceBrush");
        SetResourceReference(BorderBrushProperty, "AccentBrush");
        var body = new StackPanel();
        Child = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var title = game switch { Prank.Parcel => "快递调包", Prank.MirrorCode => "反向密码", _ => "捣蛋熔炉" };
        body.Children.Add(new TextBlock { Text = "4.1   /   " + title, FontWeight = FontWeights.Bold, FontSize = 18 });
        body.Children.Add(prompt); body.Children.Add(board);
        for (int i = 0; i < (game == Prank.Parcel ? 3 : 9); i++)
        {
            int index = i;
            var cell = new Button { Margin = new Thickness(2), MinHeight = 38, MinWidth = 66, Padding = new Thickness(4) };
            cell.Click += (_, _) => Pick(index);
            cells.Add(cell); board.Children.Add(cell);
        }
        var end = new Button { Content = "结束  F1", Margin = again.Margin };
        end.Click += (_, _) => AprilFoolsService.DismissForToday();
        again.Click += (_, _) => Restart();
        body.Children.Add(new WrapPanel { Children = { again, end } });
        pulse.Tick += (_, _) => {
            if (owner.IsActive && IsVisible && !OverlayDialogService.HasActiveOverlay) Advance();
        };
    }

    private void Restart()
    {
        pulse.Stop(); Speed(); difficulty = Level; frame = answer = moves = 0;
        playing = game == Prank.Forge;
        foreach (var b in cells) { b.Content = cells.IndexOf(b) + 1; b.IsEnabled = playing; }
        if (game == Prank.Forge)
        {
            sequence = Enumerable.Repeat(1, 9).ToArray();
            do { for (int i = 0; i < difficulty; i++) Toggle(Random.Shared.Next(9)); } while (sequence.All(v => v == 1));
            DrawFurnace();
            return;
        }
        parcel = Random.Shared.Next(3);
        sequence = Enumerable.Range(0,difficulty).Select(_ => Random.Shared.Next(9)).ToArray();
        if (game == Prank.Parcel)
        {
            prompt.Text = "看清钻石藏在哪里，跟着箱子移动。";
            cells[parcel].Content = "◆ 钻石";
        }
        else prompt.Text = "记住亮起的数字，再按相反顺序点击。";
        pulse.Start();
    }

    private void Advance()
    {
        if (frame >= difficulty)
        {
            pulse.Stop(); playing = true;
            foreach (var b in cells) b.IsEnabled = true;
            if (game == Prank.MirrorCode)
                for (int i=0;i<9;i++) cells[i].Content = i + 1;
            prompt.Text = game == Prank.Parcel ? "钻石在哪只箱子里？" : "从最后一个数字开始输入。";
            return;
        }
        if (game == Prank.Parcel)
        {
            if (frame == 0) cells[parcel].Content = parcel + 1;
            int a = sequence[frame] % 3, b = (a + 1) % 3;
            (cells[a].Content, cells[b].Content) = (cells[b].Content, cells[a].Content);
            parcel = parcel == a ? b : parcel == b ? a : parcel;
            prompt.Text = $"第 {frame+1} 次调包   ·   位置 {a+1} ↔ {b+1}";
            // The package labels are decoys. The solution follows the swaps, not a fixed slot.
            for (int i = 0; i < 3; i++) cells[i].Content = i == a || i == b ? "交换" : "箱子";
        }
        else
        {
            prompt.Text = $"记忆 {frame+1} / {difficulty}   ·   最后倒着输入";
            for (int i=0;i<9;i++) cells[i].Content = i == sequence[frame] ? $"◆ {i+1}" : "·";
        }
        frame++;
    }
    private void Toggle(int i)
    {
        for (int j=0;j<9;j++)
            if (i / 3 == j / 3 || i % 3 == j % 3) sequence[j] ^= 1;
    }
    private void DrawFurnace()
    {
        for (int i=0;i<9;i++) cells[i].Content = sequence[i] == 1 ? "● 燃" : "○ 灭";
        prompt.Text = $"点击会翻转整行和整列。让九炉全燃！已用 {moves} 步";
    }
    private void Pick(int i)
    {
        if (!playing) return;
        bool win;
        if (game == Prank.Forge)
        {
            Toggle(i); moves++; DrawFurnace();
            if (sequence.Contains(0)) return;
            win = true;
        }
        else if (game == Prank.MirrorCode)
        {
            win = sequence[^(answer+1)] == i;
            if (win && ++answer < difficulty) { prompt.Text = $"已破解 {answer} / {difficulty} 位"; return; }
        }
        else { win = i == parcel; cells[parcel].Content = "◆ 钻石"; }
        playing = false;
        prompt.Text = win ? "识破了！这局算你赢。" : game == Prank.Parcel ? $"钻石在第 {parcel+1} 格。" : "正确逆序为 " + string.Join(" · ", Enumerable.Reverse(sequence).Select(x=>x+1));
        foreach (var cell in cells) cell.IsEnabled = false;
        again.Focus();
    }
}
