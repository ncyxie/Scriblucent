using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

public class WebEditorPictureResponseTests
{
    private static string Picture(BitmapEncoder encoder, int width, BitmapMetadata? metadata = null)
    {
        var pixels = new byte[width * 40 * 4];
        new Random(width).NextBytes(pixels);
        var bitmap = BitmapSource.Create(width, 40, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        encoder.Frames.Add(BitmapFrame.Create(bitmap, null, metadata, null));
        var path = Path.Combine(Path.GetTempPath(), $"scriblucent-picture-{Guid.NewGuid():N}");
        using (var file = File.Create(path)) encoder.Save(file);
        return path;
    }

    private static (byte[] Bytes, string Type, int Width) Respond(string path, int width)
    {
        var (stream, type) = WebEditorHost.PictureResponse(path, width);
        var bytes = stream.ToArray();
        var frame = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        File.Delete(path);
        return (bytes, type, frame.PixelWidth);
    }

    [Fact]
    public void Pictures_shown_at_or_below_their_size_are_sent_as_stored()
    {
        var png = Picture(new PngBitmapEncoder(), 100);
        var stored = File.ReadAllBytes(png);
        var response = Respond(png, 128);
        Assert.Equal(stored, response.Bytes);
        Assert.Equal("image/png", response.Type);

        var jpeg = Picture(new JpegBitmapEncoder(), 100);
        stored = File.ReadAllBytes(jpeg);
        response = Respond(jpeg, 100);
        Assert.Equal(stored, response.Bytes);
        Assert.Equal("image/jpeg", response.Type);
    }

    [Fact]
    public void Larger_pictures_are_resized_in_their_own_kind()
    {
        var png = Respond(Picture(new PngBitmapEncoder(), 600), 256);
        Assert.Equal(("image/png", 256), (png.Type, png.Width));
        var jpeg = Respond(Picture(new JpegBitmapEncoder(), 600), 256);
        Assert.Equal(("image/jpeg", 256), (jpeg.Type, jpeg.Width));
    }

    [Fact]
    public void Rotated_photos_and_other_formats_are_always_decoded()
    {
        var metadata = new BitmapMetadata("jpg");
        metadata.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
        var rotated = Picture(new JpegBitmapEncoder(), 100, metadata);
        var stored = File.ReadAllBytes(rotated);
        var response = Respond(rotated, 128);
        Assert.NotEqual(stored, response.Bytes);
        Assert.Equal("image/jpeg", response.Type);

        var bmp = Respond(Picture(new BmpBitmapEncoder(), 100), 128);
        Assert.Equal("image/png", bmp.Type);
    }
}
