using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace Tmn
{
    /// <summary>
    /// Calls Windows' scripting objects by name. C# has "dynamic" for this, but that builds code for every object it meets and never
    /// lets go of it: opening the Startup page once cost 0.4 MB for good.
    /// </summary>
    internal static class Com
    {
        public static object New(string id) { return Activator.CreateInstance(Type.GetTypeFromProgID(id, true)); }
        public static object Call(object o, string name, params object[] a) { return Do(o, name, BindingFlags.InvokeMethod, a); }
        public static object Get(object o, string name) { return Do(o, name, BindingFlags.GetProperty, null); }
        public static void Set(object o, string name, object value) { Do(o, name, BindingFlags.SetProperty, new[] { value }); }
        public static void Done(object o) { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
        private static object Do(object o, string name, BindingFlags how, object[] a)
        {
            try { return o.GetType().InvokeMember(name, how, null, o, a, System.Globalization.CultureInfo.InvariantCulture); }
            catch (TargetInvocationException e) { if (e.InnerException != null) ExceptionDispatchInfo.Capture(e.InnerException).Throw(); throw; }
        }
    }
}
