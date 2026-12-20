using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>The same nine editable coordinates are stored with each holiday. The board is resolution independent.</summary>
internal sealed class HolidayWorkshop : StackPanel
{
    private readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,6,0,5), FontSize = 12 };
    private readonly Button[] pins = new Button[9];
    private readonly int[] values = new int[9];
    private readonly Stack<int[]> history = new();
    private readonly string[] labels;
    private readonly string id;
    private readonly bool tree;
    private int selected = 1;
    private readonly Button undo;
    private readonly TextBox note = new() { MaxLength = 48, Padding = new Thickness(7,4,7,4), Margin = new Thickness(0,6,0,6), ToolTip = "贺卡寄语，最多 48 字" };
    private static Button ActionButton(string title, Action action)
    {
        var button = new Button { Content = title, Margin = new Thickness(1,2,3,2), Padding = new Thickness(8,4,8,4) };
        button.Click += (_,_) => action();
        return button;
    }
    internal HolidayWorkshop(LauncherHoliday holiday)
    {
        id = holiday.Id; tree = id == "christmas";
        labels = (id switch {
            "christmas" => "铃铛 糖果 彩球 星星", "spring-festival" => "福字 红包 灯笼 春联",
            "laba" => "红豆 糯米 花生 红枣", "double-ninth" => "菊花 茱萸 远山 白云",
            "spring-eve" => "饺子 福贴 福袋 窗花", "valentine" => "玫瑰 信封 爱心 丝带",
            "lantern-festival" => "花灯 灯谜 汤圆 烟花", "dragon-boat" => "粽子 龙舟 艾草 香囊",
            "qixi" => "喜鹊 银河 牛郎 织女", "mid-autumn" => "圆月 玉兔 桂花 月饼",
            "childrens-day" => "积木 气球 纸船 风车", "halloween" => "南瓜 蝙蝠 糖果 蜡烛",
            "national-day" => "花束 鸽子 灯笼 礼花", _ => "雪花 时钟 礼花 礼物"
        }).Split(' ');
        var palette = new WrapPanel();
        for(int i=0;i<=4;i++)
        {
            int type=i;
            var name = type == 0 ? "摘下" : labels[type-1];
            palette.Children.Add(ActionButton(name, () => { selected = type; hint.Text = $"已选「{name}」，点击位置使用。"; }));
        }
        Children.Add(palette);
        hint.Text = tree ? "选挂件后点树枝。再点铃铛可敲响，再点糖果可拆开。" : "选一枚印章，点卡片盖章。右键可擦除。";
        Children.Add(hint);
        var canvas = new Canvas { Width = 280, Height = tree ? 208 : 156, ClipToBounds = true };
        var stage = new Border { Background = new SolidColorBrush(Color.FromRgb(23,49,66)), CornerRadius = new CornerRadius(10),
            Child = new Viewbox { Child = canvas, Stretch = Stretch.Uniform } };
        Children.Add(stage);
        if (tree)
        {
            var branches = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M140,3 L203,77 L181,77 L235,130 L205,130 L267,190 L13,190 L75,130 L45,130 L99,77 L77,77 Z"),
                Fill = new LinearGradientBrush(Color.FromRgb(54,164,124),Color.FromRgb(18,93,75),90),
                Stroke = Brushes.MediumAquamarine, StrokeThickness = 1.5, Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "点击树枝自动挂在最近的位置"
            };
            canvas.Children.Add(branches);
            branches.MouseLeftButtonDown += (_,e) => {
                var point = e.GetPosition(canvas);
                Place(Enumerable.Range(0,9).MinBy(i => (point - Position(i)).LengthSquared), selected);
            };
            var trunk = new Border { Background = Brushes.Sienna, Width = 26, Height = 18, ToolTip = "摇一摇，重新排列挂件", Cursor = System.Windows.Input.Cursors.Hand };
            Canvas.SetLeft(trunk,127); Canvas.SetTop(trunk,190); canvas.Children.Add(trunk);
            trunk.MouseLeftButtonDown += (_,_) => { Remember(); Random.Shared.Shuffle(values); Draw(); hint.Text = "树枝晃了晃，挂件交换了位置。"; };
        }
        for(int i=0;i<9;i++)
        {
            int index=i;
            var point = Position(i);
            var button = ActionButton("+", () => Place(index,selected));
            button.Width = tree ? 40 : 81; button.Height = 39; button.Padding = new Thickness(0);
            button.Margin = new Thickness(0);
            button.PreviewMouseRightButtonUp += (_,e) => { e.Handled = true; Place(index,0); };
            button.ContextMenu = null;
            Canvas.SetLeft(button, point.X-button.Width/2); Canvas.SetTop(button,point.Y-19.5);
            canvas.Children.Add(pins[i]=button);
        }
        note.Text = holiday.Name + "快乐！";
        AutomationProperties.SetName(note, "贺卡寄语");
        Children.Add(note);
        var tools = new WrapPanel();
        undo = ActionButton("撤销", () => { if (history.TryPop(out var last)) last.CopyTo(values,0); Draw(); });
        tools.Children.Add(undo);
        tools.Children.Add(ActionButton("清空", () => { Remember(); Array.Clear(values); Draw(); }));
        tools.Children.Add(ActionButton("保存", Save));
        tools.Children.Add(ActionButton("复制贺卡", () => {
            try
            {
                string[] symbols = { "·", "◆", "●", "♥", "★" };
                Clipboard.SetText(note.Text + "\n" + string.Join("\n",Enumerable.Range(0,3).Select(y =>
                    string.Join("  ",values.Skip(3*y).Take(3).Select(t => t==0 ? " · " : symbols[t]+labels[t-1])))));
                hint.Text = "文字贺卡已复制。";
            }
            catch (Exception ex) { hint.Text = ex.Message; }
        }));
        Children.Add(tools);
        if (ConfigService.Active?.Config.HolidayDecorations?.GetValueOrDefault(id) is {Length:>=9} saved)
        {
            for(int i=0;i<9;i++) values[i] = saved[i] is >= '0' and <= '4' ? saved[i]-'0' : 0;
            note.Text = saved.Substring(9,Math.Min(saved.Length-9,48));
        }
        Draw();
    }
    private Point Position(int i) => !tree ? new(48+i%3*92,26+i/3*52) :
        i==0 ? new(140,29) : i<3 ? new(115+(i-1)*50,73) :
        i<6 ? new(89+(i-3)*51,119) : new(66+(i-6)*74,166);

    private void Remember() { if (history.Count >= 100) history.Clear(); history.Push((int[])values.Clone()); }
    private void Place(int i,int type)
    {
        if (values[i] != type) { Remember(); values[i]=type; }
        else if (tree && type == 1) System.Media.SystemSounds.Asterisk.Play();
        else if (tree && type == 2)
        {
            Remember(); values[i]=0; Draw();
            hint.Text = "拆开一颗" + new[]{"薄荷","草莓","柠檬","牛奶"}[Random.Shared.Next(4)] + "糖！";
            return;
        }
        Draw();
        hint.Text = type == 0 ? "位置已清空。" : $"第 {i+1} 格 · {labels[type-1]}   ·   已装饰 {values.Count(v=>v>0)}/9";
        if (App.StartupArgs.DisableAnimations || AnimationSettingsService.NoAnimationModeEnabled || !SystemParameters.ClientAreaAnimation) return;
        var rotation = new RotateTransform();
        pins[i].RenderTransformOrigin = new(.5,.1); pins[i].RenderTransform = rotation;
        rotation.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(-13,13,TimeSpan.FromMilliseconds(100))
            { AutoReverse = true, RepeatBehavior = new RepeatBehavior(2), FillBehavior = FillBehavior.Stop });
    }
    private void Draw()
    {
        undo.IsEnabled = history.Count>0;
        for(int i=0;i<9;i++)
        {
            int t=values[i];
            var name = t==0 ? "空位" : labels[t-1];
            var b=pins[i];
            b.ToolTip = $"{i+1} · {name}，右键摘下";
            AutomationProperties.SetName(b,$"{i+1} · {name}");
            b.Content = tree && t!=0 ? Ornament(t) : t==0 ? "+" : name;
        }
    }
    private static FrameworkElement Ornament(int kind)
    {
        string[] shapes = { "", "M3,19 Q6,16 6,10 A6,6 0 1 1 18,10 Q18,16 21,19 Z M10,21 A2,2 0 1 0 14,21 Z",
            "M1,6 L7,10 Q12,3 17,10 L23,6 L23,18 L17,14 Q12,21 7,14 L1,18 Z",
            "M10,2 H14 V5 A9,9 0 1 1 10,5 Z", "M12,1 L15,8 L23,9 L17,15 L19,23 L12,19 L5,23 L7,15 L1,9 L9,8 Z" };
        Brush[] paints = {Brushes.Transparent,Brushes.Gold,Brushes.HotPink,Brushes.DeepSkyBlue,Brushes.Orange};
        return new System.Windows.Shapes.Path { Data=Geometry.Parse(shapes[kind]), Fill=paints[kind], Stroke=Brushes.DarkSlateGray, StrokeThickness=1.4,
            Width=24, Height=24, Stretch=Stretch.Uniform, IsHitTestVisible=false };
    }
    private void Save()
    {
        if (ConfigService.Active is not { } config) return;
        var designs = config.Config.HolidayDecorations ??= new();
        var previous = designs.GetValueOrDefault(id);
        designs[id] = string.Concat(values) + note.Text;
        try { config.Save(); hint.Text = "已保存，下次打开会恢复布置。"; }
        catch (Exception e) { if (previous==null) designs.Remove(id); else designs[id]=previous; hint.Text = e.Message; }
    }
}
