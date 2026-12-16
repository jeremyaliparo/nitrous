using System;
using System.Windows.Markup;

namespace Nitrous.Localization;

[MarkupExtensionReturnType(typeof(string))]
internal sealed class TrExtension : MarkupExtension
{
    public TrExtension() { }

    public TrExtension(string key)
    {
        Key = key;
    }

    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.X(Key);
}
