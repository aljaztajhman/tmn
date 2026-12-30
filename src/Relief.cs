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
        private Mark _before; private string _what; private DateTime _since; private bool _strained, _slowing;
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
            if (_before != null) { _what += " and " + what; _strained |= strained; _slowing |= slowing; _since = now; return; }
            if (!before.Known) return;
            _what = what; _before = before; _strained = strained; _slowing = slowing; _since = now;
        }

        /// <returns>what changed, once, when it can be told. null before that, and when there is nothing worth saying.</returns>
        public string Result(DateTime now, bool stillStrained, Func<double, string> bytes)
        {
            if (_before == null || (now - _since).TotalSeconds < Settle + Watch) return null;
            var a = Mean(_since.AddSeconds(Settle), now); var b = _before; string what = _what; bool strained = _strained; _before = null;
            if (!a.Known) return null;
            var parts = new List<string>();
            if (b.Cpu - a.Cpu >= 10) parts.Add("the processor went from " + b.Cpu.ToString("0") + "% to " + a.Cpu.ToString("0") + "%");
            if (b.Disk - a.Disk >= 20) parts.Add("the disk went from " + b.Disk.ToString("0") + "% to " + a.Disk.ToString("0") + "%");
            if (b.Memory - a.Memory >= 500e6) parts.Add("memory in use went from " + bytes(b.Memory) + " to " + bytes(a.Memory));
            // What was slowed down may still use all that nobody else wants, and that is how it is meant.
            if (parts.Count == 0 && _slowing && strained && stillStrained) return "After " + what + " the PC is about as busy as before, but other programs now go first.";
            if (parts.Count == 0) return strained && stillStrained ? "After " + what + " not much changed. Something else is slowing the PC down." : null;
            string s = Fmt.Join(parts);
            return "After " + what + ", " + s + "." + (strained && !stillStrained ? " The PC can keep up again." : stillStrained ? " It is still busy." : "");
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
            var by = Starter(p, snap); return by != null ? "Started by " + by.Name + "." : null;
        }

        /// <summary>What someone loses by ending it.</summary>
        public static string Cost(Program p)
        {
            if (p.Safety == Safety.Locked || p.IsSelf) return null;
            if (p.IsShell) return "The taskbar and folder windows close and come back.";
            if (p.UnsavedTitle != null) return "Has unsaved changes. Save them before you end it.";
            if (p.Separate > 1) return "Ending it stops " + p.Separate + " separate things that run on it.";
            int n = 0; foreach (var w in p.Windows) n++;
            return n == 0 ? "It has no window open." : n == 1 ? "Ending it closes its window." : "Ending it closes its " + n + " windows.";
        }
    }
}
