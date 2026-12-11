using QuietIsland.Core;
using Xunit;

namespace QuietIsland.Tests;

public sealed class MusicVisualizerTests
{
    [Fact]
    public void ContourFollowsLocalAudioEnergyWithoutAClockOrStandingWave()
    {
        foreach (var phase in new[] { 0d, 1, 5, 20 })
            Assert.Equal(0, MusicContour.Sample(.4, phase, 0, 0, 1, 7));
        Assert.Equal(MusicContour.Sample(.4, 0, .6, .1, 1, 7), MusicContour.Sample(.4, 20, .6, 1, 1, 7));
        var quiet = Math.Abs(MusicContour.Sample(.4, 1, .02, .02, 1, 7));
        var loud = Math.Abs(MusicContour.Sample(.4, 1, .8, .8, 1, 7));
        Assert.True(loud > quiet * 3);
    }

    [Fact]
    public void ContourEndsStayAnchoredWhileTheNearbyEdgesMove()
    {
        Assert.NotEqual(0, MusicContour.Sample(.02, 1, .8, .8, 1, 7));
        Assert.NotEqual(0, MusicContour.Sample(.98, 1, .8, .8, 1, 7));
        Assert.Equal(0, MusicContour.Sample(0, 1, 1, 1, 1, 7));
        Assert.Equal(0, MusicContour.Sample(1, 1, 1, 1, 1, 7));
    }

    [Fact]
    public void LowAndHighBandsDisplaceDifferentContourRegions()
    {
        var low = new float[32]; low[4] = .8f;
        var high = new float[32]; high[25] = .8f;
        var lowPeak = PeakPosition(low);
        var highPeak = PeakPosition(high);
        Assert.InRange(lowPeak, .7, .95);
        Assert.InRange(highPeak, .05, .35);
    }

    [Fact]
    public void EnvelopeHasSmoothAttackAndReleaseSettlesToSilenceAndResets()
    {
        var envelope = new SpectrumEnvelope(); var loud = Enumerable.Repeat(1f, 32).ToArray();
        envelope.Advance(loud, 1d / 60);
        Assert.InRange(envelope.Sample(.5), .01, .4);
        for (var i = 0; i < 60; i++) envelope.Advance(loud, 1d / 60);
        Assert.InRange(envelope.Sample(.5), .95, 1);
        envelope.Advance(new float[32], 1d / 60);
        Assert.InRange(envelope.Sample(.5), .8, 1);
        for (var i = 0; i < 40; i++) envelope.Advance(new float[32], .1);
        Assert.All(Enumerable.Range(0, 101), i =>
            Assert.Equal(0, MusicContour.Sample(i / 100d, 20, envelope.Sample(1 - i / 100d), 0, 1, 7)));
        envelope.Advance(loud, .1); envelope.Reset();
        Assert.All(envelope.Values, value => Assert.Equal(0, value));
    }

    [Fact]
    public void EnvelopeIsIndependentOfFrameRate()
    {
        var a = new SpectrumEnvelope(); var b = new SpectrumEnvelope(); var target = Enumerable.Repeat(.7f, 32).ToArray();
        for (var i = 0; i < 60; i++) a.Advance(target, 1d / 60);
        for (var i = 0; i < 30; i++) b.Advance(target, 1d / 30);
        Assert.Equal(a.Sample(.4), b.Sample(.4), 6);
    }

    private static double PeakPosition(float[] spectrum)
    {
        var envelope = new SpectrumEnvelope();
        for (var i = 0; i < 12; i++) envelope.Advance(spectrum, .1);
        var contour = Enumerable.Range(0, 101).Select(i => Math.Abs(MusicContour.Sample(i / 100d, 1, envelope.Sample(1 - i / 100d), .8, 1, 7))).ToArray();
        return Array.IndexOf(contour, contour.Max()) / 100d;
    }
}
