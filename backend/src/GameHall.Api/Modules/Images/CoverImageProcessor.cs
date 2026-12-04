using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;

namespace GameHall.Api.Modules.Images;

public sealed record ProcessedCover(byte[] Full, byte[] Thumb);

/// <summary>
/// Valida pelo conteúdo (não pelo nome nem pelo Content-Type) e recodifica sempre para WebP:
/// remove metadados (EXIF/GPS), roda segundo a orientação, limita as dimensões e gera a miniatura.
/// </summary>
public static class CoverImageProcessor
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxSourceSide = 8000; // recusa «bombas» de descompressão
    public const int FullSide = 1600;
    public const int ThumbSide = 480;

    /// <summary>Devolve null se o conteúdo não for uma imagem JPG, PNG ou WebP válida.</summary>
    public static ProcessedCover? Process(byte[] data)
    {
        try
        {
            var info = Image.Identify(new DecoderOptions { MaxFrames = 1 }, new MemoryStream(data));
            if (info is null || info.Width > MaxSourceSide || info.Height > MaxSourceSide || info.Width < 1 || info.Height < 1)
            {
                return null;
            }

            using var image = Image.Load(new DecoderOptions { MaxFrames = 1 }, new MemoryStream(data));
            var format = image.Metadata.DecodedImageFormat;
            if (format is not (JpegFormat or PngFormat or WebpFormat))
            {
                return null;
            }

            image.Mutate(x => x.AutoOrient());
            image.Metadata.ExifProfile = null;
            image.Metadata.IccProfile = null;
            image.Metadata.IptcProfile = null;
            image.Metadata.XmpProfile = null;
            return new ProcessedCover(Encode(image, FullSide), Encode(image, ThumbSide));
        }
        catch (Exception ex) when (ex is ImageFormatException or InvalidImageContentException or UnknownImageFormatException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    private static byte[] Encode(Image source, int side)
    {
        // Só reduz: uma imagem pequena nunca é ampliada (o ResizeMode.Max também amplia).
        using var copy = source.Clone(x =>
        {
            if (source.Width > side || source.Height > side)
            {
                x.Resize(new ResizeOptions { Mode = ResizeMode.Max, Size = new Size(side, side) });
            }
        });
        using var ms = new MemoryStream();
        copy.Save(ms, new WebpEncoder { Quality = 85 });
        return ms.ToArray();
    }
}
