using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ArtDock.Views;

namespace ArtDock.Tests;

/// <summary>
/// Covers <see cref="MenuEntry"/>, which makes a menu entry answer the pointer across its whole
/// row rather than only where the Fluent theme draws its highlight.
/// </summary>
/// <remarks>
/// Menus laid out in the theme's style but in no window, and hit-tested a pixel at a time. One
/// test holds the theme to the gaps the entry exists for, so a theme that closes them is noticed.
/// </remarks>
public class MenuEntryTests
{
    private const int Entries = 4;

    private static void OnStaThread(Action body)
    {
        ExceptionDispatchInfo? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        failure?.Throw();
    }

    /// <summary>A menu of entries in the Fluent theme's style, laid out but in no window.</summary>
    private static ContextMenu Menu(Func<MenuItem> entry)
    {
        // Touching Application registers pack://application, which the theme is read from.
        _ = Application.Current;
        var fluent = new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.xaml")
        };

        var menu = new ContextMenu { Style = (Style)fluent[typeof(ContextMenu)] };
        menu.Resources.MergedDictionaries.Add(fluent);
        for (var i = 0; i < Entries; i++)
        {
            var item = entry();
            item.Header = $"Entry {i}";
            if (item.Style is null)
            {
                item.Style = (Style)fluent[typeof(MenuItem)];
            }

            menu.Items.Add(item);
        }

        menu.Measure(new Size(300, 1000));
        menu.Arrange(new Rect(menu.DesiredSize));
        menu.UpdateLayout();
        return menu;
    }

    /// <summary>The entry under a point of the menu, or none.</summary>
    private static MenuItem? EntryAt(ContextMenu menu, Point point)
    {
        for (var at = VisualTreeHelper.HitTest(menu, point)?.VisualHit as DependencyObject;
             at is not null && !ReferenceEquals(at, menu);
             at = VisualTreeHelper.GetParent(at))
        {
            if (at is MenuItem item)
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>The points down one column of the menu, from the first entry's top to the last's bottom.</summary>
    private static IEnumerable<Point> DownTheEntries(ContextMenu menu, double x)
    {
        var first = (MenuItem)menu.Items[0];
        var last = (MenuItem)menu.Items[^1];
        var top = first.TranslatePoint(new Point(0, 0), menu).Y;
        var bottom = last.TranslatePoint(new Point(0, last.ActualHeight), menu).Y;
        for (var y = Math.Ceiling(top); y < bottom; y++)
        {
            yield return new Point(x, y);
        }
    }

    [Fact]
    public void TheThemeLeavesGapsBetweenPlainEntries()
    {
        OnStaThread(() =>
        {
            var menu = Menu(() => new MenuItem());

            Assert.Contains(DownTheEntries(menu, menu.ActualWidth / 2), point => EntryAt(menu, point) is null);
            Assert.Contains(DownTheEntries(menu, 2), point => EntryAt(menu, point) is null);
        });
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(2)]
    public void EveryPointOfAnEntrysRowIsThatEntry(double x)
    {
        OnStaThread(() =>
        {
            var menu = Menu(() => new MenuEntry());
            var column = x < 1 ? menu.ActualWidth * x : x;

            foreach (var point in DownTheEntries(menu, column))
            {
                Assert.NotNull(EntryAt(menu, point));
            }
        });
    }

    [Fact]
    public void AnEntryIsStyledAsAMenuEntry()
    {
        OnStaThread(() =>
        {
            // No style given either: each takes the theme's, which is the one the app runs in
            // when ThemeMode is set, and here the system's.
            var menu = new ContextMenu();
            var plain = new MenuItem { Header = "Plain" };
            var entry = new MenuEntry { Header = "Entry" };
            menu.Items.Add(plain);
            menu.Items.Add(entry);
            menu.Measure(new Size(300, 1000));
            menu.Arrange(new Rect(menu.DesiredSize));
            menu.UpdateLayout();

            Assert.NotNull(plain.Template);
            Assert.Same(plain.Template, entry.Template);
        });
    }
}
