using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// The light and dark switch: a command pin (<see cref="DockCommands.ThemeTarget"/>) whose picture
/// is the mode Windows is in, a switch whose knob slides from a sun to a moon (<see cref="ThemeArt"/>).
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
    public void TheKnob_IsAtTheModesEnd_WithAWarmSunInLight_AndACoolMoonInDark()
    {
        var light = ThemeArt.For(dark: false);
        var dark = ThemeArt.For(dark: true);

        // The knob's middle at the left end: the sun in light mode, the dark track in dark mode.
        var sun = At(light, 70, 128);
        var leftInDark = At(dark, 70, 128);
        Assert.Equal(255, sun.A);
        Assert.True(sun.R > sun.B + 80, $"sun {sun}");
        Assert.True(leftInDark.R < 80 && leftInDark.G < 80, $"track {leftInDark}");

        // The crescent's body at the right end in dark mode; the pale track there in light mode.
        var moon = At(dark, 175, 134);
        var rightInLight = At(light, 186, 128);
        Assert.Equal(255, moon.A);
        Assert.True(moon.B > moon.R + 30, $"moon {moon}");
        Assert.True(rightInLight.B > 220 && rightInLight.R > 180, $"track {rightInLight}");
    }

    [Fact]
    public void HalfwayThere_TheKnobIsInTheMiddle()
    {
        // The knob is white wherever it is, and nothing else in the picture is.
        var middle = At(ThemeArt.At(0.5), 128, 128);
        Assert.True(middle.R > 240 && middle.G > 240 && middle.B > 240, $"knob {middle}");
        var start = At(ThemeArt.At(0), 128, 128);
        Assert.False(start.R > 240 && start.G > 240 && start.B > 240, $"track {start}");
    }

    /// <summary>The colour at a point of the 256-unit box, drawn at that size.</summary>
    private static Color At(ImageSource picture, int x, int y)
    {
        Color read = default;
        var thread = new Thread(() =>
        {
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawImage(picture, new Rect(0, 0, 256, 256));
            }

            var bitmap = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
            read = Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return read;
    }
}
