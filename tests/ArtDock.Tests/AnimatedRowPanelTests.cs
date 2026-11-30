using System.Collections.ObjectModel;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ArtDock.Tests;

/// <summary>
/// The Items page's rows (<c>Controls/AnimatedRowPanel</c>): a row that moves slides to its new
/// place, and one that comes into a list already shown — a group's items as it opens — unfolds,
/// moving and fading in, rather than appearing.
/// </summary>
/// <remarks>
/// In a real list box, with the Fluent theme the dialog has, in a window put off every display:
/// the list only makes its rows in a window, and off the displays it is in front of nothing. Only
/// that each animation starts is held, since nothing is drawn there to look at.
/// </remarks>
public sealed class AnimatedRowPanelTests
{
    [Fact]
    public void ARowComingIn_Unfolds_AndTheRowsBelowSlide() => OnStaThread(() =>
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            return;
        }

        var panel = typeof(ArtDock.Controls.DockBar).Assembly.GetType("ArtDock.Controls.AnimatedRowPanel")!;
        var items = new ObservableCollection<string> { "a", "b", "c" };
        var list = new ListBox
        {
            ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(panel)),
            ItemsSource = items
        };

#pragma warning disable WPF0001 // ThemeMode, as App.xaml sets it.
        var window = new Window
        {
            Left = -32000,
            Top = -32000,
            Width = 300,
            Height = 400,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Content = list,
            ThemeMode = ThemeMode.Light
        };
#pragma warning restore WPF0001

        try
        {
            window.Show();
            window.UpdateLayout();

            // The first rows are simply there.
            var first = (UIElement)list.ItemContainerGenerator.ContainerFromItem("a");
            Assert.False(first.HasAnimatedProperties);

            items.Insert(1, "new");
            window.UpdateLayout();

            var added = (UIElement)list.ItemContainerGenerator.ContainerFromItem("new");
            var moved = (UIElement)list.ItemContainerGenerator.ContainerFromItem("b");
            Assert.True(added.HasAnimatedProperties, "the new row fades in");
            Assert.True(Assert.IsType<TranslateTransform>(added.RenderTransform).HasAnimatedProperties, "the new row moves down");
            Assert.True(Assert.IsType<TranslateTransform>(moved.RenderTransform).HasAnimatedProperties, "the row below slides");
        }
        finally
        {
            window.Close();
        }
    });

    private static void OnStaThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
