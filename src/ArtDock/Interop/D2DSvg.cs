using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ArtDock.Interop;

/// <summary>
/// Draws an SVG into a bitmap with the SVG renderer Windows has in Direct2D
/// (<c>ID2D1DeviceContext5</c>, Windows 10 1703 and later).
/// </summary>
/// <remarks>
/// <para>
/// Windows' renderer draws shapes, paths, gradients, clips and masks, and leaves out text,
/// filters and style sheets — an icon or a logo is drawn as it is, a diagram of words is not.
/// No library is carried for it, which is why it was chosen over one.
/// </para>
/// <para>
/// Drawn in software, into a WIC bitmap, so it needs no graphics card and no window; on the
/// thread that asks, which must have COM, as an STA thread does. The slots are read from
/// Windows' own interface metadata (<c>Windows.Win32.winmd</c>), not counted from a header by
/// hand: a wrong one would crash rather than fail.
/// </para>
/// </remarks>
internal static unsafe class D2DSvg
{
    private static readonly Guid WicFactoryClass = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    private static readonly Guid WicFactoryId = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
    private static readonly Guid PremultipliedBgra = new("6fddc324-4e03-4bfe-b185-3d77768dc910");
    private static readonly Guid DeviceContext5Id = new("7836d248-68cc-4df6-b9e8-de991bf62eb7");

    /// <summary><c>D2D1_RENDER_TARGET_PROPERTIES</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct RenderTargetProperties
    {
        public int Type;
        public uint Format;
        public int AlphaMode;
        public float DpiX;
        public float DpiY;
        public int Usage;
        public int MinLevel;
    }

    /// <summary><c>D2D1_SIZE_F</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct SizeF
    {
        public float Width;
        public float Height;
    }

    /// <summary><c>D2D1_COLOR_F</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ColorF
    {
        public float R;
        public float G;
        public float B;
        public float A;
    }

    /// <summary>
    /// Draws an SVG document into a bitmap of the given size, which its own width, height and
    /// view box are fitted into as SVG says.
    /// </summary>
    /// <returns>A frozen image, or null where Windows has no SVG renderer or would not read the document.</returns>
    public static ImageSource? Draw(byte[] svg, int width, int height)
    {
        nint wic = 0, bitmap = 0, target = 0, context = 0, stream = 0, document = 0;
        try
        {
            var factory = Direct2D.Factory;
            if (factory == 0)
            {
                return null;
            }

            fixed (Guid* wicClass = &WicFactoryClass, wicId = &WicFactoryId)
            {
                if (CoCreateInstance(wicClass, 0, 1, wicId, &wic) < 0)
                {
                    return null;
                }
            }

            // IWICImagingFactory::CreateBitmap, slot 17: cached on load, which is 2.
            fixed (Guid* format = &PremultipliedBgra)
            {
                if (((delegate* unmanaged[Stdcall]<nint, uint, uint, Guid*, int, nint*, int>)Vtable(wic)[17])(
                        wic, (uint)width, (uint)height, format, 2, &bitmap) < 0)
                {
                    return null;
                }
            }

            // ID2D1Factory::CreateWicBitmapRenderTarget, slot 13: software, B8G8R8A8 (87), premultiplied.
            var properties = new RenderTargetProperties { Type = 1, Format = 87, AlphaMode = 1, DpiX = 96, DpiY = 96 };
            if (((delegate* unmanaged[Stdcall]<nint, nint, RenderTargetProperties*, nint*, int>)Vtable(factory)[13])(
                    factory, bitmap, &properties, &target) < 0)
            {
                return null;
            }

            // Not there before Windows 10 1703, which has no SVG renderer.
            if (Marshal.QueryInterface(target, in DeviceContext5Id, out context) < 0)
            {
                return null;
            }

            fixed (byte* bytes = svg)
            {
                stream = SHCreateMemStream(bytes, (uint)svg.Length);
            }

            if (stream == 0)
            {
                return null;
            }

            // ID2D1DeviceContext5::CreateSvgDocument, slot 115.
            var viewport = new SizeF { Width = width, Height = height };
            if (((delegate* unmanaged[Stdcall]<nint, nint, SizeF, nint*, int>)Vtable(context)[115])(
                    context, stream, viewport, &document) < 0)
            {
                return null;
            }

            // BeginDraw 48, Clear 47 (to clear), DrawSvgDocument 116, EndDraw 49.
            ((delegate* unmanaged[Stdcall]<nint, void>)Vtable(context)[48])(context);
            var clear = default(ColorF);
            ((delegate* unmanaged[Stdcall]<nint, ColorF*, void>)Vtable(context)[47])(context, &clear);
            ((delegate* unmanaged[Stdcall]<nint, nint, void>)Vtable(context)[116])(context, document);
            ulong tag1, tag2;
            if (((delegate* unmanaged[Stdcall]<nint, ulong*, ulong*, int>)Vtable(context)[49])(context, &tag1, &tag2) < 0)
            {
                return null;
            }

            // IWICBitmapSource::CopyPixels, slot 7, the whole bitmap.
            var stride = width * 4;
            var pixels = new byte[stride * height];
            fixed (byte* into = pixels)
            {
                if (((delegate* unmanaged[Stdcall]<nint, void*, uint, uint, byte*, int>)Vtable(bitmap)[7])(
                        bitmap, null, (uint)stride, (uint)pixels.Length, into) < 0)
                {
                    return null;
                }
            }

            // A document Windows drew nothing of — all text, say — would be an icon nobody can see.
            var drawn = false;
            for (var i = 3; i < pixels.Length && !drawn; i += 4)
            {
                drawn = pixels[i] != 0;
            }

            if (!drawn)
            {
                return null;
            }

            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or COMException)
        {
            return null;
        }
        finally
        {
            foreach (var com in (ReadOnlySpan<nint>)[document, stream, context, target, bitmap, wic])
            {
                if (com != 0)
                {
                    Marshal.Release(com);
                }
            }
        }
    }

    private static void** Vtable(nint self) => *(void***)self;

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(Guid* classId, nint outer, uint context, Guid* interfaceId, nint* instance);

    [DllImport("shlwapi.dll", ExactSpelling = true)]
    private static extern nint SHCreateMemStream(byte* data, uint size);
}
