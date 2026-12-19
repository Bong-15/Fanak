using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fanak
{
    internal static class SignatureImage
    {
        internal static BitmapSource RemoveBackground(BitmapSource source, int whiteThreshold, CancellationToken cancel)
        {
            if (whiteThreshold < 100 || whiteThreshold > 255) throw new ArgumentException("배경 기준은 100~255 사이여야 합니다.");
            BitmapSource image = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int stride = checked(image.PixelWidth * 4);
            var pixels = new byte[checked(stride * image.PixelHeight)];
            image.CopyPixels(pixels, stride, 0);
            // Dark or saturated ink survives. Near-white pixels become transparent, with soft edges
            // unmatted against the paper color so pale halos do not remain on dark documents.
            const int FullInk = 55;
            for (int y = 0; y < image.PixelHeight; y++)
            {
                cancel.ThrowIfCancellationRequested();
                for (int x = y * stride; x < (y + 1) * stride; x += 4)
                {
                    int minimum = Math.Min(pixels[x], Math.Min(pixels[x + 1], pixels[x + 2]));
                    int alpha = Math.Max(0, Math.Min(255, (whiteThreshold - minimum) * 255 / (whiteThreshold - FullInk)));
                    if (alpha == 0 || pixels[x + 3] == 0)
                    {
                        pixels[x] = pixels[x + 1] = pixels[x + 2] = pixels[x + 3] = 0;
                        continue;
                    }
                    if (alpha < 255)
                        for (int c = 0; c < 3; c++)
                            pixels[x + c] = (byte)Math.Max(0, Math.Min(255, (pixels[x + c] * 255 - whiteThreshold * (255 - alpha)) / alpha));
                    pixels[x + 3] = (byte)(pixels[x + 3] * alpha / 255);
                }
            }
            var result = BitmapSource.Create(image.PixelWidth, image.PixelHeight, image.DpiX, image.DpiY, PixelFormats.Bgra32, null, pixels, stride);
            result.Freeze();
            return result;
        }
    }
}
