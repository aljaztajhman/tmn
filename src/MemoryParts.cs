using System;
using System.Collections.Generic;
using System.Linq;

namespace Tmn
{
    /// <summary>One part of the PC's memory. All of them together are all of it.</summary>
    public sealed class MemoryPart { public string Name { get; set; } public string Why { get; set; } public double Bytes; public bool Ready; /* can be used at once */ }

    /// <summary>
    /// "6 GB in use, but the list only adds up to 2,5." The rest belongs to Windows itself, or to several programs at once, and no list of programs
    /// shows it. This names every part, so that the sum is the memory this PC has.
    /// </summary>
    public static class MemoryParts
    {
        public static List<MemoryPart> Of(Snapshot snap)
        {
            var s = snap.Stats; double total = s.MemTotal, used = s.MemUsed, mine = 0, windows = 0, squeezed = 0;
            foreach (var g in snap.Programs) foreach (var p in g.Procs)
                if (p.Name.Equals("Memory Compression", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("MemCompression", StringComparison.OrdinalIgnoreCase)) squeezed += p.PrivateBytes;
                else if (g.Section == Section.Windows) windows += p.PrivateBytes; else mine += p.PrivateBytes;
            // The numbers are read a moment apart, so one part can seem to be a little more than there is.
            double left = used; Func<double, double> take = v => { v = Math.Max(0, Math.Min(left, v)); left -= v; return v; };
            mine = take(mine); windows = take(windows); squeezed = take(squeezed); double kernel = take(s.MemKernel);
            double free = Math.Min(total - used, s.MemFree), files = Math.Max(0, total - used - free);

            var res = new List<MemoryPart>();
            var top = snap.Programs.Where(g => g.Section != Section.Windows).OrderByDescending(g => g.Memory).Take(3).Where(g => g.Memory > 0).Select(g => g.Name + " " + Fmt.Bytes(g.Memory)).ToList();
            res.Add(new MemoryPart { Name = L.T("Your programs"), Bytes = mine, Why = top.Count == 0 ? "" : L.F("Most of it: {0}.", string.Join(", ", top)) });
            res.Add(new MemoryPart { Name = L.T("Programs of Windows"), Bytes = windows, Why = L.T("The desktop, search, security and services.") });
            if (squeezed >= 1 << 20) res.Add(new MemoryPart { Name = L.T("Compressed"), Bytes = squeezed, Why = L.T("What programs haven\u2019t used for a while, packed smaller so that it doesn\u2019t have to go to the disk.") });
            if (kernel > 0) res.Add(new MemoryPart { Name = L.T("Windows itself and drivers"), Bytes = kernel, Why = L.T("No list of programs shows this. If it keeps growing for days, a driver is probably at fault, and a restart gives it back.") });
            res.Add(new MemoryPart { Name = L.T("Shared"), Bytes = left, Why = L.T("Used by several programs at once, by graphics, or waiting to be saved. Windows doesn\u2019t count it as anyone\u2019s.") });
            if (s.MemFree > 0) res.Add(new MemoryPart { Name = L.T("Recent files, kept just in case"), Bytes = files, Ready = true, Why = L.T("Makes opening them again faster. Any program that needs this memory gets it at once.") });
            res.Add(new MemoryPart { Name = s.MemFree > 0 ? L.T("Empty") : L.T("Free to use"), Bytes = s.MemFree > 0 ? free : total - used, Ready = true, Why = "" });
            return res;
        }
    }
}
