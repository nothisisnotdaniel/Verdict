namespace Verdict.Core;

/// <summary>When the asker's instance reminds the deciders who have not answered (docs/model.md).</summary>
public static class DeadlineSchedule
{
    /// <summary>The later of a day before <paramref name="deadline"/> and halfway between
    /// <paramref name="openedAt"/> and <paramref name="deadline"/>.</summary>
    public static DateTimeOffset ReminderAt(DateTimeOffset openedAt, DateTimeOffset deadline)
    {
        DateTimeOffset dayBefore = deadline - TimeSpan.FromHours(24);
        DateTimeOffset halfway = openedAt + ((deadline - openedAt) / 2);
        return dayBefore > halfway ? dayBefore : halfway;
    }
}
