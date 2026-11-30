using System.Windows;
using System.Windows.Media;

namespace ArtDock.Views;

/// <summary>
/// The picture a page of the settings dialog shows beside its name in the list down the left,
/// set on the page's <c>TabItem</c> and drawn by the dialog's tab template.
/// </summary>
/// <remarks>
/// A <c>TabItem</c> has nowhere of its own to hold one. The pictures themselves are in
/// <c>SettingsPageIcons.xaml</c>.
/// </remarks>
public static class PageIcon
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(ImageSource), typeof(PageIcon), new PropertyMetadata(null));

    public static ImageSource? GetSource(DependencyObject element) => (ImageSource?)element.GetValue(SourceProperty);

    public static void SetSource(DependencyObject element, ImageSource? value) => element.SetValue(SourceProperty, value);
}
