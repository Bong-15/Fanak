using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fanak
{
    internal static class SignatureImage
    {
        internal static BitmapSource RemoveBackground(BitmapSource source, int whiteThreshold, bool trim, CancellationToken cancel)
        {
            if (whiteThreshold < 100 || whiteThreshold > 255) throw new ArgumentException("배경 기준은 100~255 사이여야 합니다.");
            BitmapSource image = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int stride = checked(image.PixelWidth * 4);
            var pixels = new byte[checked(stride * image.PixelHeight)];
            image.CopyPixels(pixels, stride, 0);
            int left = image.PixelWidth, top = image.PixelHeight, right = -1, bottom = -1;
            // Dark or saturated ink survives. Near-white pixels become transparent, with soft edges
            // unmatted against the paper color so pale halos do not remain on dark documents.
            const int FullInk = 55;
            for (int y = 0; y < image.PixelHeight; y++)
            {
                cancel.ThrowIfCancellationRequested();
                for (int x = 0; x < image.PixelWidth; x++)
                {
                    int offset = y * stride + x * 4;
                    int minimum = Math.Min(pixels[offset], Math.Min(pixels[offset + 1], pixels[offset + 2]));
                    int alpha = Math.Max(0, Math.Min(255, (whiteThreshold - minimum) * 255 / (whiteThreshold - FullInk)));
                    int visible = pixels[offset + 3] * alpha / 255;
                    if (visible == 0)
                    {
                        pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = pixels[offset + 3] = 0;
                        continue;
                    }
                    if (alpha < 255)
                        for (int c = 0; c < 3; c++)
                            pixels[offset + c] = (byte)Math.Max(0, Math.Min(255, (pixels[offset + c] * 255 - whiteThreshold * (255 - alpha)) / alpha));
                    pixels[offset + 3] = (byte)visible;
                    // Include every non-transparent pixel, including the antialiased ink edges.
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = y;
                }
            }
            if (right < 0) return null;
            BitmapSource result = BitmapSource.Create(image.PixelWidth, image.PixelHeight, image.DpiX, image.DpiY, PixelFormats.Bgra32, null, pixels, stride);
            if (trim && (left != 0 || top != 0 || right != image.PixelWidth - 1 || bottom != image.PixelHeight - 1))
                result = new CroppedBitmap(result, new Int32Rect(left, top, right - left + 1, bottom - top + 1));
            result.Freeze();
            return result;
        }
    }
}
