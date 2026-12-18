using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Fanak
{
    internal static class PdfMerger
    {
        internal static string Merge(string[] files, CancellationToken cancel)
        {
            if (files.Length < 2) throw new ArgumentException("PDF 파일을 두 개 이상 선택해 주세요.");
            string[] paths = files.Select(Path.GetFullPath).ToArray();
            foreach (string file in paths)
            {
                if (Converter.KindOf(file) != FileKind.Pdf) throw new NotSupportedException("PDF 파일만 병합할 수 있습니다.");
                if (!File.Exists(file)) throw new FileNotFoundException("파일을 찾을 수 없습니다.", file);
            }

            string engine = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "qpdf", "qpdf.exe");
            if (!File.Exists(engine)) throw new FileNotFoundException("병합 엔진(qpdf)이 없습니다. Fanak 배포 폴더를 다시 확인해 주세요.");

            // Publish the result only after QPDF has finished successfully. Use an argument file to
            // support many input files and avoid command-line quoting or length limits.
            string temporary = Path.Combine(Path.GetDirectoryName(paths[0]), ".fanak-" + Guid.NewGuid().ToString("N") + ".pdf");
            string arguments = Path.GetTempFileName();
            try
            {
                File.WriteAllLines(arguments, new[] { "--empty", "--pages" }
                    .Concat(paths.Select(file => "--file=" + file))
                    .Concat(new[] { "--", temporary }), new UTF8Encoding(false));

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
                    if (process.ExitCode != 0 || !File.Exists(temporary))
                        throw new InvalidDataException("PDF 병합에 실패했습니다. " + details);
                }

                cancel.ThrowIfCancellationRequested();
                string output = Converter.UniquePath(paths[0], "_병합", "pdf");
                File.Move(temporary, output);
                return output;
            }
            finally
            {
                Converter.TryDelete(arguments);
                Converter.TryDelete(temporary);
            }
        }

        private static void Stop(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception ex) { Log.Write("PDF 병합 엔진 종료 실패: " + ex.Message); }
        }
    }
}
