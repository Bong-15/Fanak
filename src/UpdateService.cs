using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Fanak
{
    internal sealed class UpdateRelease
    {
        public Version Version;
        public string Notes, Url, Sha256;
        public long Size;
    }

    internal static class UpdateService
    {
        private const string Api = "https://api.github.com/repos/Bong-15/Fanak/releases?per_page=100";
        internal static readonly Version Current = UpdatePackage.NormalizeVersion(Assembly.GetExecutingAssembly().GetName().Version.ToString());

        internal static string SelectInstallDirectory(string current, Version version)
        {
            if (!UpdatePackage.RequiresLocalInstall(current)) return current;
            string local = UpdatePackage.LocalInstallDirectory;
            UpdatePackage.RequireLocalInstall(local);
            string exe = Path.Combine(local, "Fanak.exe");
            if (File.Exists(exe))
            {
                var info = FileVersionInfo.GetVersionInfo(exe);
                if (info.ProductName != "Fanak 변환기") throw new IOException("로컬 설치 폴더에 다른 프로그램이 있습니다: " + local);
                if (UpdatePackage.NormalizeVersion(info.FileVersion) > version) throw new IOException("로컬 설치 폴더에 이미 더 최신 FoxDrop이 있습니다: " + local);
            }
            else if (!UpdatePackage.CanCreateLocalInstall(local)) throw new IOException("로컬 설치 폴더에 기존 구성 요소가 있습니다: " + local);
            return local;
        }

        internal static UpdateRelease Check(CancellationToken cancel)
        {
            string json;
            using (var response = Open(Api, cancel))
            using (var reader = new StreamReader(response.GetResponseStream())) json = reader.ReadToEnd();
            return SelectRelease(json, Current);
        }

        internal static UpdateRelease SelectRelease(string json, Version current)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
            var releases = serializer.Deserialize<List<Dictionary<string, object>>>(json);
            UpdateRelease latest = null;
            foreach (var release in releases)
            {
                if ((bool)release["draft"] || (bool)release["prerelease"]) continue;
                string tag = Convert.ToString(release["tag_name"]);
                var match = Regex.Match(tag, @"^(\d{6})-ver(\d+\.\d+(?:\.\d+)?)$");
                if (!match.Success) continue;
                Version version = UpdatePackage.NormalizeVersion(match.Groups[2].Value);
                if (version <= current || (latest != null && version <= latest.Version)) continue;
                string name = "Fanak_" + match.Groups[1].Value + "_ver" + match.Groups[2].Value + ".zip";
                var assets = release["assets"] as System.Collections.ArrayList;
                if (assets == null) continue;
                foreach (Dictionary<string, object> asset in assets)
                {
                    object digest;
                    if (Convert.ToString(asset["name"]) != name || !asset.TryGetValue("digest", out digest)) continue;
                    string hash = Convert.ToString(digest);
                    string url = Convert.ToString(asset["browser_download_url"]);
                    string expected = "https://github.com/Bong-15/Fanak/releases/download/" + tag + "/" + name;
                    long size = Convert.ToInt64(asset["size"]);
                    if (url != expected || size <= 0 || !Regex.IsMatch(hash, @"^sha256:[a-fA-F0-9]{64}$")) continue;
                    latest = new UpdateRelease { Version = version, Url = url, Sha256 = hash.Substring(7).ToLowerInvariant(), Size = size, Notes = Convert.ToString(release["body"]) };
                    break;
                }
            }
            return latest;
        }

        private static HttpWebResponse Open(string url, CancellationToken cancel)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            for (int redirects = 0; redirects < 6; redirects++)
            {
                cancel.ThrowIfCancellationRequested();
                var uri = new Uri(url);
                if (uri.Scheme != "https" || !(uri.Host == "api.github.com" || uri.Host == "github.com" || uri.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal))) throw new IOException("공식 GitHub HTTPS 주소가 아닙니다.");
                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.UserAgent = "Fanak/" + Current;
                request.Accept = uri.Host == "api.github.com" ? "application/vnd.github+json" : "application/octet-stream";
                request.AllowAutoRedirect = false;
                request.Timeout = 20000;
                request.ReadWriteTimeout = 30000;
                HttpWebResponse response;
                using (cancel.Register(request.Abort)) response = (HttpWebResponse)request.GetResponse();
                int status = (int)response.StatusCode;
                if (status >= 300 && status < 400)
                {
                    string next = response.Headers["Location"];
                    response.Dispose();
                    if (string.IsNullOrWhiteSpace(next)) throw new IOException("GitHub 다운로드 주소 오류");
                    url = new Uri(uri, next).AbsoluteUri;
                    continue;
                }
                return response;
            }
            throw new IOException("GitHub 다운로드 연결 오류");
        }

        internal static string Prepare(UpdateRelease release, string install, Action<long> progress, CancellationToken cancel)
        {
            UpdatePackage.RequireLocalInstall(install);
            string work = Path.Combine(install, ".fanak-update-" + Guid.NewGuid().ToString("N").Substring(0, 12));
            Directory.CreateDirectory(work);
            try
            {
                string archive = Path.Combine(work, "update.zip");
                using (var response = Open(release.Url, cancel))
                using (var input = response.GetResponseStream())
                using (var output = new FileStream(archive, FileMode.CreateNew))
                {
                    var buffer = new byte[128 * 1024]; long total = 0; int count;
                    using (cancel.Register(() => input.Close()))
                    while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        total += count;
                        if (total > release.Size) throw new IOException("다운로드 크기가 일치하지 않습니다.");
                        output.Write(buffer, 0, count); progress(total);
                    }
                    if (total != release.Size) throw new IOException("다운로드 크기가 일치하지 않습니다.");
                }
                cancel.ThrowIfCancellationRequested();
                if (UpdatePackage.Digest(archive) != release.Sha256) throw new IOException("업데이트 파일 SHA-256 검증 실패");
                progress(-1);
                UpdatePackage.Extract(archive, Path.Combine(work, "stage"), release.Version);
                cancel.ThrowIfCancellationRequested();
                File.Delete(archive);
                return work;
            }
            catch { TryCleanup(work); throw; }
        }

        // An interrupted update or a killed conversion leaves its temporary files behind, up to 300 MB each.
        internal static void CleanLeftovers(string install, string temp, DateTime olderThanUtc)
        {
            try
            {
                // A backup may be the only copy of a file, so nothing goes unless the installation is complete.
                if (UpdatePackage.Managed.All(name => File.Exists(Path.Combine(install, name)) || Directory.Exists(Path.Combine(install, name))))
                    foreach (string folder in Directory.GetDirectories(install, ".fanak-update-*"))
                        if (Directory.GetLastWriteTimeUtc(folder) < olderThanUtc) TryCleanup(folder);
                foreach (string path in Directory.GetFileSystemEntries(temp, "fanak-*"))
                {
                    if (!Regex.IsMatch(Path.GetFileName(path), @"^fanak-(updater-)?[0-9a-f]{32}(\.png)?$", RegexOptions.IgnoreCase) || File.GetLastWriteTimeUtc(path) >= olderThanUtc) continue;
                    if (Directory.Exists(path)) TryCleanup(path);
                    else Converter.TryDelete(path);
                }
            }
            catch (IOException ex) { Log.Write("임시 파일 정리 실패: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Write("임시 파일 정리 실패: " + ex.Message); }
        }

        internal static void TryCleanup(string work)
        {
            try { if (Directory.Exists(work)) Directory.Delete(UpdatePackage.ExtendedPath(Path.GetFullPath(work)), true); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        internal static void StartInstaller(string runningInstall, string work, Version version)
        {
            string install = Path.GetDirectoryName(Path.GetFullPath(work));
            UpdatePackage.RequireLocalInstall(install);
            bool newLocal = !File.Exists(Path.Combine(install, "Fanak.exe"));
            if (newLocal && (!UpdatePackage.CanCreateLocalInstall(install) || UpdatePackage.SameDirectory(install, runningInstall))) throw new IOException("로컬 설치 위치를 확인할 수 없습니다.");
            string helperFolder = Path.Combine(Path.GetTempPath(), "Fanak-updater-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(helperFolder);
            string helper = Path.Combine(helperFolder, "FanakUpdater.exe");
            File.Copy(Path.Combine(runningInstall, "FanakUpdater.exe"), helper);
            var args = new List<string> { install.TrimEnd(Path.DirectorySeparatorChar), work, Process.GetCurrentProcess().Id.ToString(), version.ToString() };
            if (newLocal) args.Add("--new-local");
            Process.Start(new ProcessStartInfo(helper, string.Join(" ", args.Select(s => "\"" + s + "\""))) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = helperFolder });
        }
    }
}
