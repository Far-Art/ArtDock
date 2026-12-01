using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace ArtDock.Services;

/// <summary>
/// Thumbnails the dock makes itself, for files Windows shows no thumbnail of unless a program
/// adds one: a PDF's first page, an SVG drawn, and the preview picture a file carries inside it.
/// </summary>
/// <remarks>
/// <para>
/// Told apart by what the file starts with, not by its name, so any file in one of the
/// containers below is shown whatever it is called: a PDF (an Illustrator file too, saved
/// PDF-compatible by default), a Photoshop file, or a ZIP package with a preview where formats
/// keep one — Office's, Visio's, XPS's and 3MF's by the package's own relationship, and
/// LibreOffice's, OpenRaster's, Krita's, Procreate's and Sketch's at their fixed names — or an
/// SVG, plain or gzipped, which has no preview because it is a drawing already. There is
/// no one standard for a thumbnail inside a file; these are the common ones.
/// </para>
/// <para>
/// Slow enough to keep off the thread that draws the dock — a PDF's page is rendered — so
/// <see cref="Draw"/> blocks, and is called from a thread of its own
/// (<see cref="PinnedAppsService.ThumbnailFor"/>).
/// </para>
/// <para>
/// A file OneDrive keeps only in the cloud is left alone: opening it to read would download it.
/// Windows' own thumbnail of such a file comes from the cloud provider, which the dock cannot ask.
/// </para>
/// </remarks>
public static class DrawnThumbnails
{
    /// <summary>
    /// Types known to carry something to show, almost always: PDFs and Illustrator files, Office's
    /// (PowerPoint always saves a preview; Word and Excel only when asked to), Photoshop's.
    /// The item editor offers the icon instead for these before anything is drawn.
    /// </summary>
    private static readonly HashSet<string> KnownTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".ai",
        ".docx", ".docm", ".dotx", ".dotm",
        ".xlsx", ".xlsm", ".xltx", ".xltm",
        ".pptx", ".pptm", ".potx", ".potm", ".ppsx", ".ppsm",
        ".vsdx", ".vsdm",
        ".odt", ".ods", ".odp", ".odg",
        ".psd", ".psb",
        ".kra", ".ora", ".procreate", ".sketch",
        ".svg", ".svgz"
    };

    /// <summary>
    /// Types never looked into: programs and links, which stand for what they start, and plain
    /// archives, which hold no preview and whose directory can be large to read.
    /// </summary>
    private static readonly HashSet<string> NeverTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lnk", ".url", ".exe", ".com", ".scr", ".msi", ".dll", ".sys", ".zip", ".jar", ".apk", ".nupkg"
    };

    /// <summary>Where formats that do not say keep their preview in a ZIP package, tried in turn.</summary>
    private static readonly string[] PreviewEntries =
    [
        "Thumbnails/thumbnail.png", // LibreOffice, OpenRaster
        "preview.png",              // Krita
        "QuickLook/Thumbnail.png",  // Procreate
        "previews/preview.png",     // Sketch
        "docProps/thumbnail.jpeg"   // Office, where the relationship is missing
    ];

    private const string ThumbnailRelationship =
        "http://schemas.openxmlformats.org/package/2006/relationships/metadata/thumbnail";

    private static readonly XNamespace Relationships =
        "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>Photoshop's thumbnail resource, a JPEG; the older 1033 is the same with its colours the other way round.</summary>
    private const ushort PhotoshopThumbnail = 1036;

    /// <summary><c>FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS</c>, <c>FILE_ATTRIBUTE_RECALL_ON_OPEN</c> and <c>FILE_ATTRIBUTE_OFFLINE</c>: a file whose contents are not on this machine.</summary>
    private const FileAttributes NotHere = (FileAttributes)0x0040_0000 | (FileAttributes)0x0004_0000 | FileAttributes.Offline;

    /// <summary>Whether the dock looks inside a type of file for a thumbnail: every type but programs, links and archives.</summary>
    /// <param name="extension">The extension, with its dot: <c>.pdf</c>; empty for none.</param>
    public static bool LooksInside(string extension) => !NeverTypes.Contains(extension);

    /// <summary>Whether a type of file is known to carry a thumbnail the dock can show, before it is looked into.</summary>
    public static bool Known(string extension) => KnownTypes.Contains(extension);

    /// <summary>
    /// Draws a file's thumbnail, its longer side at most twice <paramref name="pixelSize"/>, as
    /// Windows' thumbnail cache gives a picture's. Blocks; never on the dock's thread.
    /// </summary>
    /// <returns>A frozen image, or null for a file with nothing to show, one in the cloud, or one that could not be read.</returns>
    public static ImageSource? Draw(string path, int pixelSize)
    {
        var longest = pixelSize * 2;
        try
        {
            if ((File.GetAttributes(path) & (NotHere | FileAttributes.Directory)) != 0)
            {
                return null;
            }

            // Enough to tell text from what is not.
            var start = new byte[4096];
            int read;
            using (var file = OpenShared(path))
            {
                read = file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
            }

            var head = start.AsSpan(0, read);
            return head.StartsWith("%PDF"u8) ? PdfFirstPage(path, longest)
                : head.StartsWith("8BPS"u8) ? PhotoshopPreview(path, longest)
                : head.StartsWith("PK\x03\x04"u8) ? PackagePreview(path, longest)
                : head.StartsWith(Gzip) ? SvgPicture(ReadMarkup(path, zipped: true), longest)
                : IsMarkup(head) ? MarkupPicture(path, longest)
                : IsText(head) ? TextPage(path, longest)
                : null;
        }
        catch (Exception)
        {
            // A file is whatever is on disk under the name: a PDF with a password, an .ai saved
            // without PDF compatibility, a damaged archive, a file locked or gone. Any of them
            // keeps its icon; none of them may take the dock down from a thread of its own.
            return null;
        }
    }

    /// <summary>Opened for reading without standing in the way of the program that has it open.</summary>
    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>The first page, on white as a reader shows it, by the renderer Windows has.</summary>
    private static ImageSource? PdfFirstPage(string path, int longest)
    {
        using var file = OpenShared(path);
        var document = PdfDocument.LoadFromStreamAsync(file.AsRandomAccessStream()).AsTask().GetAwaiter().GetResult();
        if (document.PageCount == 0)
        {
            return null;
        }

        using var page = document.GetPage(0);

        // With the page's rotation and crop box taken in.
        var (width, height) = Fit(page.Size.Width, page.Size.Height, longest);
        var options = new PdfPageRenderOptions
        {
            DestinationWidth = (uint)width,
            DestinationHeight = (uint)height,
            BackgroundColor = new Windows.UI.Color { A = 255, R = 255, G = 255, B = 255 }
        };

        using var rendered = new InMemoryRandomAccessStream();
        page.RenderToStreamAsync(rendered, options).AsTask().GetAwaiter().GetResult();

        using var png = new MemoryStream();
        rendered.AsStreamForRead().CopyTo(png);
        return Decode(png.ToArray(), longest);
    }

    /// <summary>
    /// The preview picture in a ZIP package: the one an Open Packaging package names by its
    /// relationship — PowerPoint's a JPEG, Word's and Excel's a metafile — or else the first of
    /// <see cref="PreviewEntries"/> it has.
    /// </summary>
    private static ImageSource? PackagePreview(string path, int longest)
    {
        using var file = OpenShared(path);
        using var package = new ZipArchive(file, ZipArchiveMode.Read);

        // Names compared as Windows would, since packages are written by many hands.
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var each in package.Entries)
        {
            entries.TryAdd(each.FullName, each);
        }

        ZipArchiveEntry? entry = null;
        if (entries.TryGetValue("_rels/.rels", out var rels))
        {
            string? target;
            using (var stream = rels.Open())
            {
                target = XDocument.Load(stream)
                    .Root?
                    .Elements(Relationships + "Relationship")
                    .FirstOrDefault(relationship => (string?)relationship.Attribute("Type") == ThumbnailRelationship)?
                    .Attribute("Target")?.Value;
            }

            if (target is { Length: > 0 })
            {
                entries.TryGetValue(Uri.UnescapeDataString(target.TrimStart('/')), out entry);
            }
        }

        entry ??= PreviewEntries.Select(name => entries.GetValueOrDefault(name)).FirstOrDefault(found => found is not null);
        if (entry is null)
        {
            // No preview saved: an Office document's first page is drawn from the document.
            return OfficePages.Draw(entries, longest);
        }

        using var picture = new MemoryStream();
        using (var stream = entry.Open())
        {
            stream.CopyTo(picture);
        }

        var extension = Path.GetExtension(entry.Name);
        return extension.Equals(".emf", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".wmf", StringComparison.OrdinalIgnoreCase)
            ? Metafile(picture, longest)
            : Decode(picture.ToArray(), longest);
    }

    /// <summary>
    /// The JPEG in a Photoshop file's image resources, which come before any of its layers: read
    /// from the start of the file however large it is.
    /// </summary>
    private static ImageSource? PhotoshopPreview(string path, int longest)
    {
        using var file = OpenShared(path);
        using var reader = new BinaryReader(file);

        // The header: the signature, the version, and the image's size and kind, all big-endian.
        if (ReadUInt32(reader) != 0x3842_5053) // 8BPS
        {
            return null;
        }

        file.Seek(26, SeekOrigin.Begin);

        // The colour mode's data, then the image resources, each after its length.
        file.Seek(ReadUInt32(reader), SeekOrigin.Current);
        var resourcesEnd = file.Position + 4 + ReadUInt32(reader);

        while (file.Position + 12 <= resourcesEnd)
        {
            reader.ReadUInt32(); // 8BIM
            var id = ReadUInt16(reader);

            // A name, as a length and that many bytes, padded to an even count.
            var nameLength = reader.ReadByte();
            file.Seek(nameLength + ((nameLength + 1) % 2), SeekOrigin.Current);

            var size = ReadUInt32(reader);
            var next = file.Position + size + (size % 2);

            // 28 bytes of what the JPEG is, then the JPEG.
            if (id == PhotoshopThumbnail && size > 28)
            {
                file.Seek(28, SeekOrigin.Current);
                return Decode(reader.ReadBytes((int)size - 28), longest);
            }

            file.Seek(next, SeekOrigin.Begin);
        }

        return null;
    }

    /// <summary>How a gzipped file starts.</summary>
    private static ReadOnlySpan<byte> Gzip => [0x1F, 0x8B];

    /// <summary>UTF-8's byte order mark.</summary>
    private static ReadOnlySpan<byte> ByteOrderMark => [0xEF, 0xBB, 0xBF];

    /// <summary>How UTF-16 marks itself at a file's start, little-end first and big.</summary>
    private static ReadOnlySpan<byte> Utf16Little => [0xFF, 0xFE];

    private static ReadOnlySpan<byte> Utf16Big => [0xFE, 0xFF];

    /// <summary>A text file's first page, its lines as bars; a Markdown file's headings darker.</summary>
    private static ImageSource TextPage(string path, int longest) =>
        OfficePages.TextPage(path, longest, Path.GetExtension(path).ToLowerInvariant() is ".md" or ".markdown");

    /// <summary>What a reading gives, or null where it throws: HTML, as often as not, is no good XML.</summary>
    private static T? Quietly<T>(Func<T?> draw) where T : class
    {
        try
        {
            return draw();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a file's start is text: marked as UTF-16, or with no zero byte and hardly a control
    /// character but tabs and line ends in it — in any encoding that writes letters as bytes.
    /// </summary>
    public static bool IsText(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith(Utf16Little) || head.StartsWith(Utf16Big))
        {
            return true;
        }

        if (head.IsEmpty || head.Contains((byte)0))
        {
            return false;
        }

        var control = 0;
        foreach (var b in head)
        {
            if (b < 0x20 && b is not (0x09 or 0x0A or 0x0D or 0x0C))
            {
                control++;
            }
        }

        return control * 100 <= head.Length;
    }

    /// <summary>The most of an SVG read, unpacked: a picture, not a data set.</summary>
    private const int SvgLimit = 16 * 1024 * 1024;

    /// <summary>Whether a file's start is markup: a <c>&lt;</c> after any byte order mark and white space.</summary>
    private static bool IsMarkup(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith(ByteOrderMark))
        {
            head = head[3..];
        }

        head = head.TrimStart(" \t\r\n"u8);
        return head.Length > 0 && head[0] == (byte)'<';
    }

    /// <summary>
    /// A file of markup: an SVG drawn, or — for markup that is no SVG, an HTML page or a project
    /// file — its lines as a text page. An SVG that draws nothing, or will not read, keeps its icon.
    /// </summary>
    private static ImageSource? MarkupPicture(string path, int longest)
    {
        var document = Quietly(() => ReadMarkup(path, zipped: false));
        if (document?.Root is { } root && root.Name.LocalName == "svg")
        {
            return SvgPicture(document, longest);
        }

        return Path.GetExtension(path).ToLowerInvariant() is ".svg" or ".svgz" ? null : TextPage(path, longest);
    }

    /// <summary>A file's markup, read whole up to <see cref="SvgLimit"/>; null for one too large or, gzipped, not markup.</summary>
    private static XDocument? ReadMarkup(string path, bool zipped)
    {
        byte[] bytes;
        using (var file = OpenShared(path))
        using (Stream source = zipped ? new GZipStream(file, CompressionMode.Decompress) : file)
        using (var read = new MemoryStream())
        {
            var buffer = new byte[64 * 1024];
            int count;
            while ((count = source.Read(buffer)) > 0)
            {
                // Any gzip file is unpacked this far, and a .tar.gz no further.
                if (read.Length == 0 && zipped && !IsMarkup(buffer.AsSpan(0, count)))
                {
                    return null;
                }

                read.Write(buffer, 0, count);
                if (read.Length > SvgLimit)
                {
                    return null;
                }
            }

            bytes = read.ToArray();
        }

        // A document type is skipped, not read: nothing is fetched for it, and no entity it
        // defines is expanded.
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(new MemoryStream(bytes), settings);
        return XDocument.Load(reader);
    }

    /// <summary>
    /// An SVG, drawn by Windows' renderer (<see cref="Interop.D2DSvg"/>) at the size the document
    /// gives itself, fitted to the thumbnail — grown as well as shrunk, as it is drawn rather
    /// than scaled; null for a document that is no SVG, or that draws nothing.
    /// </summary>
    private static ImageSource? SvgPicture(XDocument? document, int longest)
    {
        if (document?.Root is not { } root || root.Name.LocalName != "svg")
        {
            return null;
        }

        var width = SvgLength(root.Attribute("width")?.Value);
        var height = SvgLength(root.Attribute("height")?.Value);
        var box = ViewBox(root.Attribute("viewBox")?.Value);

        // Its size as it says, its view box's for what it leaves out, and a square for neither.
        (double Width, double Height)? size = width is { } w && height is { } h ? (w, h)
            : box is { } b ? (width is { } across ? (across, across * b.Height / b.Width)
                : height is { } down ? (down * b.Width / b.Height, down)
                : (b.Width, b.Height))
            : null;

        if (box is null && size is { } stated)
        {
            // Without a view box its drawing is in pixels at its own size; with one, it is fitted.
            root.SetAttributeValue("viewBox", FormattableString.Invariant($"0 0 {stated.Width} {stated.Height}"));
        }

        var (fullWidth, fullHeight) = size ?? (longest, longest);
        var scale = longest / Math.Max(fullWidth, fullHeight);
        var pixelWidth = Math.Max(1, (int)Math.Round(fullWidth * scale));
        var pixelHeight = Math.Max(1, (int)Math.Round(fullHeight * scale));
        root.SetAttributeValue("width", pixelWidth);
        root.SetAttributeValue("height", pixelHeight);

        using var fitted = new MemoryStream();
        using (var writer = XmlWriter.Create(fitted, new XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false) }))
        {
            document.Save(writer);
        }

        return Interop.D2DSvg.Draw(fitted.ToArray(), pixelWidth, pixelHeight);
    }

    /// <summary>A number, its exponent only where digits follow the <c>e</c> — <c>1em</c> is one em — and a unit.</summary>
    private static readonly System.Text.RegularExpressions.Regex SvgLengthPattern = new(
        @"^\s*(?<number>[+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?)\s*(?<unit>[a-zA-Z%]*)\s*$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>An SVG length in pixels — a number and a unit, or a bare number — or null for a share (%) or nothing.</summary>
    private static double? SvgLength(string? value)
    {
        if (value is not { Length: > 0 })
        {
            return null;
        }

        if (SvgLengthPattern.Match(value) is not { Success: true } match)
        {
            return null;
        }

        var per = match.Groups["unit"].Value.ToLowerInvariant() switch
        {
            "" or "px" => 1.0,
            "pt" => 96 / 72.0,
            "pc" => 16.0,
            "mm" => 96 / 25.4,
            "cm" => 96 / 2.54,
            "in" => 96.0,
            "em" => 16.0,
            "ex" => 8.0,
            _ => double.NaN
        };

        return !double.IsNaN(per)
               && double.TryParse(match.Groups["number"].Value, System.Globalization.NumberStyles.Float,
                   System.Globalization.CultureInfo.InvariantCulture, out var number)
               && number > 0
            ? number * per
            : null;
    }

    /// <summary>An SVG view box's width and height, or null for one that is missing or empty.</summary>
    private static (double Width, double Height)? ViewBox(string? value)
    {
        var parts = value?.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (parts is not { Length: 4 })
        {
            return null;
        }

        var numbers = new double[4];
        for (var i = 0; i < 4; i++)
        {
            if (!double.TryParse(parts[i], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }

        return numbers[2] > 0 && numbers[3] > 0 ? (numbers[2], numbers[3]) : null;
    }

    private static uint ReadUInt32(BinaryReader reader) => BinaryPrimitives.ReadUInt32BigEndian(reader.ReadBytes(4));

    private static ushort ReadUInt16(BinaryReader reader) => BinaryPrimitives.ReadUInt16BigEndian(reader.ReadBytes(2));

    /// <summary>A size fitted inside a square of <paramref name="longest"/>, keeping its shape and never grown.</summary>
    private static (int Width, int Height) Fit(double width, double height, int longest)
    {
        var scale = Math.Min(1, longest / Math.Max(width, height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>A PNG or JPEG, decoded whole and let go of, shrunk to fit when it is larger.</summary>
    private static ImageSource? Decode(byte[] bytes, int longest)
    {
        var frame = BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = new MemoryStream(bytes);
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (frame.PixelWidth > longest || frame.PixelHeight > longest)
        {
            if (frame.PixelWidth >= frame.PixelHeight)
            {
                image.DecodePixelWidth = longest;
            }
            else
            {
                image.DecodePixelHeight = longest;
            }
        }

        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>A Windows metafile, played onto white at its own size or fitted, as WPF cannot read one.</summary>
    private static ImageSource? Metafile(Stream stream, int longest)
    {
        stream.Position = 0;
        using var metafile = new System.Drawing.Imaging.Metafile(stream);
        var (width, height) = Fit(metafile.Width, metafile.Height, longest);

        using var bitmap = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.Clear(System.Drawing.Color.White);
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
            graphics.DrawImage(metafile, 0, 0, width, height);
        }

        var bits = bitmap.LockBits(
            new System.Drawing.Rectangle(0, 0, width, height),
            System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var image = BitmapSource.Create(
                width, height, 96, 96, PixelFormats.Bgra32, null, bits.Scan0, bits.Stride * height, bits.Stride);
            image.Freeze();
            return image;
        }
        finally
        {
            bitmap.UnlockBits(bits);
        }
    }
}
