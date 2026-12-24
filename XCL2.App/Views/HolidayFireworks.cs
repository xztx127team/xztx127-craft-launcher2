using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static XCL2.App.Views.HolidayRound;
using XCL2.App.Services;

namespace XCL2.App.Views;

// All hit tests and trajectories use the same 360 × 240 scene coordinates as the artwork.
internal sealed class HolidayFireworks : Canvas
{
    private enum Model { Single, Monkey, Gatling, Battery, Fan, Snap, Match, Fountain, Chain,
        Wheel, Meteor, Pearl, Sparkler, Flower, Dragon, Gourd, Lion, Pagoda }
    private static readonly FestiveItem[] Models = { FestiveItem.Tube, FestiveItem.SkyMonkey, FestiveItem.Gatling, FestiveItem.Battery, FestiveItem.Fan,
        FestiveItem.Snap, FestiveItem.Match, FestiveItem.Fountain, FestiveItem.Chain, FestiveItem.Wheel,
        FestiveItem.Meteor,FestiveItem.Pearl,FestiveItem.Sparkler,FestiveItem.Flower,FestiveItem.Dragon,
        FestiveItem.Gourd,FestiveItem.Lion,FestiveItem.Pagoda };
    private readonly string[] _modelNames =
    {
        T("单发礼花筒","Single tube"), T("窜天猴","Sky monkey"), T("加特林 · 十二连发","Gatling · 12 shots"),
        T("方阵炮筒 · 十六发","Battery · 16 shots"), T("孔雀开屏 · 五发齐射","Peacock fan · 5 shots"),
        T("摔炮","Bang snaps"), T("擦炮","Match crackers"), T("火树银花","Silver fountain"), T("迎春串鞭","Cracker string"),
        T("旋转花轮","Spinning wheel"), T("流星雨","Meteor shower"), T("七彩祥云 · 彩珠筒","Rainbow pearls"),
        T("仙女棒","Sparkler"), T("步步生莲","Lotus bloom"), T("金龙吐焰","Dragon flame"),
        T("宝葫芦","Golden gourd"), T("醒狮报喜","Lion dance"), T("玲珑宝塔","Porcelain pagoda")
    };
    private sealed class Mortar(double x, int style, Model model)
    {
        internal double X = x;
        internal int Style = style;
        internal Model Kind = model;
        internal Point Fuse => new(X + (Kind == Model.Gatling ? 16 : 0), Kind switch
        {
            Model.Gatling => 164, Model.Battery => 185, Model.Fan => 176, _ => 182
        });
        internal double Size => Kind switch
        {
            Model.Single => 60, Model.Monkey => 93, Model.Gatling => 85, Model.Battery => 78, _ => 72
        };
    }

    private readonly string[] _names =
    {
        T("金丝垂柳","Golden willow"), T("冰蓝星环","Sapphire rings"),
        T("绯红心愿","Crimson heart"), T("锦绣牡丹","Peony")
    };
    private static readonly double[] Slots = { 180,108,252,36,324 };
    private readonly List<Mortar> _row = new();
    // One character per slot encodes both launcher and shell, with a dash for empty slots.
    private const string LayoutAlphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz!@#$%^&*()";
    internal string LayoutCode => new string(Slots.Select(x =>
        _row.FirstOrDefault(m => m.X == x) is { } m ? LayoutAlphabet[(int)m.Kind*4+m.Style] : '-').ToArray());
    private readonly BurstLayer _sky = new() { Width = 360, Height = 240, IsHitTestVisible = false };
    private readonly Action<string> _feedback;
    private readonly Image _shell = HolidayImages.Sprite(FestiveItem.Rocket, 38);
    private Mortar? _drag;
    private Point _start;
    private Mortar _selected;
    private bool _rightDrag;

