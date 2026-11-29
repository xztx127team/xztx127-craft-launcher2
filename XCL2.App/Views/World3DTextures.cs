using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using XCL2.App.Services.Worlds;

namespace XCL2.App.Views;

/// <summary>
/// Procedural 16x16 pixel-art block textures for the 3D world view. No game assets are read:
/// every texture is generated from the block name, tiles seamlessly, and has its face shading
/// baked in (the scene only has ambient light). Materials are frozen and shared across threads.
/// </summary>
internal static class World3DTextures
{
    private const int Px = 16, Scale = 4;
    private enum Face { Top, Bottom, Side }

    private readonly record struct Rgb(double R, double G, double B)
    {
        public static Rgb operator *(Rgb c, double f) => new(c.R * f, c.G * f, c.B * f);
        public static Rgb Lerp(Rgb a, Rgb b, double t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
        public static Rgb Add(Rgb c, double d) => new(c.R + d, c.G + d, c.B + d);
    }

    private static readonly ConcurrentDictionary<(string Block, int Axis, bool Positive), Material> Cache = new();

    /// <summary>Shared frozen material for one face direction of one block type.</summary>
    internal static Material BlockMaterial(string block, int axis, bool positive)
        => Cache.GetOrAdd((block, axis, positive), key => CreateMaterial(key.Block, key.Axis, key.Positive));

    private static Material CreateMaterial(string block, int axis, bool positive)
    {
        var face = axis == 1 ? (positive ? Face.Top : Face.Bottom) : Face.Side;
        double shade = axis == 1 ? positive ? 1 : .5 : axis == 0 ? .78 : .62;
        var bitmap = Render(Painter(block, face), shade);
        var brush = new ImageBrush(bitmap)
        {
            TileMode = TileMode.Tile, Stretch = Stretch.Fill,
            ViewportUnits = BrushMappingMode.RelativeToBoundingBox, Viewport = new Rect(0, 0, 1, 1)
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.NearestNeighbor);
        brush.Freeze();
        var material = new DiffuseMaterial(brush);
        material.Freeze();
        return material;
    }

    private static BitmapSource Render(Func<int, int, Rgb> paint, double shade)
    {
        const int size = Px * Scale;
        var data = new byte[size * size * 4];
        for (int y = 0; y < Px; y++)
        for (int x = 0; x < Px; x++)
        {
            var c = paint(x, y) * shade;
            byte r = Clamp(c.R), g = Clamp(c.G), b = Clamp(c.B);
            for (int dy = 0; dy < Scale; dy++)
            for (int dx = 0; dx < Scale; dx++)
            {
                int i = ((y * Scale + dy) * size + x * Scale + dx) * 4;
                data[i] = b; data[i + 1] = g; data[i + 2] = r; data[i + 3] = 255;
            }
        }
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, data, size * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static byte Clamp(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);

    // ---- noise ----------------------------------------------------------------------------

    private static int Fnv(string text)
    {
        unchecked
        {
            uint h = 2166136261;
            foreach (char c in text) h = (h ^ c) * 16777619;
            return (int)(h & 0x7FFF);
        }
    }

    private static double H(int x, int y, int seed)
    {
        unchecked
        {
            uint h = (uint)x * 374761393u + (uint)y * 668265263u + (uint)seed * 2246822519u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (double)0x1000000;
        }
    }

    /// <summary>Tileable smooth value noise; cell must divide 16.</summary>
    private static double Blob(int x, int y, int seed, int cell)
    {
        int n = Px / cell;
        double fx = (double)x / cell, fy = (double)y / cell;
        int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy);
        double tx = fx - x0, ty = fy - y0;
        tx = tx * tx * (3 - 2 * tx); ty = ty * ty * (3 - 2 * ty);
        double a = H(x0 % n, y0 % n, seed), b = H((x0 + 1) % n, y0 % n, seed);
        double c = H(x0 % n, (y0 + 1) % n, seed), d = H((x0 + 1) % n, (y0 + 1) % n, seed);
        double top = a + (b - a) * tx, bottom = c + (d - c) * tx;
        return top + (bottom - top) * ty;
    }

    // ---- block painters -------------------------------------------------------------------

    private static readonly Rgb DirtColor = new(134, 96, 67), GrassColor = new(104, 156, 62);

    private static Func<int, int, Rgb> Painter(string block, Face face)
    {
        string n = block.StartsWith("minecraft:", StringComparison.Ordinal) ? block[10..] : block;
        int seed = Fnv(n);
        var rgb = WorldMapReader.BlockColor(block);
        var b = new Rgb(rgb.R, rgb.G, rgb.B);

        if (n is "water" or "bubble_column") return (x, y) =>
        {
            double wave = Math.Sin(x * .9 + y * .35 + Blob(x, y, seed, 8) * 6) * .5 + .5;
            var c = b * (.86 + wave * .24);
            return H(x, y, seed) > .94 ? Rgb.Lerp(c, new Rgb(235, 245, 255), .45) : c;
        };
        if (n.Contains("lava", StringComparison.Ordinal) || n == "magma_block") return (x, y) =>
        {
            double t = Blob(x, y, seed, 4) * .7 + H(x, y, seed) * .3;
            return Rgb.Lerp(new Rgb(176, 44, 6), new Rgb(255, 208, 72), t);
        };
        if (n.Contains("snow", StringComparison.Ordinal)) return (x, y) =>
            Rgb.Add(Rgb.Lerp(b, new Rgb(206, 226, 240), Blob(x, y, seed, 4) * .3), (H(x, y, seed) - .5) * 8);
        if (n is "ice" or "packed_ice" or "blue_ice" or "frosted_ice") return (x, y) =>
        {
            var c = b * (.92 + .1 * Blob(x, y, seed, 4));
            return (x + y) % 9 == 0 || (x + y) % 9 == 1 && H(x, y, seed) > .4 ? Rgb.Lerp(c, new Rgb(255, 255, 255), .45) : c;
        };

        if (n is "grass_block" or "podzol" or "mycelium")
        {
            var top = n == "podzol" ? new Rgb(92, 62, 26) : n == "mycelium" ? new Rgb(112, 99, 108) : GrassColor;
            Rgb Top(int x, int y) => top * (.84 + .3 * Blob(x, y, seed, 4) + (H(x, y, seed + 3) - .5) * .12);
            Rgb Dirt(int x, int y) => DirtPaint(x, y, seed, DirtColor);
            if (face == Face.Top) return Top;
            if (face == Face.Bottom) return Dirt;
            return (x, y) => y < 2 + (int)(H(x, 99, seed) * 3) ? Top(x, y) : Dirt(x, y);
        }
        if (n.Contains("dirt", StringComparison.Ordinal) || n is "mud" or "farmland" or "soul_sand" or "soul_soil")
            return (x, y) => DirtPaint(x, y, seed, b);

        if (n.Contains("sandstone", StringComparison.Ordinal)) return (x, y) =>
        {
            var c = b * (.94 + (H(x, y, seed) - .5) * .1);
            if (face != Face.Side) return c;
            return y is 5 or 11 ? c * .88 : y is 6 or 12 ? c * 1.06 : c;
        };
        if (n.Contains("sand", StringComparison.Ordinal) && !n.Contains("soul", StringComparison.Ordinal)) return (x, y) =>
            b * (.93 + .12 * H(x, y, seed) + .05 * Blob(x, y, seed, 4));
        if (n == "gravel") return (x, y) =>
        {
            double v = Blob(x, y, seed, 2) * .6 + H(x, y, seed) * .4;
            return new Rgb(128, 124, 122) * (.62 + .56 * v);
        };

        if (n.Contains("planks", StringComparison.Ordinal)) return PlanksPaint(seed, WoodColor(n, b));
        if (n.Contains("leaves", StringComparison.Ordinal) || n.Contains("moss", StringComparison.Ordinal) && !n.StartsWith("mossy", StringComparison.Ordinal) ||
            n.Contains("grass", StringComparison.Ordinal) || n.Contains("fern", StringComparison.Ordinal) ||
            n is "sugar_cane" or "vine" or "kelp" or "seagrass" or "azalea" or "bamboo") return (x, y) =>
        {
            double v = H(x, y, seed);
            if (v < .16) return b * .42;
            if (v > .8) return b * 1.28;
            return b * (.78 + .34 * Blob(x, y, seed, 4));
        };

        if (n.Contains("log", StringComparison.Ordinal) || n.EndsWith("_stem", StringComparison.Ordinal) ||
            n.EndsWith("_wood", StringComparison.Ordinal) || n.EndsWith("_hyphae", StringComparison.Ordinal))
            return LogPaint(n, face, seed, b);

        if (n.EndsWith("_ore", StringComparison.Ordinal)) return OrePaint(n, seed);
        if (n == "bedrock") return (x, y) =>
        {
            double v = Blob(x, y, seed, 4) * .7 + H(x, y, seed) * .3;
            return new Rgb(84, 84, 86) * (.45 + 1.0 * v);
        };
        if (n.Contains("deepslate", StringComparison.Ordinal)) return (x, y) =>
            new Rgb(72, 72, 78) * (.8 + .32 * Blob(x, y, seed, 4) + (y % 4 == 1 ? .08 : 0) + (H(x, y, seed) - .5) * .12);
        if (n.Contains("cobble", StringComparison.Ordinal)) return BrickPaint(seed, b, b * 1.42, 5, 4, false);
        if (n == "bricks") return BrickPaint(seed, new Rgb(152, 98, 84), new Rgb(168, 158, 148), 8, 4, true);
        if (n.EndsWith("bricks", StringComparison.Ordinal) || n.EndsWith("_brick", StringComparison.Ordinal))
            return BrickPaint(seed, b, b * 1.28, 8, 4, true);
        if (n == "obsidian" || n == "crying_obsidian") return (x, y) =>
            Rgb.Lerp(new Rgb(20, 16, 30), new Rgb(70, 36, 112), Math.Max(0, Blob(x, y, seed, 4) - .55) * 1.8);
        if (n.Contains("end_stone", StringComparison.Ordinal)) return (x, y) =>
            new Rgb(222, 226, 168) * (.86 + .18 * Blob(x, y, seed, 4)) * (H(x, y, seed) > .9 ? .86 : 1);
        if (n.Contains("netherrack", StringComparison.Ordinal)) return (x, y) =>
            new Rgb(118, 52, 50) * (.7 + .6 * Blob(x, y, seed, 4)) * (1 + (H(x, y, seed) - .5) * .18);
        if (n is "glowstone" or "sea_lantern" or "shroomlight") return (x, y) =>
            Rgb.Lerp(new Rgb(150, 98, 40), new Rgb(255, 224, 130), Blob(x, y, seed, 4) * .8 + H(x, y, seed) * .2);

        if (n.Contains("glass", StringComparison.Ordinal)) return (x, y) =>
        {
            var c = Rgb.Lerp(b, new Rgb(214, 234, 242), .55);
            bool edge = x == 0 || y == 0 || x == Px - 1 || y == Px - 1;
            if (edge) return Rgb.Lerp(c, new Rgb(255, 255, 255), .6);
            return x - y is 3 or 4 && x > 2 && x < 12 ? Rgb.Lerp(c, new Rgb(255, 255, 255), .55) : c;
        };

        if (n.Contains("stone", StringComparison.Ordinal) || n is "andesite" or "diorite" or "granite" or "tuff" or
            "basalt" or "blackstone" or "calcite" or "dripstone_block" or "smooth_basalt")
            return StonePaint(n, seed, b);

        if (n.Contains("wool", StringComparison.Ordinal)) return (x, y) =>
            b * (.88 + .22 * H(x / 2, y, seed) + .04 * ((x + y) % 2));
        if (n.Contains("terracotta", StringComparison.Ordinal) || n.Contains("concrete", StringComparison.Ordinal) || n == "clay")
            return (x, y) => b * (.96 + (H(x, y, seed) - .5) * .06);

        // Generic block: tinted noise with a faint edge darkening so unknown blocks still read as blocks.
        return (x, y) =>
        {
            var c = b * (.9 + .2 * Blob(x, y, seed, 4) + (H(x, y, seed) - .5) * .1);
            return x == 0 || y == 0 ? c * .93 : c;
        };
    }

    private static Rgb DirtPaint(int x, int y, int seed, Rgb b)
    {
        var c = b * (.82 + .28 * Blob(x, y, seed, 4));
        double v = H(x, y, seed + 11);
        return v > .9 ? c * .7 : v < .06 ? c * 1.25 : c;
    }

    private static Func<int, int, Rgb> StonePaint(string n, int seed, Rgb b)
    {
        Rgb baseColor = n switch
        {
            "andesite" or "polished_andesite" => new Rgb(136, 136, 137),
            "diorite" or "polished_diorite" => new Rgb(192, 192, 194),
            "granite" or "polished_granite" => new Rgb(152, 104, 88),
            "tuff" => new Rgb(108, 109, 102),
            "calcite" => new Rgb(223, 224, 220),
            "blackstone" or "smooth_basalt" => new Rgb(44, 38, 44),
            "basalt" => new Rgb(76, 76, 82),
            _ => n.Contains("end_stone", StringComparison.Ordinal) ? b : new Rgb(126, 126, 126)
        };
        return (x, y) =>
        {
            var c = baseColor * (.82 + .28 * Blob(x, y, seed, 4) + (H(x, y, seed) - .5) * .1);
            if (n == "diorite" && H(x, y, seed + 5) > .9) c = c * .68;
            if ((x * 7 + y * 13 + seed) % 23 == 0 && H(x, y, seed + 9) > .5) c = c * .78;
            return c;
        };
    }

    private static Func<int, int, Rgb> OrePaint(string n, int seed)
    {
        bool deepslate = n.StartsWith("deepslate_", StringComparison.Ordinal);
        bool nether = n.StartsWith("nether_", StringComparison.Ordinal);
        Rgb host = deepslate ? new Rgb(72, 72, 78) : nether ? new Rgb(118, 52, 50) : new Rgb(126, 126, 126);
        Rgb dot = n switch
        {
            _ when n.Contains("coal", StringComparison.Ordinal) => new Rgb(28, 28, 30),
            _ when n.Contains("iron", StringComparison.Ordinal) => new Rgb(216, 175, 147),
            _ when n.Contains("gold", StringComparison.Ordinal) => new Rgb(252, 238, 75),
            _ when n.Contains("diamond", StringComparison.Ordinal) => new Rgb(92, 224, 220),
            _ when n.Contains("redstone", StringComparison.Ordinal) => new Rgb(220, 24, 24),
            _ when n.Contains("lapis", StringComparison.Ordinal) => new Rgb(36, 80, 200),
            _ when n.Contains("emerald", StringComparison.Ordinal) => new Rgb(40, 200, 90),
            _ when n.Contains("copper", StringComparison.Ordinal) => new Rgb(224, 124, 84),
            _ when n.Contains("quartz", StringComparison.Ordinal) => new Rgb(236, 230, 222),
            _ => new Rgb(230, 190, 90)
        };
        return (x, y) =>
        {
            var c = host * (.82 + .28 * Blob(x, y, seed, 4) + (H(x, y, seed) - .5) * .1);
            if (Blob(x, y, seed + 31, 4) > .66 && H(x, y, seed + 7) > .22)
                return dot * (.82 + .32 * H(x, y, seed + 13));
            return c;
        };
    }

    private static Func<int, int, Rgb> BrickPaint(int seed, Rgb brick, Rgb mortar, int bw, int bh, bool regular)
    {
        return (x, y) =>
        {
            int row = y / bh;
            int offset = row % 2 == 0 ? 0 : bw / 2;
            int bx = (x + offset) % Px;
            bool mortarLine = y % bh == bh - 1 || bx % bw == bw - 1;
            if (mortarLine) return mortar * (.92 + .1 * H(x, y, seed));
            double cell = H((x + offset) / bw, row, seed);
            return brick * (regular ? .92 + .14 * cell : .72 + .45 * cell) * (.95 + (H(x, y, seed + 1) - .5) * .1);
        };
    }

    private static Rgb WoodColor(string n, Rgb fallback)
    {
        foreach (var (key, color) in new[]
        {
            ("spruce", new Rgb(114, 84, 48)), ("birch", new Rgb(196, 176, 118)), ("jungle", new Rgb(160, 115, 80)),
            ("acacia", new Rgb(168, 90, 50)), ("dark_oak", new Rgb(66, 43, 20)), ("mangrove", new Rgb(117, 54, 48)),
            ("cherry", new Rgb(226, 178, 172)), ("bamboo", new Rgb(193, 173, 80)), ("crimson", new Rgb(101, 48, 70)),
            ("warped", new Rgb(43, 104, 99)), ("oak", new Rgb(156, 122, 78))
        })
            if (n.Contains(key, StringComparison.Ordinal)) return color;
        return fallback;
    }

    private static Func<int, int, Rgb> PlanksPaint(int seed, Rgb wood) => (x, y) =>
    {
        int board = y / 4;
        var c = wood * (.9 + .16 * H(board, 3, seed) + (H(x, y, seed) - .5) * .08);
        if (y % 4 == 3) return c * .72;
        if (x == (int)(H(board, 8, seed) * Px)) return c * .8;
        return c;
    };

    private static Func<int, int, Rgb> LogPaint(string n, Face face, int seed, Rgb fallback)
    {
        var wood = WoodColor(n, fallback);
        bool stripped = n.StartsWith("stripped_", StringComparison.Ordinal);
        bool birch = n.Contains("birch", StringComparison.Ordinal);
        var bark = birch && !stripped ? new Rgb(222, 221, 216) : wood * .62;
        if (stripped) bark = wood * .92;
        if (face != Face.Side) return (x, y) =>
        {
            double d = Math.Max(Math.Abs(x - 7.5), Math.Abs(y - 7.5));
            if (d > 6.5) return bark * (.9 + .15 * H(x, y, seed));
            return wood * (((int)d % 3 == 0 ? .84 : 1.02) + (H(x, y, seed) - .5) * .06);
        };
        return (x, y) =>
        {
            double column = H(x, 0, seed);
            var c = bark * (.8 + .3 * column + (H(x, y, seed + 2) - .5) * .1);
            if (birch && !stripped && H(x / 2, y / 2, seed + 4) > .82) c = new Rgb(36, 34, 34);
            return c;
        };
    }

    // ---- spawn / player markers ----------------------------------------------------------------

    private static readonly ConcurrentDictionary<string, Material> MarkerCache = new();

    internal static Model3DGroup CreateMarker(Point3D feet, bool spawn)
    {
        var group = new Model3DGroup();
        var main = spawn ? Color.FromRgb(255, 202, 62) : Color.FromRgb(64, 220, 255);
        var accent = spawn ? Color.FromRgb(255, 246, 200) : Color.FromRgb(226, 252, 255);
        string tag = spawn ? "spawn" : "player";

        double radius = spawn ? 3.4 : 2.6;
        var ring = MarkerCache.GetOrAdd(tag + ":ring", _ => FrozenEmissive(new ImageBrush(RingImage(main, accent))));
        group.Children.Add(Quad(new(feet.X - radius, feet.Y + .12, feet.Z - radius), new(feet.X + radius, feet.Y + .12, feet.Z - radius),
            new(feet.X + radius, feet.Y + .12, feet.Z + radius), new(feet.X - radius, feet.Y + .12, feet.Z + radius), ring));

        var beam = MarkerCache.GetOrAdd(tag + ":beam", _ => FrozenEmissive(BeamBrush(main, 150)));
        var core = MarkerCache.GetOrAdd(tag + ":core", _ => FrozenEmissive(BeamBrush(accent, 190)));
        AddBeam(group, feet, spawn ? 1.15 : .9, 56, beam);
        AddBeam(group, feet, spawn ? .32 : .26, 56, core);

        if (spawn) AddCrystal(group, new Point3D(feet.X, feet.Y + 3.4, feet.Z), 1.05, 1.9);
        else AddHead(group, new Point3D(feet.X, feet.Y + 2.5, feet.Z), 1.3);
        group.Freeze();
        return group;
    }

    private static Material FrozenEmissive(Brush brush)
    {
        brush.Freeze();
        var material = new EmissiveMaterial(brush);
        material.Freeze();
        return material;
    }

    private static Material FrozenDiffuse(Brush brush)
    {
        brush.Freeze();
        var material = new DiffuseMaterial(brush);
        material.Freeze();
        return material;
    }

    private static Brush BeamBrush(Color color, byte alpha)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(alpha / 4), color.R, color.G, color.B), .55));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, color.R, color.G, color.B), 1));
        return brush;
    }

    private static void AddBeam(Model3DGroup group, Point3D feet, double half, double height, Material material)
    {
        var top = feet.Y + height;
        group.Children.Add(Quad(new(feet.X - half, top, feet.Z), new(feet.X + half, top, feet.Z),
            new(feet.X + half, feet.Y, feet.Z), new(feet.X - half, feet.Y, feet.Z), material));
        group.Children.Add(Quad(new(feet.X, top, feet.Z - half), new(feet.X, top, feet.Z + half),
            new(feet.X, feet.Y, feet.Z + half), new(feet.X, feet.Y, feet.Z - half), material));
    }

    private static GeometryModel3D Quad(Point3D tl, Point3D tr, Point3D br, Point3D bl, Material material)
    {
        var mesh = new MeshGeometry3D();
        mesh.Positions.Add(tl); mesh.Positions.Add(tr); mesh.Positions.Add(br); mesh.Positions.Add(bl);
        mesh.TextureCoordinates.Add(new Point(0, 0)); mesh.TextureCoordinates.Add(new Point(1, 0));
        mesh.TextureCoordinates.Add(new Point(1, 1)); mesh.TextureCoordinates.Add(new Point(0, 1));
        foreach (int i in new[] { 0, 1, 2, 0, 2, 3 }) mesh.TriangleIndices.Add(i);
        mesh.Freeze();
        return new GeometryModel3D(mesh, material) { BackMaterial = material };
    }

    private static void AddCrystal(Model3DGroup group, Point3D c, double w, double h)
    {
        Material Facet(string key, Color top, Color bottom) => MarkerCache.GetOrAdd("crystal:" + key, _ =>
        {
            // Angle 90 runs the gradient from the top of the facet (apex) to its bottom edge.
            return FrozenDiffuse(new LinearGradientBrush(top, bottom, 90));
        });
        var bright = Facet("a", Color.FromRgb(255, 248, 190), Color.FromRgb(236, 168, 36));
        var mid = Facet("b", Color.FromRgb(255, 226, 120), Color.FromRgb(214, 140, 22));
        var dark = Facet("c", Color.FromRgb(224, 160, 40), Color.FromRgb(150, 88, 10));
        var darker = Facet("d", Color.FromRgb(196, 132, 30), Color.FromRgb(120, 68, 8));
        var equator = new[] { new Point3D(c.X + w, c.Y, c.Z), new Point3D(c.X, c.Y, c.Z + w), new Point3D(c.X - w, c.Y, c.Z), new Point3D(c.X, c.Y, c.Z - w) };
        for (int i = 0; i < 4; i++)
        {
            var a = equator[i]; var b = equator[(i + 1) % 4];
            group.Children.Add(Triangle(new Point3D(c.X, c.Y + h, c.Z), a, b, i % 2 == 0 ? bright : mid));
            group.Children.Add(Triangle(new Point3D(c.X, c.Y - h, c.Z), b, a, i % 2 == 0 ? dark : darker));
        }
    }

    private static GeometryModel3D Triangle(Point3D apex, Point3D a, Point3D b, Material material)
    {
        var mesh = new MeshGeometry3D();
        mesh.Positions.Add(apex); mesh.Positions.Add(a); mesh.Positions.Add(b);
        mesh.TextureCoordinates.Add(new Point(.5, 0)); mesh.TextureCoordinates.Add(new Point(0, 1)); mesh.TextureCoordinates.Add(new Point(1, 1));
        mesh.TriangleIndices.Add(0); mesh.TriangleIndices.Add(1); mesh.TriangleIndices.Add(2);
        mesh.Freeze();
        return new GeometryModel3D(mesh, material) { BackMaterial = material };
    }

    // Player marker: a Steve-style head, built from 8x8 pixel maps, one per face.
    private static readonly Dictionary<char, Color> HeadPalette = new()
    {
        ['H'] = Color.FromRgb(92, 58, 32), ['h'] = Color.FromRgb(72, 44, 24), ['S'] = Color.FromRgb(204, 142, 108),
        ['s'] = Color.FromRgb(176, 114, 84), ['W'] = Color.FromRgb(255, 255, 255), ['B'] = Color.FromRgb(72, 60, 150),
        ['N'] = Color.FromRgb(150, 94, 68), ['M'] = Color.FromRgb(112, 56, 46)
    };

    private static readonly string[] HeadFront =
    {
        "HHHHHHHH", "HHHHHHHH", "HSHHHHSH", "SSSSSSSS", "SWBSSBWS", "SSSNNSSS", "SSMMMMSS", "SsSSSSsS"
    };
    private static readonly string[] HeadBack = { "HHHHHHHH", "HHHHHHHH", "HhHHHHhH", "HHHHHHHH", "HHHHHHHH", "HHHHHHHH", "HhHHHHhH", "ssssssss" };
    private static readonly string[] HeadTop = { "hHHHHHHh", "HHHHHHHH", "HHHhhHHH", "HHHHHHHH", "HHHHHHHH", "HHhHHhHH", "HHHHHHHH", "hHHHHHHh" };
    private static readonly string[] HeadBottom = { "SSSSSSSS", "SsSSSSsS", "SSSSSSSS", "SSsSSsSS", "SSSSSSSS", "SsSSSSsS", "SSSSSSSS", "SSSSSSSS" };
    private static readonly string[] HeadSide = { "HHHHHHHH", "HHHHHHHH", "HHHHHSSS", "SSSSSSSS", "SSSSSSSS", "SSSSSsSS", "SSSSSSSS", "SsSSSSSs" };

    private static Material HeadFace(string key, string[] rows) => MarkerCache.GetOrAdd("head:" + key, _ =>
    {
        const int cell = 8, size = 8 * cell;
        var data = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var color = HeadPalette[rows[y / cell][x / cell]];
            int i = (y * size + x) * 4;
            data[i] = color.B; data[i + 1] = color.G; data[i + 2] = color.R; data[i + 3] = 255;
        }
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, data, size * 4);
        bitmap.Freeze();
        var brush = new ImageBrush(bitmap);
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.NearestNeighbor);
        return FrozenEmissive(brush);
    });

    private static void AddHead(Model3DGroup group, Point3D c, double h)
    {
        Point3D P(double dx, double dy, double dz) => new(c.X + dx * h, c.Y + dy * h, c.Z + dz * h);
        var front = HeadFace("front", HeadFront); var back = HeadFace("back", HeadBack);
        var side = HeadFace("side", HeadSide); var top = HeadFace("top", HeadTop); var bottom = HeadFace("bottom", HeadBottom);
        group.Children.Add(Quad(P(-1, 1, 1), P(1, 1, 1), P(1, -1, 1), P(-1, -1, 1), front));
        group.Children.Add(Quad(P(1, 1, -1), P(-1, 1, -1), P(-1, -1, -1), P(1, -1, -1), back));
        group.Children.Add(Quad(P(1, 1, 1), P(1, 1, -1), P(1, -1, -1), P(1, -1, 1), side));
        group.Children.Add(Quad(P(-1, 1, -1), P(-1, 1, 1), P(-1, -1, 1), P(-1, -1, -1), side));
        group.Children.Add(Quad(P(-1, 1, -1), P(1, 1, -1), P(1, 1, 1), P(-1, 1, 1), top));
        group.Children.Add(Quad(P(-1, -1, 1), P(1, -1, 1), P(1, -1, -1), P(-1, -1, -1), bottom));
    }

    private static BitmapSource RingImage(Color main, Color accent)
    {
        const int s = 192;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var center = new Point(s / 2.0, s / 2.0);
            var glow = new RadialGradientBrush();
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, main.R, main.G, main.B), 0));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(64, main.R, main.G, main.B), .6));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(150, main.R, main.G, main.B), .84));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, main.R, main.G, main.B), 1));
            dc.DrawEllipse(glow, null, center, s / 2.0, s / 2.0);
            var outer = new Pen(new SolidColorBrush(Color.FromArgb(240, main.R, main.G, main.B)), 5);
            var inner = new Pen(new SolidColorBrush(Color.FromArgb(200, accent.R, accent.G, accent.B)), 2);
            dc.DrawEllipse(null, outer, center, s * .40, s * .40);
            dc.DrawEllipse(null, inner, center, s * .30, s * .30);
            for (int i = 0; i < 24; i++)
            {
                double angle = i * Math.PI / 12, dx = Math.Sin(angle), dy = -Math.Cos(angle);
                double r1 = s * .31, r2 = s * (i % 6 == 0 ? .38 : .345);
                dc.DrawLine(inner, new Point(center.X + dx * r1, center.Y + dy * r1), new Point(center.X + dx * r2, center.Y + dy * r2));
            }
            var fill = new SolidColorBrush(Color.FromArgb(235, accent.R, accent.G, accent.B));
            for (int i = 0; i < 4; i++)
            {
                double angle = i * Math.PI / 2, dx = Math.Sin(angle), dy = -Math.Cos(angle);
                double tip = s * (i == 0 ? .5 : .47), baseDistance = s * .425, half = i == 0 ? 9 : 6;
                var geometry = new StreamGeometry();
                using (var ctx = geometry.Open())
                {
                    ctx.BeginFigure(new Point(center.X + dx * tip, center.Y + dy * tip), true, true);
                    ctx.LineTo(new Point(center.X + dx * baseDistance - dy * half, center.Y + dy * baseDistance + dx * half), true, false);
                    ctx.LineTo(new Point(center.X + dx * baseDistance + dy * half, center.Y + dy * baseDistance - dx * half), true, false);
                }
                geometry.Freeze();
                dc.DrawGeometry(fill, null, geometry);
            }
            dc.DrawEllipse(fill, null, center, 5, 5);
        }
        var bitmap = new RenderTargetBitmap(s, s, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
