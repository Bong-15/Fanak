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
        // QPDF repaired something small in the source, but the result is complete.
        private const int SucceededWithWarnings = 3;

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

        internal static bool IsEncrypted(string file)
        {
            string engine = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "qpdf", "qpdf.exe");
            if (!File.Exists(engine)) return false;
            using (var process = Process.Start(new ProcessStartInfo(engine, "--is-encrypted \"" + file + "\"") { UseShellExecute = false, CreateNoWindow = true }))
            {
                process.WaitForExit();
                return process.ExitCode == 0;
            }
        }

        // Removes the password when set is false, and otherwise saves a copy that asks for it (AES-256).
        internal static string ChangePassword(string file, string password, bool set, CancellationToken cancel)
        {
            string source = ValidatePdf(file);
            if (string.IsNullOrEmpty(password)) throw new ArgumentException("암호를 입력해 주세요.");
            if (password != null && password.IndexOfAny(new[] { '\r', '\n' }) >= 0) throw new ArgumentException("암호에 줄바꿈을 넣을 수 없습니다.");
            bool encrypted = IsEncrypted(source);
            if (!set && !encrypted) throw new InvalidOperationException("암호가 걸려 있지 않은 PDF입니다.");
            if (set && encrypted) throw new InvalidOperationException("이미 암호가 걸린 PDF입니다. 먼저 암호를 해제해 주세요.");
            string[] arguments = set
                ? new[] { source, "--encrypt", "--user-password=" + password, "--owner-password=" + password, "--bits=256", "--" }
                : new[] { source, "--password=" + password, "--decrypt" };
            return Run(source, arguments, set ? "_암호설정" : "_암호해제", set ? "PDF 암호 설정" : "PDF 암호 해제", cancel);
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
                ReadStructure(source, metadata, cancel);
                PdfSignature.CreateUpdate(metadata, update, image, placements, cancel);
                return ApplyUpdate(source, update, "_서명", "PDF 서명 삽입", cancel);
            }
            finally
            {
                Converter.TryDelete(metadata);
                Converter.TryDelete(update);
            }
        }

        internal static void ReadStructure(string file, string metadata, CancellationToken cancel)
        {
            Execute(new[] { "--json=2", "--json-key=pages", "--json-key=qpdf", "--json-stream-data=none", ValidatePdf(file), metadata }, "PDF 정보 읽기", cancel);
        }

        internal static string ApplyUpdate(string file, string update, string suffix, string title, CancellationToken cancel)
        {
            string source = ValidatePdf(file);
            return Run(source, new[] { source, "--update-from-json=" + update, "--min-version=1.4" }, suffix, title, cancel);
        }

        internal static void WriteDecrypted(string file, string output, CancellationToken cancel)
        {
            Execute(new[] { ValidatePdf(file), "--decrypt", output }, "PDF 읽기", cancel);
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
            if (!File.Exists(engine)) throw new FileNotFoundException("PDF 엔진(qpdf)이 없습니다. FoxDrop 배포 폴더를 다시 확인해 주세요.");
            cancel.ThrowIfCancellationRequested();
            // Arguments go through standard input: no length or quoting limits, and a password never reaches the disk.
            byte[] arguments = new UTF8Encoding(false).GetBytes(string.Join("\n", options) + "\n");
            var startInfo = new ProcessStartInfo(engine, "@-")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8
            };
            using (var process = Process.Start(startInfo))
            using (cancel.Register(() => Stop(process)))
            {
                var errors = process.StandardError.ReadToEndAsync();
                try
                {
                    process.StandardInput.BaseStream.Write(arguments, 0, arguments.Length);
                    process.StandardInput.Close();
                }
                catch (IOException) { } // It stopped before reading everything; its exit code says why.
                process.WaitForExit();
                string details = errors.GetAwaiter().GetResult().Trim();
                cancel.ThrowIfCancellationRequested();
                if (process.ExitCode == SucceededWithWarnings) Log.Write(title + " 경고: " + details);
                else if (process.ExitCode != 0)
                {
                    if (details.IndexOf("invalid password", StringComparison.OrdinalIgnoreCase) >= 0)
                        throw new InvalidDataException(title.StartsWith("PDF 암호", StringComparison.Ordinal) ? "암호가 맞지 않습니다." : "암호가 걸린 PDF입니다. 메뉴의 \"암호\"에서 먼저 해제해 주세요.");
                    throw new InvalidDataException(title + "에 실패했습니다. " + details);
                }
            }
        }

        private static void Stop(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception ex) { Log.Write("PDF 엔진 종료 실패: " + ex.Message); }
        }
    }
}
