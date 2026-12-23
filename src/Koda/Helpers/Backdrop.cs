using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Koda.Core;
using Koda.Services;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Koda.Helpers;

// Only the featured cover, collection headers and Now Playing use blurred artwork.
internal static class Backdrop
{
    private static readonly PageCache Textures = new(TimeSpan.FromMinutes(12), limit: 4);
    private static readonly ConditionalWeakTable<ImageBrush, object> Requests = new();

    internal static void Clear(ImageBrush brush)
    {
        Requests.Remove(brush);
        brush.ImageSource = null;
    }

    internal static async void Paint(ImageBrush brush, Artwork? art)
    {
        Clear(brush);
        if (Profiles.IsSwitching || art is null) return;
        var request = new object();
        Requests.Add(brush, request);
        var profile = Profiles.ActiveKey;
        try
        {
            var cover = await Textures.Value("blur/" + art.Resized(ArtAccent.Side), async () =>
            {
                if (await ArtAccent.CoverAsync(art) is not { } pixels) throw new InvalidDataException();
                var bytes = await Task.Run(() => AlbumBlur.Apply(pixels, ArtAccent.Side));
                var texture = new WriteableBitmap(ArtAccent.Side, ArtAccent.Side);
                using (var stream = texture.PixelBuffer.AsStream()) stream.Write(bytes);
                texture.Invalidate();
                return texture;
            });
            if (!Profiles.IsSwitching && profile == Profiles.ActiveKey
                && Requests.TryGetValue(brush, out var latest) && latest == request)
                brush.ImageSource = cover;
        }
        catch (Exception)
        {
            // A missing cover leaves the theme's base color visible.
        }
    }
}
