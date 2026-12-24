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

    // A sparse QPDF JSON update: it holds only the pages that change and the objects added for them.
    internal sealed class PdfUpdate
    {
        private readonly JavaScriptSerializer _serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };
        private readonly Dictionary<string, object> _changed = new Dictionary<string, object>();
        private readonly Dictionary<string, object> _objects;
        private readonly object[] _pages;
        private readonly object _header;
        private int _lastId;
        private string _prefix;

        internal PdfUpdate(string metadata)
        {
            var root = Dictionary(_serializer.DeserializeObject(File.ReadAllText(metadata, Encoding.UTF8)));
            _pages = (object[])root["pages"];
            var qpdf = (object[])root["qpdf"];
            _header = qpdf[0];
            _objects = Dictionary(qpdf[1]);
            _lastId = Convert.ToInt32(Dictionary(_header)["maxobjectid"], CultureInfo.InvariantCulture);
        }

        internal int PageCount { get { return _pages.Length; } }

        // Draws over one page. The content gets the matrix of the whole displayed page and the name its resource was given.
        internal void Append(int number, string category, string name, string resource, Func<double[], string, byte[]> content)
        {
            if (_prefix == null) _prefix = AddStream(new Dictionary<string, object>(), Encoding.ASCII.GetBytes("q\n"));
            var pageInfo = Dictionary(_pages[number - 1]);
            string pageReference = (string)pageInfo["object"];
            var page = Dictionary(Resolve(pageReference));
            // Clone inherited or shared resources so other pages using the same dictionary are unchanged.
            var resources = CopyDictionary(Inherited(page, "/Resources"));
            var named = CopyDictionary(Resolve(Value(resources, category)));
            string free = name;
            for (int suffix = 1; named.ContainsKey(free); suffix++) free = name + suffix;
            named.Add(free, resource);
            resources[category] = named;
            byte[] drawing = Encoding.ASCII.GetBytes("\nQ\n").Concat(content(PageMatrix(page), free)).ToArray();
            page["/Resources"] = resources;
            string suffixReference = AddStream(new Dictionary<string, object>(), drawing);
            object[] original = pageInfo["contents"] as object[] ?? new object[0];
            page["/Contents"] = new object[] { _prefix }.Concat(original).Concat(new object[] { suffixReference }).ToArray();
            Set(pageReference, page);
        }

        internal string Reserve() { return checked(++_lastId).ToString(CultureInfo.InvariantCulture) + " 0 R"; }

        internal void Set(string reference, Dictionary<string, object> value)
        {
            _changed.Add("obj:" + reference, new Dictionary<string, object> { { "value", value } });
        }

        internal string Add(Dictionary<string, object> value)
        {
            string reference = Reserve();
            Set(reference, value);
            return reference;
        }

        internal string AddStream(Dictionary<string, object> dictionary, byte[] data)
        {
            string reference = Reserve();
            _changed.Add("obj:" + reference, new Dictionary<string, object> { { "stream", new Dictionary<string, object> { { "dict", dictionary }, { "data", Convert.ToBase64String(data) } } } });
            return reference;
        }

        internal void Save(string update)
        {
            File.WriteAllText(update, _serializer.Serialize(new Dictionary<string, object> { { "qpdf", new[] { _header, (object)_changed } } }), new UTF8Encoding(false));
        }

        // PDF user space is bottom-up and may have a nonzero origin and an inherited rotation.
        // This maps the unit square onto the displayed page without changing page boxes.
        private double[] PageMatrix(Dictionary<string, object> page)
        {
            double[] media = Box(Inherited(page, "/MediaBox"));
            object cropValue = Inherited(page, "/CropBox");
            double[] crop = cropValue == null ? media : Box(cropValue);
            double x0 = Math.Max(media[0], crop[0]), y0 = Math.Max(media[1], crop[1]);
            double x1 = Math.Min(media[2], crop[2]), y1 = Math.Min(media[3], crop[3]);
            double w = x1 - x0, h = y1 - y0;
            if (w <= 0 || h <= 0) throw new InvalidDataException("PDF 페이지 크기가 올바르지 않습니다.");
            int rotation = Convert.ToInt32(Inherited(page, "/Rotate") ?? 0, CultureInfo.InvariantCulture);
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
            Point corner = origin + down;
            return new[] { right.X, right.Y, -down.X, -down.Y, corner.X, corner.Y };
        }

        private double[] Box(object value)
        {
            var coordinates = value as object[];
            if (coordinates == null || coordinates.Length != 4) throw new InvalidDataException("PDF 페이지 영역을 읽을 수 없습니다.");
            double[] numbers = coordinates.Select(v => Convert.ToDouble(Resolve(v), CultureInfo.InvariantCulture)).ToArray();
            if (numbers.Any(n => double.IsNaN(n) || double.IsInfinity(n))) throw new InvalidDataException("PDF 페이지 영역을 읽을 수 없습니다.");
            return new[] { Math.Min(numbers[0], numbers[2]), Math.Min(numbers[1], numbers[3]), Math.Max(numbers[0], numbers[2]), Math.Max(numbers[1], numbers[3]) };
        }

        private object Inherited(Dictionary<string, object> page, string key)
        {
            for (int depth = 0; depth < 100 && page != null; depth++)
            {
                object value = Value(page, key);
                if (value != null) return Resolve(value);
                page = Resolve(Value(page, "/Parent")) as Dictionary<string, object>;
            }
            return null;
        }

        private object Resolve(object value)
        {
            for (int depth = 0; depth < 100; depth++)
            {
                string reference = value as string;
                object envelope;
                if (reference == null || !_objects.TryGetValue("obj:" + reference, out envelope)) return value;
                value = Value(Dictionary(envelope), "value");
            }
            throw new InvalidDataException("PDF 객체 참조를 읽을 수 없습니다.");
        }

        private static object Value(Dictionary<string, object> dictionary, string key) { object value; return dictionary.TryGetValue(key, out value) ? value : null; }
        private static Dictionary<string, object> Dictionary(object value)
        {
            var dictionary = value as Dictionary<string, object>;
            if (dictionary == null) throw new InvalidDataException("PDF 객체를 읽을 수 없습니다.");
            return dictionary;
        }
        private static Dictionary<string, object> CopyDictionary(object value) { return value == null ? new Dictionary<string, object>() : new Dictionary<string, object>(Dictionary(value)); }
    }

    internal static class PdfSignature
    {
        internal static void CreateUpdate(string metadata, string update, BitmapSource image, PdfSignaturePlacement[] placements, CancellationToken cancel)
        {
            var pdf = new PdfUpdate(metadata);
            foreach (PdfSignaturePlacement placement in placements)
                ValidatePlacement(placement, pdf.PageCount);

            string imageReference = AddImage(pdf, image, cancel);
            foreach (var group in placements.GroupBy(p => p.Page))
            {
                cancel.ThrowIfCancellationRequested();
                pdf.Append(group.Key, "/XObject", "/FanakSignature", imageReference, (page, name) =>
                {
                    var content = new StringBuilder();
                    foreach (PdfSignaturePlacement p in group)
                    {
                        // The unit square an image is drawn in, moved to its place inside the page's own unit square.
                        double x = p.X, y = 1 - p.Y - p.Height;
                        var matrix = new[] { page[0] * p.Width, page[1] * p.Width, page[2] * p.Height, page[3] * p.Height,
                            page[0] * x + page[2] * y + page[4], page[1] * x + page[3] * y + page[5] };
                        content.Append("q ").Append(string.Join(" ", matrix.Select(v => v.ToString("0.########", CultureInfo.InvariantCulture)))).Append(" cm ").Append(name).Append(" Do Q\n");
                    }
                    return Encoding.ASCII.GetBytes(content.ToString());
                });
            }
            cancel.ThrowIfCancellationRequested();
            pdf.Save(update);
        }

        private static void ValidatePlacement(PdfSignaturePlacement p, int count)
        {
            if (p == null || p.Page < 1 || p.Page > count || new[] { p.X, p.Y, p.Width, p.Height }.Any(v => double.IsNaN(v) || double.IsInfinity(v)) ||
                p.X < 0 || p.Y < 0 || p.Width <= 0 || p.Height <= 0 || p.X + p.Width > 1.000001 || p.Y + p.Height > 1.000001)
                throw new ArgumentException("서명이 올바른 PDF 페이지 영역 안에 배치되어야 합니다.");
        }

        private static string AddImage(PdfUpdate pdf, BitmapSource source, CancellationToken cancel)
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
                dictionary.Add("/SMask", pdf.AddStream(ImageDictionary(width, height, "/DeviceGray"), Converter.ZlibBytes(alpha)));
            return pdf.AddStream(dictionary, Converter.ZlibBytes(rgb));
        }

        private static Dictionary<string, object> ImageDictionary(int width, int height, string colorSpace)
        {
            return new Dictionary<string, object> { { "/Type", "/XObject" }, { "/Subtype", "/Image" }, { "/Width", width }, { "/Height", height },
                { "/BitsPerComponent", 8 }, { "/ColorSpace", colorSpace }, { "/Filter", "/FlateDecode" } };
        }
    }
}
