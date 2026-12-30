using System;
using System.Collections.Generic;

namespace Tmn
{
    /// <summary>
    /// The heart of TMN: an order that only changes when the person asks.
    ///  * Rows never swap places because a number changed.
    ///  * While "held" (the pointer is over the list), nothing is added or removed either.
    ///    Things that closed stay as empty places; things that opened wait.
    ///  * When let go, closed ones leave and new ones slot in. Everyone else keeps their relative order.
    /// </summary>
    public sealed class HeldOrder<T> where T : class
    {
        private readonly List<T> _items = new List<T>();
        private readonly HashSet<T> _gone = new HashSet<T>();
        private readonly List<T> _waiting = new List<T>();

        public IList<T> Items { get { return _items; } }
        public int WaitingCount { get { return _waiting.Count; } }
        public int GoneCount { get { return _gone.Count; } }
        public bool IsGone(T item) { return _gone.Contains(item); }

        /// <returns>true if the visible sequence changed.</returns>
        public bool Update(ICollection<T> now, bool hold, Comparison<T> sort)
        {
            var live = now as HashSet<T> ?? new HashSet<T>(now);
            var known = new HashSet<T>(_items);

            _gone.Clear();
            foreach (var i in _items) if (!live.Contains(i)) _gone.Add(i);
            _waiting.Clear();
            foreach (var n in now) if (!known.Contains(n)) _waiting.Add(n);
            if (hold) return false;

            bool changed = _gone.Count > 0 || _waiting.Count > 0;
            if (_gone.Count > 0) { _items.RemoveAll(_gone.Contains); _gone.Clear(); }
            _waiting.Sort(sort);
            foreach (var w in _waiting)
            {
                int at = 0;
                while (at < _items.Count && sort(_items[at], w) <= 0) at++;
                _items.Insert(at, w);
            }
            _waiting.Clear();
            return changed;
        }

        /// <summary>Takes a row out so the next Update can place it afresh (it moved to another section).</summary>
        public void Remove(T item) { _items.Remove(item); _gone.Remove(item); }

        public void Resort(Comparison<T> sort)
        {
            // List.Sort is unstable; keep today's order for ties.
            var index = new Dictionary<T, int>();
            for (int i = 0; i < _items.Count; i++) index[_items[i]] = i;
            _items.Sort((a, b) => { int c = sort(a, b); return c != 0 ? c : index[a].CompareTo(index[b]); });
        }

        /// <summary>How many rows would move if sorted now.</summary>
        public int OutOfPlace(Comparison<T> sort)
        {
            var copy = new List<T>(_items);
            var index = new Dictionary<T, int>();
            for (int i = 0; i < copy.Count; i++) index[copy[i]] = i;
            copy.Sort((a, b) => { int c = sort(a, b); return c != 0 ? c : index[a].CompareTo(index[b]); });
            int n = 0;
            for (int i = 0; i < copy.Count; i++) if (!ReferenceEquals(copy[i], _items[i])) n++;
            return n;
        }
    }
}
