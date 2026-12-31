using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Tmn
{
    /// <summary>Remembers what starts by itself, so a program that adds itself doesn't go unnoticed. The first look only learns.</summary>
    public sealed class StartupNews
    {
        private readonly string _file; private readonly object _lock = new object();
        private volatile Dictionary<string, DateTime> _seen;   // a finished copy for whoever only asks: never waits for the disk
        private Dictionary<string, DateTime> _known;   // MinValue: was there from the beginning
        /// <summary>After this many days something isn't new any more.</summary>
        public const int Days = 7;
        public StartupNews(string file) { _file = file; }

        /// <returns>the programs that weren't there before and do start by themselves.</returns>
        public List<StartupGroup> Look(List<StartupGroup> groups, DateTime now, string self)
        {
            lock (_lock)
            {
                bool first = false;
                if (_known == null)
                {
                    try { _known = Read(); }
                    // It is there but can't be read right now. Learning everything again would forget what was new.
                    catch (IOException e) { Log.Write(e); return new List<StartupGroup>(); }
                    catch (UnauthorizedAccessException e) { Log.Write(e); return new List<StartupGroup>(); }
                    if (_known == null) { _known = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase); first = true; }
                }
                var res = new List<StartupGroup>(); bool changed = first;
                foreach (var g in groups)
                {
                    if (g.Zone != Zone.Programs) continue;
                    // An update can rename a program or one of its entries. It is only new when nothing about it is known.
                    DateTime since = DateTime.MinValue; bool known = _known.TryGetValue(Fmt.Line(g.Key), out since);
                    foreach (var i in g.Items) { DateTime t; if (!known && _known.TryGetValue(Fmt.Line(i.Id), out t)) { known = true; since = t; } }
                    bool mine = self != null && g.Items.Exists(i => string.Equals(i.Path, self, StringComparison.OrdinalIgnoreCase));
                    if (!known) { since = first || mine ? DateTime.MinValue : now; if (since != DateTime.MinValue && g.Items.Exists(i => i.Enabled)) res.Add(g); }
                    foreach (string k in Names(g)) if (!_known.ContainsKey(k)) { _known[k] = since; changed = true; }
                }
                if (changed || _seen == null) _seen = new Dictionary<string, DateTime>(_known, StringComparer.OrdinalIgnoreCase);
                if (changed) Write();
                return res;
            }
        }

        /// <returns>when it was first seen, or null when it isn't new.</returns>
        public DateTime? Since(StartupGroup g, DateTime now)
        {
            var seen = _seen; DateTime t; if (seen == null || !seen.TryGetValue(Fmt.Line(g.Key), out t) || t == DateTime.MinValue) return null;
            return t <= now && (now - t).TotalDays < Days ? t : (DateTime?)null;
        }

        private static IEnumerable<string> Names(StartupGroup g) { yield return Fmt.Line(g.Key); foreach (var i in g.Items) yield return Fmt.Line(i.Id); }

        /// <returns>null when there is nothing to compare with yet.</returns>
        private Dictionary<string, DateTime> Read()
        {
            if (!File.Exists(_file)) return null;
            var d = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in File.ReadAllLines(_file))
            {
                int i = line.IndexOf('\t'); DateTime t; if (i <= 0) continue;
                if (!DateTime.TryParseExact(line.Substring(0, i), "s", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) t = DateTime.MinValue;
                d[line.Substring(i + 1)] = t;
            }
            return d.Count == 0 ? null : d;
        }

        private void Write()
        {
            try
            {
                var lines = new List<string>(); foreach (var kv in _known) lines.Add((kv.Value == DateTime.MinValue ? "-" : kv.Value.ToString("s", CultureInfo.InvariantCulture)) + "\t" + kv.Key);
                Disk.Write(_file, string.Join("\r\n", lines) + "\r\n");
            }
            catch (IOException e) { Log.Write(e); }
            catch (UnauthorizedAccessException e) { Log.Write(e); }
        }
    }

    /// <summary>What a startup program is for and what you miss when it is switched off. Only for programs we are sure about.</summary>
    public static class StartupAdvice
    {
        private static readonly string Sync = L.T("Keeps your files the same here and online. Switched off, they stop syncing until you open it.");
        private static readonly string Chat = L.T("Switched off, messages and calls don\u2019t reach you here until you open it.");
        private static readonly string Games = L.T("Opens the game store when you sign in. Switched off, you can still open it yourself, and your games stay.");
        private static readonly string Remote = L.T("Lets another device reach this PC. Switched off, that may not work any more.");
        private static readonly Dictionary<string, string> ByFile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "onedrive.exe", Sync }, { "dropbox.exe", Sync }, { "googledrivefs.exe", Sync },
            { "discord.exe", Chat }, { "slack.exe", Chat }, { "ms-teams.exe", Chat }, { "teams.exe", Chat }, { "telegram.exe", Chat }, { "whatsapp.exe", Chat }, { "skype.exe", Chat }, { "zoom.exe", Chat }, { "viber.exe", Chat },
            { "steam.exe", Games }, { "epicgameslauncher.exe", Games }, { "eadesktop.exe", Games }, { "battle.net.exe", Games }, { "galaxyclient.exe", Games }, { "upc.exe", Games },
            { "pservice.exe", Remote }, { "teamviewer_service.exe", Remote }, { "anydesk.exe", Remote },
            { "officeclicktorun.exe", L.T("Keeps Microsoft Office up to date. Keep it on: without its service, Word, Excel and the others may not open.") },
            { "securityhealthsystray.exe", L.T("Shows the Windows Security icon beside the clock. The protection itself doesn\u2019t need it.") },
            { "msedge.exe", L.T("Opens part of Edge ahead of time, so its window appears faster. Edge works without it.") },
            { "chrome.exe", L.T("Opens Chrome, or part of it, when you sign in. Chrome works without it.") },
            { "spotify.exe", L.T("Opens Spotify when you sign in. Nothing is lost without it.") },
            { "docker desktop.exe", L.T("Starts Docker when you sign in. Switched off, containers don\u2019t run until you open it.") },
        };
        // These start through a helper called Update.exe, so the file says nothing.
        private static readonly string[] ByName = { "Discord", "Slack", "Microsoft Teams" };

        /// <summary>Known, and only a convenience: nothing breaks and nothing is lost when it no longer starts by itself.</summary>
        public static bool MayGo(StartupGroup g)
        {
            string s = For(g); if (s == null) return false;
            return s == Chat || s == Games || s == ByFile["msedge.exe"] || s == ByFile["chrome.exe"] || s == ByFile["spotify.exe"] || s == ByFile["docker desktop.exe"];
        }

        public static string For(StartupGroup g)
        {
            if (g.Zone != Zone.Programs) return null;
            string s;
            foreach (var i in g.Items) if (!string.IsNullOrEmpty(i.Path)) { int cut = i.Path.LastIndexOf('\\'); if (ByFile.TryGetValue(i.Path.Substring(cut + 1), out s)) return s; }
            foreach (string n in ByName) if (g.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) return Chat;
            return g.Name.IndexOf("updat", StringComparison.OrdinalIgnoreCase) >= 0 ? L.T("It probably keeps a program up to date, also with security fixes, so it is usually worth keeping.") : null;
        }
    }
}
