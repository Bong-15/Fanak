using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Fanak
{
    internal sealed class OcrLanguageOption
    {
        public string Name, Tag;
        public override string ToString() { return Name; }
    }

    internal static class ImageOcr
    {
        internal static OcrLanguageOption[] Languages()
        {
            var installed = OcrEngine.AvailableRecognizerLanguages.Select(language => new OcrLanguageOption
            {
                Name = language.DisplayName + " (" + language.LanguageTag + ")", Tag = language.LanguageTag
            }).ToArray();
            if (installed.Length == 0) return installed;
            return new[] { new OcrLanguageOption { Name = "시스템 언어 (자동)", Tag = "" } }.Concat(installed).ToArray();
        }

        internal static OcrEngine CreateEngine(string language)
        {
            OcrEngine engine;
            if (string.IsNullOrEmpty(language))
            {
                engine = OcrEngine.TryCreateFromUserProfileLanguages();
                if (engine == null)
                {
                    Language first = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
                    if (first != null) engine = OcrEngine.TryCreateFromLanguage(first);
                }
            }
            else engine = OcrEngine.TryCreateFromLanguage(new Language(language));
            if (engine == null) throw new InvalidOperationException("선택한 Windows 글자 인식(OCR) 언어가 설치되어 있지 않습니다.");
            return engine;
        }

        internal static string Recognize(string file, string language, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            OcrEngine engine = CreateEngine(language);
            BitmapSource image = Converter.LoadUpright(file);
            int maximum = checked((int)OcrEngine.MaxImageDimension);
            if (Math.Max(image.PixelWidth, image.PixelHeight) > maximum)
            {
                var size = ImageProcessing.Fit(image.PixelWidth, image.PixelHeight, maximum, maximum, true);
                image = ImageProcessing.ResizeExact(image, size.Width, size.Height);
            }
            image = Converter.FlattenOnWhite(image);
            byte[] png = Converter.EncodeImage(image, "PNG", 90);
            using (var memory = new InMemoryRandomAccessStream())
            {
                using (var writer = new DataWriter(memory))
                {
                    writer.WriteBytes(png);
                    Converter.Wait(writer.StoreAsync());
                    writer.DetachStream();
                }
                memory.Seek(0);
                var decoder = Converter.Wait(Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(memory));
                using (SoftwareBitmap bitmap = Converter.Wait(decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore)))
                {
                    OcrResult result = Converter.Wait(engine.RecognizeAsync(bitmap));
                    cancel.ThrowIfCancellationRequested();
                    return string.Join(Environment.NewLine, result.Lines.Select(line => line.Text));
                }
            }
        }

        internal static string Save(string file, string language, string recognized, CancellationToken cancel)
        {
            string value = recognized ?? Task.Run(() => Recognize(file, language, cancel)).GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException("이미지에서 인식된 텍스트가 없습니다.");
            string output = Converter.UniquePath(file, "_OCR", "txt");
            cancel.ThrowIfCancellationRequested();
            ImageProcessing.WriteBytes(output, new UTF8Encoding(false).GetBytes(value));
            return output;
        }
    }
}
