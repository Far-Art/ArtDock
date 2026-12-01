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
    public void AnOfficeFile_IsDrawnByItsPreview(string name, string preview, bool jpeg) => OnStaThread(() =>
        AssertRedAndWide(DrawnThumbnails.Draw(OfficeFile(name, preview, RedPicture(jpeg)), 128)));

    [Fact]
    public void AnOfficeFile_WithAMetafilePreview_IsDrawn() => OnStaThread(() =>
        AssertRedAndWide(DrawnThumbnails.Draw(OfficeFile("letter.docx", "docProps/thumbnail.emf", RedMetafile()), 128)));

    [Theory]
    [InlineData("notes.odt", "Thumbnails/thumbnail.png")]
    [InlineData("painting.kra", "preview.png")]
    [InlineData("sketch.procreate", "QuickLook/Thumbnail.png")]
    public void APackage_IsDrawnByAPreviewWhereFormatsKeepOne(string name, string preview) => OnStaThread(() =>
        AssertRedAndWide(DrawnThumbnails.Draw(Package(name, (preview, RedPicture(jpeg: false))), 128)));

    [Theory]
    [InlineData("layers.psd")]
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
    [InlineData("logo.svgz", true)]
    [InlineData("misnamed.txt", false)]
    public void AnSvg_IsDrawn(string name, bool zipped) => OnStaThread(() =>
        AssertRedAndWide(DrawnThumbnails.Draw(SvgFile(name, RedSvg, zipped), 128)));

    /// <summary>
    /// A document's own size says its shape — with a unit or without one, without a view box, with
    /// a document type Illustrator writes — and a small icon is drawn up to the thumbnail's size,
    /// not left small. One unit stands for all: the shape is the same in any of them.
    /// </summary>
    [Theory]
    [InlineData("width=\"20mm\" height=\"10mm\"")]
    [InlineData("width=\"24\" height=\"12\"")]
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

        Assert.Null(DrawnThumbnails.Draw(SvgFile("broken.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect"), 128));

        // Markup that is no SVG is no blank: it is drawn as the text it is.
        Assert.NotNull(DrawnThumbnails.Draw(SvgFile("page.html", "<!DOCTYPE html><html><body><p>Hello</p></body></html>"), 128));
        Assert.NotNull(DrawnThumbnails.Draw(SvgFile("project.xml", "<Project><Item/></Project>"), 128));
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
        Assert.Null(pin.TypeLabel);

        var asIcon = new DockItem { Id = "icon", Label = "Icon", TargetPath = path, UseIconNotThumbnail = true };
        PinnedAppsService.LoadIcon(asIcon);
        Assert.Null(asIcon.TypeIcon);

        var text = PathOf("plain.txt");
        File.WriteAllText(text, "hello");
        var plain = new DockItem { Id = "text", Label = "Text", TargetPath = text };
        PinnedAppsService.LoadIcon(plain);
        Assert.Null(plain.TypeIcon);
    });

    private const string WordNamespaces =
        "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" "
        + "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\"";

    private static byte[] Xml(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>A Word document of the given body, with a styles part that may make Normal run right to left.</summary>
    private string WordFile(string name, string body, bool normalRightToLeft = false) => Package(
        name,
        ("word/document.xml", Xml($"<w:document {WordNamespaces}><w:body>{body}</w:body></w:document>")),
        ("word/styles.xml", Xml(
            $"<w:styles {WordNamespaces}>"
            + "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/>"
            + (normalRightToLeft ? "<w:pPr><w:bidi/></w:pPr>" : "") + "</w:style>"
            + "<w:style w:type=\"paragraph\" w:styleId=\"1\"><w:name w:val=\"heading 1\"/><w:basedOn w:val=\"Normal\"/></w:style>"
            + "</w:styles>")));

    private static string Paragraph(string text, string properties = "") =>
        $"<w:p><w:pPr>{properties}</w:pPr><w:r><w:t>{text}</w:t></w:r></w:p>";

    /// <summary>Every pixel of a drawn page, as straight BGRA.</summary>
    private static (uint[] Pixels, int Width, int Height) PixelsOf(ImageSource image)
    {
        var bitmap = new FormatConvertedBitmap((BitmapSource)image, PixelFormats.Bgra32, null, 0);
        var pixels = new uint[bitmap.PixelWidth * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return (pixels, bitmap.PixelWidth, bitmap.PixelHeight);
    }

    /// <summary>A bar's grey, light or dark, told from the white page and its pale edge.</summary>
    private static bool IsInk(uint pixel) => ((pixel >> 16) & 0xFF) < 200;

    /// <summary>The darkest grey: a heading's or a title's.</summary>
    private static bool IsDark(uint pixel) => ((pixel >> 16) & 0xFF) < 130;

    /// <summary>
    /// A Word document saved without a preview is drawn as its first page: an A4 page, white
    /// inside its edge, its heading in the dark grey at the top and its text below in bars.
    /// </summary>
    [Fact]
    public void AWordDocument_WithNoPreview_IsDrawnAsItsFirstPage() => OnStaThread(() =>
    {
        var body = Paragraph("A title for the page", "<w:pStyle w:val=\"1\"/>")
                   + Paragraph(new string('x', 300))
                   + Paragraph("an item in a list", "<w:numPr><w:ilvl w:val=\"0\"/></w:numPr>")
                   + "<w:tbl><w:tr><w:tc>" + Paragraph("cell") + "</w:tc><w:tc>" + Paragraph("another") + "</w:tc></w:tr></w:tbl>"
                   + "<w:p><w:r><w:drawing><wp:inline><wp:extent cx=\"2743200\" cy=\"1371600\"/></wp:inline></w:drawing></w:r></w:p>";

        var image = DrawnThumbnails.Draw(WordFile("letter.docx", body), 128);

        Assert.NotNull(image);
        var (pixels, width, height) = PixelsOf(image);
        Assert.Equal((181, 256), (width, height));
        Assert.Equal(0xFFFFFFFFu, pixels[(height / 2 * width) + 4]);

        var firstDark = Array.FindIndex(pixels, IsDark) / width;
        Assert.InRange(firstDark, 1, height / 4);
        Assert.True(pixels.Count(IsInk) > 500, "hardly anything was drawn on the page");
    });

    /// <summary>
    /// A Hebrew document runs right to left by its Normal style, not by each paragraph: its short
    /// line is drawn against the right margin, as Word shows it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWordParagraph_StartsFromTheSideItsLanguageDoes(bool rightToLeft) => OnStaThread(() =>
    {
        var image = DrawnThumbnails.Draw(WordFile($"short-{rightToLeft}.docx", Paragraph("short"), rightToLeft), 128);

        Assert.NotNull(image);
        var (pixels, width, _) = PixelsOf(image);
        var row = Array.FindIndex(pixels, IsInk) / width;
        var inkAcross = Enumerable.Range(0, width).Where(x => IsInk(pixels[(row * width) + x])).ToList();

        Assert.True(rightToLeft ? inkAcross.Min() > width / 2 : inkAcross.Max() < width / 2,
            $"the line runs from {inkAcross.Min()} to {inkAcross.Max()} on a page {width} wide");
    });

    /// <summary>
    /// An Excel workbook with no preview is drawn as its first sheet: a landscape grid with a bar
    /// where each cell holds something, mirrored for a right-to-left sheet.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnExcelWorkbook_WithNoPreview_IsDrawnAsItsFirstSheet(bool rightToLeft) => OnStaThread(() =>
    {
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var path = Package(
            $"sheet-{rightToLeft}.xlsx",
            ("xl/workbook.xml", Xml($"<workbook xmlns=\"{main}\" xmlns:r=\"{relationships}\"><sheets><sheet name=\"One\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>")),
            ("xl/_rels/workbook.xml.rels", Xml("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\" Type=\"x\"/></Relationships>")),
            ("xl/sharedStrings.xml", Xml($"<sst xmlns=\"{main}\"><si><t>A heading</t></si></sst>")),
            ("xl/worksheets/sheet1.xml", Xml(
                $"<worksheet xmlns=\"{main}\"><sheetViews><sheetView rightToLeft=\"{(rightToLeft ? 1 : 0)}\"/></sheetViews>"
                + "<sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c></row><row r=\"2\"><c r=\"B2\"><v>42</v></c></row></sheetData></worksheet>")));

        var image = DrawnThumbnails.Draw(path, 128);

        Assert.NotNull(image);
        var (pixels, width, height) = PixelsOf(image);
        Assert.True(width > height, $"a sheet came back {width}×{height}");

        // A1's bar, in the first row, at the start of the sheet's first column.
        var middleOfFirstRow = (int)(height * 0.052 / 2);
        var inkInFirstRow = Enumerable.Range(0, width).Where(x => IsInk(pixels[(middleOfFirstRow * width) + x])).ToList();
        Assert.NotEmpty(inkInFirstRow);
        Assert.True(rightToLeft ? inkInFirstRow.Min() > width * 0.75 : inkInFirstRow.Max() < width * 0.25,
            $"A1's bar runs from {inkInFirstRow.Min()} to {inkInFirstRow.Max()} on a sheet {width} wide");
    });

    /// <summary>A PowerPoint presentation with no preview is drawn as its first slide: its title as dark bars where its box sits.</summary>
    [Fact]
    public void APresentation_WithNoPreview_IsDrawnAsItsFirstSlide() => OnStaThread(() =>
    {
        const string presentation = "http://schemas.openxmlformats.org/presentationml/2006/main";
        const string drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
        const string relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var path = Package(
            "deck.pptx",
            ("ppt/presentation.xml", Xml($"<p:presentation xmlns:p=\"{presentation}\" xmlns:r=\"{relationships}\"><p:sldIdLst><p:sldId id=\"256\" r:id=\"rId2\"/></p:sldIdLst><p:sldSz cx=\"12192000\" cy=\"6858000\"/></p:presentation>")),
            ("ppt/_rels/presentation.xml.rels", Xml("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId2\" Target=\"slides/slide1.xml\" Type=\"x\"/></Relationships>")),
            ("ppt/slides/slide1.xml", Xml(
                $"<p:sld xmlns:p=\"{presentation}\" xmlns:a=\"{drawing}\"><p:cSld><p:spTree>"
                + "<p:sp><p:nvSpPr><p:nvPr><p:ph type=\"title\"/></p:nvPr></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"6096000\" y=\"3429000\"/><a:ext cx=\"6096000\" cy=\"3429000\"/></a:xfrm></p:spPr>"
                + "<p:txBody><a:p><a:r><a:t>A title</a:t></a:r></a:p></p:txBody></p:sp>"
                + "</p:spTree></p:cSld></p:sld>")));

        var image = DrawnThumbnails.Draw(path, 128);

        Assert.NotNull(image);
        var (pixels, width, height) = PixelsOf(image);
        Assert.Equal((256, 144), (width, height));

        // Only in the box's quarter: the bottom right.
        var dark = Enumerable.Range(0, pixels.Length).Where(i => IsDark(pixels[i])).ToList();
        Assert.NotEmpty(dark);
        Assert.All(dark, i => Assert.True(i % width >= width / 2 && i / width >= height / 2, $"a title bar at {i % width},{i / width}"));
    });

    /// <summary>A plain file shown by its icon is labelled with its type, in capitals, at most five letters.</summary>
    [Theory]
    [InlineData("notes.md", "MD")]
    [InlineData("report.PDFX", "PDFX")]
    [InlineData("drawing.procreatex", "PROCR")]
    public void APlainFile_IsLabelledWithItsType(string name, string expected) => OnStaThread(() =>
    {
        var path = PathOf(name);
        File.WriteAllText(path, "hello");
        var pin = new DockItem { Id = name, Label = name, TargetPath = path };

        PinnedAppsService.LoadIcon(pin);

        Assert.Equal(expected, pin.TypeLabel);
        Assert.Null(pin.TypeIcon);
    });

    /// <summary>
    /// Only a plain file is: not a program, a shortcut, a folder, a file with no extension, an item
    /// given an image of its own, or a Store app.
    /// </summary>
    [Fact]
    public void WhatIsNotAPlainFile_IsNotLabelled()
    {
        var bare = PathOf("README");
        File.WriteAllText(bare, "hello");
        var chosen = PathOf("chosen.txt");
        File.WriteAllText(chosen, "hello");

        DockItem[] unlabelled =
        [
            new() { Id = "program", Label = "Notepad", TargetPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe") },
            new() { Id = "shortcut", Label = "Shortcut", TargetPath = PathOf("Something.lnk") },
            new() { Id = "address", Label = "Address", TargetPath = PathOf("Somewhere.url") },
            new() { Id = "folder", Label = "Folder", TargetPath = _folder },
            new() { Id = "bare", Label = "Bare", TargetPath = bare },
            new() { Id = "chosen", Label = "Chosen", TargetPath = chosen, IconPath = PathOf("picture.png") },
            new() { Id = "store", Label = "Store", Aumid = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App" },
            new() { Id = "web", Label = "Web", TargetPath = "https://example.com/page.html" },
        ];

        Assert.All(unlabelled, pin => Assert.Null(PinnedAppsService.TypeLabelOf(pin)));
    }

    /// <summary>
    /// On the dock the label is a dark pill centred where the type's icon would hang, off the
    /// item's bottom-right corner, and the icon elsewhere is drawn as it is without one.
    /// </summary>
    [Fact]
    public void ALabelledItem_DrawsItsTypeWhereTheTypeIconWouldBe() => OnStaThread(() =>
    {
        const int size = 50, canvas = 60;
        const uint blue = 0xFF0000FF;

        uint[] Render(string? label)
        {
            var item = new DockItem { Id = "labelled", Label = "Labelled", Icon = Solid(blue, 64, 64), TypeLabel = label };
            var visual = new DockItemVisual(item, size);
            visual.Measure(new Size(size, size));
            visual.Arrange(new Rect(0, 0, size, size));
            var target = new RenderTargetBitmap(canvas, canvas, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var pixels = new uint[canvas * canvas];
            target.CopyPixels(pixels, canvas * 4, 0);
            return pixels;
        }

        var labelled = Render("PDF");
        var plain = Render(null);

        var inset = size * DockItemVisual.IconInset;
        var square = new Rect(inset, inset, size - (2 * inset), size - (2 * inset));
        var spot = ThumbnailBadge.In(square, ThumbnailBadge.Place.Default);
        var labelHeight = square.Height * DockItemVisual.TypeLabelHeight;
        uint At(uint[] pixels, double x, double y) => pixels[((int)y * canvas) + (int)x];
        bool IsDarkGrey(uint pixel) => ((pixel >> 16) & 0xFF) < 90 && (pixel & 0xFF) < 90 && pixel >> 24 > 200;

        // The pill centred on the type icon's spot — above its letters, over the icon, and below
        // them, past it — where the plain item is its icon's blue, and then nothing.
        var middle = spot.X + (spot.Width / 2);
        var above = spot.Y + (spot.Height / 2) - (labelHeight * 0.38);
        var below = spot.Y + (spot.Height / 2) + (labelHeight * 0.38);
        Assert.True(IsDarkGrey(At(labelled, middle, above)), "no label over the icon's corner");
        Assert.Equal(blue, At(plain, middle, above));
        Assert.True(IsDarkGrey(At(labelled, middle, below)), "the label does not hang off the icon");
        Assert.Equal(0u, At(plain, middle, below) >> 24);

        // The bottom of the icon away from the corner, where nothing is drawn over it, is its own.
        Assert.Equal(blue, At(labelled, square.X + 6, square.Bottom - (labelHeight * 0.3)));

        // Above it, the icon untouched.
        Assert.Equal(At(plain, size / 2.0, size / 3.0), At(labelled, size / 2.0, size / 3.0));
        Assert.Equal(blue, At(labelled, size / 2.0, size / 3.0));
    });

    /// <summary>
    /// How a file shows its type follows its item's choice — hidden, the type's icon, or the
    /// badge, on a thumbnail and on an icon alike — and, with none chosen, is its own: the type's
    /// icon on a thumbnail, the badge on an icon. A pin from a settings file written before the
    /// choice has none, and keeps none when copied.
    /// </summary>
    [Fact]
    public void AFilesType_IsShownAsItsItemChooses() => OnStaThread(() =>
    {
        var text = PathOf("marked.md");
        File.WriteAllText(text, "hello");
        var thumbnailed = Package($"marked-{Guid.NewGuid():N}.xyz", ("Thumbnails/thumbnail.png", RedPicture(jpeg: false)));

        DockItem Pin(string path, string? choice) =>
            PinnedAppsService.ToDockItem(new PinnedAppSetting { Id = Guid.NewGuid().ToString("N"), Label = "x", TargetPath = path, FileType = choice });

        // An icon: the badge unless chosen otherwise.
        var own = Pin(text, null);
        PinnedAppsService.LoadIcon(own);
        Assert.Equal(("MD", false), (own.TypeLabel, own.TypeIcon is not null));

        var iconOnIcon = Pin(text, "Icon");
        Assert.NotNull(PinnedAppsService.LoadIcon(iconOnIcon));
        Assert.Equal((null, true), (iconOnIcon.TypeLabel, iconOnIcon.TypeIcon is not null));

        var hidden = Pin(text, "hidden");
        PinnedAppsService.LoadIcon(hidden);
        Assert.Equal((null, false), (hidden.TypeLabel, hidden.TypeIcon is not null));

        // A thumbnail: the type's icon unless chosen otherwise.
        var thumbnailOwn = Pin(thumbnailed, null);
        AssertRedAndWide(ThumbnailWait.IconOnceMade(thumbnailOwn));
        Assert.Equal((null, true), (thumbnailOwn.TypeLabel, thumbnailOwn.TypeIcon is not null));

        var badgeOnThumbnail = Pin(thumbnailed, "Badge");
        AssertRedAndWide(PinnedAppsService.LoadIcon(badgeOnThumbnail));
        Assert.Equal(("XYZ", false), (badgeOnThumbnail.TypeLabel, badgeOnThumbnail.TypeIcon is not null));

        var hiddenThumbnail = Pin(thumbnailed, "Hidden");
        AssertRedAndWide(PinnedAppsService.LoadIcon(hiddenThumbnail));
        Assert.Equal((null, false), (hiddenThumbnail.TypeLabel, hiddenThumbnail.TypeIcon is not null));

        // A name not known is no choice; a choice survives a copy, as no choice does.
        Assert.Null(Pin(text, "Sparkles").FileTypeMark);
        var fromBefore = System.Text.Json.JsonSerializer.Deserialize<PinnedAppSetting>("{\"Id\":\"old\",\"Label\":\"Old\",\"TargetPath\":\"C:\\\\a.md\"}")!;
        Assert.Null(fromBefore.FileType);
        Assert.Null(fromBefore.Clone().FileType);
        Assert.Equal("Badge", new PinnedAppSetting { Id = "x", Label = "x", FileType = "Badge" }.Clone().FileType);
        Assert.DoesNotContain("FileType", System.Text.Json.JsonSerializer.Serialize(fromBefore));
    });

    /// <summary>
    /// The item editor's boxes, clicked, change the item on the dock in place: its choices are
    /// flipped and its picture read again — thumbnail or icon, with its type or without — and set
    /// back, it is as it was.
    /// </summary>
    [Fact]
    public void AnItemsLook_FollowsItsChoicesInPlace() => OnStaThread(() =>
    {
        var item = new DockItem
        {
            Id = "toggled",
            Label = "Toggled",
            TargetPath = Package($"toggled-{Guid.NewGuid():N}.xyz", ("Thumbnails/thumbnail.png", RedPicture(jpeg: false)))
        };
        var thumbnail = ThumbnailWait.IconOnceMade(item);
        AssertRedAndWide(thumbnail);
        Assert.NotNull(item.TypeIcon);

        // By its icon: the type's label in place of the type's icon.
        item.UseIconNotThumbnail = true;
        var icon = PinnedAppsService.LoadIcon(item);
        Assert.NotNull(icon);
        Assert.NotSame(thumbnail, icon);
        Assert.Null(item.TypeIcon);
        Assert.Equal("XYZ", item.TypeLabel);

        // And without its type.
        item.FileTypeMark = FileTypeMark.Hidden;
        PinnedAppsService.LoadIcon(item);
        Assert.Null(item.TypeLabel);

        // Back as it was: the thumbnail, kept, and its type's icon.
        item.UseIconNotThumbnail = false;
        item.FileTypeMark = null;
        Assert.Same(thumbnail, PinnedAppsService.LoadIcon(item));
        Assert.NotNull(item.TypeIcon);
    });

    [Theory]
    [InlineData(new byte[] { 0x68, 0x65, 0x6C, 0x6C, 0x6F, 0x0D, 0x0A, 0x09, 0x78 }, true)]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x68, 0x00, 0x69, 0x00 }, true)]
    [InlineData(new byte[] { 0xD7, 0xA9, 0xD7, 0x9C, 0xD7, 0x95, 0xD7, 0x9D }, true)]
    [InlineData(new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00 }, false)]
    [InlineData(new byte[] { 0x01, 0x02, 0x03, 0x04, 0x41 }, false)]
    [InlineData(new byte[0], false)]
    public void TextIsToldByWhatAFileHolds(byte[] head, bool text) =>
        Assert.Equal(text, DrawnThumbnails.IsText(head));

    private string TextFile(string name, string text)
    {
        var path = PathOf(name);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>
    /// A page's lines, top to bottom: the row each starts on, where its ink starts and ends across,
    /// and whether any of it is the dark grey — a run of rows with ink in them being one line.
    /// </summary>
    private static List<(int Row, int From, int To, bool Dark)> Lines(ImageSource image)
    {
        var (pixels, width, height) = PixelsOf(image);
        var lines = new List<(int Row, int From, int To, bool Dark)>();
        var last = -2;
        for (var y = 1; y < height - 1; y++)
        {
            var ink = Enumerable.Range(1, width - 2).Where(x => IsInk(pixels[(y * width) + x])).ToList();
            if (ink.Count == 0)
            {
                continue;
            }

            var dark = ink.Any(x => IsDark(pixels[(y * width) + x]));
            if (y == last + 1)
            {
                var line = lines[^1];
                lines[^1] = (line.Row, Math.Min(line.From, ink.Min()), Math.Max(line.To, ink.Max()), line.Dark || dark);
            }
            else
            {
                lines.Add((y, ink.Min(), ink.Max(), dark));
            }

            last = y;
        }

        return lines;
    }

    /// <summary>
    /// A text file is drawn as a page of its lines: each where it is indented, as long as it runs,
    /// a blank line a gap — so a nested line starts further in than the one above it.
    /// </summary>
    [Fact]
    public void ATextFile_IsDrawnAsAPageOfItsLines() => OnStaThread(() =>
    {
        var image = DrawnThumbnails.Draw(TextFile("code.cs", "class Example\n{\n        int value = 42;\n\nshort\n"), 128);

        Assert.NotNull(image);
        var lines = Lines(image);
        Assert.Equal(4, lines.Count);
        Assert.True(lines[2].From > lines[0].From + 5, $"the indented line starts at {lines[2].From}, the first at {lines[0].From}");
        Assert.True(lines[3].Row - lines[2].Row > lines[1].Row - lines[0].Row, "the blank line left no gap");
        Assert.True(lines[1].To - lines[1].From < lines[0].To - lines[0].From, "a one-letter line is as long as a long one");
    });

    [Fact]
    public void AHebrewLine_StartsFromTheRight() => OnStaThread(() =>
    {
        var image = DrawnThumbnails.Draw(TextFile("hebrew.txt", "שלום\nhello\n"), 128);

        Assert.NotNull(image);
        var (_, width, _) = PixelsOf(image);
        var lines = Lines(image);
        Assert.True(lines[0].From > width / 2, $"the Hebrew line runs from {lines[0].From} to {lines[0].To}");
        Assert.True(lines[1].To < width / 2, $"the English line runs from {lines[1].From} to {lines[1].To}");
    });

    [Fact]
    public void AMarkdownHeading_IsDrawnDarker() => OnStaThread(() =>
    {
        var markdown = Lines(DrawnThumbnails.Draw(TextFile("notes.md", "# A heading\nsome text\n"), 128)!);
        Assert.True(markdown[0].Dark && !markdown[1].Dark);

        // Not in a file that is not Markdown, where # starts a comment as often as not.
        var script = Lines(DrawnThumbnails.Draw(TextFile("script.py", "# a comment\nprint()\n"), 128)!);
        Assert.False(script[0].Dark);
    });

    /// <summary>Markup that is no SVG — HTML, which is seldom good XML — is drawn as text rather than left out.</summary>
    [Fact]
    public void Html_IsDrawnAsText() => OnStaThread(() =>
    {
        var image = DrawnThumbnails.Draw(TextFile("page.html", "<!DOCTYPE html>\n<html>\n<body>\n<p>Unclosed\n<br>\n</body>\n"), 128);
        Assert.NotNull(image);
        Assert.Equal(6, Lines(image).Count);
    });

    /// <summary>A script Windows runs keeps its icon, as a program does; a file of no text keeps its own.</summary>
    [Fact]
    public void AScriptOrABinaryFile_HasNoTextPage() => OnStaThread(() =>
    {
        Assert.False(PinnedAppsService.HasThumbnail(TextFile("run.bat", "@echo off\necho hello\n")));

        var binary = PathOf("data.bin");
        File.WriteAllBytes(binary, [0x00, 0x01, 0x02, 0x03, 0x41, 0x42]);
        Assert.Null(DrawnThumbnails.Draw(binary, 128));
    });

    [Fact]
    public void AFileWithNothingToShow_HasNoThumbnail() => OnStaThread(() =>
    {
        // A package that is no Office document, with no preview in it.
        var plain = Package("plain.zipped", ("readme.txt", "hello"u8.ToArray()));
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

        var drawn = new ManualResetEventSlim();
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

        var drawn = new ManualResetEventSlim();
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
