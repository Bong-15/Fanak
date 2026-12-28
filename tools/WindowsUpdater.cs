using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Fanak;

internal static class WindowsUpdater
{
    [STAThread]
    private static int Main(string[] args)
    {
        UpdatePackage.EnableLongPaths();
        string install = null;
        string work = null;
        bool smoke = args.Length == 5 && args[4] == "--smoke";
        bool newLocal = args.Length == 5 && args[4] == "--new-local";
        try
        {
            if (args.Length != 4 && !smoke && !newLocal) throw new ArgumentException("업데이트 인수 오류");
            install = Path.GetFullPath(args[0]);
            work = Path.GetFullPath(args[1]);
            if (!string.Equals(Path.GetDirectoryName(work), install.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(work).StartsWith(".fanak-update-", StringComparison.Ordinal)) throw new IOException("업데이트 작업 폴더 오류");
            UpdatePackage.RequireLocalInstall(install);
            if (newLocal ? !UpdatePackage.CanCreateLocalInstall(install) : !File.Exists(Path.Combine(install, "Fanak.exe"))) throw new IOException("FoxDrop 설치 폴더를 확인할 수 없습니다.");
            var version = UpdatePackage.NormalizeVersion(args[3]);
            string stage = Path.Combine(work, "stage");
            UpdatePackage.Validate(stage, version);
            try { using (var old = Process.GetProcessById(int.Parse(args[2]))) if (!old.WaitForExit(60000)) throw new IOException("기존 FoxDrop을 종료하지 못했습니다."); }
            catch (ArgumentException) { }
            using (var mutex = new Mutex(false, smoke ? @"Local\Fanak.UpdateSmoke" : @"Local\Fanak.SingleInstance"))
            {
                bool locked = false;
                try { locked = mutex.WaitOne(15000); } catch (AbandonedMutexException) { locked = true; }
                if (!locked) throw new IOException("FoxDrop을 종료한 뒤 다시 시도해 주세요.");
                try
                {
                    UpdatePackage.Replace(install, stage, Path.Combine(work, "backup"), () =>
                    {
                        if (smoke)
                        {
                            using (var process = Process.Start(new ProcessStartInfo(Path.Combine(install, "Fanak.exe"), "--version") { UseShellExecute = false, CreateNoWindow = true }))
                                if (!process.WaitForExit(30000) || process.ExitCode != 0) throw new IOException("업데이트 실행 검사 실패");
                        }
                        else
                        {
                            mutex.ReleaseMutex(); locked = false;
                            Process.Start(new ProcessStartInfo(Path.Combine(install, "Fanak.exe")) { WorkingDirectory = install });
                        }
                    });
                }
                finally { if (locked) mutex.ReleaseMutex(); }
            }
            try { Directory.Delete(UpdatePackage.ExtendedPath(work), true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return 0;
        }
        catch (Exception ex)
        {
            if (!smoke)
            {
                MessageBox.Show("업데이트를 완료하지 못했습니다. 기존 FoxDrop을 다시 실행해 주세요.\n" + ex.Message + (work == null ? "" : "\n복구 파일: " + work), "FoxDrop 업데이트", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
