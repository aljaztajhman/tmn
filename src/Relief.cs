using System;
using System.Collections.Generic;

namespace Tmn
{
    /// <summary>Answers the question after the press: did it help? Compares the PC just before with the PC a few seconds later, and
    /// only says what was measured. Something else may have changed meanwhile, so it says "after", never "because".</summary>
    public sealed class Relief
    {
        public sealed class Mark { public double Cpu, Disk, Memory; public bool Known; }
        private sealed class Look { public DateTime When; public double Cpu, Disk, Memory; }
        private readonly List<Look> _last = new List<Look>();
        /// <summary>The last result was a real difference.</summary>
        public bool Helped { get; private set; }
        public bool Waiting { get { return _before != null; } }
        private Mark _before, _was; private bool _cpu, _disk, _mem, _short; private string _what, _whatWas; private DateTime _since; private bool _strained, _slowing;
        /// <summary>The first seconds after ending something are busy with the ending itself.</summary>
        public const double Settle = 3, Watch = 9;

        public void Add(SystemStats s, DateTime now)
        {
            if (_last.Count > 0 && (now - _last[_last.Count - 1].When).TotalSeconds > 5) _last.Clear();   // it was asleep: old numbers say nothing
            _last.Add(new Look { When = now, Cpu = s.Cpu, Disk = s.DiskActive, Memory = s.MemUsed });
            _last.RemoveAll(l => (now - l.When).TotalSeconds > 20);
        }

        /// <summary>How the PC is right now. Taken when the button is pressed.</summary>
        public Mark Now()
        {
            var m = new Mark(); if (_last.Count == 0) return m;
            var end = _last[_last.Count - 1].When; return Mean(end.AddSeconds(-6), end);
        }

        private Mark Mean(DateTime from, DateTime to)
        {
            var m = new Mark(); int n = 0;
            foreach (var l in _last) if (l.When >= from && l.When <= to) { m.Cpu += l.Cpu; m.Disk += l.Disk; m.Memory += l.Memory; n++; }
            if (n >= 3) { m.Cpu /= n; m.Disk /= n; m.Memory /= n; m.Known = true; }
            return m;
        }

        /// <param name="what">"ending Chrome"</param>
        public void Began(string what, Mark before, bool strained, DateTime now, bool slowing = false)
        {
            // Two in a row are judged together, from before the first one.
            if (_before != null) { _what = L.F("{0} and {1}", _what, what); _strained |= strained; _slowing |= slowing; _since = now; return; }
            if (!before.Known) return;
            _what = what; _before = before; _strained = strained; _slowing = slowing; _since = now;
        }

        /// <param name="still">what is still busy, in a sentence. Empty when nothing is.</param>
        private string Join(List<string> parts, string still)
        {
            return L.F("After {0}, {1}.", _whatWas, Fmt.Join(parts)) + (still.Length > 0 ? " " + still : _short ? " " + L.T("The PC can keep up again.") : "");
        }
        /// <summary>The last result with the figures of this moment, so that it never says something else than the readings beside it.</summary>
        public string Again(SystemStats s, string still, Func<double, string> bytes)
        {
            if (_was == null) return _lastSaid;
            var parts = new List<string>();
            if (_cpu) parts.Add(L.F("the processor went from {0} to {1}", Fmt.Pct(_was.Cpu), Fmt.Pct(s.Cpu)));
            if (_disk) parts.Add(L.F("the disk went from {0} to {1}", Fmt.Pct(_was.Disk), Fmt.Pct(s.DiskActive)));
            if (_mem) parts.Add(L.F("memory in use went from {0} to {1}", bytes(_was.Memory), bytes(s.MemUsed)));
            return Join(parts, still);
        }
        private string _lastSaid = "";
        public string Result(DateTime now, string still, Func<double, string> bytes) { string s = Measured(now, still, bytes); if (s != null) _lastSaid = s; return s; }

