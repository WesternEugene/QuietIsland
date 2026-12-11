using QuietIsland.Core;
using Xunit;

namespace QuietIsland.Tests;

public sealed class MediaApplicationPolicyTests
{
    [Theory]
    [InlineData("chrome.exe")]
    [InlineData("Brave")]
    [InlineData("MSEdge")]
    [InlineData("Microsoft.MicrosoftEdge_8wekyb3d8bbwe!MicrosoftEdge")]
    [InlineData("308046B0AF4A39CB")]
    [InlineData("Spotify.exe|SpotifyAB.SpotifyMusic!Spotify")]
    [InlineData("SpotifyAB.SpotifyMusic!Spotify")]
    [InlineData("mpc-hc64.exe")]
    [InlineData(@"C:\Program Files\VideoLAN\VLC\vlc.exe")]
    [InlineData("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App")]
    public void RecognizesPlayerAndBrowserIdentities(string app) => Assert.True(MediaApplicationPolicy.IsMediaApplication(app));

    [Theory]
    [InlineData("")]
    [InlineData("Discord.exe")]
    [InlineData("Discord.exe|Chrome")]
    [InlineData("Game.exe|Spotify")]
    [InlineData("obs-browser-page")]
    [InlineData(@"C:\Program Files\obs-studio\bin\64bit\obs64.exe")]
    [InlineData("obs64|com.obsproject.Studio")]
    [InlineData("Minecraft.Windows_8wekyb3d8bbwe!App")]
    [InlineData("SpotifyGame.exe")]
    [InlineData("ChromeGame")]
    [InlineData("not-chrome.exe")]
    public void DoesNotTreatChatGamesOrNameSubstringsAsMediaApplications(string app) => Assert.False(MediaApplicationPolicy.IsMediaApplication(app));

    [Theory]
    [InlineData("Telegram")]
    [InlineData("Telegram.exe")]
    [InlineData("Telegram.TelegramDesktop.Store")]
    [InlineData("TelegramMessengerLLP.TelegramDesktop_t4vj0pshhgkwm!Telegram.TelegramDesktop")]
    public void TelegramRequiresTransportPlaybackInsteadOfProcessAudio(string app)
    {
        Assert.True(MediaApplicationPolicy.IsTelegram(app));
        Assert.False(MediaApplicationPolicy.AllowsNativeAudio(app));
    }

    // Transport sessions and process audio must resolve to the same source.
    [Theory]
    [InlineData("MSEdge", "msedge")]
    [InlineData("308046B0AF4A39CB", "firefox")]
    [InlineData("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "music.ui")]
    [InlineData("Music.UI.exe", "music.ui")]
    public void TransportIdentityAndExecutableShareOneCanonicalId(string app, string expected) =>
        Assert.Equal(expected, MediaApplicationPolicy.CanonicalId(app));
}
