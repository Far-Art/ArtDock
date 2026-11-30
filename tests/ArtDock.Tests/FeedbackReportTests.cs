using System.IO;
using ArtDock.Services;

namespace ArtDock.Tests;

/// <summary>
/// Covers the address the feedback dialog opens: the issue form each kind goes to, the fields
/// it fills, and that a report too long for an address is cut to fit rather than refused.
/// </summary>
public class FeedbackReportTests
{
    private const string Repository = "https://github.com/example/releases";

    private static Dictionary<string, string> Query(Uri url) =>
        url.Query.TrimStart('?').Split('&')
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));

    [Theory]
    [InlineData(FeedbackKind.Bug, "bug.yml")]
    [InlineData(FeedbackKind.Feature, "feature.yml")]
    [InlineData(FeedbackKind.Message, "message.yml")]
    public void EachKind_OpensItsForm(FeedbackKind kind, string template)
    {
        var url = FeedbackReport.IssueUrl(Repository, kind, "Title", "Text", null, null, out _);

        Assert.StartsWith(Repository + "/issues/new?", url.OriginalString);
        Assert.Equal(template, Query(url)["template"]);
    }

    [Fact]
    public void TheFields_AreFilledByTheFormsIds()
    {
        var url = FeedbackReport.IssueUrl(
            Repository, FeedbackKind.Bug, "Icons vanish & come back", "When I drag one\nit goes.", "Windows 11", "Stack", out var cut);

        var query = Query(url);
        Assert.False(cut);
        Assert.Equal("Icons vanish & come back", query["title"]);
        Assert.Equal("When I drag one\nit goes.", query["description"]);
        Assert.Equal("Windows 11", query["system"]);
        Assert.Equal("Stack", query["crash"]);
    }

    [Fact]
    public void AFieldLeftOut_IsNotInTheAddress()
    {
        var query = Query(FeedbackReport.IssueUrl(Repository, FeedbackKind.Feature, "T", "D", null, "  ", out _));

        Assert.False(query.ContainsKey("system"));
        Assert.False(query.ContainsKey("crash"));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("я")]
    [InlineData("字")]
    public void ALongReport_IsCutToFit(string character)
    {
        var crash = string.Concat(Enumerable.Repeat(character, 20_000));

        var url = FeedbackReport.IssueUrl(Repository, FeedbackKind.Bug, "Crash", "It crashed.", "Windows 11", crash, out var cut);

        Assert.True(cut);
        Assert.True(url.OriginalString.Length <= FeedbackReport.MaxUrlLength, $"{url.OriginalString.Length}");

        // The crash is what gives way; what the user wrote is kept whole.
        var query = Query(url);
        Assert.Equal("It crashed.", query["description"]);
        Assert.EndsWith(FeedbackReport.CutNote, query["crash"]);

        // And no more than had to be: an escaped character is at most nine long.
        Assert.True(url.OriginalString.Length > FeedbackReport.MaxUrlLength - 10, $"{url.OriginalString.Length}");
    }

    [Fact]
    public void WhatTheUserWrote_IsCutOnlyWhenNothingElseIsLeft()
    {
        var description = new string('d', 20_000);

        var url = FeedbackReport.IssueUrl(Repository, FeedbackKind.Bug, "T", description, "S", "C", out var cut);

        var query = Query(url);
        Assert.True(cut);
        Assert.True(url.OriginalString.Length <= FeedbackReport.MaxUrlLength);
        Assert.Equal("S", query["system"]);
        Assert.Equal("C", query["crash"]);
        Assert.EndsWith(FeedbackReport.CutNote, query["description"]);
    }

    [Fact]
    public void AnEmptyTitle_IsTheDescriptionsFirstLine()
    {
        Assert.Equal("The dock flickers", FeedbackReport.TitleOrFirstLine(" ", "The dock flickers\nwhen I drag."));
        Assert.Equal("Mine", FeedbackReport.TitleOrFirstLine(" Mine ", "Text"));
        Assert.Equal(78, FeedbackReport.TitleOrFirstLine("", new string('x', 200)).Length);
    }

    [Fact]
    public void TheDetails_SayNothingPersonal()
    {
        var settings = new DockSettings
        {
            PinnedApps = [new PinnedAppSetting { Label = "Secret project", TargetPath =@"C:\Users\someone\secret.exe" }]
        };

        var details = FeedbackReport.Settings(settings);

        Assert.DoesNotContain("Secret", details);
        Assert.DoesNotContain(@"C:\", details);
        Assert.Contains("1 items", details);
    }

    [Fact]
    public void TheProcessor_IsNamedWithItsThreads()
    {
        var line = FeedbackReport.Processor();

        Assert.StartsWith("CPU: ", line);
        Assert.EndsWith($" · {Environment.ProcessorCount} threads", line);
    }

    [Fact]
    public void AnAdapter_IsNamedOnceWithItsDriver()
    {
        // One adapter with two outputs, as EnumDisplayDevices lists it, and one without a driver.
        var lines = FeedbackReport.Graphics(
        [
            ("NVIDIA GeForce RTX 4080", "32.0.15.6614"),
            ("NVIDIA GeForce RTX 4080", "32.0.15.6614"),
            ("Intel(R) UHD Graphics", null),
            ("", "1.0")
        ]).ToList();

        Assert.Equal(["GPU: NVIDIA GeForce RTX 4080 · driver 32.0.15.6614", "GPU: Intel(R) UHD Graphics"], lines);
    }

    [Fact]
    public void NoAdapter_IsSaidSo()
    {
        Assert.Equal(["GPU: unknown"], FeedbackReport.Graphics([]));
    }

    [Fact]
    public void TheCopiedText_HasEveryPart()
    {
        var text = FeedbackReport.AsText(FeedbackKind.Bug, "T", "D", "S", "C");

        Assert.StartsWith("Bug report: T", text);
        Assert.Contains("System", text);
        Assert.Contains("Crash report", text);
    }

    [Fact]
    public void TheFormsInTheRepository_HaveTheFieldsTheAddressFills()
    {
        var folder = Path.Combine(RepositoryRoot(), "tools", "issue-templates");

        foreach (var kind in Enum.GetValues<FeedbackKind>())
        {
            var form = File.ReadAllText(Path.Combine(folder, FeedbackReport.Template(kind)));
            Assert.Contains("id: description", form);
            Assert.Contains("id: system", form);
        }

        Assert.Contains("id: crash", File.ReadAllText(Path.Combine(folder, FeedbackReport.Template(FeedbackKind.Bug))));
    }

    [Fact]
    public void TheBuild_NamesARepository()
    {
        Assert.StartsWith("https://github.com/", FeedbackReport.Repository);
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ArtDock.sln")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Could not find the repository from the test's output folder.");
    }
}
