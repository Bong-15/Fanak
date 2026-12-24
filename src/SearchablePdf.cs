using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Fanak
{
    // Lays invisible, selectable text over the pages of a scan. The pages themselves are not redrawn or compressed again.
    internal static class SearchablePdf
    {
        private const double RenderDpi = 300;
        // A scan may carry a few real words, such as a download stamp, and still need reading.
        private const int StampChars = 300;
        private const double ScanCoverage = 0.5;
        private const double UnreadableShare = 0.2;
        private const double Descent = 0.2;
        private const double GlyphWidth = 0.5;

        private sealed class Word
        {
            // Fractions of the displayed page, from its upper-left corner, before the page's tilt is applied.
            public double X, Width;
            public string Text;
            public bool SpaceAfter;
        }

        private sealed class Line
        {
            public double Top, Height;
            public List<Word> Words = new List<Word>();
        }

        private sealed class Layer
        {
            public double Angle;
            public List<Line> Lines = new List<Line>();
        }

        internal static string Create(string file, string language, CancellationToken cancel, Action<int, int> progress, out int added, out int total)
        {
            OcrEngine engine = ImageOcr.CreateEngine(language);
            string metadata = Path.GetTempFileName(), update = Path.GetTempFileName(), plain = null;
            try
            {
                // First, because it also explains a locked or broken file.
                PdfOperations.ReadStructure(file, metadata, cancel);
                string readableFile = Path.GetFullPath(file);
                if (PdfOperations.IsEncrypted(readableFile))
                {
                    // It opens without a password but is stored encrypted, which neither reader below handles.
                    // The copy is only looked at; the result keeps the protection of the original.
                    plain = Path.Combine(Path.GetTempPath(), "fanak-" + Guid.NewGuid().ToString("N") + ".pdf");
                    PdfOperations.WriteDecrypted(file, plain, cancel);
                    readableFile = plain;
                }
                List<PdfPageContent> existing = ReadExisting(readableFile);
                var layers = new Dictionary<int, Layer>();
                bool readable = false;
                StorageFile source = Converter.Wait(StorageFile.GetFileFromPathAsync(readableFile));
                PdfDocument document = Converter.Wait(PdfDocument.LoadFromFileAsync(source));
                total = checked((int)document.PageCount);
                for (int i = 0; i < total; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (progress != null) progress(i + 1, total);
                    PdfPageContent content = existing != null && existing.Count == total ? existing[i] : null;
                    bool replace;
                    if (!NeedsText(content, out replace)) { readable = true; continue; }
                    using (PdfPage page = document.GetPage((uint)i))
                    {
                        Layer layer = Recognize(page, engine, replace ? null : content);
                        if (layer.Lines.Count > 0) layers.Add(i + 1, layer);
                    }
                }
                cancel.ThrowIfCancellationRequested();
                added = layers.Count;
                if (added == 0)
                    throw new InvalidOperationException(readable ? "이미 글자를 검색할 수 있는 PDF입니다. 새로 넣을 글자가 없습니다." : "글자를 찾지 못했습니다. 스캔 상태나 인식 언어를 확인해 주세요.");
                WriteUpdate(metadata, update, layers, cancel);
                return PdfOperations.ApplyUpdate(file, update, "_검색가능", "검색 가능한 PDF 만들기", cancel);
            }
            finally
            {
                Converter.TryDelete(metadata);
                Converter.TryDelete(update);
                if (plain != null) Converter.TryDelete(plain);
            }
        }

        // Null when the text cannot be read, in which case every page is treated as a scan.
        private static List<PdfPageContent> ReadExisting(string file)
        {
            try
            {
                var pdf = new PdfFile(File.ReadAllBytes(file));
                var reader = new PdfPageReader(pdf);
                return pdf.Pages().Select(reader.Read).ToList();
            }
            catch (Exception ex)
            {
                if (ex is OutOfMemoryException || ex is UnauthorizedAccessException) throw;
                Log.Write("PDF에 있는 글자를 확인하지 못함: " + file + " - " + ex.Message);
                return null;
            }
        }

        private static bool NeedsText(PdfPageContent page, out bool replace)
        {
            replace = page == null;
            if (page == null) return true;
            string text = string.Concat(page.Text.Concat(page.Sideways).Select(t => t.Text));
            int chars = text.Count(c => !char.IsWhiteSpace(c));
            // The font has no usable character codes, so what is there cannot be searched anyway.
            replace = chars > 0 && text.Count(c => c == '\uFFFD') > chars * UnreadableShare;
            if (replace || chars < 10) return true;
            double covered = page.Images.Sum(m => (m.X1 - m.X0) * (m.Y1 - m.Y0));
            return chars < StampChars && covered > page.Width * page.Height * ScanCoverage;
        }

        private static Layer Recognize(PdfPage page, OcrEngine engine, PdfPageContent existing)
        {
            double dpi = Math.Min(RenderDpi, OcrEngine.MaxImageDimension * 96.0 / Math.Max(1, Math.Max(page.Size.Width, page.Size.Height)));
            using (var memory = new InMemoryRandomAccessStream())
            {
                Converter.Wait(page.RenderToStreamAsync(memory, new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, Math.Floor(page.Size.Width * dpi / 96)),
                    DestinationHeight = (uint)Math.Max(1, Math.Floor(page.Size.Height * dpi / 96))
                }));
                BitmapDecoder decoder = Converter.Wait(BitmapDecoder.CreateAsync(memory));
                using (SoftwareBitmap bitmap = Converter.Wait(decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore)))
                    return ToLayer(Converter.Wait(engine.RecognizeAsync(bitmap)), bitmap.PixelWidth, bitmap.PixelHeight, existing);
            }
        }

        private static Layer ToLayer(OcrResult result, double width, double height, PdfPageContent existing)
        {
            // Word boxes are given as if the page had been straightened first; this is the tilt to put back.
            var layer = new Layer { Angle = (result.TextAngle ?? 0) * Math.PI / 180 };
            foreach (OcrLine source in result.Lines)
            {
                OcrWord[] words = source.Words.Where(w => w.BoundingRect.Width > 0 && w.BoundingRect.Height > 0 &&
                    !Covered(w.BoundingRect, layer.Angle, width, height, existing)).ToArray();
                if (words.Length == 0) continue;
                double top = words.Min(w => w.BoundingRect.Top), bottom = words.Max(w => w.BoundingRect.Bottom);
                var line = new Line { Top = top / height, Height = (bottom - top) / height };
                for (int i = 0; i < words.Length; i++)
                {
                    bool last = i == words.Length - 1;
                    line.Words.Add(new Word
                    {
                        X = words[i].BoundingRect.X / width, Width = words[i].BoundingRect.Width / width, Text = words[i].Text,
                        // Chinese and Japanese come back one character at a time, and a space between them would break the search.
                        SpaceAfter = last || !(Unspaced(words[i].Text[words[i].Text.Length - 1]) && Unspaced(words[i + 1].Text[0]))
                    });
                }
                layer.Lines.Add(line);
            }
            return layer;
        }

        private static bool Unspaced(char c)
        {
            return (c >= '\u3000' && c <= '\u30FF') || (c >= '\u3400' && c <= '\u9FFF') || (c >= '\uFF00' && c <= '\uFFEF');
        }

        // True where the page already has real text, so nothing is found twice.
        private static bool Covered(Windows.Foundation.Rect box, double angle, double width, double height, PdfPageContent existing)
        {
            if (existing == null) return false;
            double dx = box.X + box.Width / 2 - width / 2, dy = box.Y + box.Height / 2 - height / 2;
            double x = (width / 2 + dx * Math.Cos(angle) - dy * Math.Sin(angle)) / width * existing.Width;
            double y = (height / 2 + dx * Math.Sin(angle) + dy * Math.Cos(angle)) / height * existing.Height;
            return existing.Text.Any(t => x >= t.X && x <= t.EndX && y >= t.Y - t.Size && y <= t.Y + t.Size * 0.3);
        }

        private static void WriteUpdate(string metadata, string update, Dictionary<int, Layer> layers, CancellationToken cancel)
        {
            var pdf = new PdfUpdate(metadata);
            var codes = new Dictionary<string, int>();
            string font = pdf.Reserve();
            foreach (KeyValuePair<int, Layer> layer in layers)
            {
                cancel.ThrowIfCancellationRequested();
                pdf.Append(layer.Key, "/Font", "/FanakText", font, (matrix, name) => Encoding.ASCII.GetBytes(Draw(layer.Value, matrix, name, codes)));
            }
            AddFont(pdf, font, codes);
            pdf.Save(update);
        }

        private static string Draw(Layer layer, double[] page, string font, Dictionary<string, int> codes)
        {
            double width = Math.Sqrt(page[0] * page[0] + page[1] * page[1]), height = Math.Sqrt(page[2] * page[2] + page[3] * page[3]);
            var text = new StringBuilder("q ");
            Operator(text, "cm", page[0] / width, page[1] / width, page[2] / height, page[3] / height, page[4], page[5]);
            if (Math.Abs(layer.Angle) > 0.0005)
            {
                double cos = Math.Cos(layer.Angle), sin = Math.Sin(layer.Angle), x = width / 2, y = height / 2;
                Operator(text, "cm", cos, -sin, sin, cos, x - cos * x - sin * y, y + sin * x - cos * y);
            }
            text.Append("BT 3 Tr\n");
            foreach (Line line in layer.Lines)
            {
                double size = Math.Max(1, line.Height * height);
                double baseline = height - (line.Top + line.Height) * height + size * Descent;
                text.Append(font).Append(' ');
                Operator(text, "Tf", size);
                for (int i = 0; i < line.Words.Count; i++)
                {
                    Word word = line.Words[i];
                    double left = word.X * width, wide = word.Width * width;
                    double end = i + 1 < line.Words.Count ? line.Words[i + 1].X * width : left + wide + size * GlyphWidth;
                    // Without a space the word reaches the next one, so readers do not see a gap to fill in.
                    if (!word.SpaceAfter && end > left) wide = end - left;
                    int count;
                    string hex = Encode(word.Text, codes, out count);
                    Operator(text, "Tm", 1, 0, 0, 1, left, baseline);
                    Operator(text, "Tz", 100 * wide / (count * GlyphWidth * size));
                    text.Append('<').Append(hex).Append("> Tj\n");
                    if (!word.SpaceAfter) continue;
                    Operator(text, "Tz", Math.Max(1, 100 * (end - left - wide) / (GlyphWidth * size)));
                    text.Append('<').Append(Encode(" ", codes, out count)).Append("> Tj\n");
                }
            }
            return text.Append("ET Q\n").ToString();
        }

        private static void Operator(StringBuilder text, string name, params double[] values)
        {
            foreach (double value in values) text.Append(value.ToString("0.####", CultureInfo.InvariantCulture)).Append(' ');
            text.Append(name).Append(' ');
        }

        // Each different character gets the next free code, which the font then maps back to Unicode.
        private static string Encode(string text, Dictionary<string, int> codes, out int count)
        {
            var hex = new StringBuilder();
            count = 0;
            for (int i = 0; i < text.Length; i++, count++)
            {
                string character = char.IsSurrogatePair(text, i) ? text.Substring(i++, 2) : text.Substring(i, 1);
                int code;
                if (!codes.TryGetValue(character, out code)) codes.Add(character, code = codes.Count + 1);
                hex.Append(code.ToString("X4"));
            }
            return hex.ToString();
        }

        private static void AddFont(PdfUpdate pdf, string reference, Dictionary<string, int> codes)
        {
            var map = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
                "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
            var entries = codes.OrderBy(c => c.Value).ToArray();
            for (int i = 0; i < entries.Length; i += 100)
            {
                var block = entries.Skip(i).Take(100).ToArray();
                map.Append(block.Length).Append(" beginbfchar\n");
                foreach (var entry in block)
                    map.Append('<').Append(entry.Value.ToString("X4")).Append("> <").Append(string.Concat(entry.Key.Select(c => ((int)c).ToString("X4")))).Append(">\n");
                map.Append("endbfchar\n");
            }
            map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");

            // Every code draws the same empty glyph.
            var glyphs = new byte[(codes.Count + 1) * 2];
            for (int i = 1; i < glyphs.Length; i += 2) glyphs[i] = 1;

            byte[] program = Convert.FromBase64String(EmptyFont);
            string descriptor = pdf.Add(new Dictionary<string, object> { { "/Type", "/FontDescriptor" }, { "/FontName", FontName }, { "/Flags", 4 }, { "/FontBBox", new object[] { 0, -200, 500, 800 } },
                { "/ItalicAngle", 0 }, { "/Ascent", 800 }, { "/Descent", -200 }, { "/CapHeight", 800 }, { "/StemV", 80 },
                { "/FontFile2", pdf.AddStream(new Dictionary<string, object> { { "/Length1", program.Length } }, program) } });
            string descendant = pdf.Add(new Dictionary<string, object> { { "/Type", "/Font" }, { "/Subtype", "/CIDFontType2" }, { "/BaseFont", FontName },
                { "/CIDSystemInfo", new Dictionary<string, object> { { "/Registry", "u:Adobe" }, { "/Ordering", "u:Identity" }, { "/Supplement", 0 } } },
                { "/DW", (int)(GlyphWidth * 1000) }, { "/FontDescriptor", descriptor }, { "/CIDToGIDMap", pdf.AddStream(new Dictionary<string, object>(), glyphs) } });
            pdf.Set(reference, new Dictionary<string, object> { { "/Type", "/Font" }, { "/Subtype", "/Type0" }, { "/BaseFont", FontName }, { "/Encoding", "/Identity-H" },
                { "/DescendantFonts", new object[] { descendant } }, { "/ToUnicode", pdf.AddStream(new Dictionary<string, object>(), Encoding.ASCII.GetBytes(map.ToString())) } });
        }

        private const string FontName = "/FanakGlyphless";
        // A TrueType font made for this. Its one glyph is a line without area: nothing to paint even if a program ignores
        // the invisible mode, but with a height, because some readers drop characters that have none.
        private const string EmptyFont =
            "AAEAAAAKAIAAAwAgT1MvMlcpSvMAAACsAAAAYGNtYXAADABTAAABDAAAACxnbHlmPFvy9QAAATgAAAAgaGVhZGEIQz0AAAFYAAAANmhoZWEFFgEvAAABkAAAACRobXR4A+gAAAAAAbQA" +
            "AAAIbG9jYQAQAAAAAAG8AAAABm1heHAABAAEAAABxAAAACBuYW1lAvoPVQAAAeQAAABGcG9zdAADAAEAAAIsAAAAIAADAfQBkAAFAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAEAAAAAAAAAAAAAAABGQU5LAEAAIAAgAyD/OAAAAyAAyAAAAAEAAAAAAAADIAAAACAAAQAAAAEAAwABAAAADAAEACAAAAAEAAQAAQAAACD//wAAACD////hAAEAAAAAAAEA" +
            "AP84AfQDIAACAAABAQEAAAH0/wb/OAPo/gwAAAAAAQAAAAEAAKRHeHNfDzz1AAAD6AAAAAAAAAAAAAAAAAAAAAAAAP84AfQDIAAAAAgAAgAAAAAAAAABAAADIP84AAAB9AAAAAAB9AAB" +
            "AAAAAAAAAAAAAAAAAAAAAgH0AAAB9AAAAAAAAAAQAAAAAQAAAAIAAwABAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAMAKgADAAEECQABABwAAAADAAEECQAEABwAAAADAAEECQAGABwA" +
            "AABGAGEAbgBhAGsARwBsAHkAcABoAGwAZQBzAHMAAAADAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAA";
    }
}
