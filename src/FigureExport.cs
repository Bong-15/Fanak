using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage;

namespace Fanak
{
    internal sealed class FigureOptions
    {
        public double WidthMm = 174;
        public int Dpi = 300;
        public string Format = "TIFF";
        public bool Gray;
        public bool Trim = true;
        // Filled while running: files whose pixels fall short of the requested DPI at this width.
        public readonly List<string> LowResolution = new List<string>();
    }

    internal sealed class FigureSource
    {
        public string File;
        public bool IsPdf;
        public int Width, Height;
        public Int32Rect Content;
        public string Error;
    }

    // Saves a picture or PDF page at a printed width. Pixels are never invented: a picture that is too small keeps
    // the ones it has, and its file states the DPI it really reaches at that width.
    internal static class FigureExport
    {
        internal const double MinWidthMm = 10;
        internal const double MaxWidthMm = 1000;
        private const byte White = 250;
        private const double ScanPixels = 2000;

        internal static double EffectiveDpi(int pixels, double widthMm)
        {
            return pixels / (widthMm / 25.4);
        }

        internal static int TargetPixels(double widthMm, int dpi)
        {
            return Math.Max(1, (int)Math.Round(widthMm / 25.4 * dpi));
        }

        internal static List<string> Run(string file, FigureOptions options, CancellationToken cancel)
        {
            if (options == null || options.WidthMm < MinWidthMm || options.WidthMm > MaxWidthMm || options.Dpi < Converter.MinDpi || options.Dpi > Converter.MaxDpi)
                throw new ArgumentException("그림 폭은 " + MinWidthMm + "~" + MaxWidthMm + " mm, DPI는 " + Converter.MinDpi + "~" + Converter.MaxDpi + " 사이여야 합니다.");
            if (options.Format != "TIFF" && options.Format != "PNG") throw new ArgumentException("논문 그림은 TIFF 또는 PNG로 저장합니다.");
            FileKind kind = Converter.KindOf(file);
            if (kind == FileKind.Image) return new List<string> { SaveImage(file, options, cancel) };
            if (kind != FileKind.Pdf) throw new NotSupportedException("이미지와 PDF에 사용할 수 있는 기능입니다.");
            // Windows.Data.Pdf blocks on async calls, which must not happen on the STA conversion thread.
            return Task.Run(() => SavePdf(file, options, cancel)).GetAwaiter().GetResult();
        }

        internal static FigureSource Inspect(string file)
        {
            var source = new FigureSource { File = file, IsPdf = Converter.KindOf(file) == FileKind.Pdf };
            if (source.IsPdf) return source;
            try
            {
                BitmapSource image = Converter.FlattenOnWhite(Converter.LoadUpright(file));
                source.Width = image.PixelWidth;
                source.Height = image.PixelHeight;
                source.Content = ContentArea(image);
            }
            catch (Exception ex) { source.Error = ex.Message; }
            return source;
        }

        private static string SaveImage(string file, FigureOptions options, CancellationToken cancel)
        {
            BitmapSource image = Converter.FlattenOnWhite(Converter.LoadUpright(file));
            cancel.ThrowIfCancellationRequested();
            if (options.Trim) image = new CroppedBitmap(image, ContentArea(image));
            int target = TargetPixels(options.WidthMm, options.Dpi), dpi = options.Dpi;
            if (image.PixelWidth >= target)
                image = ImageProcessing.ResizeExact(image, target, Math.Max(1, (int)Math.Round(image.PixelHeight * (double)target / image.PixelWidth)));
            else
            {
                dpi = (int)Math.Round(EffectiveDpi(image.PixelWidth, options.WidthMm));
                if (dpi < 1) throw new ArgumentException("이 폭으로 인쇄하기에는 이미지가 너무 작습니다.");
                if (dpi < options.Dpi) options.LowResolution.Add(Path.GetFileName(file) + " " + dpi + " DPI");
            }
            return Save(image, file, "", options, dpi, cancel);
        }

