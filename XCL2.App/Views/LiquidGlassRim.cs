using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Media3D;
using XCL2.App.Services;

namespace XCL2.App.Views;

// One textured bevel. UV displacement follows the changing normal of a curved
// glass edge. The material samples only the independent wallpaper visual.
public sealed class LiquidGlassRim : Grid
{
    private readonly VisualBrush _texture = CreateTexture();
    private Point _lastLight = new(double.NaN, double.NaN);

    private static VisualBrush CreateTexture()
    {
        var brush = new VisualBrush
        {
            AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill
        };
        // The wallpaper under a static page does not change; rasterise it once and reuse the bitmap
        // instead of re-rendering the whole visual tree for every 3D frame.
        RenderOptions.SetCachingHint(brush, CachingHint.Cache);
        RenderOptions.SetCacheInvalidationThresholdMinimum(brush, 0.5);
        RenderOptions.SetCacheInvalidationThresholdMaximum(brush, 2.0);
        return brush;
    }
    private readonly OrthographicCamera _camera = new(new Point3D(0, 0, 2), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), 1);
    private readonly GeometryModel3D _surface = new();
    private readonly DirectionalLight _light = new(Colors.White, new Vector3D(.45, -.5, -1));
    private readonly DirectionalLight _fill = new(Color.FromRgb(91,153,211), new Vector3D(-.7,.8,-.65));
    private FrameworkElement? _region;
    private readonly PointerFrame _frame;
    private int _strength;
    private Size _meshSize;

    public LiquidGlassRim()
    {
        _frame = new PointerFrame(PositionLight);
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        Unloaded += (_, _) => Track(null);
    }

    private void Track(FrameworkElement? region)
    {
        if (region == _region) return;
        if (_region != null) _region.PreviewMouseMove -= MoveLight;
        _frame.Cancel();
        _region = region;
        if (_region != null) _region.PreviewMouseMove += MoveLight;
    }

    private void MoveLight(object sender, MouseEventArgs e)
    {
        // A few pixels of pointer travel do not visibly change the highlight, but each update re-renders
        // the whole page-sized 3D surface, so ignore tiny moves.
        var point = e.GetPosition(this);
        if (!double.IsNaN(_lastLight.X) && Math.Abs(point.X - _lastLight.X) < 4 && Math.Abs(point.Y - _lastLight.Y) < 4) return;
        _lastLight = point;
        _frame.Move(point);
    }

    /// <summary>Hide the rim without dropping its texture, e.g. while the window is being resized.</summary>
    internal void Suspend()
    {
        if (Visibility == Visibility.Visible) Visibility = Visibility.Collapsed;
        _frame.Cancel();
    }

    private void PositionLight(Point p)
    {
        var x = Math.Clamp(1 - 2 * p.X / Math.Max(1, ActualWidth), -1, 1);
        var y = Math.Clamp(2 * p.Y / Math.Max(1, ActualHeight) - 1, -1, 1);
        _light.Direction = new Vector3D(x * 1.25, y * 1.25, -.92);
        _fill.Direction = new Vector3D(-x * .8 - .28, -y * .8 + .3, -.64);
    }

    private void InitializeSurface()
    {
        var material = new MaterialGroup();
        material.Children.Add(new EmissiveMaterial(_texture));
        material.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromRgb(142, 152, 171)), 51));
        material.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromRgb(33, 39, 54)), 10));
        _surface.Material = material;
        var view = new Viewport3D { Camera = _camera, IsHitTestVisible = false };
        view.Children.Add(new ModelVisual3D { Content = _surface });
        view.Children.Add(new ModelVisual3D { Content = _light });
        view.Children.Add(new ModelVisual3D { Content = _fill });
        Children.Add(view);
    }

    internal void SetSource(Visual? source, Rect bounds, int strength, Size size = default)
    {
        if (source == null || bounds.IsEmpty || strength <= 0)
        {
            Track(null);
            _texture.Visual = null;
            Visibility = Visibility.Collapsed;
            return;
        }
        if (Children.Count == 0) InitializeSurface();
        if (Window.GetWindow(this) is MainWindow owner && Parent is LauncherMaterialLayer layer)
            Track(layer.IsDialog ? owner.OverlayCard : owner.ContentAreaBorder);
        Visibility = Visibility.Visible;
        if (_texture.Visual != source) _texture.Visual = source;
        if (_texture.Viewbox != bounds) _texture.Viewbox = bounds;
        if (size.Width <= 1 || size.Height <= 1 || (_meshSize == size && _strength == strength)) return;
        _strength = strength;
        _meshSize = size;
        _camera.Width = size.Width;
        _surface.Geometry = BuildBevel(size.Width, size.Height, strength / 100d);
    }

    private static MeshGeometry3D BuildBevel(double width, double height, double strength)
    {
        const int layers = 14, arcSteps = 14, count = 4 * (arcSteps + 1);
        double radius = Math.Min(20, Math.Min(width, height) * .24);
        double depth = radius * (.32 + .55 * strength);
        var mesh = new MeshGeometry3D();
        for (int layer = 0; layer <= layers; layer++)
        {
            double t = (double)layer / layers;
            double inset = t * depth;
            double slope = Math.Cos(t * Math.PI / 2);
            // Snell's law for a glass/air interface, n = 1.5.
            double bend = Math.Asin(slope) - Math.Asin(slope / 1.5);
            double shift = Math.Tan(bend) * depth * strength * (1 - t * t);
            for (int corner = 0; corner < 4; corner++)
            for (int step = 0; step <= arcSteps; step++)
            {
                double angle = (corner - 1 + (double)step / arcSteps) * Math.PI / 2;
                double nx = Math.Cos(angle), ny = Math.Sin(angle);
                double cx = corner < 2 ? width - radius : radius;
                double cy = corner is 1 or 2 ? height - radius : radius;
                double x = cx + (radius - inset) * nx, y = cy + (radius - inset) * ny;
                mesh.Positions.Add(new Point3D(x - width / 2, height / 2 - y, 0));
                mesh.Normals.Add(new Vector3D(nx * slope, -ny * slope, Math.Sqrt(1 - slope * slope)));
                mesh.TextureCoordinates.Add(new Point(Math.Clamp((x - nx * shift) / width, 0, 1),
                    Math.Clamp((y - ny * shift) / height, 0, 1)));
            }
            if (layer == 0) continue;
            for (int i = 0; i < count; i++)
            {
                int a = (layer - 1) * count + i, b = (layer - 1) * count + (i + 1) % count;
                mesh.TriangleIndices.Add(a); mesh.TriangleIndices.Add(a + count); mesh.TriangleIndices.Add(b);
                mesh.TriangleIndices.Add(b); mesh.TriangleIndices.Add(a + count); mesh.TriangleIndices.Add(b + count);
            }
        }
        mesh.Freeze();
        return mesh;
    }
}
