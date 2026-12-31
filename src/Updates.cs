using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Tmn
{
    /// <summary>What the download page says about the newest version.</summary>
    public sealed class Release
    {
        public Version Version;
        public string Sha256, Notes = "";
        public long Size;
    }

    /// <summary>
    /// Finds a newer TMN and puts it in the place of this one. Nothing about the PC is sent: it reads one small text file.
    /// The new file is checked completely before the old one moves, and the old one comes back if the new one doesn't open.
    /// </summary>
    public static class Updates
    {
        /// <summary>The one place to change if the downloads ever move.</summary>
        public const string Home = "https://github.com/aljaztajhman/tmn-downloads/releases";
        private const int MaxNote = 4096, MaxExe = 64 << 20;

        /// <summary>The tests use a server on this PC. Never with admin rights: anyone could set this for an admin copy.</summary>
        internal static string Source
        {
            get
            {
                string s = Environment.GetEnvironmentVariable("TMN_UPDATES"); Uri u;
                return !string.IsNullOrEmpty(s) && !Elevated.IsAdmin && Uri.TryCreate(s, UriKind.Absolute, out u) && u.IsLoopback ? s.TrimEnd('/') : Home;
            }
        }

        /// <summary>winget refuses to update or remove a program that has changed since it installed it, so there it does the updating.</summary>
        internal static bool ByWinget(string exe) { return exe.IndexOf("\\WinGet\\Packages\\", StringComparison.OrdinalIgnoreCase) >= 0; }

        /// <returns>the newest release, whether or not it is newer than this copy.</returns>
        public static Release Latest()
        {
            using (var m = new MemoryStream())
            {
                Get(Source + "/latest/download/latest.txt", m, MaxNote, 15000, null);
                return Parse(Encoding.UTF8.GetString(m.ToArray()));
            }
        }

        internal static Release Parse(string text)
        {
            var r = new Release();
            foreach (string raw in text.TrimStart('\uFEFF').Split('\n'))
            {
                string line = raw.Trim(); int i = line.IndexOf('='); if (i < 1) continue;
                string v = line.Substring(i + 1).Trim();
                switch (line.Substring(0, i).Trim())
                {
                    case "version": Version n; if (Version.TryParse(v, out n) && n.Build >= 0) r.Version = new Version(n.Major, n.Minor, n.Build); break;
                    case "sha256": if (IsHash(v)) r.Sha256 = v.ToLowerInvariant(); break;
                    case "size": long.TryParse(v, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out r.Size); break;
                    case "notes": r.Notes = v.Length > 140 ? v.Substring(0, 139) + "\u2026" : v; break;
                }
            }
            if (r.Version == null || r.Sha256 == null || r.Size <= 0 || r.Size > MaxExe) throw new InvalidDataException(L.T("The list of versions can\u2019t be read."));
            return r;
        }

        private static bool IsHash(string s)
        {
            if (s.Length != 64) return false;
            foreach (char c in s) if (!Uri.IsHexDigit(c)) return false;
            return true;
        }

        /// <summary>Downloads that release to a file and makes sure it is exactly what was promised. Throws, and leaves no file, if not.</summary>
        public static void Download(Release r, string to, Action<int> percent)
        {
            try
            {
                using (var f = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    Get(Source + "/download/v" + r.Version.ToString(3) + "/TMN.exe", f, r.Size, 30000, n => { if (percent != null) percent((int)(n * 100 / r.Size)); });
                    f.Flush(true);
                }
                Verify(r, to);
            }
            catch { Drop(to); throw; }
        }

        internal static void Verify(Release r, string file)
        {
            var info = new FileInfo(file);
            if (info.Length != r.Size) throw new InvalidDataException(L.T("The download is incomplete."));
            using (var sha = SHA256.Create())
            using (var f = File.OpenRead(file))
                if (BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant() != r.Sha256) throw new InvalidDataException(L.T("The download isn\u2019t the file that was published."));
            var v = FileVersionInfo.GetVersionInfo(file);
            if (v.ProductName != "TMN" || new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart) != r.Version) throw new InvalidDataException(L.T("The download is a different program or version."));
        }

        private static void Get(string url, Stream to, long max, int timeout, Action<long> progress)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var q = (HttpWebRequest)WebRequest.Create(url);
            q.UserAgent = "TMN"; q.Timeout = timeout; q.ReadWriteTimeout = timeout;
            q.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            if (q.Proxy != null) q.Proxy.Credentials = CredentialCache.DefaultCredentials;
            using (var a = (HttpWebResponse)q.GetResponse())
            {
                if (a.ResponseUri.Scheme != Uri.UriSchemeHttps && Source == Home) throw new InvalidDataException(L.T("The download page sent TMN to an address that isn\u2019t secure."));
                using (var s = a.GetResponseStream())
                {
                    var b = new byte[32768]; long all = 0; int n;
                    while ((n = s.Read(b, 0, b.Length)) > 0)
                    {
                        all += n; if (all > max) throw new InvalidDataException(L.T("The download is bigger than it should be."));
                        to.Write(b, 0, n); if (progress != null) progress(all);
                    }
                }
            }
        }

        /// <summary>Lets the new file open once, out of sight, before anything is replaced. A version that can't start on this PC, or
        /// that security software blocks, is found out here while the old one is still untouched.</summary>
        internal static bool Opens(string file)
        {
            var start = new ProcessStartInfo(file, "--check") { UseShellExecute = false, CreateNoWindow = true };
            try
            {
                using (var p = Process.Start(start))
                {
                    if (p.WaitForExit(40000)) return p.ExitCode == 0;
                    try { p.Kill(); p.WaitForExit(3000); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                    return false;
                }
            }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        /// <summary>Puts the new file where this program is. A running program can't be overwritten, but it can be moved aside.</summary>
        internal static void Swap(string exe, string fresh)
        {
            if (_aside != null && File.Exists(_aside)) Undo(exe);   // an earlier try that couldn't be taken back: this copy goes home first
            string old = exe + ".old";
            Drop(old);
            if (File.Exists(old)) old = exe + "." + DateTime.Now.Ticks + ".old";   // still in use by someone
            File.Move(exe, old);
            try { File.Move(fresh, exe); } catch { File.Move(old, exe); throw; }
            _aside = old;
        }
        private static string _aside;

        /// <summary>The new one didn't open: put this one back.</summary>
        internal static void Undo(string exe)
        {
            string bad = exe + ".bad"; Drop(bad);
            bool there = File.Exists(exe);   // security software may have taken it away
            if (there) File.Move(exe, bad);
            try { File.Move(_aside, exe); } catch { if (there) File.Move(bad, exe); throw; }
            _aside = null; Drop(bad);
        }

        /// <summary>Removes what an update left behind.</summary>
        internal static void Tidy(string exe)
        {
            try { foreach (string f in Directory.GetFiles(Path.GetDirectoryName(exe), Path.GetFileName(exe) + ".*")) if (f.EndsWith(".old") || f.EndsWith(".new") || f.EndsWith(".bad")) Drop(f); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        internal static bool CanWrite(string folder)
        {
            string f = Path.Combine(folder, "tmn-" + Guid.NewGuid().ToString("N") + ".tmp");
            try { using (new FileStream(f, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) return true; }
            catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; }
        }

        internal static void Drop(string f) { try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
