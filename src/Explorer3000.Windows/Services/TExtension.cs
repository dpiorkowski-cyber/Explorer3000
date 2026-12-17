using System.Windows.Markup;

namespace Explorer3000.Localization;

/// <summary>Tłumaczenie w XAML: <c>Header="{l:T 'Data modyfikacji'}"</c> (xmlns:l="clr-namespace:Explorer3000.Localization").</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string text) => Text = text;

    [ConstructorArgument("text")]
    public string Text { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
}