    private readonly DispatcherTimer _auto = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3.6) };
    private readonly bool _skyOnly;
    private bool _opening;
    private bool Automatic => ConfigService.Active?.Config.HolidayAutoIgnite == true;

    internal HolidayFireworks(Action<string> feedback, string? saved, bool spring = false, bool skyOnly = false)
    {
        _feedback = feedback;
        _skyOnly = skyOnly;
        _opening = spring;
        Width = 360;
        Height = 240;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        if (saved?.Length == Slots.Length)
            for (int i=0;i<Slots.Length;i++)
            {
                int value = LayoutAlphabet.IndexOf(saved[i]);
                if (value >= 0) _row.Add(new Mortar(Slots[i],value%4,(Model)(value/4)));
            }
        if (_row.Count == 0) _row.Add(new Mortar(180,0,Model.Single));
        _selected = _row[0];
        Children.Add(_sky);
        if (skyOnly) { IsHitTestVisible = false; return; }
        _auto.Tick += (_,_) =>
        {
            if (!Automatic || !IsVisible || !IsLoaded) { _auto.Stop(); return; }
            if (_drag == null && Window.GetWindow(this) is { WindowState: not WindowState.Minimized })
                Fire(_selected,new Point(Random.Shared.Next(60,300),Random.Shared.Next(60,113)),false);
        };
        Loaded += (_,_) => SyncIgnition();
        Unloaded += (_,_) => _auto.Stop();
        IsVisibleChanged += (_,_) => SyncIgnition();
        _shell.Visibility = Visibility.Collapsed;
        _shell.RenderTransformOrigin = new Point(.5,.5);
        Children.Add(_shell);
        Redraw();
        MouseDown += Press;
        MouseMove += Aim;
        MouseUp += Release;
        LostMouseCapture += (_,_) => CancelDrag();
        IsVisibleChanged += (_,_) => { if (!IsVisible && IsMouseCaptured) ReleaseMouseCapture(); };
        ContextMenuOpening += (_,e) => e.Handled = true;
    }

    private void SyncIgnition()
    {
        bool visible = IsLoaded && IsVisible;
        if (_opening && visible)
        {
            // Exactly one opening shell, even when a saved launcher is a multi-shot battery.
            _sky.Launch(_selected.Fuse,new Point(180,74),_selected.Style,scale:1.2);
            _opening = false;
        }
        _auto.IsEnabled = visible && Automatic;
    }

    internal bool AutoEnabled => Automatic;
    internal event Action? IgnitionChanged;
    internal void ToggleIgnition() => SetIgnition(!Automatic);

    private void SetIgnition(bool auto)
    {
        if (ConfigService.Active is not { } service) return;
        var before = service.Config.HolidayAutoIgnite;
        service.Config.HolidayAutoIgnite = auto;
        try { service.Save(); }
        catch (Exception ex) { service.Config.HolidayAutoIgnite = before; _feedback(ex.Message); return; }
        SyncIgnition();
        IgnitionChanged?.Invoke();
        if (auto) Fire(_selected,new Point(_selected.X,72),false);
        _feedback(auto ? T("自动点燃中，收起即暂停。","Auto ignition on. Fold to pause.") :
            T("手动点燃 · 点击炮筒或拖动发射。","Manual ignition. Tap or drag a launcher."));
    }

    private Mortar? Hit(Point p) => _row.FirstOrDefault(m => Math.Abs(p.X-m.X) < 34 && p.Y >= 235-m.Size);

    private void Press(object sender, MouseButtonEventArgs e)
    {
        if (_drag != null || e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        _start = e.GetPosition(this);
        _drag = Hit(_start) ?? _selected;
        _shell.Source = HolidayImages.Icon(_drag.Kind == Model.Monkey ? FestiveItem.SkyMonkey : FestiveItem.Rocket);
        _rightDrag = e.ChangedButton == MouseButton.Right;
        if (!CaptureMouse()) _drag = null;
        e.Handled = true;
    }

    private void Aim(object sender, MouseEventArgs e)
    {
        if (_drag == null) return;
        var p = e.GetPosition(this);
        if ((p-_start).Length < 5) return;
        _shell.Visibility = Visibility.Visible;
        SetLeft(_shell, p.X-19);
        SetTop(_shell, p.Y-19);
        _shell.RenderTransform = new RotateTransform(Math.Atan2(p.X-_drag.X,185-p.Y)*180/Math.PI-24);
    }

    private void CancelDrag()
    {
        _drag = null;
        _shell.Visibility = Visibility.Collapsed;
    }

    private void Release(object sender, MouseButtonEventArgs e)
    {
        if (_drag is not { } tube || e.ChangedButton != (_rightDrag ? MouseButton.Right : MouseButton.Left)) return;
        var p = e.GetPosition(this);
        var moved = (p-_start).Length > 8;
        CancelDrag();
        ReleaseMouseCapture();
        e.Handled = true;
        if (p.X < 0 || p.X > Width || p.Y < 0 || p.Y > Height) return;
        _selected = tube;
        Redraw();
        if (!_rightDrag && moved && tube.Kind is Model.Snap or Model.Match) Fire(tube,p);
        else if (moved && Hit(_start) != null && p.Y > 165 && Math.Abs(p.X-_start.X) > 32) Add(tube.Style,tube.Kind,p.X);
        else if (_rightDrag && !moved) OpenControls?.Invoke(p);
        else if (p.Y <= 165 && (moved || Hit(p) == null)) Fire(tube,p);
        else Fire(tube,new Point(tube.X,Random.Shared.Next(59,105)));
    }

    private void Redraw()
    {
        if (Children.Count > 2) Children.RemoveRange(2,Children.Count-2);
        foreach (var tube in _row)
        {
            double size = tube.Size - (tube == _selected ? 0 : 6);
            var image = HolidayImages.Sprite(Models[(int)tube.Kind],size);
            SetLeft(image,tube.X-size/2);
            SetTop(image,238-size);
            Children.Add(image);
            var emblem = HolidayImages.Sprite(Badge(tube.Style),tube == _selected ? 21 : 15);
            SetLeft(emblem,tube.X-emblem.Width/2);
            SetTop(emblem,tube.Kind == Model.Single ? 206 : 215);
            Children.Add(emblem);
        }
    }

    private static FestiveItem Badge(int style) => style switch
    {
        0 => FestiveItem.Star, 1 => FestiveItem.Bauble, 2 => FestiveItem.Rose, _ => FestiveItem.Lotus
    };

    private void Add(int style, Model model, double? wanted = null)
    {
        var free = Slots.Where(x => _row.All(m => m.X != x)).ToArray();
        if (free.Length == 0) { _feedback(T("已有五筒，右键可撤下。","Five tubes in place. Right-click to remove one.")); return; }
        var x = wanted.HasValue ? free.MinBy(n => Math.Abs(n-wanted.Value)) : free[0];
        _row.Add(_selected = new Mortar(x,style,model));
        Redraw();
        SelectedLauncher(_selected);
    }

    private void SelectedLauncher(Mortar tube)
    {
        if (Automatic) Fire(tube,new Point(tube.X,80),false);
        var how = tube.Kind switch
        {
            Model.Snap => T("拖到落点摔响","Drag and drop to pop"),
            Model.Match => T("在画面上划一下点燃","Swipe to strike"),
            _ => T("点击点燃，拖动瞄准","Tap to light or drag to aim")
        };
        _feedback(_modelNames[(int)tube.Kind]+" · "+_names[tube.Style]+" · "+how);
    }

    internal event Action<Point>? OpenControls;

    internal ContextMenu Menu()
    {
        var menu = new ContextMenu { PlacementTarget = this };
        var tube = _selected;
        var ignition = new MenuItem { Header = Automatic ? T("点燃方式 · 自动","Ignition · Auto") : T("点燃方式 · 手动","Ignition · Manual") };
        foreach (bool auto in new[]{false,true})
        {
            var item = new MenuItem { Header = auto ? T("自动点燃","Automatic") : T("手动点燃","Manual"), IsChecked = auto == Automatic };
            item.Click += (_,_) => SetIgnition(auto);
            ignition.Items.Add(item);
        }
        menu.Items.Add(ignition);
        var modelMenu = new MenuItem { Header = T("更换炮型","Change launcher") };
        var addModel = new MenuItem { Header = T("拉出新炮","Add launcher"), IsEnabled = _row.Count < Slots.Length };
        menu.Items.Add(modelMenu);
        menu.Items.Add(addModel);
        string[] groups = { T("升空与齐射","Aerial"), T("年味小炮","Crackers"), T("花火与流星","Sparks"), T("瑞兽与花灯","Festival") };
        foreach (string name in groups)
        {
            modelMenu.Items.Add(new MenuItem { Header = name });
            addModel.Items.Add(new MenuItem { Header = name });
        }
        for (int i=0;i<Models.Length;i++)
        {
            var model = (Model)i;
            int group = i < 5 ? 0 : i < 9 ? 1 : i < 13 ? 2 : 3;
            var changeModel = new MenuItem { Header = _modelNames[i], Icon = HolidayImages.Sprite(Models[i],26), IsChecked = model == tube.Kind };
            changeModel.Click += (_,_) => { tube.Kind = model; Redraw(); SelectedLauncher(tube); };
            ((MenuItem)modelMenu.Items[group]).Items.Add(changeModel);
            var create = new MenuItem { Header = _modelNames[i], Icon = HolidayImages.Sprite(Models[i],26) };
            create.Click += (_,_) => Add(tube.Style,model);
            ((MenuItem)addModel.Items[group]).Items.Add(create);
        }
        var change = new MenuItem { Header = T("本筒样式","Shell style") };
        var extra = new MenuItem { Header = T("按花型加同款炮","Add by shell style"), IsEnabled = _row.Count < 5 };
        menu.Items.Add(change);
        menu.Items.Add(extra);
        for (int i=0;i<_names.Length;i++)
        {
            int style = i;
            var choice = new MenuItem { Header = _names[i], Icon = HolidayImages.Sprite(Badge(i),19), IsChecked = i == tube.Style };
            choice.Click += (_,_) => { tube.Style = style; Redraw(); SelectedLauncher(tube); };
            change.Items.Add(choice);
            var add = new MenuItem { Header = _names[i], Icon = HolidayImages.Sprite(Badge(i),19) };
            add.Click += (_,_) => Add(style,tube.Kind);
            extra.Items.Add(add);
        }
        var volley = new MenuItem { Header = T("全部齐放","Fire all") };
        volley.Click += (_,_) => Volley();
        menu.Items.Add(volley);
        var remove = new MenuItem { Header = T("撤下这一筒","Remove tube"), IsEnabled = _row.Count > 1 };
        remove.Click += (_,_) => { _row.Remove(tube); _selected = _row[0]; Redraw(); };
        menu.Items.Add(remove);
        return menu;
    }

    private void Fire(Mortar tube, Point target, bool announce = true)
    {
        if (announce) _feedback(_modelNames[(int)tube.Kind]+" · "+_names[tube.Style]);
        var origin = tube.Fuse;
        switch (tube.Kind)
        {
            case Model.Snap:
                _sky.Launch(origin,new Point(target.X,Math.Clamp(target.Y,130,208)),tube.Style,scale:.46,ground:true);
                break;
            case Model.Match:
                for (int i=0;i<5;i++)
                    _sky.Launch(origin,origin+new Vector(i*6-12,-6-i*4),0,i*.04,.14,ground:true);
                _sky.Launch(origin,target,tube.Style,.36,.8);
                break;
            case Model.Fountain:
                for (int i=0;i<20;i++)
                    _sky.Launch(origin,origin+new Vector(Math.Sin(i*2.4)*44,-48-i%4*18),tube.Style,i*.065,.31);
                break;
            case Model.Chain:
                for (int i=0;i<14;i++)
                    _sky.Launch(origin,origin+new Vector(i%2==0 ? -17 : 17,27-i*5),i%2==0 ? 0 : tube.Style,i*.085,.31,ground:true);
                break;
            case Model.Wheel:
                for (int i=0;i<24;i++)
                {
                    double a = Math.Tau*i/12;
                    _sky.Launch(origin,target+new Vector(Math.Cos(a),Math.Sin(a))*(i<12 ? 22 : 47),tube.Style,i*.052,.33);
                }
                break;
            case Model.Meteor:
                for (int i=0;i<9;i++)
                    _sky.Launch(new Point(68+i*34,0),new Point(24+i*34,target.Y+31*Math.Sin(i)),tube.Style,i*.1,.52);
                break;
            case Model.Pearl:
                for (int i=0;i<7;i++)
                    _sky.Launch(origin,new Point(target.X+Math.Sin(i*2.1)*19,134-i*15),(tube.Style+i)%4,i*.19,.53);
                break;
            case Model.Sparkler:
                for (int i=0;i<15;i++)
                    _sky.Launch(target,target+new Vector(Random.Shared.Next(-14,15),Random.Shared.Next(-15,16)),tube.Style,i*.08,.24,ground:true);
                break;
            case Model.Flower:
                for (int i=0;i<8;i++)
                    _sky.Launch(origin,target+new Vector(Math.Cos(i*Math.PI/4)*43,Math.Sin(i*Math.PI/4)*29),tube.Style,i*.05,.46);
                _sky.Launch(origin,target,0,.39,.68);
                break;
            case Model.Dragon:
                for (int i=0;i<14;i++)
                    _sky.Launch(origin,new Point(target.X+(i-7)*15,target.Y+Math.Sin(i*.78)*31),tube.Style,i*.063,.33+i*.02);
                break;
            case Model.Gourd:
                _sky.Launch(origin,new Point(target.X,113),tube.Style,0,.92);
                _sky.Launch(origin,new Point(target.X,48),tube.Style,.28,.59);
                break;
            case Model.Lion:
                foreach (int sign in new[]{-1,1})
                {
                    _sky.Launch(origin,target+new Vector(sign*38,-15),tube.Style,0,.57);
                    _sky.Launch(origin,target+new Vector(sign*38,-15),0,.17,.26);
                }
                _sky.Launch(origin,target+new Vector(0,25),3,.42,.92);
                break;
            case Model.Pagoda:
                for (int tier=0;tier<4;tier++)
                    for (int k=tier-3;k<=3-tier;k+=2)
                        _sky.Launch(origin,new Point(target.X+k*22,134-tier*32),tube.Style,tier*.23,.48);
                break;
            case Model.Monkey:
                _sky.Launch(origin,new Point(target.X,Math.Min(63,target.Y)),tube.Style,scale: 1.32,monkey: true);
                break;
            case Model.Gatling:
                for (int i=0;i<12;i++)
                {
                    double sweep = Math.Sin(i*.66)*64;
                    _sky.Launch(origin,new Point(target.X+sweep,target.Y+17*Math.Cos(i*.66)),tube.Style,i*.093,.56);
                }
                break;
            case Model.Battery:
                double center = Math.Clamp(target.X,94,266);
                for (int row=0;row<4;row++)
                    for (int col=0;col<4;col++)
                    {
                        double offset = col-1.5;
                        _sky.Launch(origin+new Vector(offset*13,9-row*5),
                            new Point(center+offset*44,target.Y+29-row*21),tube.Style,row*.34+col*.038,.65);
                    }
                break;
            case Model.Fan:
                for (int i=-2;i<=2;i++)
                    _sky.Launch(origin+new Vector(i*11,Math.Abs(i)*6),
                        new Point(Math.Clamp(target.X,123,237)+i*50,target.Y-27+i*i*11),tube.Style,0,.85);
                break;
            default:
                _sky.Launch(origin,target,tube.Style);
                break;
        }
    }

    internal void Volley()
    {
        foreach (var tube in _row) Fire(tube,new Point(tube.X,Random.Shared.Next(60,99)),false);
        _feedback(T($"烟花齐放 · {_row.Count} 筒",$"Volley · {_row.Count} launchers"));
    }

    internal void Reward(bool won, int? color)
    {
        if (!_skyOnly && won && (_row.Count > 1 || _selected.Kind != Model.Single)) { Volley(); return; }
        if (!won && color == null) { Fire(_selected,new Point(_selected.X,77),false); return; }
        int count = won ? 3 : 1;
        for (int i=0;i<count;i++)
            _sky.Launch(_selected.Fuse,new Point(won ? 79+101*i : 84+Random.Shared.Next(192), i==1 ? 53 : 85),
                color ?? (won ? i : _selected.Style));
    }

    private sealed class BurstLayer : FrameworkElement
    {
        private sealed record Shot(Point Start, Point End, int Style, double Born, double Scale, bool Monkey);
        private readonly List<Shot> _shots = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly DispatcherTimer _tick = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
        private static readonly Color[] Palette = { Colors.Gold, Colors.DeepSkyBlue, Colors.HotPink, Colors.OrangeRed, Colors.Aquamarine };
        private static readonly Pen[] Trails = Palette.Select(c =>
        {
            var p = new Pen(new SolidColorBrush(c),1.35) { EndLineCap = PenLineCap.Round };
            p.Freeze();
            return p;
        }).ToArray();
        private static readonly Brush[] Glows = Palette.Select(c =>
        {
            var b = new RadialGradientBrush();
            b.GradientStops.Add(new GradientStop(Colors.White,0));
            b.GradientStops.Add(new GradientStop(c,.23));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0,c.R,c.G,c.B),1));
            b.Freeze();
            return (Brush)b;
        }).ToArray();

        internal BurstLayer()
        {
            _tick.Tick += (_,_) =>
            {
                _shots.RemoveAll(s => _clock.Elapsed.TotalSeconds-s.Born > 1.95);
                if (_shots.Count == 0) _tick.Stop();
                InvalidateVisual();
            };
            IsVisibleChanged += (_,_) =>
            {
                if (IsVisible) return;
                _tick.Stop();
                _shots.Clear();
                InvalidateVisual();
            };
        }

        internal void Launch(Point origin, Point end, int style, double delay = 0, double scale = 1, bool monkey = false, bool ground = false)
        {
            // A full row of sixteen-shot batteries fits without spawning per-particle controls or timers.
            int limit = HolidayWorkshop.Motion ? 120 : 18;
            while (_shots.Count >= limit) _shots.RemoveAt(0);
            double margin = 44*scale;
            end = new Point(Math.Clamp(end.X,margin,360-margin),Math.Clamp(end.Y,margin,ground ? 216 : 138));
            _shots.Add(new Shot(origin,end,style,_clock.Elapsed.TotalSeconds+delay,scale,monkey));
            if (HolidayWorkshop.Motion) _tick.Start();
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double now = _clock.Elapsed.TotalSeconds;
            foreach (var shot in _shots)
            {
                double age = _tick.IsEnabled ? now-shot.Born : 1.1;
                if (age < 0) continue;
                if (age < .46)
                {
                    Point At(double t) => shot.Start+(shot.End-shot.Start)*t+new Vector(shot.Monkey ? Math.Sin(6*Math.PI*t)*9*(1-t) : 0,-46*t*(1-t));
                    double t = age/.46;
                    dc.DrawLine(Trails[0],At(Math.Max(0,t-.18)),At(t));
                    dc.DrawEllipse(Glows[0],null,At(t),6,6);
                    if (shot.Monkey)
                    {
                        var p = At(t);
                        dc.DrawImage(HolidayImages.Icon(FestiveItem.SkyMonkey),new Rect(p.X-19,p.Y-31,38,38));
                    }
                    continue;
                }
                double u = Math.Clamp((age-.46)/1.49,0,1);
                double radius = 58*shot.Scale*(1-Math.Pow(1-u,3));
                dc.PushOpacity(Math.Min(1,(1-u)*1.65));
                if (u < .15) dc.DrawEllipse(Glows[shot.Style],null,shot.End,20*(1-u/.15),20*(1-u/.15));
                int rays = _shots.Count > 24 ? 18 : shot.Scale < .9 ? 32 : 60;
                for (int i=0;i<rays;i++)
                {
                    var a = Math.Tau*i/rays;
                    double scale = .68+.32*Math.Sin(i*78.7);
                    Vector v = shot.Style switch
                    {
                        1 => new Vector(Math.Cos(a),Math.Sin(a))*(i%2==0 ? 1 : .58),
                        2 => new Vector(Math.Pow(Math.Sin(a),3),(-13*Math.Cos(a)+5*Math.Cos(2*a)+2*Math.Cos(3*a)+Math.Cos(4*a))/16),
                        _ => new Vector(Math.Cos(a),Math.Sin(a))*scale
                    };
                    int c = shot.Style == 3 ? i%5 : shot.Style;
                    var fall = new Vector(0,(shot.Style == 0 ? 89 : 25)*u*u*shot.Scale);
                    var tip = shot.End+v*radius+fall;
                    var tail = shot.End+v*(radius*(shot.Style == 0 ? .78 : .91))+fall*.74;
                    dc.DrawLine(Trails[c],tail,tip);
                    var glow = 2.7+1.3*Math.Sin(i*47+u*26);
                    dc.DrawEllipse(Glows[c],null,tip,glow,glow);
                }
                dc.Pop();
            }
        }
    }
}
