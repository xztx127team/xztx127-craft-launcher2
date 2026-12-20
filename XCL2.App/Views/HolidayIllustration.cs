using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using XCL2.App.Services;

namespace XCL2.App.Views;

/// <summary>Small vector scenes with one finite animation per deliberate interaction.</summary>
public sealed class HolidayIllustration : FrameworkElement
{
    private static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
        "Phase", typeof(double), typeof(HolidayIllustration),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private bool _celebrate;
    private string _id = "";
    private int _step;
    private static readonly Brush[] Colorset = { Brushes.Gold, Brushes.Coral, Brushes.DeepSkyBlue, Brushes.Plum, Brushes.PaleGreen };

    internal void Show(string id, int step, bool animate, bool celebrate = false)
    {
        _id = id;
        _step = Math.Clamp(step, 0, 5);
        _celebrate = celebrate;
        BeginAnimation(PhaseProperty, null);
        if (animate && !App.StartupArgs.DisableAnimations && !AnimationSettingsService.NoAnimationModeEnabled && SystemParameters.ClientAreaAnimation)
            BeginAnimation(PhaseProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(celebrate ? 940 : 440)) { FillBehavior = FillBehavior.Stop });
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double t = (double)GetValue(PhaseProperty);
        var ink = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.Gray;
        void Dot(Brush color, double x, double y, double radius) => dc.DrawEllipse(color, null, new Point(x,y), radius, radius);
        void Line(Brush color, double x, double y, double x2, double y2, double width = 1.4) =>
            dc.DrawLine(new Pen(color,width), new Point(x,y), new Point(x2,y2));
        void Shape(Brush color, params Point[] points)
        {
            var geometry = new StreamGeometry();
            using (var stream = geometry.Open())
            {
                stream.BeginFigure(points[0], true, true);
                stream.PolyLineTo(points.Skip(1).ToArray(), true, false);
            }
            geometry.Freeze();
            dc.DrawGeometry(color, null, geometry);
        }
        void Lantern(double x, double y, bool lit)
        {
            Line(ink,x,y-9,x,y-6);
            dc.DrawEllipse(lit ? Brushes.OrangeRed : Brushes.IndianRed, null, new Point(x,y), 6,7);
            if (lit) dc.DrawEllipse(Brushes.Gold, null, new Point(x,y), 2,5);
            Line(Brushes.Goldenrod,x-3,y+6,x+3,y+6,2);
            Line(Brushes.Goldenrod,x,y+6,x,y+10);
        }
        void Burst(double x, double y, int offset)
        {
            var radius = _step == 0 ? 3 : 3 + 9*t;
            for (int i=0; i<9; i++)
            {
                double a = i * 2*Math.PI/9 + _step*.29;
                var color = Colorset[(i+offset+_step)%Colorset.Length];
                Line(color,x+Math.Cos(a)*radius*.5,y+Math.Sin(a)*radius*.5,x+Math.Cos(a)*radius,y+Math.Sin(a)*radius);
            }
        }
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        switch (_id)
        {
            case "spring-eve":
                Burst(12,10,2); Burst(54,10,1); Lantern(33,15,true);
                break;
            case "laba":
                Shape(Brushes.SteelBlue,new(14,13),new(52,13),new(44,27),new(22,27));
                dc.DrawEllipse(Brushes.Peru,null,new(33,13),19,4);
                for(int k=0;k<8;k++) Dot(Colorset[k%5],19+k*4,12+(k%2)*2,1.5);
                Line(Brushes.Sienna,41,11,51,2,2);
                break;
            case "double-ninth":
                Shape(Brushes.SeaGreen,new(3,28),new(23,5),new(49,28));
                Shape(Brushes.Teal,new(21,28),new(43,9),new(64,28));
                Dot(Brushes.Coral,53,6,4);
                for(int k=0;k<=_step;k++) Dot(Brushes.Gold,7+k*3,26-k*3,1.4);
                break;
            case "valentine":
                Shape(Brushes.HotPink,new(12,7),new(55,7),new(55,27),new(12,27));
                Shape(Brushes.Pink,new(12,7),new(55,7),new(33,21));
                Dot(Brushes.Crimson,30,15,4);Dot(Brushes.Crimson,36,15,4);
                Shape(Brushes.Crimson,new(26,15),new(40,15),new(33,23));
                break;
            case "christmas":
                Line(Brushes.Sienna,33,23,33,30,4);
                for (int i=0; i<3; i++)
                    Shape(Brushes.SeaGreen,new(33,2+i*5),new(24-i*2,12+i*7),new(42+i*2,12+i*7));
                for (int i=0; i<Math.Min(_step,5); i++)
                    Dot(Colorset[i],33+new[]{0,-4,5,-7,3}[i],5+i*4,1.4+t);
                break;
            case "spring-festival":
                Shape(Brushes.SaddleBrown,new(19,8),new(48,8),new(48,30),new(19,30));
                Line(Brushes.BurlyWood,33,9,33,30);
                for (int i=0;i<Math.Min(2,_step);i++)
                {
                    double x = i==0 ? 47 : 19;
                    Line(Brushes.Firebrick,x,10,x,29,5);
                    for (int k=0;k<4;k++) Dot(Brushes.Gold,x,12+k*4,.8);
                }
                if (_step>=3) Line(Brushes.Firebrick,23,6,44,6,4);
                Lantern(9,12,true); Lantern(57,12,true);
                break;
            case "lantern-festival":
                Line(ink,5,2,60,5);
                for (int i=0;i<3;i++) Lantern(14+i*19,12+i%2*4,i<_step);
                break;
            case "new-year": case "national-day":
                Burst(32,15,0);
                if (_id=="national-day" || _step>1) { Burst(12,20,2); Burst(55,12,3); }
                break;
            case "dragon-boat":
                double boat = _step == 0 ? 0 : ((_step-1)%5+t)*6;
                Line(ink,63,6,63,26); Shape(Brushes.Tomato,new(63,6),new(55,9),new(63,12));
                for(int i=0;i<5;i++) Line(Brushes.SteelBlue,i*15,27,i*15+9,27);
                Shape(Brushes.IndianRed,new(2+boat,16),new(25+boat,16),new(30+boat,10),new(28+boat,20),new(8+boat,22));
                Dot(Brushes.Goldenrod,30+boat,10,3);
                for(int i=0;i<3;i++) { Dot(Brushes.Goldenrod,7+boat+i*6,13,2); Line(ink,9+boat+i*6,15,5+boat+i*6+3*t,23); }
                break;
            case "qixi":
                Dot(Brushes.Gold,5,16,2); Dot(Brushes.Gold,61,16,2);
                for(int i=0;i<Math.Min(8,_step*2);i++)
                {
                    double x=7+7*i, y=22-9*Math.Sin((i+.5)*Math.PI/8);
                    Line(Brushes.SteelBlue,x-1,y-2,x+3,y); Line(Brushes.MediumPurple,x+3,y,x+6,y-3);
                }
                break;
            case "mid-autumn":
                Dot(Brushes.Gold,34,14,10);
                double offset = _step == 0 ? 0 : (Math.Min(3,_step)-1+t)*7;
                for (int i=0;i<3;i++)
                {
                    Dot(Brushes.LightSlateGray,19+i*6-offset,19-i%2*3,6);
                    Dot(Brushes.SlateGray,37+i*6+offset,20-i%2*3,6);
                }
                break;
            case "childrens-day":
                Line(Brushes.Peru,33,13,33,30,2);
                dc.PushTransform(new RotateTransform((_step==0 ? 0 : _step-1+t)*90,33,14));
                for(int i=0;i<4;i++)
                {
                    Shape(Colorset[(i+_step)%5],new(33,14),new(23,4),new(35,2));
                    dc.PushTransform(new RotateTransform(90,33,14));
                }
                for(int i=0;i<5;i++) dc.Pop();
                Dot(ink,33,14,2);
                break;
            case "halloween":
                Line(Brushes.SeaGreen,32,8,35,3,3);
                dc.DrawEllipse(Brushes.DarkOrange,null,new Point(33,18),14,11);
                var glow = _step%2 == 1 ? Brushes.LightYellow : Brushes.Maroon;
                Shape(glow,new(24,17),new(28,11),new(30,17));
                Shape(glow,new(35,17),new(39,11),new(42,17));
                Shape(glow,new(26,21),new(31,23),new(39,20),new(35,26),new(29,25));
                break;
        }
        if (_celebrate)
        {
            for (int i=0; i<10; i++)
            {
                var x = 4 + i*6.5 + 2*Math.Sin(i+t*4);
                var y = 30 - (8+i%4*4)*Math.Sin(t*Math.PI) - (i*7 % 24);
                var color = Colorset[i % Colorset.Length];
                Line(color,x-1.6,y,x+1.6,y,.9);
                Line(color,x,y-1.8,x,y+1.8,.9);
            }
        }
        dc.Pop();
    }
}
