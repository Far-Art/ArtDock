using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// The light and dark switch: a command pin (<see cref="DockCommands.ThemeTarget"/>) whose picture
/// is the mode Windows is in, a sun turning into a moon (<see cref="ThemeArt"/>).
/// </summary>
/// <remarks>
/// Nothing here switches the mode: that writes the user's own registry.
/// </remarks>
public sealed class ThemeSwitchTests
{
    [Fact]
    public void TheSwitch_IsPinnedAsACommand_AndOfferedByTheAddMenu()
    {
        var pin = DockPresets.Create("theme");

        Assert.NotNull(pin);
        Assert.Equal(DockCommands.ThemeTarget, pin.TargetPath);
        Assert.True(DockCommands.IsCommand(pin.TargetPath));
        Assert.True(DockCommands.IsThemeSwitch(pin.TargetPath));
        Assert.False(DockCommands.IsThemeSwitch(DockCommands.StartTarget));
        var entry = Assert.Single(DockPresets.Menu().SelectMany(group => group), entry => entry.Key == "theme");
        Assert.Equal(DockPresets.PresetLabel(pin.TargetPath, null), entry.Label);
    }

    [Fact]
    public void ItsName_IsTheModeWindowsIsIn_WhateverWasStored()
    {
        var pin = DockPresets.Create("theme")!;
        pin.Label = "Renamed";

        Assert.Equal(DockCommands.ThemeLabel, pin.Label);
        Assert.Equal(DockCommands.ThemeLabel, PinnedAppsService.ToDockItem(pin).Label);
        Assert.NotEqual(DockPresets.PresetLabel(pin.TargetPath, null), DockCommands.ThemeLabel);
    }

    [Fact]
    public void ItCannotBeEdited()
    {
        Assert.False(new Views.ItemRow(DockPresets.Create("theme")!).IsEditable);
        Assert.True(new Views.ItemRow(DockPresets.Create("start")!).IsEditable);
        Assert.False(new Views.ItemRow(DockPresets.CreateSeparator()).IsEditable);
    }

    [Fact]
    public void ItsPicture_IsTheModeWindowsIsIn()
    {
        var icon = DockCommands.IconFor(DockCommands.ThemeTarget);

        Assert.Same(ThemeArt.For(ThemeSwitch.IsDark), icon);
        Assert.True(ThemeArt.Draws(icon));
    }

    [Fact]
    public void ItsPicture_IsNotKept_SoAChangeOfModeShows()
    {
        var pin = DockPresets.Create("theme")!;

        var item = PinnedAppsService.ToDockItem(pin);
        Assert.Same(ThemeArt.For(ThemeSwitch.IsDark), PinnedAppsService.LoadIcon(item));
    }

    [Fact]
    public void EveryStep_HasTheSameBounds_SoThePictureHoldsStillInItsSlot()
    {
        for (var step = 0; step <= ThemeArt.Steps; step++)
        {
            var picture = ThemeArt.At((double)step / ThemeArt.Steps);
            Assert.Equal(256, picture.Width, 3);
            Assert.Equal(256, picture.Height, 3);
        }
    }

    [Fact]
    public void TheAddMenusPicture_ShowsBothModes_InTheSameBox()
    {
        Assert.Equal(256, ThemeArt.Both.Width, 3);
        Assert.Equal(256, ThemeArt.Both.Height, 3);
        Assert.Same(ThemeArt.Both, ThemeArt.Both);
        Assert.False(ThemeArt.Draws(ThemeArt.Both));
    }

    [Fact]
    public void TheSteps_AreKept_AndTheEndsDiffer()
    {
        Assert.Same(ThemeArt.At(0.5), ThemeArt.At(0.5));
        Assert.Same(ThemeArt.For(dark: false), ThemeArt.At(0));
        Assert.Same(ThemeArt.For(dark: true), ThemeArt.At(1));
        Assert.NotSame(ThemeArt.At(0), ThemeArt.At(1));
        Assert.False(ThemeArt.Draws(null));
    }

    [Fact]
    public void TheSun_IsWarm_AndTheMoon_IsCool()
    {
        // Read at the middle of the picture, which the disc covers in both.
        var sun = Middle(ThemeArt.For(dark: false));
        var moon = Middle(ThemeArt.For(dark: true));

        Assert.Equal(255, sun.A);
        Assert.Equal(255, moon.A);
        Assert.True(sun.R > sun.B + 80, $"sun {sun}");
        Assert.True(moon.B > moon.R, $"moon {moon}");
    }

    private static Color Middle(ImageSource picture)
    {
        Color read = default;
        var thread = new Thread(() =>
        {
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawImage(picture, new Rect(0, 0, 64, 64));
            }

            var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(28, 36, 1, 1), pixel, 4, 0);
            read = Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return read;
    }
}
