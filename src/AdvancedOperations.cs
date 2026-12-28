using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Fanak
{
    internal static class AdvancedOperations
    {
        internal static readonly HashSet<string> VideoActions = new HashSet<string> { "MP4", "MOV", "WEBM", "MP3", "WAV", "VIDGIF", "FRAME", "HD720", "HD1080", "VIDCOMPRESS", "MUTE" };
        internal static readonly HashSet<string> Actions = new HashSet<string>(VideoActions.Concat(new[] { "BACKGROUND", "HALF", "PDFDOCX", "PDFLAYOUT", "PDFMD", "PDFTXT", "PDFSPLIT", "WEBP", "HEIC" }));

        internal static List<string> Run(string source, string action, ConvertRequest request, string preview = null)
        {
            string app = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fanak.exe");
            string helper = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "advanced", "FanakAdvanced", "FanakAdvanced.exe");
            if (!File.Exists(helper)) throw new FileNotFoundException("FoxDrop 고급 변환 구성요소가 없습니다. 전체 패키지를 다시 설치하세요.", helper);
            var args = new List<string> { action, source, "--windows-ocr", app };
            if (!request.TrimSignature) args.Add("--keep-canvas");
            if (request.Dpi.HasValue) { args.Add("--dpi"); args.Add(request.Dpi.Value.ToString()); }
            if (request.Resample) args.Add("--resample");
            if (request.Crop.HasValue)
            {
                var crop = request.Crop.Value;
                args.Add("--crop"); args.Add(string.Join(",", crop.X, crop.Y, crop.Width, crop.Height));
            }
            if (preview != null) { args.Add("--preview"); args.Add(preview); }
            var start = new ProcessStartInfo(helper, string.Join(" ", args.Select(Quote)))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using (var process = Process.Start(start))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                var errors = process.StandardError.ReadToEndAsync();
                using (request.Cancel.Register(() => Stop(process)))
                {
                    process.WaitForExit();
                    request.Cancel.ThrowIfCancellationRequested();
                    string message = output.GetAwaiter().GetResult().Trim();
                    var json = new JavaScriptSerializer();
                    if (process.ExitCode != 0)
                    {
                        string detail = errors.GetAwaiter().GetResult().Trim();
                        if (message.StartsWith("\"")) detail = json.Deserialize<string>(message);
                        throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail) ? "고급 변환을 완료하지 못했습니다." : detail);
                    }
                    return json.Deserialize<List<string>>(message);
                }
            }
        }

        private static string Quote(string value) { return "\"" + value.Replace("\"", "\\\"") + "\""; }

        private static void Stop(Process process)
        {
            try
            {
                if (process.HasExited) return;
                using (var kill = Process.Start(new ProcessStartInfo("taskkill.exe", "/PID " + process.Id + " /T /F") { UseShellExecute = false, CreateNoWindow = true }))
                    kill.WaitForExit();
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }
}
