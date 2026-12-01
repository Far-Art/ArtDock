using System.IO;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArtDock.Controls;
using ArtDock.Dock;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Covers the thumbnails the dock draws itself, for files Windows has none for: a PDF's first
/// page, and the preview picture inside an Office, Photoshop or other packaged file — found by
/// what the file starts with, not what it is called.
/// </summary>
/// <remarks>
/// Every file is written for the test, in one solid colour, so what came back can be told
/// from an icon by looking at the middle of it.
/// </remarks>
public sealed class DrawnThumbnailTests : IDisposable
{
    private const uint Red = 0xFFFF0000;

    private readonly string _folder =
        Path.Combine(Path.GetTempPath(), "ArtDockTests", Guid.NewGuid().ToString("N"));

    public DrawnThumbnailTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A stray folder in %TEMP% is not a failure of anything under test.
        }
    }

    private static void OnStaThread(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private string PathOf(string name) => Path.Combine(_folder, name);

    /// <summary>A one-page PDF of the given size in points, filled red.</summary>
    private static byte[] RedPdf(int width = 200, int height = 100)
    {
        var content = $"1 0 0 rg 0 0 {width} {height} re f\n";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream"
        ];

        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            pdf.Append($"{offset:D10} 00000 n \n");
        }

        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    /// <summary>A red picture, encoded as a JPEG or a PNG.</summary>
    private static byte[] RedPicture(bool jpeg, int width = 200, int height = 100)
    {
        var bitmap = BitmapSource.Create(
            width, height, 96, 96, PixelFormats.Bgr32, null,
            Enumerable.Repeat(Red, width * height).ToArray(), width * 4);

        BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder() : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>A ZIP package of the given entries.</summary>
    private string Package(string name, params (string Name, byte[] Data)[] entries)
    {
        var path = PathOf(name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entryName, data) in entries)
        {
            using var stream = zip.CreateEntry(entryName).Open();
            stream.Write(data);
        }

        return path;
    }

    /// <summary>An Office package whose preview its relationships name, as Office writes one.</summary>
    private string OfficeFile(string name, string preview, byte[] picture) => Package(
        name,
        ("[Content_Types].xml", Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>")),
        ("_rels/.rels", Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
            + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/thumbnail\" "
            + $"Target=\"{preview}\"/></Relationships>")),
        (preview, picture));

    /// <summary>A Photoshop file with nothing in it but its header and a thumbnail resource.</summary>
    private string PhotoshopFile(string name)
    {
        var jpeg = RedPicture(jpeg: true, 160, 80);
        using var data = new MemoryStream();

        void BigEndian(uint value, int bytes)
        {
            for (var i = bytes - 1; i >= 0; i--)
            {
                data.WriteByte((byte)(value >> (8 * i)));
            }
        }

        data.Write("8BPS"u8);
        BigEndian(1, 2);          // version
        data.Write(new byte[6]);  // reserved
        BigEndian(3, 2);          // channels
        BigEndian(80, 4);         // height
        BigEndian(160, 4);        // width
        BigEndian(8, 2);          // depth
        BigEndian(3, 2);          // RGB
        BigEndian(0, 4);          // colour mode data

        // One resource before the thumbnail, with a name, so the walk past it is tried too.
        var other = new byte[] { 1, 2, 3 };
        var thumbnail = new byte[28 + jpeg.Length];
        jpeg.CopyTo(thumbnail, 28);

        var resources = new MemoryStream();
        void Resource(ushort id, string resourceName, byte[] body)
        {
            resources.Write("8BIM"u8);
            resources.WriteByte((byte)(id >> 8));
            resources.WriteByte((byte)id);
            resources.WriteByte((byte)resourceName.Length);
            resources.Write(Encoding.ASCII.GetBytes(resourceName));
            if ((resourceName.Length + 1) % 2 == 1)
            {
                resources.WriteByte(0);
            }

            var size = (uint)body.Length;
            resources.Write([(byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size]);
            resources.Write(body);
            if (size % 2 == 1)
            {
                resources.WriteByte(0);
            }
        }

        Resource(1005, "ab", other);
        Resource(1036, "", thumbnail);

        BigEndian((uint)resources.Length, 4);
        resources.WriteTo(data);

        var path = PathOf(name);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    /// <summary>A red rectangle as a Windows metafile, as Word and Excel save their previews.</summary>
    private static byte[] RedMetafile()
    {
        var file = Path.Combine(Path.GetTempPath(), $"artdock-{Guid.NewGuid():N}.emf");
        var bounds = new NativeRect { Right = 2000, Bottom = 1000 }; // in hundredths of a millimetre
        var dc = CreateEnhMetaFile(0, file, ref bounds, null);
        var brush = CreateSolidBrush(0x0000FF); // COLORREF is 0x00BBGGRR
        var area = new NativeRect { Right = 200, Bottom = 100 };
        FillRect(dc, ref area, brush);
        DeleteObject(brush);
        DeleteEnhMetaFile(CloseEnhMetaFile(dc));

        try
        {
            return File.ReadAllBytes(file);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static (byte B, byte G, byte R, byte A) Middle(ImageSource image)
    {
        var bitmap = new FormatConvertedBitmap((BitmapSource)image, PixelFormats.Bgra32, null, 0);
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(bitmap.PixelWidth / 2, bitmap.PixelHeight / 2, 1, 1), pixel, 4, 0);
        return (pixel[0], pixel[1], pixel[2], pixel[3]);
    }

    private static void AssertRedAndWide(ImageSource? image)
    {
        Assert.NotNull(image);
        Assert.True(Middle(image) is { A: 255, R: > 200, G: < 60, B: < 60 }, $"the middle is {Middle(image)}, not red");

        var bitmap = (BitmapSource)image;
        Assert.True(bitmap.PixelWidth > bitmap.PixelHeight * 1.5, $"a 2:1 file came back {bitmap.PixelWidth}×{bitmap.PixelHeight}");
        Assert.True(bitmap.PixelWidth <= 256, $"it came back {bitmap.PixelWidth} wide");
    }

    [Theory]
    [InlineData("page.pdf")]
    [InlineData("drawing.ai")]
    [InlineData("misnamed.dat")]
    public void APdf_IsDrawnByItsFirstPage(string name) => OnStaThread(() =>
    {
        var path = PathOf(name);
        File.WriteAllBytes(path, RedPdf());
        AssertRedAndWide(DrawnThumbnails.Draw(path, 128));
    });

    [Fact]
    public void ALargePdfPage_IsShrunkToFit() => OnStaThread(() =>
    {
        var path = PathOf("poster.pdf");
        File.WriteAllBytes(path, RedPdf(1600, 800));
        AssertRedAndWide(DrawnThumbnails.Draw(path, 128));
    });

    [Theory]
    [InlineData("slides.pptx", "docProps/thumbnail.jpeg", true)]
    [InlineData("sheet.xlsx", "docProps/thumbnail.png", false)]
    public void AnOfficeFile_IsDrawnByItsPreview(string name, string preview, bool jpeg) => OnStaThread(() =>
        AssertRedAndWide(DrawnThumbnails.Draw(OfficeFile(name, preview, RedPicture(jpeg)), 128)));

    [Fact]
    public void AnOfficeFile_WithAMetafilePreview_IsDrawn() => OnStaThread(() =>
        AssertRedAndWide(DrawnThumbnails.Draw(OfficeFile("letter.docx", "docProps/thumbnail.emf", RedMetafile()), 128)));

    [Theory]
    [InlineData("notes.odt", "Thumbnails/thumbnail.png")]
    [InlineData("painting.kra", "preview.png")]
    [InlineData("sketch.procreate", "QuickLook/Thumbnail.png")]
    [InlineData("made-up.format", "Thumbnails/thumbnail.png")]
    public void APackage_IsDrawnByAPreviewWhereFormatsKeepOne(string name, string preview) => OnStaThread(() =>
        AssertRedAndWide(DrawnThumbnails.Draw(Package(name, (preview, RedPicture(jpeg: false))), 128)));

    [Theory]
    [InlineData("layers.psd")]
    [InlineData("large.psb")]
    public void APhotoshopFile_IsDrawnByItsThumbnail(string name) => OnStaThread(() =>
        AssertRedAndWide(DrawnThumbnails.Draw(PhotoshopFile(name), 128)));

    private string SvgFile(string name, string svg, bool zipped = false)
    {
        var path = PathOf(name);
        var bytes = Encoding.UTF8.GetBytes(svg);
        if (zipped)
        {
            using var file = File.Create(path);
            using var gzip = new GZipStream(file, CompressionLevel.Optimal);
            gzip.Write(bytes);
        }
        else
        {
            File.WriteAllBytes(path, bytes);
        }

        return path;
    }

    private const string RedSvg =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 200 100\"><rect width=\"200\" height=\"100\" fill=\"#ff0000\"/></svg>";

    [Theory]
    [InlineData("logo.svg", false)]
    [InlineData("logo.svgz", true)]
    [InlineData("misnamed.txt", false)]
    public void AnSvg_IsDrawn(string name, bool zipped) => OnStaThread(() =>
        AssertRedAndWide(DrawnThumbnails.Draw(SvgFile(name, RedSvg, zipped), 128)));

    /// <summary>
    /// A document's own size says its shape — in any unit, without a view box, with a document
    /// type Illustrator writes — and a small icon is drawn up to the thumbnail's size, not left small.
    /// </summary>
    [Theory]
    [InlineData("width=\"200\" height=\"100\"")]
    [InlineData("width=\"20mm\" height=\"10mm\"")]
    [InlineData("width=\"2in\" height=\"1in\"")]
    [InlineData("width=\"24\" height=\"12\"")]
    [InlineData("width=\"2em\" height=\"1em\"")]
    public void AnSvg_TakesItsShapeFromItsSize(string size) => OnStaThread(() =>
    {
        var svg = "<?xml version=\"1.0\"?>\n<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\">\n"
                  + $"<svg xmlns=\"http://www.w3.org/2000/svg\" {size}><rect width=\"100%\" height=\"100%\" fill=\"red\"/></svg>";
        var image = DrawnThumbnails.Draw(SvgFile("sized.svg", svg), 128);

        AssertRedAndWide(image);
        Assert.Equal(256, ((BitmapSource)image!).PixelWidth);
    });

    [Fact]
    public void MarkupThatDrawsNothing_HasNoThumbnail() => OnStaThread(() =>
    {
        // Windows' renderer leaves text out, which would leave nothing to see.
        Assert.Null(DrawnThumbnails.Draw(SvgFile("words.svg",
            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 100 50\"><text x=\"0\" y=\"20\">Hello</text></svg>"), 128));

        Assert.Null(DrawnThumbnails.Draw(SvgFile("page.html", "<!DOCTYPE html><html><body><p>Hello</p></body></html>"), 128));
        Assert.Null(DrawnThumbnails.Draw(SvgFile("project.xml", "<Project><Item/></Project>"), 128));
        Assert.Null(DrawnThumbnails.Draw(SvgFile("broken.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect"), 128));
    });

    /// <summary>
    /// A pinned Photoshop file shows its preview whether or not Windows counts its type as a
    /// picture: Photoshop registers it as one, and without its thumbnail handler Windows then has
    /// nothing for it — which is how the dock first showed Photoshop files with their icons.
    /// </summary>
    [Fact]
    public void APinnedPhotoshopFile_ShowsItsPreview() => OnStaThread(() =>
    {
        var path = PhotoshopFile($"pinned-{Guid.NewGuid():N}.psd");
        AssertRedAndWide(ThumbnailWait.IconOnceMade(new DockItem { Id = "psd", Label = "PSD", TargetPath = path }));
    });

    private static (byte B, byte G, byte R, byte A) PixelAt(ImageSource image, double x, double y)
    {
        var bitmap = new FormatConvertedBitmap((BitmapSource)image, PixelFormats.Bgra32, null, 0);
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect((int)x, (int)y, 1, 1), pixel, 4, 0);
        return (pixel[0], pixel[1], pixel[2], pixel[3]);
    }

    private static BitmapSource Solid(uint bgra, int width, int height)
    {
        var bitmap = BitmapSource.Create(
            width, height, 96, 96, PixelFormats.Bgra32, null, Enumerable.Repeat(bgra, width * height).ToArray(), width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>
    /// The type icon is placed against the item's square: inside it from 0 to 1, a share of
    /// the square across, and at the ends of the sliders its middle on the square's edge.
    /// </summary>
    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(0.0, 0.0)]
    [InlineData(0.5, 0.25)]
    public void ATypeIcon_IsPlacedInsideTheItemsSquare(double across, double down)
    {
        var square = new Rect(4, 4, 42, 42);
        var placed = ThumbnailBadge.In(square, new ThumbnailBadge.Place(across, down));

        Assert.Equal(42 * ThumbnailBadge.Share, placed.Width, 6);
        Assert.True(square.Contains(placed), $"{placed} is not inside {square}");

        var margin = placed.Width * ThumbnailBadge.Margin;
        Assert.Equal(square.X + margin + (across * (square.Width - placed.Width - (2 * margin))), placed.X, 6);
        Assert.Equal(square.Y + margin + (down * (square.Height - placed.Height - (2 * margin))), placed.Y, 6);
    }

    [Fact]
    public void ATypeIcon_AtTheEndsOfTheSliders_HangsHalfOffTheItem()
    {
        var square = new Rect(4, 4, 42, 42);

        var past = ThumbnailBadge.In(square, new ThumbnailBadge.Place(1.5, 1.5));
        Assert.Equal(square.Right, past.X + (past.Width / 2), 6);
        Assert.Equal(square.Bottom, past.Y + (past.Height / 2), 6);

        var before = ThumbnailBadge.In(square, new ThumbnailBadge.Place(-0.5, -0.5));
        Assert.Equal(square.Left, before.X + (before.Width / 2), 6);
        Assert.Equal(square.Top, before.Y + (before.Height / 2), 6);
    }

    /// <summary>
    /// On the dock the item draws its type icon where it is put, and its thumbnail exactly where
    /// it was wherever that is — inside, or hanging off the item.
    /// </summary>
    [Fact]
    public void AnItemsThumbnail_StaysPut_WhereverItsTypeIconGoes() => OnStaThread(() =>
    {
        const int size = 50, canvas = 100, offset = 25;
        var item = new DockItem { Id = "typed", Label = "Typed", Icon = Solid(Red, 80, 40), TypeIcon = Solid(0xFF0000FF, 64, 64) };

        Int32Rect? thumbnail = null;
        foreach (var place in new[] { ThumbnailBadge.Place.Default, new(1.0, 1.0), new(0.0, 0.0), new(0.5, 0.5), new(1.5, 1.5), new(-0.5, 0.5) })
        {
            var visual = new DockItemVisual(item, size) { TypeIconPlace = place };
            visual.Measure(new Size(size, size));
            visual.Arrange(new Rect(offset, offset, size, size));

            var target = new RenderTargetBitmap(canvas, canvas, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var pixels = new uint[canvas * canvas];
            target.CopyPixels(pixels, canvas * 4, 0);

            Int32Rect Bounds(Func<uint, bool> matches)
            {
                int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
                for (var i = 0; i < pixels.Length; i++)
                {
                    if (matches(pixels[i]))
                    {
                        int x = i % canvas, y = i / canvas;
                        (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
                    }
                }

                return new Int32Rect(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
            }

            var red = Bounds(pixel => pixel == Red);
            var blue = Bounds(pixel => pixel == 0xFF0000FF);

            // The thumbnail's pixels the same for every place.
            thumbnail ??= red;
            Assert.Equal(thumbnail, red);

            // The type icon where it was put, against the item's square: its inset box, which the
            // thumbnail's left edge shows.
            var inset = size * DockItemVisual.IconInset;
            var expected = ThumbnailBadge.In(new Rect(inset, inset, size - (2 * inset), size - (2 * inset)), place);
            var squareLeft = red.X - inset;
            Assert.InRange(blue.X - squareLeft, expected.X - 1.5, expected.X + 1.5);
            Assert.InRange(blue.Width, expected.Width - 2, expected.Width + 2);
        }
    });

    /// <summary>
    /// An item shown by its file's thumbnail is given the file's type icon, and the thumbnail is
    /// left bare; an item shown by its icon has none.
    /// </summary>
    [Fact]
    public void APinnedFile_IsGivenItsTypesIcon_AndItsThumbnailIsLeftBare() => OnStaThread(() =>
    {
        var path = Package($"typed-{Guid.NewGuid():N}.xyz", ("Thumbnails/thumbnail.png", RedPicture(jpeg: false)));
        var pin = new DockItem { Id = "typed", Label = "Typed", TargetPath = path };

        var icon = ThumbnailWait.IconOnceMade(pin);
        AssertRedAndWide(icon);
        var bitmap = (BitmapSource)icon!;
        Assert.True(PixelAt(icon!, bitmap.PixelWidth - 3, bitmap.PixelHeight - 3) is { R: > 200, G: < 60, B: < 60 }, "the thumbnail's corner is not bare");
        Assert.NotNull(pin.TypeIcon);

        var asIcon = new DockItem { Id = "icon", Label = "Icon", TargetPath = path, UseIconNotThumbnail = true };
        PinnedAppsService.LoadIcon(asIcon);
        Assert.Null(asIcon.TypeIcon);

        var text = PathOf("plain.txt");
        File.WriteAllText(text, "hello");
        var plain = new DockItem { Id = "text", Label = "Text", TargetPath = text };
        PinnedAppsService.LoadIcon(plain);
        Assert.Null(plain.TypeIcon);
    });

    [Fact]
    public void AFileWithNothingToShow_HasNoThumbnail() => OnStaThread(() =>
    {
        var text = PathOf("notes.txt");
        File.WriteAllText(text, "hello");
        Assert.Null(DrawnThumbnails.Draw(text, 128));

        // Word, saved without a preview.
        var plain = Package("plain.docx", ("word/document.xml", "<w:document/>"u8.ToArray()));
        Assert.Null(DrawnThumbnails.Draw(plain, 128));

        var broken = PathOf("broken.pdf");
        File.WriteAllText(broken, "%PDF-1.4 and then nothing");
        Assert.Null(DrawnThumbnails.Draw(broken, 128));

        Assert.Null(DrawnThumbnails.Draw(_folder, 128));
        Assert.Null(DrawnThumbnails.Draw(PathOf("missing.pdf"), 128));
    });

    [Theory]
    [InlineData(".exe", false)]
    [InlineData(".lnk", false)]
    [InlineData(".zip", false)]
    [InlineData(".pdf", true)]
    [InlineData(".txt", true)]
    [InlineData("", true)]
    public void EveryTypeButProgramsLinksAndArchives_IsLookedInto(string extension, bool looked) =>
        Assert.Equal(looked, DrawnThumbnails.LooksInside(extension));

    /// <summary>
    /// The dock shows the file's icon at first, draws the thumbnail on a thread of its own, says
    /// so, and hands it over when asked again.
    /// </summary>
    [Fact]
    public void APinnedPdf_ArrivesAfterItsIcon() => OnStaThread(() =>
    {
        var path = PathOf($"arrives-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, RedPdf());
        var pin = new DockItem { Id = "pdf", Label = "PDF", TargetPath = path };

        using var drawn = new ManualResetEventSlim();
        void OnDrawn(string what)
        {
            if (what == path)
            {
                drawn.Set();
            }
        }

        PinnedAppsService.ThumbnailDrawn += OnDrawn;
        try
        {
            Assert.Null(PinnedAppsService.ThumbnailFor(pin));
            Assert.True(drawn.Wait(TimeSpan.FromSeconds(10)), "the thumbnail was never drawn");
            AssertRedAndWide(PinnedAppsService.ThumbnailFor(pin));
        }
        finally
        {
            PinnedAppsService.ThumbnailDrawn -= OnDrawn;
        }
    });

    /// <summary>
    /// A file of a type not known to carry a thumbnail is offered its icon instead only once one
    /// has been found in it.
    /// </summary>
    [Fact]
    public void AnUnknownType_HasAThumbnailOnceOneIsFound() => OnStaThread(() =>
    {
        var path = Package($"design-{Guid.NewGuid():N}.xyz", ("Thumbnails/thumbnail.png", RedPicture(jpeg: false)));
        var pin = new DockItem { Id = "xyz", Label = "XYZ", TargetPath = path };
        Assert.False(PinnedAppsService.HasThumbnail(path));

        using var drawn = new ManualResetEventSlim();
        void OnDrawn(string what)
        {
            if (what == path)
            {
                drawn.Set();
            }
        }

        PinnedAppsService.ThumbnailDrawn += OnDrawn;
        try
        {
            PinnedAppsService.ThumbnailFor(pin);
            Assert.True(drawn.Wait(TimeSpan.FromSeconds(10)), "the thumbnail was never drawn");
            Assert.True(PinnedAppsService.HasThumbnail(path));
        }
        finally
        {
            PinnedAppsService.ThumbnailDrawn -= OnDrawn;
        }
    });

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateEnhMetaFileW")]
    private static extern nint CreateEnhMetaFile(nint reference, string file, ref NativeRect bounds, string? description);

    [DllImport("gdi32.dll")]
    private static extern nint CloseEnhMetaFile(nint dc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteEnhMetaFile(nint metafile);

    [DllImport("gdi32.dll")]
    private static extern nint CreateSolidBrush(uint colour);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint handle);

    [DllImport("user32.dll")]
    private static extern int FillRect(nint dc, ref NativeRect area, nint brush);
}
