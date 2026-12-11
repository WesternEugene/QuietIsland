using QuietIsland.Core;
using Xunit;

namespace QuietIsland.Tests;

public class ClipboardClearScheduleTests
{
    [Fact]
    public void ChangingTheIntervalOrClearingManuallyStartsANewPeriod()
    {
        var schedule = new ClipboardClearSchedule();
        var start = DateTimeOffset.UnixEpoch;
        const int day = 24 * 60;
        Assert.False(schedule.IsDue(0, start));
        Assert.False(schedule.IsDue(day, start));
        Assert.False(schedule.IsDue(day, start.AddDays(1).AddTicks(-1)));
        Assert.True(schedule.IsDue(day, start.AddDays(1)));
        schedule.Restart(day, start.AddDays(1));
        Assert.False(schedule.IsDue(day, start.AddDays(1)));

        var changed = start.AddHours(30);
        Assert.False(schedule.IsDue(60, changed));
        schedule.Restart(60, changed.AddMinutes(45));
        Assert.False(schedule.IsDue(60, changed.AddHours(1)));
        Assert.True(schedule.IsDue(60, changed.AddHours(2)));
        Assert.False(schedule.IsDue(0, changed.AddDays(10)));
    }
}
