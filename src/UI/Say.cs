using System;
using System.Windows.Markup;

namespace Tmn
{
    /// <summary>A text of the window in the language TMN speaks: Text="{t:Say 'Memory'}".</summary>
    [MarkupExtensionReturnType(typeof(string))]
    public sealed class SayExtension : MarkupExtension
    {
        public SayExtension(string english) { English = english; }
        [ConstructorArgument("english")] public string English { get; set; }
        public override object ProvideValue(IServiceProvider s) { return L.T(English); }
    }
}
