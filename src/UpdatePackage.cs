using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Fanak
{
    internal static class UpdatePackage
    {
        // The portable folder may contain settings and the user's own files. Only shipped items are replaced.
        internal static readonly string[] Managed = { "advanced", "qpdf", "ThirdPartyLicenses", "ThirdParty-Notice.md", "사용설명서.txt", "FanakUpdater.exe", "Fanak.exe" };

        internal static string LocalInstallDirectory
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fanak", "App"); }
        }

        internal static bool SameDirectory(string left, string right)
        {
            return string.Equals(Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        }

        internal static bool RequiresLocalInstall(string install)
        {
            string path = Path.GetFullPath(install);
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
            if (new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network) return true;
            // Windows can disguise cloud placeholders for older applications. Expose them only
            // while inspecting the update destination, then restore the thread's original mode.
            sbyte previous = -1;
            try { previous = RtlSetThreadPlaceholderCompatibilityMode(2); }
            catch (EntryPointNotFoundException) { }
            try
            {
                for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
                    if (IsReparseOrInaccessible(directory.FullName)) return true;
                foreach (string name in Managed)
                    if (IsReparseOrInaccessible(Path.Combine(path, name))) return true;
                return false;
            }
            finally { if (previous >= 0) RtlSetThreadPlaceholderCompatibilityMode(previous); }
        }

        private static bool IsReparseOrInaccessible(string path)
        {
            uint attributes = GetFileAttributes(ExtendedPath(path));
            if (attributes == uint.MaxValue)
            {
                int error = Marshal.GetLastWin32Error();
                return error != 2 && error != 3; // A new installation may not exist yet.
            }
            return (attributes & (uint)FileAttributes.ReparsePoint) != 0;
        }

        [DllImport("ntdll.dll")]
        private static extern sbyte RtlSetThreadPlaceholderCompatibilityMode(sbyte mode);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFileAttributesW")]
        private static extern uint GetFileAttributes(string path);

        internal static void RequireLocalInstall(string install)
        {
            if (RequiresLocalInstall(install)) throw new IOException("동기화 또는 네트워크 폴더에서는 업데이트 파일을 안전하게 교체할 수 없습니다. 로컬 설치 위치를 사용해 주세요.");
        }

        internal static bool CanCreateLocalInstall(string install)
        {
            return SameDirectory(install, LocalInstallDirectory) && !RequiresLocalInstall(install) &&
                !Managed.Any(name => File.Exists(Path.Combine(install, name)) || Directory.Exists(Path.Combine(install, name)));
        }

        internal static void EnableLongPaths()
        {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
        }

        internal static string ExtendedPath(string fullPath)
        {
            if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal)) return fullPath;
            return fullPath.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + fullPath.Substring(2) : @"\\?\" + fullPath;
        }

        internal static Version NormalizeVersion(string text)
        {
            Version value;
            if (!Version.TryParse(text, out value) || value.Revision > 0) throw new InvalidDataException("버전 정보가 올바르지 않습니다.");
            return new Version(value.Major, value.Minor, Math.Max(0, value.Build));
        }

        internal static string Digest(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        internal static void Extract(string archive, string stage, Version version)
        {
            Directory.CreateDirectory(ExtendedPath(Path.GetFullPath(stage)));
            string prefix = ExtendedPath(Path.GetFullPath(stage).TrimEnd(Path.DirectorySeparatorChar)) + Path.DirectorySeparatorChar;
            using (var file = File.OpenRead(archive))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    if (name == "Fanak/") continue;
                    if (!name.StartsWith("Fanak/", StringComparison.Ordinal)) throw new InvalidDataException("업데이트 ZIP 구조가 올바르지 않습니다.");
                    string relative = name.Substring(6).TrimEnd('/');
                    string[] parts = relative.Split('/');
                    if (parts.Any(p => p.Length == 0 || p == "." || p == ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.EndsWith(".") || p.EndsWith(" ")) || !Managed.Contains(parts[0], StringComparer.OrdinalIgnoreCase))
                        throw new InvalidDataException("허용되지 않은 업데이트 파일 경로입니다.");
                    // Every relative component has already been checked. Use Win32's extended path
                    // form so bundled libraries can install even when their full path exceeds MAX_PATH.
                    string target = prefix + string.Join(Path.DirectorySeparatorChar.ToString(), parts);
                    if (name.EndsWith("/")) Directory.CreateDirectory(target);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        using (var input = entry.Open())
                        using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None)) input.CopyTo(output);
                    }
                }
            }
            Validate(stage, version);
        }

        internal static void Validate(string stage, Version version)
        {
            foreach (string name in Managed)
                if (!File.Exists(Path.Combine(stage, name)) && !Directory.Exists(Path.Combine(stage, name))) throw new InvalidDataException("업데이트 파일 누락: " + name);
            foreach (string path in new[] { "Fanak.exe", "FanakUpdater.exe", "advanced/FanakAdvanced/FanakAdvanced.exe", "qpdf/qpdf.exe" })
                if (!File.Exists(Path.Combine(stage, path))) throw new InvalidDataException("업데이트 실행 파일 누락: " + path);
            var actual = NormalizeVersion(FileVersionInfo.GetVersionInfo(Path.Combine(stage, "Fanak.exe")).FileVersion);
            if (actual != version) throw new InvalidDataException("다운로드된 프로그램 버전이 일치하지 않습니다.");
        }

        internal static void Move(string source, string target)
        {
            if (Directory.Exists(source)) Directory.Move(source, target);
            else File.Move(source, target);
        }

        internal static void Replace(string install, string stage, string backup, Action launch)
        {
            RequireLocalInstall(install);
            Directory.CreateDirectory(backup);
            var old = new List<string>();
            var added = new List<string>();
            try
            {
                foreach (string name in Managed)
                {
                    string destination = Path.Combine(install, name);
                    if (File.Exists(destination) || Directory.Exists(destination))
                    {
                        if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0) throw new IOException("업데이트 경로가 연결된 폴더입니다: " + name);
                        Move(destination, Path.Combine(backup, name)); old.Add(name);
                    }
                    Move(Path.Combine(stage, name), destination); added.Add(name);
                }
                launch();
            }
            catch
            {
                foreach (string name in added.AsEnumerable().Reverse()) Move(Path.Combine(install, name), Path.Combine(stage, name));
                foreach (string name in old.AsEnumerable().Reverse()) Move(Path.Combine(backup, name), Path.Combine(install, name));
                throw;
            }
        }
    }
}
