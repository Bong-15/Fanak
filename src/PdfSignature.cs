using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fanak
{
    internal sealed class PdfSignaturePlacement
    {
        public int Page;
        // Fractions of the displayed, rotated page, measured from its upper-left corner.
        public double X, Y, Width, Height;
    }

    internal static class PdfSignature
    {
        internal static void CreateUpdate(string metadata, string update, BitmapSource image, PdfSignaturePlacement[] placements, CancellationToken cancel)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };
            var root = Dictionary(serializer.DeserializeObject(File.ReadAllText(metadata, Encoding.UTF8)));
            var pages = (object[])root["pages"];
            var qpdf = (object[])root["qpdf"];
            var objects = Dictionary(qpdf[1]);
            var changed = new Dictionary<string, object>();
            int nextId = Convert.ToInt32(Dictionary(qpdf[0])["maxobjectid"], CultureInfo.InvariantCulture);
            foreach (PdfSignaturePlacement placement in placements)
                ValidatePlacement(placement, pages.Length);

            string imageReference = AddImage(changed, ref nextId, image, cancel);
            string prefix = AddStream(changed, ref nextId, new Dictionary<string, object>(), Encoding.ASCII.GetBytes("q\n"));

            foreach (var group in placements.GroupBy(p => p.Page))
            {
                cancel.ThrowIfCancellationRequested();
                var pageInfo = Dictionary(pages[group.Key - 1]);
                string pageReference = (string)pageInfo["object"];
                var page = Dictionary(Resolve(pageReference, objects));
                // Clone inherited or shared resources so other pages using the same dictionary are unchanged.
                var resources = CopyDictionary(Inherited(page, "/Resources", objects));
                var xobjects = CopyDictionary(Resolve(Value(resources, "/XObject"), objects));
                string name = "/FanakSignature";
                for (int suffix = 1; xobjects.ContainsKey(name); suffix++) name = "/FanakSignature" + suffix;
                xobjects.Add(name, imageReference);
                resources["/XObject"] = xobjects;
                page["/Resources"] = resources;

                var content = new StringBuilder("\nQ\n");
                foreach (PdfSignaturePlacement placement in group)
                {
                    double[] matrix = PlacementMatrix(page, objects, placement);
                    content.Append("q ").Append(string.Join(" ", matrix.Select(Number))).Append(" cm ").Append(name).Append(" Do Q\n");
                }
                string suffixReference = AddStream(changed, ref nextId, new Dictionary<string, object>(), Encoding.ASCII.GetBytes(content.ToString()));
                object[] original = pageInfo["contents"] as object[] ?? new object[0];
                page["/Contents"] = new object[] { prefix }.Concat(original).Concat(new object[] { suffixReference }).ToArray();
                changed.Add("obj:" + pageReference, new Dictionary<string, object> { { "value", page } });
            }

            // Sparse QPDF JSON update: only change affected pages and add the image/stream objects.
            cancel.ThrowIfCancellationRequested();
            File.WriteAllText(update, serializer.Serialize(new Dictionary<string, object> { { "qpdf", new[] { qpdf[0], (object)changed } } }), new UTF8Encoding(false));
        }

        private static void ValidatePlacement(PdfSignaturePlacement p, int count)
        {
            if (p == null || p.Page < 1 || p.Page > count || new[] { p.X, p.Y, p.Width, p.Height }.Any(v => double.IsNaN(v) || double.IsInfinity(v)) ||
                p.X < 0 || p.Y < 0 || p.Width <= 0 || p.Height <= 0 || p.X + p.Width > 1.000001 || p.Y + p.Height > 1.000001)
                throw new ArgumentException("서명이 올바른 PDF 페이지 영역 안에 배치되어야 합니다.");
        }

        private static string AddImage(Dictionary<string, object> changed, ref int nextId, BitmapSource source, CancellationToken cancel)
        {
            BitmapSource image = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int width = image.PixelWidth, height = image.PixelHeight;
            int count = checked(width * height);
            var pixels = new byte[checked(count * 4)];
            image.CopyPixels(pixels, checked(width * 4), 0);
            var rgb = new byte[checked(count * 3)];
            var alpha = new byte[count];
            bool transparent = false, visible = false;
            for (int i = 0; i < count; i++)
            {
                if (i % width == 0) cancel.ThrowIfCancellationRequested();
                rgb[3 * i] = pixels[4 * i + 2]; rgb[3 * i + 1] = pixels[4 * i + 1]; rgb[3 * i + 2] = pixels[4 * i];
                alpha[i] = pixels[4 * i + 3];
                transparent |= alpha[i] != 255;
                visible |= alpha[i] != 0;
            }
            if (!visible) throw new ArgumentException("서명 이미지에 보이는 픽셀이 없습니다.");

            var dictionary = ImageDictionary(width, height, "/DeviceRGB");
            if (transparent)
                dictionary.Add("/SMask", AddStream(changed, ref nextId, ImageDictionary(width, height, "/DeviceGray"), Converter.ZlibBytes(alpha)));
            return AddStream(changed, ref nextId, dictionary, Converter.ZlibBytes(rgb));
        }

        private static Dictionary<string, object> ImageDictionary(int width, int height, string colorSpace)
        {
            return new Dictionary<string, object> { { "/Type", "/XObject" }, { "/Subtype", "/Image" }, { "/Width", width }, { "/Height", height },
                { "/BitsPerComponent", 8 }, { "/ColorSpace", colorSpace }, { "/Filter", "/FlateDecode" } };
        }

        private static string AddStream(Dictionary<string, object> changed, ref int nextId, Dictionary<string, object> dictionary, byte[] data)
        {
            string reference = checked(++nextId).ToString(CultureInfo.InvariantCulture) + " 0 R";
            changed.Add("obj:" + reference, new Dictionary<string, object> { { "stream", new Dictionary<string, object> { { "dict", dictionary }, { "data", Convert.ToBase64String(data) } } } });
            return reference;
        }

        // PDF user space is bottom-up and may have a nonzero origin and an inherited rotation.
        // Convert the displayed-page rectangle to an image matrix without changing page boxes.
        private static double[] PlacementMatrix(Dictionary<string, object> page, Dictionary<string, object> objects, PdfSignaturePlacement p)
        {
            double[] media = Box(Inherited(page, "/MediaBox", objects), objects);
            object cropValue = Inherited(page, "/CropBox", objects);
            double[] crop = cropValue == null ? media : Box(cropValue, objects);
            double x0 = Math.Max(media[0], crop[0]), y0 = Math.Max(media[1], crop[1]);
            double x1 = Math.Min(media[2], crop[2]), y1 = Math.Min(media[3], crop[3]);
            double w = x1 - x0, h = y1 - y0;
            if (w <= 0 || h <= 0) throw new InvalidDataException("PDF 페이지 크기가 올바르지 않습니다.");
            int rotation = Convert.ToInt32(Inherited(page, "/Rotate", objects) ?? 0, CultureInfo.InvariantCulture);
            rotation = (rotation % 360 + 360) % 360;
            Point origin; Vector right, down;
            switch (rotation)
            {
                case 0: origin = new Point(x0, y1); right = new Vector(w, 0); down = new Vector(0, -h); break;
                case 90: origin = new Point(x0, y0); right = new Vector(0, h); down = new Vector(w, 0); break;
                case 180: origin = new Point(x1, y0); right = new Vector(-w, 0); down = new Vector(0, h); break;
                case 270: origin = new Point(x1, y1); right = new Vector(0, -h); down = new Vector(-w, 0); break;
                default: throw new InvalidDataException("PDF 페이지의 회전 각도가 올바르지 않습니다.");
            }
            Point position = origin + right * p.X + down * (p.Y + p.Height);
            Vector horizontal = right * p.Width, vertical = down * -p.Height;
            return new[] { horizontal.X, horizontal.Y, vertical.X, vertical.Y, position.X, position.Y };
        }

        private static double[] Box(object value, Dictionary<string, object> objects)
        {
            var coordinates = value as object[];
            if (coordinates == null || coordinates.Length != 4) throw new InvalidDataException("PDF 페이지 영역을 읽을 수 없습니다.");
            double[] numbers = coordinates.Select(v => Convert.ToDouble(Resolve(v, objects), CultureInfo.InvariantCulture)).ToArray();
            if (numbers.Any(n => double.IsNaN(n) || double.IsInfinity(n))) throw new InvalidDataException("PDF 페이지 영역을 읽을 수 없습니다.");
            return new[] { Math.Min(numbers[0], numbers[2]), Math.Min(numbers[1], numbers[3]), Math.Max(numbers[0], numbers[2]), Math.Max(numbers[1], numbers[3]) };
        }

        private static object Inherited(Dictionary<string, object> page, string key, Dictionary<string, object> objects)
        {
            for (int depth = 0; depth < 100 && page != null; depth++)
            {
                object value = Value(page, key);
                if (value != null) return Resolve(value, objects);
                page = Resolve(Value(page, "/Parent"), objects) as Dictionary<string, object>;
            }
            return null;
        }

        private static object Resolve(object value, Dictionary<string, object> objects)
        {
            for (int depth = 0; depth < 100; depth++)
            {
                string reference = value as string;
                object envelope;
                if (reference == null || !objects.TryGetValue("obj:" + reference, out envelope)) return value;
                value = Value(Dictionary(envelope), "value");
            }
            throw new InvalidDataException("PDF 객체 참조를 읽을 수 없습니다.");
        }

        private static string Number(double value) { return value.ToString("0.########", CultureInfo.InvariantCulture); }
        private static object Value(Dictionary<string, object> dictionary, string key) { object value; return dictionary.TryGetValue(key, out value) ? value : null; }
        private static Dictionary<string, object> Dictionary(object value)
        {
            var dictionary = value as Dictionary<string, object>;
            if (dictionary == null) throw new InvalidDataException("PDF 객체를 읽을 수 없습니다.");
            return dictionary;
        }
        private static Dictionary<string, object> CopyDictionary(object value) { return value == null ? new Dictionary<string, object>() : new Dictionary<string, object>(Dictionary(value)); }
    }
}