        /// <returns>what changed, once, when it can be told. null before that, and when there is nothing worth saying.</returns>
        private string Measured(DateTime now, string still, Func<double, string> bytes)
        {
            if (_before == null || (now - _since).TotalSeconds < Settle + Watch) return null;
            var a = Mean(_since.AddSeconds(Settle), now); var b = _before; string what = _what; bool strained = _strained; _before = null;
            if (!a.Known) return null;
            Helped = false; _was = null; var parts = new List<string>();
            if (b.Cpu - a.Cpu >= 10) parts.Add(L.F("the processor went from {0} to {1}", Fmt.Pct(b.Cpu), Fmt.Pct(a.Cpu)));
            if (b.Disk - a.Disk >= 20) parts.Add(L.F("the disk went from {0} to {1}", Fmt.Pct(b.Disk), Fmt.Pct(a.Disk)));
            if (b.Memory - a.Memory >= 500e6) parts.Add(L.F("memory in use went from {0} to {1}", bytes(b.Memory), bytes(a.Memory)));
            // What was slowed down may still use all that nobody else wants, and that is how it is meant.
            if (parts.Count == 0 && _slowing && strained && still.Length > 0) return L.F("After {0} the PC is about as busy as before, but other programs now go first.", what);
            if (parts.Count == 0) return strained && still.Length > 0 ? L.F("After {0} not much changed. Something else is slowing the PC down.", what) : null;
            Helped = true; _was = b; _whatWas = what; _short = strained; _cpu = b.Cpu - a.Cpu >= 10; _disk = b.Disk - a.Disk >= 20; _mem = b.Memory - a.Memory >= 500e6;
            return Join(parts, still);
        }
    }

    /// <summary>What a program is and what ending it costs, for someone who has never heard of it. Facts only.</summary>
    public static class Plain
    {
        /// <summary>The program that started this one, or null when that says nothing: Windows starts most things.</summary>
        public static Program Starter(Program p, Snapshot snap)
        {
            Proc parent; if (p.Main == null || !snap.ByPid.TryGetValue(p.Main.ParentPid, out parent) || parent.CreateTime > p.Main.CreateTime) return null;
            foreach (var g in snap.Programs) if (g != p && g.Procs.Contains(parent)) return g.IsShell || g.Section == Section.Windows ? null : g;
            return null;
        }

        /// <summary>One short line, or null.</summary>
        public static string What(Program p, Snapshot snap)
        {
            string s = Explain.For(p.Main);
            if (s != null) { int i = s.IndexOf(". ", StringComparison.Ordinal); return i > 0 ? s.Substring(0, i + 1) : s; }
            var by = Starter(p, snap); return by != null ? L.F("Started by {0}.", by.Name) : null;
        }

        /// <summary>What it is or does, in a few words beside its number. Empty when nothing is known: a guess would be worse.</summary>
        public static string Words(Program p, string known)
        {
            if (p.UnsavedTitle != null) return L.T("Has unsaved changes");
            if (known != null) { int i = known.IndexOf(". ", StringComparison.Ordinal); return (i > 0 ? known.Substring(0, i) : known).TrimEnd('.'); }
            int n = 0; string title = null; foreach (var w in p.Windows) { n++; title = (w.Title ?? "").Trim(); }
            if (n > 1) return L.F("{0} windows", n);
            return n == 1 && title.Length > 0 && !string.Equals(title, p.Name, StringComparison.OrdinalIgnoreCase) ? title : "";
        }

        /// <summary>What someone loses by ending it.</summary>
        public static string Cost(Program p)
        {
            if (p.Safety == Safety.Locked || p.IsSelf) return null;
            if (p.IsShell) return L.T("The taskbar and folder windows close and come back.");
            if (p.UnsavedTitle != null) return L.T("It has unsaved changes. End lets it ask you to save them.");
            if (p.Separate > 1) return L.F("Ending it stops {0} separate things that run on it.", p.Separate);
            int n = 0; string title = null; foreach (var w in p.Windows) { n++; title = (w.Title ?? "").Trim(); }
            // Its title is often the only sign that it is in the middle of something: "Exporting holiday video, 40%".
            if (n == 1 && title.Length > 0 && !string.Equals(title, p.Name, StringComparison.OrdinalIgnoreCase)) return L.F("Ending it closes its window: {0}", title.Length > 80 ? title.Substring(0, 79).TrimEnd() + "…" : title);
            return n == 0 ? L.T("It has no window open.") : n == 1 ? L.T("Ending it closes its window.") : L.F("Ending it closes its {0} windows.", n);
        }
    }
}
