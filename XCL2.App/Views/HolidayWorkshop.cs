using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using XCL2.App.Services;
using static XCL2.App.Views.HolidayRound;
using static XCL2.App.Views.FestiveItem;

namespace XCL2.App.Views;

internal sealed class HolidayWorkshop : StackPanel
{
    private readonly LauncherHoliday _holiday;
    private readonly FestiveItem[] _items;
    private readonly string[] _labels;
    private readonly int[] _values = new int[9];
    private readonly Stack<int[]> _history = new();
    private readonly Canvas _scene = new() { Width = 360, Height = 240, ClipToBounds = true };
    private readonly Canvas _decorations = new() { Width = 360, Height = 240, IsHitTestVisible = false };
    private readonly Canvas _rewards = new() { Width = 360, Height = 240, IsHitTestVisible = false };
    private readonly TextBlock _hint = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,4,0,4) };
    private readonly TextBox _note = new() { MaxLength = 48, Padding = new Thickness(6,4,6,4), Margin = new Thickness(0,5,0,4) };
    private readonly HolidayFireworks? _fireworks, _nationalSky;
    private readonly Button _settings;
    private int _left = 1, _right = -1;
    private bool Tree => _holiday.Id == "christmas";
    internal static bool Motion => !App.StartupArgs.DisableAnimations && !AnimationSettingsService.NoAnimationModeEnabled
        && SystemParameters.ClientAreaAnimation;

    internal static string Guide(string id) => id switch
    {
        "christmas" => T("点树枝挂饰品，右键可分别设置左右键。再点糖果就能拆开。","Click a branch to decorate. Right-click to assign each button. Click a sweet again to unwrap it."),
        "spring-festival" or "new-year" =>
            T("右键换炮型、选花样或加炮。往上拖瞄准，横拖加炮。点标题栏 ⋯ 调大小或放到桌面。","Right-click a tube for styles or more tubes. Drag up to aim or sideways along the ground to add one."),
        _ => T("点击画面布置节日场景，右键可更换饰品、设置左右键或写邮件。","Click to decorate. Right-click to choose items, assign buttons or write an email.")
    };

    internal HolidayWorkshop(LauncherHoliday holiday)
    {
        _holiday = holiday;
        var config = ConfigService.Active?.Config;
        (_items,string zh,string en) = holiday.Id switch
        {
            "christmas" => (new[]{Bell,Mint,Bauble,Star}, "铃铛 薄荷糖 彩球 金星","Bell Mint Bauble Star"),
            "new-year" => (new[]{Star,FestiveItem.Clock,Rocket,Gift},"星星 时钟 礼花 礼物","Star Clock Rocket Gift"),
            "spring-festival" => (new[]{Tube,Packet,Lantern,Rocket},"烟花筒 红包 灯笼 烟花","Tube Packet Lantern Rocket"),
            "lantern-festival" => (new[]{Lantern,Lotus,Tangyuan,Rabbit},"花灯 莲灯 汤圆 玉兔","Lantern Lotus Tangyuan Rabbit"),
            "dragon-boat" => (new[]{Zongzi,Boat,Lotus,Packet},"粽子 龙舟 莲花 红包","Zongzi Boat Lotus Packet"),
            "qixi" => (new[]{Magpie,Star,Rose,Letter},"喜鹊 星辰 玫瑰 情书","Magpie Star Rose Letter"),
            "mid-autumn" => (new[]{Moon,Rabbit,Lantern,Cake},"圆月 玉兔 花灯 月饼","Moon Rabbit Lantern Mooncake"),
            "childrens-day" => (new[]{Bear,Balloon,Train,Pinwheel},"小熊 气球 火车 风车","Bear Balloon Train Pinwheel"),
            "national-day" => (new[]{Rose,Dove,Lantern,Rocket},"鲜花 白鸽 灯笼 礼花","Rose Dove Lantern Rocket"),
            "halloween" => (new[]{Pumpkin,Moon,Candy,Mint},"南瓜灯 满月 星星糖 薄荷糖","Pumpkin Moon Candy Mint"),
            "laba" => (new[]{Beans,Rice,Peanuts,Dates},"红豆 糯米 花生 红枣","Beans Rice Peanuts Dates"),
            "double-ninth" => (new[]{Mum,Berries,RiceCake,Dove},"菊花 茱萸 重阳糕 白鸽","Mum Berries Cake Dove"),
            "spring-eve" => (new[]{Dumplings,Fish,Packet,Tangyuan},"饺子 鱼 红包 汤圆","Dumplings Fish Packet Tangyuan"),
            "valentine" => (new[]{Rose,Letter,Candy,Gift},"玫瑰 情书 糖果 礼物","Rose Letter Candy Gift"),
            _ => throw new ArgumentOutOfRangeException(nameof(holiday))
        };
        _labels = T(zh,en).Split(' ');
        _scene.Background = new ImageBrush(HolidayImages.Landscape(holiday.Id)) { Stretch = Stretch.Fill };
        _scene.Clip = new RectangleGeometry(new Rect(0,0,360,240),12,12);
        _scene.Cursor = Cursors.Hand;
        _scene.Children.Add(_rewards);
        _scene.Children.Add(_decorations);
        if (holiday.Id is "spring-festival" or "new-year")
        {
            _fireworks = new HolidayFireworks(Say,config?.HolidayFireworkLayouts?.GetValueOrDefault(holiday.Id),spring: holiday.Id == "spring-festival");
            _fireworks.OpenControls += point => OpenMenu(point);
            _scene.Children.Add(_fireworks);
        }
        else
        {
            if (holiday.Id == "national-day")
            {
                _nationalSky = new HolidayFireworks(Say,null,skyOnly:true);
                _scene.Children.Add(_nationalSky);
            }
            _scene.MouseLeftButtonDown += (_,e) => { Place(e.GetPosition(_scene),_left); e.Handled = true; };
            _scene.MouseRightButtonUp += (_,e) =>
            {
                e.Handled = true;
                var point = e.GetPosition(_scene);
                if (_right < 0 || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || !OnBranches(point))
                    OpenMenu(point);
                else Place(point,_right);
            };
            _scene.ContextMenuOpening += (_,e) => e.Handled = true;
        }
        Children.Add(new Viewbox { Child = _scene, Stretch = Stretch.Uniform });
        _hint.SetResourceReference(TextBlock.ForegroundProperty,"TextSecondaryBrush");
        AutomationProperties.SetLiveSetting(_hint,AutomationLiveSetting.Polite);
        Children.Add(_hint);

        var bar = new WrapPanel();
        _settings = ActionButton("",() => OpenMenu(null));
        _settings.PreviewMouseRightButtonUp += (_,e) => { e.Handled = true; OpenMenu(null); };
        bar.Children.Add(_settings);
        if (_fireworks != null)
        {
            var ignite = ActionButton("", () => _fireworks.ToggleIgnition());
            void UpdateLabel() => ignite.Content = _fireworks.AutoEnabled ? T("自动点燃","Auto") : T("手动点燃","Manual");
            _fireworks.IgnitionChanged += UpdateLabel;
            UpdateLabel();
            bar.Children.Add(ignite);
        }
        var mail = new Expander { Header = T("节日邮件","Postcard"), Margin = new Thickness(6,1,0,1), VerticalAlignment = VerticalAlignment.Center };
        var editor = new StackPanel();
        mail.Expanded += (_,_) => editor.Visibility = Visibility.Visible;
        mail.Collapsed += (_,_) => editor.Visibility = Visibility.Collapsed;
        editor.Visibility = Visibility.Collapsed;
        _mail = mail;
        bar.Children.Add(mail);
        Children.Add(bar);
        _note.Text = T(holiday.Name+"快乐！","Happy "+holiday.Name+"!");
        AutomationProperties.SetName(_note,T("贺卡寄语，最多 48 字","Message, up to 48 characters"));
        editor.Children.Add(_note);
        var actions = new WrapPanel();
        actions.Children.Add(ActionButton(T("保存","Save"),Save));
        actions.Children.Add(ActionButton(T("复制贺卡","Copy card"),CopyCard));
        actions.Children.Add(ActionButton(T("写邮件","Email draft"),Email));
        editor.Children.Add(actions);
        Children.Add(editor);

        if (config?.HolidayDecorations?.GetValueOrDefault(holiday.Id) is { Length: >= 9 } saved)
        {
            for (int i=0;i<9;i++) _values[i] = saved[i] is >= '0' and <= '4' ? saved[i]-'0' : 0;
            _note.Text = saved.Substring(9,Math.Min(saved.Length-9,48));
        }
        if (config?.HolidayMouseBindings?.TryGetValue(holiday.Id,out int keys) == true && keys is >= 0 and < 30)
            (_left,_right) = (keys/6,keys%6-1);
        Draw();
        ShowGuide();
    }

    private readonly Expander _mail;
    private static Button ActionButton(string name, Action action)
    {
        var button = new Button { Content = name, Padding = new Thickness(7,3,7,3), Margin = new Thickness(0,1,4,1), FontSize = 12 };
        button.Click += (_,_) => action();
        return button;
    }

    internal void ShowGuide() => Say(_right >= 0 && _fireworks == null
        ? T($"左键{ NameOf(_left) }，右键{ NameOf(_right) }。Shift + 右键或点击按键栏可改设置。",
            $"Left · {NameOf(_left)}, right · {NameOf(_right)}. Shift + right-click to customize.")
        : Guide(_holiday.Id));
    private void Say(string text) => _hint.Text = text;
    private string NameOf(int type) => type switch
    {
        -1 => T("菜单","Menu"), 0 => T("摘下","Remove"), _ => _labels[type-1]
    };

    internal void ShowControls() => OpenMenu(null);

    private void OpenMenu(Point? at)
    {
        var menu = _fireworks?.Menu() ?? new ContextMenu();
        void Add(string text, Action act, bool enabled = true)
        {
            var option = new MenuItem { Header = text, IsEnabled = enabled };
            option.Click += (_,_) => act();
            menu.Items.Add(option);
        }
        if (_fireworks == null)
        {
            foreach (var left in new[]{true,false})
            {
                var group = new MenuItem { Header = left ? T("设置左键","Left button") : T("设置右键","Right button") };
                for (int type=left ? 0 : -1;type<=4;type++)
                {
                    int selected = type;
                    var option = new MenuItem { Header = NameOf(type), IsChecked = type == (left ? _left : _right) };
                    if (type > 0) option.Icon = HolidayImages.Sprite(_items[type-1],20);
                    option.Click += (_,_) =>
                    {
                        if (left) _left = selected; else _right = selected;
                        Draw();
                        Say(T("点下方按键栏或 Shift + 右键可重新设置。","Use the controls below or Shift + right-click to change bindings."));
                    };
                    group.Items.Add(option);
                }
                menu.Items.Add(group);
            }
            if (at is Point p && OnBranches(p)) Add(T("摘下这里的饰品","Remove here"),() => Place(p,0));
            if (Tree) Add(T("摇一摇圣诞树","Shake the tree"),() =>
            {
                Remember();
                Random.Shared.Shuffle(_values);
                Draw();
                Say(T("挂件换了位置！","Ornaments shuffled!"));
            });
        }
        menu.Items.Add(new Separator());
        if (_fireworks == null || _history.Count > 0 || _values.Any(x => x!=0))
        {
            Add(T("撤销布置","Undo"),() => { _history.Pop().CopyTo(_values,0); Draw(); },_history.Count > 0);
            Add(T("清空饰品","Clear decorations"),() => { Remember(); Array.Clear(_values); Draw(); },_values.Any(x => x!=0));
        }
        Add(_fireworks == null ? T("保存布置和按键","Save layout and controls") : T("保存烟花布置","Save launch tubes"),Save);
        Add(T("写节日邮件","Write a postcard"),() => { _mail.IsExpanded = true; _note.Focus(); _note.BringIntoView(); });
        Add(T("操作提示","Controls"),ShowGuide);
        menu.PlacementTarget = at.HasValue ? _scene : _settings;
        menu.Placement = at.HasValue ? PlacementMode.MousePoint : PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private bool OnBranches(Point p) => !Tree || (p.Y >= 22 && p.Y < 228 && Math.Abs(p.X-180) < 18+p.Y*.64);
    private Point Position(int i) => !Tree ? new(61+i%3*119,43+i/3*77) :
        i == 0 ? new(180,51) : i < 3 ? new(147+(i-1)*66,99) :
        i < 6 ? new(114+(i-3)*66,149) : new(79+(i-6)*101,200);

    private void Remember()
    {
        if (_history.Count >= 100) _history.Clear();
        _history.Push((int[])_values.Clone());
    }

    private void Place(Point p, int type)
    {
        if (!OnBranches(p)) { Say(T("请点树枝，右键空白处可以设置按键。","Click a branch or right-click the snow for controls.")); return; }
        int i = Enumerable.Range(0,9).MinBy(n => (Position(n)-p).LengthSquared);
        if (type == _values[i] && type > 0 && _items[type-1] is Mint or Candy)
        {
            Remember();
            _values[i] = 0;
            Draw();
            Say(T("拆开了一颗","Unwrapped ")+NameOf(type)+"!");
            return;
        }
        if (_values[i] != type) { Remember(); _values[i] = type; }
        else if (Tree && type == 1) System.Media.SystemSounds.Asterisk.Play();
        Draw(i);
        Say($"{NameOf(type)}   ·   {_values.Count(v => v != 0)} / 9");
    }

    private void Draw(int changed = -1)
    {
        _settings.Content = _fireworks != null ? T("炮型、花样与齐放","Fireworks") :
            T($"左键 {NameOf(_left)}  ·  右键 {NameOf(_right)}",$"L · {NameOf(_left)}   R · {NameOf(_right)}");
        _decorations.Children.Clear();
        for (int i=0;i<9;i++)
        {
            if (_values[i] == 0) continue;
            var p = Position(i);
            var image = Put(_decorations,_items[_values[i]-1],p.X,p.Y,Tree ? 47 : 59);
            if (i == changed && Motion)
            {
                var rotate = new RotateTransform();
                image.RenderTransformOrigin = new Point(.5,.08);
                image.RenderTransform = rotate;
                rotate.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(-19,0,TimeSpan.FromMilliseconds(780))
                    { EasingFunction = new ElasticEase { Oscillations = 3, Springiness = 4 }, FillBehavior = FillBehavior.Stop });
            }
        }
    }

    private static Image Put(Canvas layer, FestiveItem item, double x, double y, double size)
    {
        var image = HolidayImages.Sprite(item,size);
        Canvas.SetLeft(image,x-size/2);
        Canvas.SetTop(image,y-size/2);
        layer.Children.Add(image);
        return image;
    }

    internal void Progress(HolidayRound round, int previous, int? color = null)
    {
        _rewards.Children.Clear();
        int n = round.Progress;
        if (color.HasValue) _nationalSky?.Reward(round.Won,color);
        if (_fireworks != null)
        {
            if (previous >= 0 && (n > previous || color.HasValue)) _fireworks.Reward(round.Won,color);
            return;
        }
        void Award(FestiveItem item,double x,double y,double size,double travel = 0)
        {
            var image = Put(_rewards,item,x,y,size);
            if (previous < 0 || !Motion) return;
            var move = new TranslateTransform();
            image.RenderTransform = move;
            var slide = new DoubleAnimation(travel,0,TimeSpan.FromMilliseconds(550)) { EasingFunction = new QuadraticEase() };
            move.BeginAnimation(TranslateTransform.XProperty,slide);
            move.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(12,0,TimeSpan.FromMilliseconds(450))
                { EasingFunction = new BackEase { Amplitude = .8 } });
        }
        switch (_holiday.Id)
        {
            case "christmas":
                if (round.Won) Award(Star,180,22,44);
                break;
            case "lantern-festival":
                for (int i=0;i<n;i++) Award(Lotus,76+i*104,199-12*(i%2),66);
                break;
            case "dragon-boat":
                Award(Boat,62+236d*n/round.Goal,178,120,previous < 0 ? 0 : (previous-n)*236d/round.Goal);
                break;
            case "qixi":
                Award(Magpie,40+19*n,108-4*n,62,-18);
                if (round.Won) Award(Rose,210,88,50);
                break;
            case "mid-autumn":
                Award(Rabbit,76,192,88);
                if (round.Won) Award(Cake,151,195,70);
                break;
            case "childrens-day":
                for (int i=0;i<n;i++) Award(Balloon,46+88*i,144-24*i,58);
                break;
            case "halloween":
                Award(round.Won ? Candy : Pumpkin,180,182,98);
                break;
            case "laba":
                if (round.Won) Award(Porridge,178,160,155);
                else if (previous >= 0 && n>previous) Award(Star,180,105,43);
                break;
            case "double-ninth":
                Award(Mum,120+9*n,216-9*n,52);
                break;
            case "spring-eve":
                for (int i=0;i<n;i++) Award(Lantern,34+i*58,34,52);
                break;
            case "valentine":
                for (int i=0;i<n;i++) Award(Rose,56+i*47,190,56);
                if (round.Won) Award(Letter,180,113,105);
                break;
        }
    }

    private void Save()
    {
        if (ConfigService.Active is not { } service) return;
        var designs = service.Config.HolidayDecorations ??= new();
        var bindings = service.Config.HolidayMouseBindings ??= new();
        string key = _holiday.Id;
        var layouts = service.Config.HolidayFireworkLayouts ??= new();
        var oldLayout = layouts.GetValueOrDefault(key);
        if (_fireworks != null) layouts[key] = _fireworks.LayoutCode;
        var previous = designs.GetValueOrDefault(key);
        bool hadBinding = bindings.TryGetValue(key,out int old);
        designs[key] = string.Concat(_values)+_note.Text;
        bindings[key] = _left*6+_right+1;
        try { service.Save(); Say(T("布置、按键与寄语已保存。","Saved your design, controls and note.")); }
        catch (Exception ex)
        {
            if (oldLayout == null) layouts.Remove(key); else layouts[key] = oldLayout;
            if (previous == null) designs.Remove(key); else designs[key] = previous;
            if (hadBinding) bindings[key] = old; else bindings.Remove(key);
            Say(ex.Message);
        }
    }

    private void CopyCard()
    {
        try
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new VisualBrush(_scene),null,new Rect(0,0,360,240));
                var message = new FormattedText(_note.Text,System.Globalization.CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,new Typeface("Segoe UI"),14,Brushes.White,1) { MaxTextWidth = 336, TextAlignment = TextAlignment.Center };
                var y = 228-message.Height;
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(176,15,20,35)),null,new Rect(6,y-4,348,message.Height+8),6,6);
                dc.DrawText(message,new Point(12,y));
            }
            var bitmap = new RenderTargetBitmap(1080,720,288,288,PixelFormats.Pbgra32);
            bitmap.Render(visual);
            Clipboard.SetImage(bitmap);
            Say(T("已复制图片，可粘贴到邮件正文。","Card copied. Paste it into your email."));
        }
        catch (Exception ex) { Say(ex.Message); }
    }

    private void Email()
    {
        try
        {
            var body = _note.Text;
            var items = _values.Where(v => v>0).Distinct().Select(NameOf);
            if (items.Any()) body += "\r\n\r\n"+string.Join(" · ",items);
            string uri = "mailto:?subject="+Uri.EscapeDataString(_holiday.Name)+"&body="+Uri.EscapeDataString(body);
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            Say(T("请在邮件客户端确认收件人并发送。","Choose a recipient and send in your mail app."));
        }
        catch (Exception ex) { Say(T("未能打开邮件客户端，可复制贺卡。","Could not open mail. Try copying the card. ")+ex.Message); }
    }
}
