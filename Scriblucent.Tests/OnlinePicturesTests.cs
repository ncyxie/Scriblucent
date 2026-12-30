using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

public sealed class OnlinePicturesTests
{
    [Theory]
    [InlineData("93.184.216.34", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("2606:2800:220:1:248:1893:25c8:1946", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("::ffff:192.168.1.1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    public void Only_public_addresses_are_asked_for_pictures(string address, bool open) => Assert.Equal(open, OnlinePictures.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public async Task Addresses_on_this_computer_or_of_other_kinds_give_nothing()
        => Assert.Empty(await OnlinePictures.DownloadAsync(["http://127.0.0.1:9/x.png", "http://localhost:9/x.png", "file:///C:/Windows/win.ini", "x"], TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)));

    [Fact]
    public void An_svg_is_told_by_its_text_also_packed()
    {
        static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
        var svg = Bytes("\uFEFF<?xml version='1.0'?>\n<!-- made by hand -->\n<svg xmlns='http://www.w3.org/2000/svg'/>");
        using var packed = new MemoryStream();
        using (var zip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true)) zip.Write(svg);
        Assert.Equal(svg, NotePictures.Svg(svg));
        Assert.Equal(svg, NotePictures.Svg(packed.ToArray()));
        Assert.Null(NotePictures.Svg(Bytes("about <svg> files")));
        Assert.Null(NotePictures.Svg(Bytes("<html><body>none</body></html>")));
        Assert.Null(NotePictures.Svg([]));
        Assert.Null(NotePictures.Svg([0x1F, 0x8B, 1, 2, 3]));
    }
}
