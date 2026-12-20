using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Lino.Windows;

// Render the Space's stored Unicode choice without relying on WPF's
// monochrome fallback font. Pictures are small, bundled and decoded on demand.
internal static class SpaceEmoji
{
    private static readonly Lazy<ZipArchive> Sprites = new(() => new ZipArchive(
        typeof(SpaceEmoji).Assembly.GetManifestResourceStream("Lino.Windows.SpaceEmoji")
            ?? throw new InvalidOperationException("Bundled Space emoji artwork is missing.")));
    private static readonly Dictionary<string,BitmapSource?> Cache = new(StringComparer.Ordinal);

    internal static FrameworkElement Create(string symbol,double size=20)
    {
        if (string.IsNullOrWhiteSpace(symbol) || symbol=="•" || symbol.Length>32)
        {
            var dot=new Ellipse { Width=size*.34,Height=size*.34, HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false };
            dot.SetResourceReference(Shape.FillProperty,"LinoTextSecondary");
            return dot;
        }

        if (!Cache.TryGetValue(symbol,out var image))
        {
            var file=string.Join("-",symbol.EnumerateRunes().Select(r=>r.Value.ToString("x",System.Globalization.CultureInfo.InvariantCulture)))+".png";
            var entry=Sprites.Value.GetEntry(file) ?? Sprites.Value.GetEntry(file.Replace("-fe0f","",StringComparison.Ordinal));
            if (entry!=null)
            {
                using var compressed=entry.Open();
                using var bytes=new System.IO.MemoryStream();
                compressed.CopyTo(bytes);
                bytes.Position=0;
                var bitmap=new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption=BitmapCacheOption.OnLoad;
                bitmap.StreamSource=bytes;
                bitmap.EndInit();
                bitmap.Freeze();
                image=bitmap;
            }
            Cache[symbol]=image;
        }
        if (image!=null)
        {
            var element=new Image {Source=image, Width=size, Height=size, Stretch=Stretch.Uniform,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false,
                SnapsToDevicePixels=true};
            RenderOptions.SetBitmapScalingMode(element,BitmapScalingMode.HighQuality);
            return element;
        }

        var fallback=new TextBlock {Text=symbol, FontFamily=new FontFamily("Segoe UI Emoji"), FontSize=size*.85,
            MaxWidth=size*1.2,TextTrimming=TextTrimming.CharacterEllipsis,HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
        fallback.SetResourceReference(TextBlock.ForegroundProperty,"LinoTextPrimary");
        return fallback;
    }
}
