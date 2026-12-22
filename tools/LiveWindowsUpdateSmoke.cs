using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Automation;
using Microsoft.Win32;

internal static class LiveWindowsUpdateSmoke
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "FanakConvert";

    private static void Assert(bool condition, string message)
    { if (!condition) throw new Exception(message); }

    private static string ImagePath(Process process)
    {
        try { return process.MainModule.FileName; }
        catch { return ""; }
    }

    private static string SignatureFingerprint()
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fanak", "Signatures");
        if (!Directory.Exists(directory)) return "";
        using (var sha = SHA256.Create())
            return string.Join("\n", Directory.GetFiles(directory).OrderBy(path => path).Select(path => Path.GetFileName(path) + ":" + Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(path)))));
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string install = Path.GetFullPath(args[0]);
        string executable = Path.Combine(install, "Fanak.exe");
        object originalStart = null;
        bool startExists = false;
        try
        {
            Assert(Process.GetProcessesByName("Fanak").Length == 0, "An existing Fanak instance is running; avoid touching the user's installed app.");
            Assert(FileVersionInfo.GetVersionInfo(executable).FileVersion == "1.6.1.0", "The previous release is not 1.6.1");
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                if (key != null) { originalStart = key.GetValue(RunName); startExists = originalStart != null; }
            }
            string settings = "hotkey=78\r\ndefault_dpi=450\r\nnotify_on_done=0\r\nauto_check_updates=1\r\n";
            File.WriteAllText(Path.Combine(install, "settings.ini"), settings);
            File.WriteAllText(Path.Combine(install, "preserve.txt"), "untouched");
            string signatures = SignatureFingerprint();
            using (var old = Process.Start(new ProcessStartInfo(executable) { WorkingDirectory = install, UseShellExecute = false }))
            {
                Console.WriteLine("Started actual published Windows Fanak 1.6.1; waiting for automatic check.");
                var windowCondition = new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, old.Id), new PropertyCondition(AutomationElement.NameProperty, "Fanak 업데이트"));
                AutomationElement window = null;
                DateTime deadline = DateTime.UtcNow.AddSeconds(60);
                while (DateTime.UtcNow < deadline && !old.HasExited && window == null)
                {
                    window = AutomationElement.RootElement.FindFirst(TreeScope.Children, windowCondition);
                    if (window == null) Thread.Sleep(300);
                }
                Assert(window != null, "1.6.1 never displayed the automatic 1.6.2 update dialog");
                var button = window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, "다운로드 및 설치"));
                Assert(button != null, "Update install button missing");
                var patterns = button.GetSupportedPatterns();
                Assert(patterns.Contains(InvokePattern.Pattern), "Install button does not support invocation");
                Console.WriteLine("PASS: actual 1.6.1 UI automatically found a newer release and offered installation.");
                ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                Assert(old.WaitForExit(240000), "Previous app did not shut down after download and installation approval");
                Console.WriteLine("PASS: actual updater downloaded and staged the release, then exited the previous app.");
                deadline = DateTime.UtcNow.AddSeconds(90);
                Process current = null;
                while (DateTime.UtcNow < deadline && current == null)
                {
                    if (File.Exists(executable) && FileVersionInfo.GetVersionInfo(executable).FileVersion == "1.6.2.0")
                        current = Process.GetProcessesByName("Fanak").FirstOrDefault(p => p.Id != old.Id && string.Equals(ImagePath(p), executable, StringComparison.OrdinalIgnoreCase));
                    if (current == null) Thread.Sleep(400);
                }
                Assert(current != null, "The actual new Fanak app did not restart in the original installation folder");
                using (current)
                {
                    Assert(File.ReadAllText(Path.Combine(install, "settings.ini")) == settings, "Settings changed unexpectedly");
                    Assert(File.ReadAllText(Path.Combine(install, "preserve.txt")) == "untouched", "Personal file was not preserved");
                    Assert(SignatureFingerprint() == signatures, "The existing signature library changed during the update");
                    Console.WriteLine("PASS: real published Windows 1.6.1 -> 1.6.2 update, new application process launched, settings and signatures unchanged.");
                }
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            // These are exclusively processes launched from the isolated test installation.
            foreach (var process in Process.GetProcessesByName("Fanak"))
            {
                using (process)
                    if (string.Equals(ImagePath(process), executable, StringComparison.OrdinalIgnoreCase))
                    {
                        try { process.Kill(); process.WaitForExit(10000); } catch (InvalidOperationException) { }
                    }
            }
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (key != null && string.Equals(key.GetValue(RunName) as string, "\"" + executable + "\"", StringComparison.OrdinalIgnoreCase))
                {
                    if (startExists) key.SetValue(RunName, originalStart); else key.DeleteValue(RunName, false);
                }
            }
        }
    }
}
