using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;

[assembly: AssemblyTitle("TMN - Task Manager Next")]
[assembly: AssemblyProduct("TMN")]
[assembly: AssemblyDescription("A task manager that holds still")]
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]
[assembly: ComVisible(false)]
[assembly: ThemeInfo(ResourceDictionaryLocation.None, ResourceDictionaryLocation.None)]
// TMN often sits in Downloads. A file beside it that is named like a part of Windows must never be loaded instead of the real one.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
