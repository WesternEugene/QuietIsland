namespace QuietIsland.Core;

public sealed class ClipboardClearSchedule
{
    private int intervalMinutes;
    private DateTimeOffset startedAt;

    public void Restart(int minutes, DateTimeOffset now)
    {
        intervalMinutes = minutes;
        startedAt = now;
    }

    public bool IsDue(int minutes, DateTimeOffset now)
    {
        if (minutes != intervalMinutes) Restart(minutes, now);
        return minutes > 0 && now - startedAt >= TimeSpan.FromMinutes(minutes);
    }
}
