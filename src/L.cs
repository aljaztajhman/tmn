using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Tmn
{
    /// <summary>
    /// The language TMN speaks. English is written in the code, and is the key: a language is one text file (lang\sl.txt) with the English line and
    /// the translated line under it. What a file leaves out stays English, so a half-finished translation already works.
    /// </summary>
    public static class L
    {
        private static Dictionary<string, string> _words;
        private static Func<int, int> _form = n => n == 1 ? 0 : 1;
        /// <summary>"en", "sl" and so on.</summary>
        public static string Code = "en";
        /// <summary>For the names of days and months. Numbers and times keep the format that is set in Windows.</summary>
        public static CultureInfo Culture = CultureInfo.InvariantCulture;
        /// <summary>For a date in the middle of a sentence.</summary>
        public static CultureInfo Inside = CultureInfo.InvariantCulture;

        /// <summary>This text in the chosen language.</summary>
        public static string T(string en) { string s; return _words != null && _words.TryGetValue(en, out s) ? s : en; }
        /// <summary>The same with {0}, {1} filled in. A translation with a mistake in its braces must not break anything.</summary>
        public static string F(string en, params object[] a) { try { return string.Format(T(en), a); } catch (FormatException) { return string.Format(en, a); } }
        /// <summary>"1 day", "5 days". The translation of "day|days" lists as many forms as the language has: "dan|dneva|dnevi|dni".</summary>
        public static string N(int n, string one, string many)
        {
            string both = one + "|" + many; var f = T(both).Split('|'); if (_words == null || f.Length == 2 && !_words.ContainsKey(both)) return n.ToString("N0") + " " + (n == 1 ? one : many);
            return n.ToString("N0") + " " + f[Math.Min(f.Length - 1, _form(n))];
        }

        public static void Use(string code, string text)
        {
            Code = code; _words = code == "en" || text == null ? null : Read(text);
            _form = Forms(code); Culture = CultureInfo.InvariantCulture;
            if (_words != null) try { Culture = CultureInfo.GetCultureInfo(code); } catch (CultureNotFoundException) { }
            Inside = Culture;
            if (code == "sl" && _words != null)
            {
                // Windows only knows "31. december". In a sentence it is "31. decembra".
                Inside = (CultureInfo)Culture.Clone(); Inside.DateTimeFormat.MonthGenitiveNames = "januarja,februarja,marca,aprila,maja,junija,julija,avgusta,septembra,oktobra,novembra,decembra,".Split(',');
            }
        }

        // ------------------------------------------------------------------ the files, which are inside the exe
        private const string End = ".lang.txt";
        /// <summary>Every language there is: its code, and its name in itself (the first line of the file, "name: ...").</summary>
        public static List<KeyValuePair<string, string>> All()
        {
            var res = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("en", "English") };
            foreach (string f in typeof(L).Assembly.GetManifestResourceNames())
                if (f.EndsWith(End, StringComparison.Ordinal))
                {
                    string code = f.Substring(0, f.Length - End.Length), first; using (var r = new StreamReader(typeof(L).Assembly.GetManifestResourceStream(f), Encoding.UTF8)) first = r.ReadLine() ?? "";
                    res.Add(new KeyValuePair<string, string>(code, first.StartsWith("name: ", StringComparison.Ordinal) ? first.Substring(6).Trim() : code));
                }
            return res;
        }
        /// <param name="wish">a code. Empty, or one that TMN doesn't speak, is English: nobody gets a translation they didn't choose.</param>
        public static void Choose(string wish)
        {
            string code = wish.Length > 0 ? wish : "en"; var s = typeof(L).Assembly.GetManifestResourceStream(code + End);
            if (s == null) { Use("en", null); return; }
            using (var r = new StreamReader(s, Encoding.UTF8)) Use(code, r.ReadToEnd());
        }

        /// <summary>Which of a word's forms goes with a number. Languages not named here have one for 1 and one for the rest.</summary>
        private static Func<int, int> Forms(string code)
        {
            switch (code)
            {
                case "sl": return n => { int h = n % 100; return h == 1 ? 0 : h == 2 ? 1 : h == 3 || h == 4 ? 2 : 3; };
                case "hr": case "sr": case "bs": case "uk": case "ru": return n => n % 10 == 1 && n % 100 != 11 ? 0 : n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14) ? 1 : 2;
                case "cs": case "sk": return n => n == 1 ? 0 : n >= 2 && n <= 4 ? 1 : 2;
                case "pl": return n => n == 1 ? 0 : n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14) ? 1 : 2;
                case "fr": return n => n < 2 ? 0 : 1;
                case "ja": case "zh": case "ko": case "vi": case "th": case "id": return n => 0;
                default: return n => n == 1 ? 0 : 1;
            }
        }

        /// <summary>"= English" and under it "> translation". \n in either is a new line. Anything else is a note for the translator.</summary>
        internal static Dictionary<string, string> Read(string text)
        {
            var d = new Dictionary<string, string>(); string en = null;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.StartsWith("= ", StringComparison.Ordinal)) en = line.Substring(2).Replace("\\n", "\n");
                else if (line.StartsWith("> ", StringComparison.Ordinal) && en != null) { if (line.Length > 2) d[en] = line.Substring(2).Replace("\\n", "\n"); en = null; }
            }
            return d;
        }
    }
}
