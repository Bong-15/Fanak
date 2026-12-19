using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fanak
{
    internal sealed class ImageResizeOptions
    {
        public int Width, Height;
        public bool KeepAspect = true;
        public string Format = Converter.KeepFormat;
    }

    internal sealed class ImageCompressOptions
    {
        public string Format = "JPG";
        public int Quality = 85;
        public long? TargetKb;
    }

    internal enum ImageLayout { Horizontal, Vertical, Grid }

    internal sealed class ImageMergeOptions
    {
        public ImageLayout Layout = ImageLayout.Grid;
        public int Columns = 2;
        public int Gap = 20;
        public bool Labels;
        public bool Transparent;
        public int Dpi = 300;
        public string Format = "PNG";
    }

    internal sealed class ImageMergeItem
    {
        public string File;
        public int Width, Height;
        public BitmapSource Thumbnail;
    }

    internal sealed class ImageMergePlan
    {
        public int Width, Height, LabelHeight, LabelFont;
        public Rect[] Images;
        public Point[] Labels;
    }

    internal static class ImageProcessing
    {
        // Rendering and WIC pixel buffers use managed arrays; limit a single new bitmap to a practical size.
        internal const long MaxPixels = 100000000;

        internal static void CheckDimensions(int width, int height)
        {
            if (width < 1 || height < 1 || (long)width * height > MaxPixels)
                throw new ArgumentException("이미지 크기는 1픽셀 이상, 총 1억 픽셀 이하로 지정해 주세요.");
        }

        internal static Int32Rect Fit(int originalWidth, int originalHeight, int width, int height, bool keepAspect)
        {
            if (width < 1 || height < 1) throw new ArgumentException("가로·세로 픽셀 수는 1 이상이어야 합니다.");
            if (keepAspect)
            {
                double scale = Math.Min(width / (double)originalWidth, height / (double)originalHeight);
                width = Math.Max(1, Math.Min(width, (int)Math.Round(originalWidth * scale)));
                height = Math.Max(1, Math.Min(height, (int)Math.Round(originalHeight * scale)));
            }
            CheckDimensions(width, height);
            return new Int32Rect(0, 0, width, height);
        }

        internal static BitmapSource ResizeExact(BitmapSource image, int width, int height)
        {
            CheckDimensions(width, height);
            if (image.PixelWidth == width && image.PixelHeight == height) return image;
            BitmapSource scaled = new TransformedBitmap(image, new ScaleTransform(width / (double)image.PixelWidth, height / (double)image.PixelHeight));
            if (scaled.PixelWidth != width || scaled.PixelHeight != height)
            {
                var visual = new DrawingVisual();
                RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
                using (DrawingContext drawing = visual.RenderOpen()) drawing.DrawImage(image, new Rect(0, 0, width, height));
                var rendered = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                rendered.Render(visual);
                scaled = rendered;
            }
            BitmapSource result = Converter.WithDpi(scaled, image.DpiX > 0 ? image.DpiX : 96, image.DpiY > 0 ? image.DpiY : 96);
            result.Freeze();
            return result;
        }

        internal static string Resize(string file, ImageResizeOptions options, CancellationToken cancel)
        {
            if (options == null) throw new ArgumentException("이미지 크기를 지정해 주세요.");
            BitmapSource image = Converter.LoadUpright(file);
            Int32Rect size = Fit(image.PixelWidth, image.PixelHeight, options.Width, options.Height, options.KeepAspect);
            string format = options.Format == Converter.KeepFormat ? Converter.DefaultImageFormat(file) : options.Format;
            ValidateFormat(format, new[] { "PNG", "JPG", "TIFF", "BMP", "GIF" });
            BitmapSource result = ResizeExact(image, size.Width, size.Height);
            string output = Converter.UniquePath(file, "_" + size.Width + "x" + size.Height, format.ToLowerInvariant());
            cancel.ThrowIfCancellationRequested();
            Converter.WriteImage(result, output, format);
            return output;
        }

        internal static string Compress(string file, ImageCompressOptions options, CancellationToken cancel)
        {
            if (options == null) throw new ArgumentException("이미지 압축 옵션을 지정해 주세요.");
            ValidateFormat(options.Format, new[] { "JPG", "PNG" });
            if (options.Quality < 1 || options.Quality > 100) throw new ArgumentException("JPEG 품질은 1~100 사이로 지정해 주세요.");
            if (options.TargetKb.HasValue && (options.TargetKb.Value < 1 || options.TargetKb.Value > long.MaxValue / 1024))
                throw new ArgumentException("목표 용량은 1 KB 이상이어야 합니다.");
            BitmapSource image = Converter.LoadUpright(file);
            long original = new FileInfo(file).Length;
            byte[] bytes = options.TargetKb.HasValue ? CompressToTarget(image, options, options.TargetKb.Value * 1024, cancel) :
                Converter.EncodeImage(image, options.Format, options.Quality);
            if (bytes.LongLength >= original) throw new InvalidOperationException("이 압축 옵션으로는 원본보다 용량을 줄일 수 없습니다.");
            string output = Converter.UniquePath(file, "_압축", options.Format.ToLowerInvariant());
            cancel.ThrowIfCancellationRequested();
            WriteBytes(output, bytes);
            return output;
        }

        private static byte[] CompressToTarget(BitmapSource original, ImageCompressOptions options, long target, CancellationToken cancel)
        {
            int width = original.PixelWidth, height = original.PixelHeight;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                BitmapSource image = ResizeExact(original, width, height);
                byte[] high = Converter.EncodeImage(image, options.Format, options.Quality);
                if (high.LongLength <= target) return high;
                byte[] smallest = high;
                if (options.Format == "JPG")
                {
                    int low = Math.Min(20, options.Quality), upper = options.Quality;
                    smallest = Converter.EncodeImage(image, "JPG", low);
                    if (smallest.LongLength <= target)
                    {
                        byte[] best = smallest;
                        while (upper - low > 1)
                        {
                            cancel.ThrowIfCancellationRequested();
                            int middle = (upper + low) / 2;
                            byte[] candidate = Converter.EncodeImage(image, "JPG", middle);
                            if (candidate.LongLength <= target) { best = candidate; low = middle; }
                            else upper = middle;
                        }
                        return best;
                    }
                }
                if (width == 1 && height == 1) throw new InvalidOperationException("지정한 목표 용량으로 압축할 수 없습니다.");
                // Restart from the original at the next size instead of repeatedly resampling an already resized image.
                double scale = Math.Max(0.15, Math.Min(0.9, Math.Sqrt(target / (double)smallest.LongLength) * 0.95));
                width = Math.Max(1, (int)Math.Floor(width * scale));
                height = Math.Max(1, (int)Math.Floor(height * scale));
            }
        }

        internal static void WriteBytes(string output, byte[] bytes)
        {
            bool created = false;
            try
            {
                using (var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write))
                {
                    created = true;
                    stream.Write(bytes, 0, bytes.Length);
                }
            }
            catch { if (created) Converter.TryDelete(output); throw; }
        }

        internal static ImageMergeItem ReadMergeItem(string file)
        {
            BitmapSource image = Converter.LoadUpright(file);
            double scale = Math.Min(1, 360.0 / Math.Max(image.PixelWidth, image.PixelHeight));
            BitmapSource thumbnail = ResizeExact(image, Math.Max(1, (int)Math.Round(image.PixelWidth * scale)), Math.Max(1, (int)Math.Round(image.PixelHeight * scale)));
            return new ImageMergeItem { File = file, Width = image.PixelWidth, Height = image.PixelHeight, Thumbnail = thumbnail };
        }

        internal static ImageMergePlan PlanMerge(IList<ImageMergeItem> items, ImageMergeOptions options)
        {
            if (items.Count < 2 || options == null) throw new ArgumentException("이미지 두 장 이상과 병합 옵션을 지정해 주세요.");
            if (!Enum.IsDefined(typeof(ImageLayout), options.Layout) || options.Columns < 1 || options.Gap < 0 || options.Dpi < Converter.MinDpi || options.Dpi > Converter.MaxDpi)
                throw new ArgumentException("이미지 병합 옵션이 올바르지 않습니다.");
            ValidateFormat(options.Format, new[] { "PNG", "JPG", "TIFF" });
            int columns = options.Layout == ImageLayout.Horizontal ? items.Count : options.Layout == ImageLayout.Vertical ? 1 : Math.Min(items.Count, options.Columns);
            int rows = (items.Count + columns - 1) / columns;
            int[] widths = new int[columns], heights = new int[rows];
            int labelFont = options.Labels ? Math.Max(12, Math.Min(48, (int)Math.Round(items.Max(item => item.Width) * 0.05))) : 0;
            int labelHeight = options.Labels ? labelFont + 8 : 0;
            for (int i = 0; i < items.Count; i++)
            {
                widths[i % columns] = Math.Max(widths[i % columns], items[i].Width);
                heights[i / columns] = Math.Max(heights[i / columns], checked(items[i].Height + labelHeight));
            }
            long width = widths.Sum(w => (long)w) + (long)options.Gap * (columns - 1);
            long height = heights.Sum(h => (long)h) + (long)options.Gap * (rows - 1);
            if (width > int.MaxValue || height > int.MaxValue) throw new ArgumentException("병합 결과가 너무 큽니다.");
            CheckDimensions((int)width, (int)height);
            int[] left = new int[columns], top = new int[rows];
            for (int c = 1; c < columns; c++) left[c] = left[c - 1] + widths[c - 1] + options.Gap;
            for (int r = 1; r < rows; r++) top[r] = top[r - 1] + heights[r - 1] + options.Gap;
            var plan = new ImageMergePlan { Width = (int)width, Height = (int)height, LabelHeight = labelHeight, LabelFont = labelFont, Images = new Rect[items.Count], Labels = new Point[items.Count] };
            for (int i = 0; i < items.Count; i++)
            {
                int column = i % columns, row = i / columns;
                var item = items[i];
                double x = left[column] + (widths[column] - item.Width) / 2;
                double y = top[row] + labelHeight + (heights[row] - labelHeight - item.Height) / 2;
                plan.Images[i] = new Rect(x, y, item.Width, item.Height);
                plan.Labels[i] = new Point(left[column] + 3, top[row] + 2);
            }
            return plan;
        }

        internal static BitmapSource RenderMerge(ImageMergePlan plan, IList<BitmapSource> images, ImageMergeOptions options, double scale)
        {
            int width = Math.Max(1, (int)Math.Ceiling(plan.Width * scale)), height = Math.Max(1, (int)Math.Ceiling(plan.Height * scale));
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (DrawingContext drawing = visual.RenderOpen())
            {
                if (!options.Transparent || options.Format == "JPG") drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                drawing.PushTransform(new ScaleTransform(scale, scale));
                for (int i = 0; i < images.Count; i++)
                {
                    drawing.DrawImage(images[i], plan.Images[i]);
                    if (options.Labels)
                    {
                        var label = new FormattedText(PanelLabel(i), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                            new Typeface(new FontFamily("Arial"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), plan.LabelFont, Brushes.Black, 1.0);
                        drawing.DrawText(label, plan.Labels[i]);
                    }
                }
                drawing.Pop();
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            BitmapSource result = scale == 1 ? Converter.WithDpi(bitmap, options.Dpi, options.Dpi) : bitmap;
            result.Freeze();
            return result;
        }

        private static string PanelLabel(int index)
        {
            string label = "";
            for (int number = index + 1; number > 0; number = (number - 1) / 26) label = (char)('A' + (number - 1) % 26) + label;
            return label;
        }

        internal static string Merge(string[] files, ImageMergeOptions options, CancellationToken cancel)
        {
            var images = new List<BitmapSource>();
            var items = new List<ImageMergeItem>();
            foreach (string file in files)
            {
                cancel.ThrowIfCancellationRequested();
                if (Converter.KindOf(file) != FileKind.Image) throw new ArgumentException("이미지 파일만 병합할 수 있습니다.");
                BitmapSource image = Converter.LoadUpright(file);
                images.Add(image);
                items.Add(new ImageMergeItem { File = file, Width = image.PixelWidth, Height = image.PixelHeight });
            }
            ImageMergePlan plan = PlanMerge(items, options);
            BitmapSource combined = RenderMerge(plan, images, options, 1);
            cancel.ThrowIfCancellationRequested();
            string output = Converter.UniquePath(files[0], "_이미지병합", options.Format.ToLowerInvariant());
            Converter.WriteImage(combined, output, options.Format);
            return output;
        }

        private static void ValidateFormat(string format, string[] allowed)
        {
            if (!allowed.Contains(format)) throw new ArgumentException("저장 이미지 형식이 올바르지 않습니다.");
        }
    }
}
