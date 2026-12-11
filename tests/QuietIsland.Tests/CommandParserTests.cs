using QuietIsland.Core;
using Xunit;

namespace QuietIsland.Tests;

public sealed class CommandParserTests
{
    [Theory]
    [InlineData("s", CommandKind.SettingsSearch, "", null)]
    [InlineData("S   Windows Update", CommandKind.SettingsSearch, "Windows Update", null)]
    [InlineData("s\tbluetooth", CommandKind.SettingsSearch, "bluetooth", null)]
    [InlineData("> 10 см в дюймы", CommandKind.Shell, "10 см в дюймы", null)]
    [InlineData("?10 см в дюймы", CommandKind.Ai, "10 см в дюймы", null)]
    [InlineData("web 10 см в дюймы", CommandKind.Web, "10 см в дюймы", null)]
    [InlineData("happ", CommandKind.System, "happ", null)]
    [InlineData("VPN", CommandKind.System, "vpn", null)]
    [InlineData("1,5 + 2,5", CommandKind.Calculate, "1,5 + 2,5", "4")]
    [InlineData("ext:pdf path:D:\\Projects", CommandKind.Search, "ext:pdf path:D:\\Projects", null)]
    [InlineData("settings.json", CommandKind.Search, "settings.json", null)]
    [InlineData("с экран", CommandKind.Search, "с экран", null)]
    public void PrefixesAndKeywordsSelectTheCommand(string input, CommandKind kind, string text, string? result)
    {
        var command = CommandParser.Parse(input);
        Assert.Equal(kind, command.Kind);
        Assert.Equal(text, command.Text);
        Assert.Equal(result, command.Result);
    }

    [Fact]
    public void TimerRecognizesRussianMinutes()
    {
        var command = CommandParser.Parse("таймер 10 мин");
        Assert.Equal(CommandKind.Timer, command.Kind);
        Assert.Equal(TimeSpan.FromMinutes(10), command.Duration);
    }

    [Theory]
    [InlineData("2 + 3 * 4", "14")]
    [InlineData("(2 + 3) * 4", "20")]
    [InlineData("2^3^2", "512")]
    [InlineData("-2^2", "-4")]
    [InlineData("sqrt(81) + 10%", "9.1")]
    [InlineData("1/0", null)]
    [InlineData("Process.Start('cmd')", null)]
    [InlineData("2 +", null)]
    [InlineData("sqrt(-1)", null)]
    public void CalculatorEvaluatesArithmeticAndRejectsCodeOrNonFiniteValues(string expression, string? expected) =>
        Assert.Equal(expected, Calculator.Evaluate(expression));

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void FluidAnimationRequiresPlayingMusic(bool music, bool playing, bool expected) =>
        Assert.Equal(expected, AnimationPolicy.ShouldAnimate(music, playing));
}
