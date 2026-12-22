using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading;

internal static class LocalMigrationSmoke
{
    private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static Assembly _app;
    private static object Call(string type, string method, params object[] args)
    { return _app.GetType("Fanak." + type, true).GetMethod(method, Flags).Invoke(null, args); }
    private static void Assert(bool condition, string message)
    { if (!condition) throw new Exception(message); }

    private static int Main(string[] args)
    {
        AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
        AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
        try
        {
            string source = Path.GetFullPath(args[0]);
            _app = Assembly.LoadFrom(args.Length == 3 && args[1] == "--detect-only" ? args[2] : Path.Combine(source, "Fanak.exe"));
            string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fanak", "App");
            Assert((bool)Call("UpdatePackage", "RequiresLocalInstall", source), "Reparse-point installation was not detected");
            Assert((bool)Call("UpdatePackage", "RequiresLocalInstall", @"\\nas\share\Fanak"), "UNC installation was not detected");
            Assert(!(bool)Call("UpdatePackage", "RequiresLocalInstall", local), "Local installation was incorrectly blocked");
            var target = (string)Call("UpdateService", "SelectInstallDirectory", source, new Version(1, 6, 3));
            Assert(target == local, "Wrong relocation target");
            Console.WriteLine("PASS: reparse-point and network installation detection; local destination selected");
            if (args.Length >= 2 && args[1] == "--detect-only") return 0;
            Assert(!File.Exists(Path.Combine(local, "Fanak.exe")), "Refusing to replace an existing local installation during the smoke test");
            string json;
            using (var response = (HttpWebResponse)Call("UpdateService", "Open", "https://api.github.com/repos/Bong-15/Fanak/releases?per_page=100", CancellationToken.None))
            using (var reader = new StreamReader(response.GetResponseStream())) json = reader.ReadToEnd();
            object release = Call("UpdateService", "SelectRelease", json, new Version(1, 6, 2));
            Assert(release != null && (Version)release.GetType().GetField("Version", Flags).GetValue(release) == new Version(1, 6, 3), "Expected published 1.6.3 release");
            string work = (string)Call("UpdateService", "Prepare", release, target, new Action<long>(_ => { }), CancellationToken.None);
            var settingsType = _app.GetType("Fanak.AppSettings", true);
            object settings = Activator.CreateInstance(settingsType);
            settingsType.GetField("DefaultDpi", Flags).SetValue(settings, 450);
            settingsType.GetField("HotkeyKeys", Flags).SetValue(settings, new[] { 0x78 });
            settingsType.GetField("AutoCheckUpdates", Flags).SetValue(settings, false);
            settingsType.GetMethod("SaveToNew", Flags).Invoke(settings, new object[] { Path.Combine(target, "settings.ini") });
            Call("UpdateService", "StartInstaller", source, work, new Version(1, 6, 3));
            Console.WriteLine("PASS: verified real release and launched local-install helper from a reparse-point source");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
