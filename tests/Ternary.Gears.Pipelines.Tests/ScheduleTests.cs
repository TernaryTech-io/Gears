using Ternary.Gears.Pipelines.Standard;

namespace Ternary.Gears.Pipelines.Tests;

/// <summary>A5 step 5 (decision 36): when a Schedule trigger fires next, in its time zone.</summary>
public sealed class ScheduleTests
{
    private static DateTime Utc(string text) => DateTime.SpecifyKind(DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);

    private static string? Next(ScheduleSettings s, string after) => Schedules.Next(s, Utc(after))?.ToString("yyyy-MM-dd HH:mm");

    [Fact]
    public void Minutes_and_hours_run_on_the_clock()
    {
        var every15 = new ScheduleSettings { Every = ScheduleEvery.Minutes, Interval = 15 };
        Assert.Equal("2026-11-21 10:15", Next(every15, "2026-11-21 10:07"));
        Assert.Equal("2026-11-21 10:30", Next(every15, "2026-11-21 10:15"));
        Assert.Equal("2026-11-22 00:00", Next(every15, "2026-11-21 23:50"));
        Assert.Equal("2026-11-21 12:00", Next(new ScheduleSettings { Every = ScheduleEvery.Hours, Interval = 6 }, "2026-11-21 06:00"));
        Assert.Equal("Every 15 minutes", Schedules.Describe(every15));
    }

    [Fact]
    public void Days_weekdays_weeks_and_months()
    {
        // Saturday 2026-11-21.
        Assert.Equal("2026-11-21 08:00", Next(new ScheduleSettings { Every = ScheduleEvery.Day, At = "08:00" }, "2026-11-21 07:59"));
        Assert.Equal("2026-11-22 08:00", Next(new ScheduleSettings { Every = ScheduleEvery.Day, At = "8:00" }, "2026-11-21 08:00"));
        Assert.Equal("2026-11-23 08:00", Next(new ScheduleSettings { Every = ScheduleEvery.Weekdays, At = "08:00" }, "2026-11-21 09:00"));
        Assert.Equal("2026-11-25 17:30", Next(new ScheduleSettings { Every = ScheduleEvery.Week, Day = DayOfWeek.Wednesday, At = "17:30" }, "2026-11-21 09:00"));
        // The 31st, in a 30-day month: its last day.
        Assert.Equal("2026-11-30 06:00", Next(new ScheduleSettings { Every = ScheduleEvery.Month, DayOfMonth = 31, At = "06:00" }, "2026-11-21 09:00"));
        Assert.Equal("Weekdays at 08:00 (UTC)", Schedules.Describe(new ScheduleSettings { Every = ScheduleEvery.Weekdays }));
    }

    [Fact]
    public void A_time_zone_moves_the_time_and_summer_time_is_followed()
    {
        var london = new ScheduleSettings { Every = ScheduleEvery.Day, At = "09:00", TimeZone = "Europe/London" };
        Assert.Equal("2026-01-15 09:00", Next(london, "2026-01-15 00:00"));
        Assert.Equal("2026-07-15 08:00", Next(london, "2026-07-15 00:00"));
        // 01:30 doesn't happen in London on 2026-03-29 (the clocks go forward): the next day's does.
        Assert.Equal("2026-03-30 00:30", Next(new ScheduleSettings { Every = ScheduleEvery.Day, At = "01:30", TimeZone = "Europe/London" }, "2026-03-28 12:00"));
    }

    [Fact]
    public void Cron_expressions()
    {
        var weekdays = new ScheduleSettings { Every = ScheduleEvery.Cron, Cron = "0 8 * * 1-5" };
        Assert.Equal("2026-11-23 08:00", Next(weekdays, "2026-11-21 00:00"));
        Assert.Equal("2026-11-21 10:10", Next(new ScheduleSettings { Every = ScheduleEvery.Cron, Cron = "*/10 * * * *" }, "2026-11-21 10:00"));
        Assert.Equal("2026-12-01 00:00", Next(new ScheduleSettings { Every = ScheduleEvery.Cron, Cron = "0 0 1 * *" }, "2026-11-21 10:00"));
        // Both days restricted: either one (the 1st, or a Sunday).
        Assert.Equal("2026-11-22 00:00", Next(new ScheduleSettings { Every = ScheduleEvery.Cron, Cron = "0 0 1 * 7" }, "2026-11-21 10:00"));
    }

    [Fact]
    public void Problems_are_named()
    {
        Assert.Contains("five fields", Schedules.Problem(new ScheduleSettings { Every = ScheduleEvery.Cron, Cron = "0 8 * *" }));
        Assert.Contains("hour (25)", Schedules.Problem(new ScheduleSettings { Every = ScheduleEvery.Cron, Cron = "0 25 * * *" }));
        Assert.Contains("isn't a time", Schedules.Problem(new ScheduleSettings { Every = ScheduleEvery.Day, At = "8am" }));
        Assert.Contains("time zone", Schedules.Problem(new ScheduleSettings { TimeZone = "Mars/Olympus" }));
        Assert.Null(Schedules.Next(new ScheduleSettings { Every = ScheduleEvery.Minutes, Interval = 0 }, DateTime.UtcNow));
    }
}
