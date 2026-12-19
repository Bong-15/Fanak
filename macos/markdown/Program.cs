using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Fanak
{
    internal static class PortableProgram
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
#if NET8_0_OR_GREATER
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
#endif
            try
            {
                if (args.Length != 1) throw new ArgumentException("변환할 문서 한 개를 지정하세요.");
                Console.WriteLine(MarkdownConverter.Convert(Path.GetFullPath(args[0])));
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }
    }

    internal static class Converter
    {
        internal static string UniquePath(string source, string suffix, string extension)
        {
            string stem = Path.Combine(Path.GetDirectoryName(source), Path.GetFileNameWithoutExtension(source) + suffix);
            string path = stem + "." + extension;
            for (int i = 1; File.Exists(path) || Directory.Exists(path); i++) path = stem + " (" + i + ")." + extension;
            return path;
        }

        internal static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException ex) { Log.Write(ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Write(ex.Message); }
        }
    }

    internal static class Log
    {
        internal static void Write(string message) { Console.Error.WriteLine(message); }
    }

#if NET8_0_OR_GREATER
    internal static class PortableImage
    {
        internal static byte[] ToPng(byte[] data, string extension)
        {
            if (!OperatingSystem.IsMacOS() || !System.Text.RegularExpressions.Regex.IsMatch(extension, "^[a-z0-9]{1,12}$")) return null;
            string folder = Path.Combine(Path.GetTempPath(), "fanak-md-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string input = Path.Combine(folder, "image." + extension), output = Path.Combine(folder, "image.png");
                File.WriteAllBytes(input, data);
                var start = new ProcessStartInfo("/usr/bin/sips") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (string arg in new[] { "-s", "format", "png", input, "--out", output }) start.ArgumentList.Add(arg);
                using (Process process = Process.Start(start))
                {
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    var stderr = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(30000)) { process.Kill(); return null; }
                    if (process.ExitCode != 0 || !File.Exists(output)) return null;
                }
                return File.ReadAllBytes(output);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception)
            {
                Log.Write(ex.Message);
                return null;
            }
            finally { Directory.Delete(folder, true); }
        }
    }
#endif
}
