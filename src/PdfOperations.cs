using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;

namespace Fanak
{
    internal enum PdfCompression { Lossless, Balanced, Small }

    internal sealed class PdfPageEdit
    {
        public int Number;
        public int Rotation;
    }

    internal static class PdfOperations
    {
        internal static string Merge(string[] files, CancellationToken cancel)
        {
            if (files.Length < 2) throw new ArgumentException("PDF 파일을 두 개 이상 선택해 주세요.");
            string[] paths = files.Select(ValidatePdf).ToArray();
            var arguments = new[] { "--empty", "--pages" }.Concat(paths.Select(file => "--file=" + file)).Concat(new[] { "--" });
            return Run(paths[0], arguments, "_병합", "PDF 병합", cancel);
        }

        internal static string Edit(string file, PdfPageEdit[] pages, bool extract, CancellationToken cancel)
        {
            string source = ValidatePdf(file);
            if (pages == null || pages.Length == 0) throw new ArgumentException("저장할 페이지를 한 쪽 이상 선택해 주세요.");
            if (pages.Any(p => p.Number < 1 || p.Rotation < 0 || p.Rotation >= 360 || p.Rotation % 90 != 0))
                throw new ArgumentException("페이지 번호 또는 회전 각도가 올바르지 않습니다.");

            string range = string.Join(",", pages.Select(p => p.Number.ToString(CultureInfo.InvariantCulture)));
            var arguments = new List<string> { extract ? "--empty" : source, "--pages", "--file=" + source, "--range=" + range, "--" };
            // QPDF applies rotations after page selection, so use the positions in the output.
            foreach (int angle in new[] { 90, 180, 270 })
            {
                string[] positions = pages.Select((page, index) => new { page, index }).Where(p => p.page.Rotation == angle)
                    .Select(p => (p.index + 1).ToString(CultureInfo.InvariantCulture)).ToArray();
                if (positions.Length > 0) arguments.Add("--rotate=+" + angle + ":" + string.Join(",", positions));
            }
            return Run(source, arguments, extract ? "_추출" : "_편집", "PDF 페이지 편집", cancel);
        }

        internal static string Compress(string file, PdfCompression mode, CancellationToken cancel)
        {
            string source = ValidatePdf(file);
            if (!Enum.IsDefined(typeof(PdfCompression), mode)) throw new ArgumentException("PDF 압축 옵션이 올바르지 않습니다.");
            var arguments = new List<string> { source, "--compress-streams=y", "--recompress-flate", "--compression-level=9", "--object-streams=generate" };
            if (mode != PdfCompression.Lossless)
            {
                arguments.Add("--optimize-images");
                arguments.Add("--jpeg-quality=" + (mode == PdfCompression.Balanced ? 85 : 60));
            }
            return Run(source, arguments, "_압축", "PDF 압축", cancel, true);
        }

        internal static string Sign(string file, string signature, BitmapSource image, PdfSignaturePlacement[] placements, CancellationToken cancel)
        {
            string source = ValidatePdf(file);
            if (image == null)
            {
                if (string.IsNullOrEmpty(signature) || Converter.KindOf(signature) != FileKind.Image || !File.Exists(signature))
                    throw new ArgumentException("서명 이미지 파일을 선택해 주세요.");
                image = Converter.LoadUpright(signature);
            }
            if (placements == null || placements.Length == 0) throw new ArgumentException("PDF에 서명을 배치해 주세요.");
            string metadata = Path.GetTempFileName();
            string update = Path.GetTempFileName();
            try
            {
                Execute(new[] { "--json=2", "--json-key=pages", "--json-key=qpdf", "--json-stream-data=none", source, metadata }, "PDF 정보 읽기", cancel);
                PdfSignature.CreateUpdate(metadata, update, image, placements, cancel);
                return Run(source, new[] { source, "--update-from-json=" + update, "--min-version=1.4" }, "_서명", "PDF 서명 삽입", cancel);
            }
            finally
            {
                Converter.TryDelete(metadata);
                Converter.TryDelete(update);
            }
        }

        private static string ValidatePdf(string file)
        {
            string path = Path.GetFullPath(file);
            if (Converter.KindOf(path) != FileKind.Pdf) throw new NotSupportedException("PDF 파일에 사용할 수 있는 기능입니다.");
            if (!File.Exists(path)) throw new FileNotFoundException("파일을 찾을 수 없습니다.", path);
            return path;
        }

        private static string Run(string source, IEnumerable<string> options, string suffix, string title, CancellationToken cancel, bool requireSmaller = false)
        {
            // Publish the result only after QPDF has finished successfully. Use an argument file to
            // support many input files and avoid command-line quoting or length limits.
            string temporary = Path.Combine(Path.GetDirectoryName(source), ".fanak-" + Guid.NewGuid().ToString("N") + ".pdf");
            try
            {
                Execute(options.Concat(new[] { temporary }), title, cancel);
                if (!File.Exists(temporary)) throw new InvalidDataException(title + " 결과가 없습니다.");
                cancel.ThrowIfCancellationRequested();
                if (requireSmaller && new FileInfo(temporary).Length >= new FileInfo(source).Length)
                    throw new InvalidOperationException("이 압축 옵션으로는 원본보다 용량을 줄일 수 없습니다.");
                string output = Converter.UniquePath(source, suffix, "pdf");
                File.Move(temporary, output);
                return output;
            }
            finally
            {
                Converter.TryDelete(temporary);
            }
        }

        private static void Execute(IEnumerable<string> options, string title, CancellationToken cancel)
        {
            string engine = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "qpdf", "qpdf.exe");
            if (!File.Exists(engine)) throw new FileNotFoundException("PDF 엔진(qpdf)이 없습니다. Fanak 배포 폴더를 다시 확인해 주세요.");
            string arguments = Path.GetTempFileName();
            try
            {
                File.WriteAllLines(arguments, options, new UTF8Encoding(false));
                cancel.ThrowIfCancellationRequested();
                var startInfo = new ProcessStartInfo(engine, "\"@" + arguments + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    StandardErrorEncoding = Encoding.UTF8
                };
                using (var process = Process.Start(startInfo))
                using (cancel.Register(() => Stop(process)))
                {
                    var errors = process.StandardError.ReadToEndAsync();
                    process.WaitForExit();
                    string details = errors.GetAwaiter().GetResult().Trim();
                    cancel.ThrowIfCancellationRequested();
                    if (process.ExitCode != 0) throw new InvalidDataException(title + "에 실패했습니다. " + details);
                }
            }
            finally { Converter.TryDelete(arguments); }
        }

        private static void Stop(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception ex) { Log.Write("PDF 엔진 종료 실패: " + ex.Message); }
        }
    }
}
