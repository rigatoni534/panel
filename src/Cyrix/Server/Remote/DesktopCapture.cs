using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using DrawingImaging = System.Drawing.Imaging;

namespace Cyrix.Server.Remote;

public sealed record CapturedFrame(int Width, int Height, byte[] Jpeg);

public static class DesktopCapture
{
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    private const uint SrcCopy = 0x00CC0020;

    public static CapturedFrame? CaptureJpeg(int maxWidth, int quality)
    {
        var left = GetSystemMetrics(SmXVirtualScreen);
        var top = GetSystemMetrics(SmYVirtualScreen);
        var width = GetSystemMetrics(SmCxVirtualScreen);
        var height = GetSystemMetrics(SmCyVirtualScreen);

        if (width <= 0 || height <= 0)
        {
            left = 0;
            top = 0;
            width = Math.Max(1, GetSystemMetrics(SmCxScreen));
            height = Math.Max(1, GetSystemMetrics(SmCyScreen));
        }

        if (width <= 0 || height <= 0)
        {
            return null;
        }

        var clampedWidth = Math.Clamp(maxWidth, 640, 3840);
        var scale = Math.Min(1.0, (double)clampedWidth / width);
        var outputWidth = Math.Max(2, (int)Math.Round(width * scale));
        var outputHeight = Math.Max(2, (int)Math.Round(height * scale));

        var screenDc = GetDC(IntPtr.Zero);

        if (screenDc == IntPtr.Zero)
        {
            return null;
        }

        var memoryDc = CreateCompatibleDC(screenDc);

        if (memoryDc == IntPtr.Zero)
        {
            ReleaseDC(IntPtr.Zero, screenDc);
            return null;
        }

        var bitmap = CreateCompatibleBitmap(screenDc, width, height);

        if (bitmap == IntPtr.Zero)
        {
            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
            return null;
        }

        var previous = SelectObject(memoryDc, bitmap);

        try
        {
            if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, left, top, SrcCopy))
            {
                return null;
            }

            using var captured = Drawing.Image.FromHbitmap(bitmap);

            if (outputWidth == width && outputHeight == height)
            {
                return Encode(captured, outputWidth, outputHeight, quality);
            }

            using var scaled = new Drawing.Bitmap(
                outputWidth,
                outputHeight,
                DrawingImaging.PixelFormat.Format24bppRgb);

            using (var graphics = Drawing.Graphics.FromImage(scaled))
            {
                graphics.InterpolationMode = Drawing2D.InterpolationMode.HighQualityBilinear;
                graphics.PixelOffsetMode = Drawing2D.PixelOffsetMode.HighQuality;
                graphics.DrawImage(captured, new Drawing.Rectangle(0, 0, outputWidth, outputHeight));
            }

            return Encode(scaled, outputWidth, outputHeight, quality);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (previous != IntPtr.Zero)
            {
                SelectObject(memoryDc, previous);
            }

            DeleteObject(bitmap);
            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static CapturedFrame? Encode(Drawing.Image image, int width, int height, int quality)
    {
        var codec = DrawingImaging.ImageCodecInfo.GetImageEncoders()
            .FirstOrDefault(encoder => encoder.FormatID == DrawingImaging.ImageFormat.Jpeg.Guid);

        if (codec is null)
        {
            return null;
        }

        using var parameters = new DrawingImaging.EncoderParameters(1);
        parameters.Param[0] = new DrawingImaging.EncoderParameter(
            DrawingImaging.Encoder.Quality,
            (long)Math.Clamp(quality, 30, 90));

        using var stream = new MemoryStream();
        image.Save(stream, codec, parameters);

        return new CapturedFrame(width, height, stream.ToArray());
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr deviceContext);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr deviceContext, int width, int height);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr deviceContext, IntPtr graphicsObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(
        IntPtr destination,
        int x,
        int y,
        int width,
        int height,
        IntPtr source,
        int sourceX,
        int sourceY,
        uint rasterOperation);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr graphicsObject);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr deviceContext);
}
