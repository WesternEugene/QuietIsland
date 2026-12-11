using QuietIsland.Core;
using Xunit;

namespace QuietIsland.Tests;

public sealed class RecordingAndSpeechTests
{
    [Fact]
    public void LoopbackSilenceKeepsSoundAtItsOriginalTime()
    {
        using var output = new MemoryStream(); var timeline = new PcmTimeline(output, 10, 2);
        timeline.Append(new byte[] { 1, 2, 3, 4 }, TimeSpan.FromSeconds(20.2));
        timeline.FillTo(TimeSpan.FromSeconds(30));
        var bytes = output.ToArray();
        Assert.Equal(600, bytes.Length);
        Assert.All(bytes.Take(400), b => Assert.Equal((byte)0, b));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, bytes[400..404]);
        Assert.All(bytes.Skip(404), b => Assert.Equal((byte)0, b));
    }

    [Fact]
    public void CompletelySilentCaptureStillHasFullAudioDuration()
    {
        using var output = new MemoryStream(); var timeline = new PcmTimeline(output, 48000, 8);
        timeline.FillTo(TimeSpan.FromSeconds(2));
        Assert.Equal(768000, output.Length);
    }

    [Fact]
    public void DictationCannotRestartDuringTranscription()
    {
        var gate = new SpeechSessionGate(); gate.BeginListening();
        Assert.True(gate.BeginTranscription());
        Assert.Throws<InvalidOperationException>(gate.BeginListening);
        Assert.False(gate.BeginTranscription());
        gate.Finish(); gate.BeginListening();
        Assert.Equal(SpeechStage.Listening, gate.Stage);
    }
}
