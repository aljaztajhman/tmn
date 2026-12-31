using System;
using System.Collections.Generic;
using System.Linq;

namespace Tmn
{
    /// <summary>A saved "Optimize for": some programs under one name. Switched on, it starts when one of them opens and ends when all have closed.</summary>
    public sealed class Setup
    {
        public string Name = "";
        public readonly List<KeyValuePair<string, string>> For = new List<KeyValuePair<string, string>>();   // key, name
        public bool Auto;
        public bool Same(ICollection<string> keys) { return keys.Count == For.Count && For.TrueForAll(f => keys.Contains(f.Key)); }
        public string When { get { var n = For.Select(f => f.Value).ToList(); return n.Count <= 1 ? string.Concat(n) : L.F("{0} or {1}", string.Join(", ", n.Take(n.Count - 1)), n[n.Count - 1]); } }
    }

    /// <summary>What something used just before it was closed.</summary>
    public struct Use { public long Memory; public double Cpu; }

    /// <summary>Notices that a program opens. What was already open when TMN first looked didn't open, and one that only starts itself anew didn't either.</summary>
    public sealed class SetupWatch
    {
        public const double Gap = 15;
        private HashSet<string> _open;
        private readonly Dictionary<string, DateTime> _left = new Dictionary<string, DateTime>(), _ours = new Dictionary<string, DateTime>();

        /// <summary>TMN itself opens it now.</summary>
        public void Expect(string key, DateTime now) { _ours[key] = now.AddSeconds(90); }

        /// <param name="open">the programs with a window</param>
        /// <returns>what opened since the last look</returns>
        public List<string> Look(IEnumerable<string> open, DateTime now)
        {
            var is_ = new HashSet<string>(open); var res = new List<string>(); DateTime t;
            if (_open != null)
            {
                foreach (string k in is_) if (!_open.Contains(k))
                {
                    bool ours = _ours.TryGetValue(k, out t) && now < t; _ours.Remove(k);
                    if (!ours && !(_left.TryGetValue(k, out t) && now >= t && (now - t).TotalSeconds < Gap)) res.Add(k);
                }
                foreach (string k in _open) if (!is_.Contains(k)) _left[k] = now;
            }
            foreach (string k in _left.Where(x => is_.Contains(x.Key) || (now - x.Value).TotalSeconds > Gap).Select(x => x.Key).ToList()) _left.Remove(k);
            _open = is_; return res;
        }
    }
}
