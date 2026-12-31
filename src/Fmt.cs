using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Tmn
{
    public static class Fmt
    {
        public static string Pct(double v) { return v < 0.05 ? "0%" : v < 9.95 ? v.ToString("0.0") + "%" : v.ToString("0") + "%"; }
        public static string Bytes(double b)
        {
            if (b >= 1099511627776.0) return (b / 1099511627776.0).ToString("0.0") + " TB";
            if (b >= 1073741824.0) return (b / 1073741824.0).ToString("0.0") + " GB";
            if (b >= 1048576.0 * 9.95) return (b / 1048576.0).ToString("0") + " MB";
            if (b >= 1048576.0) return (b / 1048576.0).ToString("0.0") + " MB";
            return b < 1 ? "0" : Math.Ceiling(b / 1024.0).ToString("0") + " KB";
        }
        public static string Rate(double b) { return b < 512 ? "0" : Bytes(b) + "/s"; }
        /// <summary>Months and days are in the language TMN speaks, whatever language Windows is in.</summary>
        public static string Day(DateTime t, bool weekday = false) { return t.ToString(L.T(weekday ? "dddd, d MMMM" : "d MMMM"), weekday ? L.Culture : L.Inside); }
        public static string Weekday(DateTime t) { string s = t.ToString("dddd", L.Culture); return char.ToUpper(s[0]) + s.Substring(1); }
        public static string Count(int n, string one, string many) { return n.ToString("N0") + " " + (n == 1 ? one : many); }
        /// <summary>"a", "a and b", "a, b and c".</summary>
        public static string Join(List<string> n) { return n.Count < 2 ? string.Concat(n) : L.F("{0} and {1}", string.Join(", ", n.Take(n.Count - 1)), n[n.Count - 1]); }
        /// <summary>Text for one field in a file where tabs and lines have a meaning.</summary>
        public static string Line(string s) { return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }
        /// <summary>Where every second counts: 1 min 14 s.</summary>
        public static string Seconds(double s) { int n = (int)Math.Round(s); return n < 60 ? n + " s" : n / 60 + " min" + (n % 60 > 0 ? " " + n % 60 + " s" : ""); }
        /// <summary>For something that is over: 3 min 48 s was about 4 minutes, not 3.</summary>
        public static string About(TimeSpan t) { return t.TotalMinutes >= 1 && t.TotalMinutes < 10 && t.Seconds > 0 ? (int)t.TotalMinutes + " min " + t.Seconds + " s" : Span(t.TotalMinutes >= 1 ? TimeSpan.FromMinutes(Math.Round(t.TotalMinutes, MidpointRounding.AwayFromZero)) : t); }
        public static string Span(TimeSpan t)
        {
            if (t.TotalDays >= 1) return Count((int)t.TotalDays, "day", "days") + " " + t.Hours + " h";
            if (t.TotalHours >= 1) return (int)t.TotalHours + " h " + t.Minutes + " min";
            return t.TotalMinutes >= 1 ? (int)t.TotalMinutes + " min" : Math.Max(0, (int)t.TotalSeconds) + " s";
        }
    }
}
