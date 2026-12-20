using System.Windows;
using System.Windows.Media;


namespace XCL2.App.Services;

/// <summary>One drawing surface. All seeds and pens are reused between frames.</summary>
internal sealed class LauncherParticleLayer : FrameworkElement
{
    private readonly record struct Seed(double X, double Phase, double Speed, double Angle);
    private readonly Seed[] _seeds;
    private readonly LauncherVisualEffects.Kind _kind;
    private double _time, _strength;
    private static readonly Brush[] Paper = { Brushes.Coral, Brushes.Gold, Brushes.Turquoise, Brushes.Orchid, Brushes.CornflowerBlue, Brushes.PaleGreen };
    private static readonly Pen[] Streaks = { Pen(Brushes.SteelBlue, 1), Pen(Brushes.LightSkyBlue, 1.5), Pen(Brushes.AliceBlue, 2) };
    internal LauncherParticleLayer(LauncherVisualEffects.Kind kind)
    {
        _kind = kind;
        IsHitTestVisible = false;
        Focusable = false;
        ClipToBounds = true;
        var random = new Random(271828);
        _seeds = Enumerable.Range(0, 100).Select(_ => new Seed(random.NextDouble(), random.NextDouble(),
            .65 + random.NextDouble() * .8, random.NextDouble() * Math.Tau)).ToArray();
    }

    private static Pen Pen(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }

    internal void Frame(double seconds, double strength)
    {
        _time = seconds;
        _strength = strength;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 3 || height < 3) return;
        dc.PushOpacity(_strength);
        switch (_kind)
        {
            case LauncherVisualEffects.Kind.Stars:
                var center = new Point(width * (.5 + .06 * Math.Sin(_time * .6)), height * .47);
                for (int i = 0; i < _seeds.Length; i++)
                {
                    var s = _seeds[i];
                    var depth = (s.Phase + _time * .34 * s.Speed) % 1;
                    var ray = new Vector(Math.Cos(s.Angle) * width * .79, Math.Sin(s.Angle) * height * .85);
                    var head = center + ray * (depth * depth);
                    var tail = center + ray * (depth * depth * (1 - .20 * depth));
                    dc.DrawLine(Streaks[(int)(depth * 3)], tail, head);
                    if (depth > .72) dc.DrawEllipse(Brushes.White, null, head, 1.4, 1.4);
                }
                break;
            case LauncherVisualEffects.Kind.Confetti:
                for (int i = 0; i < _seeds.Length; i++)
                {
                    var s = _seeds[i];
                    var age = (_time * .43 + s.Phase * .32 + (i / 25) * .25) % 1;
                    var left = i % 2 == 0;
                    var travel = age * (1 - age * .35);
                    var x = (left ? .09 : .91) * width + (left ? 1 : -1) * travel * width * (.25 + .7 * s.X);
                    var y = height * (1.02 - age * (2.5 + .9 * s.Speed) + 3.2 * age * age);
                    x += Math.Sin(age * 12 + s.Angle) * 11 * age;
                    var face = Math.Cos(age * 19 + s.Angle);
                    var half = 1.2 + 3.6 * Math.Abs(face);
                    dc.DrawRoundedRectangle(Paper[i % Paper.Length], null, new Rect(x - half, y, half * 2, 3 + s.Speed * 4), 1, 1);
                }
                break;
        }
        dc.Pop();
    }
}
