using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace XCL2.App.Views;

// Cell order in Objects.png, Traditions.png and Ingredients.png. The transparent margin belongs to each sprite.
internal enum FestiveItem
{
    Bell, Mint, Bauble, Star, Tube, Rocket, Lantern, Packet,
    Pumpkin, Candy, Bear, Pinwheel, Train, Balloon, Gift, Clock,
    Boat, Zongzi, Magpie, Lotus, Cake, Rabbit, Mum, Berries,
    Letter, Rose, Dove, Porridge, RiceCake, Fish, Dumplings, Tangyuan,
    Beans, Rice, Longan, LotusSeed, Dates, Peanuts, BlackRice, Millet, Apple, Lettuce, Lit, Unlit, Moon, Rain, Filling, Card,
    SkyMonkey, Gatling, Battery, Fan, Snap, Match, Fountain, Chain,
    Wheel, Meteor, Pearl, Sparkler, Flower, Dragon, Gourd, Lion, Pagoda
}

internal static class HolidayImages
{
    private static readonly Dictionary<string, BitmapSource> Sheets = new();
    private static readonly Dictionary<(string, int), BitmapSource> Tiles = new();

    private static BitmapSource Cell(string file, int index)
    {
        if (Tiles.TryGetValue((file, index), out var tile)) return tile;
        if (!Sheets.TryGetValue(file, out var atlas))
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri($"pack://application:,,,/Resources/Holidays/{file}.png");
            // The atlas is only shown in a small card. Decode at a bounded size so
            // opening the home page does not allocate the full 1536px source.
            image.DecodePixelWidth = file == "Scenes" ? 1024 : 768;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            Sheets[file] = atlas = image;
        }
        int grid = file switch { "Launchers" or "Crackers" => 2, "Specials" => 3, _ => 4 };
        int x = index % grid, y = index / grid;
        int left = atlas.PixelWidth*x/grid, top = atlas.PixelHeight*y/grid;
        int inset = file == "Scenes" ? 2 : 0;
        var region = new Int32Rect(left+inset, top+inset,
            atlas.PixelWidth*(x+1)/grid-left-2*inset, atlas.PixelHeight*(y+1)/grid-top-2*inset);
        if (file == "Crackers")
        {
            // The two upper packets are shorter than the fountain and the string below them.
            int split = x == 0 ? 530 : 516;
            region = new Int32Rect(left,y == 0 ? 0 : split,region.Width,y == 0 ? split : atlas.PixelHeight-split);
        }
        tile = new CroppedBitmap(atlas, region);
        tile.Freeze();
        return Tiles[(file,index)] = tile;
    }

    internal static BitmapSource Landscape(string id) => Cell("Scenes", id switch
    {
        "christmas" => 0, "new-year" => 1, "spring-festival" => 2, "lantern-festival" => 3,
        "dragon-boat" => 4, "qixi" => 5, "mid-autumn" => 6, "childrens-day" => 7,
        "national-day" => 8, "halloween" => 9, "laba" => 10, "double-ninth" => 11,
        "spring-eve" => 12, "valentine" => 13, _ => throw new ArgumentOutOfRangeException(nameof(id))
    });

    internal static BitmapSource Icon(FestiveItem item)
    {
        int i = (int)item;
        return i switch
        {
            < 16 => Cell("Objects",i), < 32 => Cell("Traditions",i-16), < 48 => Cell("Ingredients",i-32),
            < 52 => Cell("Launchers",i-48), < 56 => Cell("Crackers",i-52), _ => Cell("Specials",i-56)
        };
    }

    internal static Image Sprite(FestiveItem item, double size)
    {
        var image = new Image
        {
            Width = size, Height = size, Stretch = Stretch.Uniform, IsHitTestVisible = false,
            Source = Icon(item)
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }
}

public sealed class HolidayIllustration : Border
{
    internal void Show(string id)
    {
        Background = new ImageBrush(HolidayImages.Landscape(id)) { Stretch = Stretch.UniformToFill };
        CornerRadius = new CornerRadius(5);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }
}