        private static List<string> SavePdf(string file, FigureOptions options, CancellationToken cancel)
        {
            var outputs = new List<string>();
            try
            {
                PdfDocument document;
                try { document = Converter.Wait(PdfDocument.LoadFromFileAsync(Converter.Wait(StorageFile.GetFileFromPathAsync(Path.GetFullPath(file))))); }
                catch (Exception ex) { throw new InvalidOperationException("PDF를 열 수 없습니다. 파일이 손상됐거나 암호가 걸려 있을 수 있습니다. (" + ex.Message + ")", ex); }
                int digits = document.PageCount.ToString(CultureInfo.InvariantCulture).Length;
                for (uint i = 0; i < document.PageCount; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    using (PdfPage page = document.GetPage(i))
                    {
                        var area = new Windows.Foundation.Rect(0, 0, page.Size.Width, page.Size.Height);
                        if (options.Trim) area = ContentArea(page);
                        // The page is drawn again at the final size, so lines and text stay sharp.
                        int width = TargetPixels(options.WidthMm, options.Dpi);
                        int height = Math.Max(1, (int)Math.Round(width * area.Height / area.Width));
                        Converter.CheckRenderSize(width, height);
                        BitmapSource image = Converter.FlattenOnWhite(Converter.RenderPageBitmap(page, (uint)width, (uint)height, options.Dpi, area));
                        string suffix = document.PageCount == 1 ? "" : "_p" + (i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
                        outputs.Add(Save(image, file, suffix, options, options.Dpi, cancel));
                    }
                }
                return outputs;
            }
            catch (OperationCanceledException) { return outputs; }
            catch
            {
                outputs.ForEach(Converter.TryDelete);
                throw;
            }
        }

        private static string Save(BitmapSource image, string file, string suffix, FigureOptions options, int dpi, CancellationToken cancel)
        {
            // Journals reject an alpha channel, and 24-bit colour or 8-bit grey opens everywhere.
            image = Converter.WithDpi(new FormatConvertedBitmap(image, options.Gray ? PixelFormats.Gray8 : PixelFormats.Bgr24, null, 0), dpi, dpi);
            string output = Converter.UniquePath(file, suffix + "_" + options.WidthMm.ToString("0.#", CultureInfo.InvariantCulture) + "mm_" + dpi + "dpi", options.Format == "TIFF" ? "tif" : "png");
            cancel.ThrowIfCancellationRequested();
            Converter.WriteImage(image, output, options.Format);
            Converter.VerifySavedDpi(output, dpi);
            return output;
        }

        private static Windows.Foundation.Rect ContentArea(PdfPage page)
        {
            double width = page.Size.Width, height = page.Size.Height, scale = ScanPixels / Math.Max(width, height);
            BitmapSource scan = Converter.FlattenOnWhite(Converter.RenderPageBitmap(page, (uint)Math.Max(1, Math.Round(width * scale)), (uint)Math.Max(1, Math.Round(height * scale)), 96));
            Int32Rect found = ContentArea(scan);
            // One scan pixel of slack keeps a thin border line from being shaved off.
            double x = Math.Max(0, found.X - 1) / scale, y = Math.Max(0, found.Y - 1) / scale;
            double right = Math.Min(width, (found.X + found.Width + 1) / scale), bottom = Math.Min(height, (found.Y + found.Height + 1) / scale);
            return new Windows.Foundation.Rect(x, y, right - x, bottom - y);
        }

        // The smallest rectangle holding everything that is not white; the whole picture when nothing is.
        internal static Int32Rect ContentArea(BitmapSource image)
        {
            int width = image.PixelWidth, height = image.PixelHeight, stride = checked(width * 4);
            var bgr = image.Format == PixelFormats.Bgr32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
            var row = new byte[stride];
            int left = width, top = -1, right = -1, bottom = -1;
            for (int y = 0; y < height; y++)
            {
                bgr.CopyPixels(new Int32Rect(0, y, width, 1), row, stride, 0);
                int first = 0;
                while (first < width && IsWhite(row, first)) first++;
                if (first == width) continue;
                int last = width - 1;
                while (IsWhite(row, last)) last--;
                if (top < 0) top = y;
                bottom = y;
                left = Math.Min(left, first);
                right = Math.Max(right, last);
            }
            return top < 0 ? new Int32Rect(0, 0, width, height) : new Int32Rect(left, top, right - left + 1, bottom - top + 1);
        }

        private static bool IsWhite(byte[] row, int x)
        {
            return row[x * 4] >= White && row[x * 4 + 1] >= White && row[x * 4 + 2] >= White;
        }
    }
}
