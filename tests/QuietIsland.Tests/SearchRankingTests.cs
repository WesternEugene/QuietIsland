using QuietIsland.Core;
using Xunit;

namespace QuietIsland.Tests;

public sealed class SearchRankingTests
{
    private static readonly string[] Applications =
        ["AVS Converter", "Visual Studio 2022", "Visual Studio Code", "Oracle VirtualBox", "OBS Studio", "Windows Media Player", "XML Notepad", "XMLReader"];

    // Same ordering as the search panel: score, then name.
    [Theory]
    [InlineData("vs", "Visual Studio 2022")]
    [InlineData("vsc", "Visual Studio Code")]
    [InlineData("VB", "Oracle VirtualBox")]
    [InlineData("wmp", "Windows Media Player")]
    [InlineData("xn", "XML Notepad")]
    [InlineData("xr", "XMLReader")]
    [InlineData("visual studio code", "Visual Studio Code")]
    [InlineData("virtual", "Oracle VirtualBox")]
    public void NamesWordPrefixesAndInitialsRankTheIntendedApplicationFirst(string query, string expected)
    {
        var best = Applications.Select(name => (Name: name, Score: ApplicationMatcher.Score(name, query)))
            .Where(x => x.Score > 0).OrderByDescending(x => x.Score).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).First();
        Assert.Equal(expected, best.Name);
    }

    [Fact]
    public void UnrelatedQueryMatchesNoApplication() =>
        Assert.All(Applications, name => Assert.Equal(0, ApplicationMatcher.Score(name, "zzqnonexistent")));

    [Theory]
    [InlineData("экран", "ms-settings:display")]
    [InlineData("display", "ms-settings:display")]
    [InlineData("звук", "ms-settings:sound")]
    [InlineData("bluetooth", "ms-settings:bluetooth")]
    [InlineData("windows update", "ms-settings:windowsupdate")]
    public void SettingsSearchFindsPagesByRussianOrEnglishName(string query, string target) =>
        Assert.Equal(target, WindowsSettingsCatalog.Search(query)[0].Target);

    [Fact]
    public void EmptySettingsQueryOffersEveryPage() => Assert.True(WindowsSettingsCatalog.Search(" ").Count >= 10);
}
