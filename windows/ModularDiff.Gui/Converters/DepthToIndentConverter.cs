using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ModularDiff.Gui.Converters;

/// <summary>A row's place in the tree, as the view draws it: each level of folders indents its
/// rows a little further. The node only knows its depth — how deep that looks is the view's call.</summary>
public sealed class DepthToIndentConverter : IValueConverter
{
    public double IndentPerLevel { get; set; } = 17;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new Thickness((value is int depth ? depth : 0) * IndentPerLevel, 0, 0, 0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
