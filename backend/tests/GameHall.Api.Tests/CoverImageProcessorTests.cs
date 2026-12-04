using Xunit;
using GameHall.Api.Modules.Images;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;

namespace GameHall.Api.Tests;

public class CoverImageProcessorTests
{
    private static byte[] Encode(int w, int h, Func<Image<Rgba32>, byte[]> save)
    {
        using var img = new Image<Rgba32>(w, h, new Rgba32(200, 50, 50, 255));
        return save(img);
    }

    private static byte[] Png(Image<Rgba32> i) { using var ms = new MemoryStream(); i.SaveAsPng(ms); return ms.ToArray(); }

    [Fact]
    public void Large_images_are_limited_and_get_a_thumbnail()
    {
        var p = CoverImageProcessor.Process(Encode(3000, 1500, Png))!;
        using var full = Image.Load(p.Full);
        using var thumb = Image.Load(p.Thumb);
        Assert.Equal(1600, full.Width);
        Assert.Equal(800, full.Height);
        Assert.Equal(480, thumb.Width);
    }

    [Fact]
    public void Small_images_are_not_enlarged()
    {
        var p = CoverImageProcessor.Process(Encode(200, 100, Png))!;
        using var full = Image.Load(p.Full);
        Assert.Equal(200, full.Width);
    }

    [Fact]
    public void Metadata_such_as_exif_gps_is_removed()
    {
        var jpeg = Encode(300, 200, i =>
        {
            i.Metadata.ExifProfile = new ExifProfile();
            i.Metadata.ExifProfile.SetValue(ExifTag.Software, "camera-secreta");
            using var ms = new MemoryStream();
            i.SaveAsJpeg(ms, new JpegEncoder());
            return ms.ToArray();
        });
        Assert.Contains("camera-secreta", System.Text.Encoding.Latin1.GetString(jpeg));

        var p = CoverImageProcessor.Process(jpeg)!;
        Assert.DoesNotContain("camera-secreta", System.Text.Encoding.Latin1.GetString(p.Full));
        using var result = Image.Load(p.Full);
        Assert.Null(result.Metadata.ExifProfile);
    }

    [Fact]
    public void Garbage_and_unsupported_formats_are_refused()
    {
        Assert.Null(CoverImageProcessor.Process(System.Text.Encoding.UTF8.GetBytes("não sou uma imagem")));
        Assert.Null(CoverImageProcessor.Process([]));
        var gif = Encode(10, 10, i => { using var ms = new MemoryStream(); i.SaveAsGif(ms); return ms.ToArray(); });
        Assert.Null(CoverImageProcessor.Process(gif));
    }
}
