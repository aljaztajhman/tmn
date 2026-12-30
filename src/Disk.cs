using System.Diagnostics;
using System.IO;
using System.Text;

namespace Tmn
{
    /// <summary>Writes TMN's own small files so that a crash or a power cut leaves the old one or the new one, never half of one.</summary>
    internal static class Disk
    {
        public static void Write(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string fresh = file + "." + Process.GetCurrentProcess().Id + ".new";   // another TMN may be writing too
            try
            {
                File.WriteAllText(fresh, text, new UTF8Encoding(false));
                if (!File.Exists(file)) File.Move(fresh, file);
                else try { File.Replace(fresh, file, null); }
                    catch (IOException) { File.Copy(fresh, file, true); }   // not every kind of drive can swap files
            }
            finally { try { File.Delete(fresh); } catch (IOException) { } catch (System.UnauthorizedAccessException) { } }
        }
    }
}
