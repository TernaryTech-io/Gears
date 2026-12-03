using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Nodes;
using Ternary.Gears.Records;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>How often a Schedule trigger fires.</summary>
public enum ScheduleEvery
{
    /// <summary>Every so many minutes, on the clock (every 15: at :00, :15, :30, :45).</summary>
    Minutes,
    /// <summary>Every so many hours, on the hour.</summary>
    Hours,
    /// <summary>Every day at a time.</summary>
    Day,
    /// <summary>Monday to Friday at a time.</summary>
    Weekdays,
    /// <summary>One day of the week at a time.</summary>
    Week,
    /// <summary>One day of the month at a time (the last day, in a shorter month).</summary>
    Month,
    /// <summary>A cron expression: minute, hour, day of the month, month, day of the week.</summary>
    Cron
}

/// <summary>The Schedule trigger's settings.</summary>
public sealed class ScheduleSettings
{
    [Display(Name = "Every", Description = "How often it runs.")]
    public ScheduleEvery Every { get; set; } = ScheduleEvery.Day;

    [ShownWhen(nameof(Every), ScheduleEvery.Minutes, ScheduleEvery.Hours)]
    [Display(Name = "How many", Description = "Every this many minutes or hours, on the clock: every 15 minutes runs at :00, :15, :30 and :45.")]
    public int Interval { get; set; } = 15;

    [ShownWhen(nameof(Every), ScheduleEvery.Day, ScheduleEvery.Weekdays, ScheduleEvery.Week, ScheduleEvery.Month)]
    [Display(Name = "At", Description = "The time of day, as 08:00 (24-hour).")]
    public string At { get; set; } = "08:00";

    [ShownWhen(nameof(Every), ScheduleEvery.Week)]
    [Display(Name = "On", Description = "The day of the week.")]
    public DayOfWeek Day { get; set; } = DayOfWeek.Monday;

    [ShownWhen(nameof(Every), ScheduleEvery.Month)]
    [Display(Name = "Day of the month", Description = "1 to 31; a shorter month runs on its last day.")]
    public int DayOfMonth { get; set; } = 1;

    [ShownWhen(nameof(Every), ScheduleEvery.Cron)]
    [Display(Name = "Cron", Description = "Five fields: minute, hour, day of the month, month, day of the week (0 or 7 is Sunday). As 0 8 * * 1-5: 08:00 on weekdays.")]
    public string? Cron { get; set; }

    [Display(Name = "Time zone", Description = "Whose clock the times are on, as Europe/London or America/Chicago. UTC when empty.")]
    public string? TimeZone { get; set; }
}

/// <summary>
/// Timers &amp; Triggers: a run on a schedule, fired by the Gears server (decision 36) in every
/// environment whose Schedules are on (decision 41). A workflow runs on the server; a pipeline
/// starts in the environment's running Worker (a stopped one misses its time, and that's kept).
/// The item it sends on holds <c>scheduledFor</c>, the time it was due (UTC).
/// </summary>
[NodeType("Schedule", Key = "ScheduleTrigger", Category = "Triggers", Kind = NodeKind.Trigger,
    Description = "Starts a run on a schedule: every so many minutes or hours, daily, on weekdays, weekly, monthly, or by cron.")]
public sealed class ScheduleTriggerNode : Node<ScheduleSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context) => Task.FromResult(Success());
}

/// <summary>How a page action runs on the rows it's passed (Trigger-Models-Plan decision 9).</summary>
public enum PageActionRuns
{
    /// <summary>Each row its own run (a workflow) or item (a pipeline), holding the row's values.</summary>
    OncePerRow,
    /// <summary>One run, or one item, holding them all as <c>rows</c>.</summary>
    OnceForAllRows
}

/// <summary>The Page action trigger's settings.</summary>
public sealed class PageActionSettings
{
    [Display(Name = "Who may run it", Description = "The least role in the environment that may run it from a page; the server checks it.")]
    public ProjectRole Role { get; set; } = ProjectRole.Viewer;

    [Picks(SettingPicks.AnyModel)]
    [Display(Name = "Model", Description = "What the rows it's passed are: a model, a file type or a shape. Shapes the steps after it and its test data, and rows that don't fit fail here.")]
    public string? Model { get; set; }

    [Display(Name = "Runs", Description = "Once per row: each row its own run, whose values are the row's ({{ Name }}). Once for all rows: one run with them all as rows ({{ rows[0].Name }}), for a summary or a bulk action.")]
    public PageActionRuns Runs { get; set; } = PageActionRuns.OncePerRow;
}

/// <summary>
/// Timers &amp; Triggers: a run started from an app's page, by its "Run automation" action
/// (decision 42), with the rows it passes (a table's selected rows). Once per row (the default):
/// a workflow runs for each row, its item the row's values and the action's, and the page gets
/// each run's result as a list; a pipeline gets an item per row. Once for all rows: one item
/// holding <c>rows</c> and the action's values, and a workflow's last step's first item (or a
/// Respond node's body) goes back to the page. Only callers with the role it names may run it (decision 43).
/// </summary>
[NodeType("Page action", Key = "PageActionTrigger", Category = "Triggers", Kind = NodeKind.Trigger,
    Description = "Starts a run from an app's page, on the rows it passes (a table's selected rows).")]
public sealed class PageActionTriggerNode(Data.GearsModels? models = null) : Node<PageActionSettings>
{
    // Once per row, the item is the row (and the action's values); once for all rows, each of its rows is checked.
    public override Task<NodeResult> RunAsync(NodeContext context)
        => Task.FromResult(TriggerFit.Problem(models, Settings.Model, context.State.Values, rows: Settings.Runs == PageActionRuns.OnceForAllRows) is { } problem
            ? Failure(problem) : Success());
}

/// <summary>What an Explorer action takes: files or folders.</summary>
public enum ExplorerActionTakes
{
    Files,
    Folders,
    /// <summary>Either, from before Trigger-Models-Plan step 2: read as Files, and no longer offered.</summary>
    [System.ComponentModel.Browsable(false)]
    Either
}

/// <summary>The Explorer action trigger's settings.</summary>
public sealed class ExplorerActionSettings
{
    [Display(Name = "Label", Description = "What the File Explorer's Run workflow… menu calls it; the automation's name when it's empty.")]
    public string? Label { get; set; }

    [Display(Name = "Who may run it", Description = "The least role that may run it from the File Explorer; the server checks it.")]
    public ProjectRole Role { get; set; } = ProjectRole.Editor;

    [Display(Name = "Takes", Description = "What it runs on: files or folders.")]
    public ExplorerActionTakes Takes { get; set; } = ExplorerActionTakes.Files;

    [Picks(SettingPicks.FileType)]
    [ShownWhen(nameof(Takes), ExplorerActionTakes.Files)]
    [Display(Name = "File type", Description = "Only files of this type, whose fields the item holds; any file when it's empty.")]
    public string? FileType { get; set; }

    /// <summary>The types it took before Trigger-Models-Plan step 2: read as <see cref="FileType"/> (the first), and no longer offered.</summary>
    [System.ComponentModel.Browsable(false)]
    public List<string> FileTypes { get; set; } = [];

    /// <summary>What it takes: Either, from before, is Files.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ExplorerActionTakes Taking => Takes == ExplorerActionTakes.Folders ? ExplorerActionTakes.Folders : ExplorerActionTakes.Files;

    /// <summary>The file type it's for: <see cref="FileType"/>, else the first of the old list; null for any (and for folders).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Type => Taking == ExplorerActionTakes.Folders ? null
        : FileType is { } one && one.Trim().Length > 0 ? one.Trim()
        : FileTypes.Select(f => f.Trim()).FirstOrDefault(f => f.Length > 0);

    /// <summary>How a node saved before Trigger-Models-Plan step 2 is read now, for the pipeline's checks; null when it's current.</summary>
    public static string? Legacy(JsonObject settings)
    {
        List<string> notes = [];
        if (settings["takes"] is JsonValue takes && takes.TryGetValue<string>(out var taken) && string.Equals(taken, "either", StringComparison.OrdinalIgnoreCase))
            notes.Add("It took files or folders, and now takes files: choose Folders for folders");
        var types = (settings["fileTypes"] as JsonArray ?? []).Select(t => t?.ToString().Trim() ?? "").Where(t => t.Length > 0).ToList();
        // One type reads as it did; several now mean the first.
        if (types.Count > 1 && string.IsNullOrWhiteSpace(settings["fileType"]?.ToString()))
            notes.Add($"It took {string.Join(", ", types)} files, and now takes {types[0]} files only: choose its file type");
        return notes.Count == 0 ? null : string.Join(". ", notes) + ".";
    }
}

/// <summary>
/// Timers &amp; Triggers: a run started from the File Explorer's Run workflow… menu, the Studio's
/// or the app's (File-Storage-Plan S8 step 5), on the files or folders chosen. A workflow runs once
/// per item, holding <c>file</c> (as a File trigger's) or <c>folder</c>; a pipeline gets an item per
/// one. Only callers with the role it names may run it, and only on items they may see.
/// </summary>
[NodeType("Explorer action", Key = "ExplorerActionTrigger", Category = "Triggers", Kind = NodeKind.Trigger,
    Description = "Starts a run from the File Explorer's Run workflow… menu, on the files or folders chosen.")]
public sealed class ExplorerActionTriggerNode : Node<ExplorerActionSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context) => Task.FromResult(Success());
}

/// <summary>When a Schedule trigger fires: its next time, and how it reads.</summary>
public static class Schedules
{
    /// <summary>The furthest ahead a next time is looked for.</summary>
    private const int MaxDays = 366 * 5;

    /// <summary>What's wrong with a schedule's settings; null when it can run.</summary>
    public static string? Problem(ScheduleSettings s)
    {
        if (Zone(s) is null)
            return $"There's no time zone {s.TimeZone}: name one as Europe/London.";
        return s.Every switch
        {
            ScheduleEvery.Minutes when s.Interval is < 1 or > 1440 => "Every 1 to 1,440 minutes.",
            ScheduleEvery.Hours when s.Interval is < 1 or > 24 => "Every 1 to 24 hours.",
            ScheduleEvery.Day or ScheduleEvery.Weekdays or ScheduleEvery.Week or ScheduleEvery.Month when Time(s.At) is null => $"{s.At} isn't a time: as 08:00.",
            ScheduleEvery.Month when s.DayOfMonth is < 1 or > 31 => "The day of the month is 1 to 31.",
            ScheduleEvery.Cron => CronSchedule.TryParse(s.Cron, out _, out var why) ? null : why,
            _ => null
        };
    }

    /// <summary>The first time after <paramref name="afterUtc"/> it fires (UTC); null when it can't run, or never does.</summary>
    public static DateTime? Next(ScheduleSettings s, DateTime afterUtc)
    {
        if (Problem(s) is not null || Zone(s) is not { } zone)
            return null;
        var (days, minutes) = Pattern(s);
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(afterUtc, DateTimeKind.Utc), zone);
        var startMinute = local.Hour * 60 + local.Minute;
        for (var d = 0; d < MaxDays; d++)
        {
            var day = DateOnly.FromDateTime(local).AddDays(d);
            if (!days(day))
                continue;
            foreach (var minute in minutes)
            {
                if (d == 0 && minute <= startMinute)
                    continue;
                var at = day.ToDateTime(new TimeOnly(minute / 60, minute % 60));
                // A time the clock skips (summer time starting) doesn't happen; one it repeats fires the first time.
                if (zone.IsInvalidTime(at))
                    continue;
                var utc = TimeZoneInfo.ConvertTimeToUtc(at, zone);
                if (utc > afterUtc)
                    return utc;
            }
        }
        return null;
    }

    /// <summary>How the schedule reads: "Every day at 08:00 (UTC)".</summary>
    public static string Describe(ScheduleSettings s)
    {
        var zone = string.IsNullOrWhiteSpace(s.TimeZone) ? "UTC" : s.TimeZone.Trim();
        return s.Every switch
        {
            ScheduleEvery.Minutes => s.Interval == 1 ? "Every minute" : $"Every {s.Interval} minutes",
            ScheduleEvery.Hours => s.Interval == 1 ? "Every hour" : $"Every {s.Interval} hours",
            ScheduleEvery.Day => $"Every day at {s.At} ({zone})",
            ScheduleEvery.Weekdays => $"Weekdays at {s.At} ({zone})",
            ScheduleEvery.Week => $"Every {s.Day} at {s.At} ({zone})",
            ScheduleEvery.Month => $"Monthly on day {s.DayOfMonth} at {s.At} ({zone})",
            _ => $"Cron {s.Cron?.Trim()} ({zone})"
        };
    }

    private static TimeZoneInfo? Zone(ScheduleSettings s)
    {
        if (string.IsNullOrWhiteSpace(s.TimeZone) || s.TimeZone.Trim().Equals("UTC", StringComparison.OrdinalIgnoreCase))
            return TimeZoneInfo.Utc;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(s.TimeZone.Trim());
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null;
        }
    }

    private static int? Time(string? text)
        => TimeOnly.TryParseExact(text?.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t.Hour * 60 + t.Minute : null;

    // The days it runs on, and the minutes of those days, in order.
    private static (Func<DateOnly, bool> Days, int[] Minutes) Pattern(ScheduleSettings s)
    {
        var at = Time(s.At) ?? 0;
        return s.Every switch
        {
            ScheduleEvery.Minutes => (_ => true, [.. Enumerable.Range(0, 1440).Where(m => m % s.Interval == 0)]),
            ScheduleEvery.Hours => (_ => true, [.. Enumerable.Range(0, 24).Where(h => h % s.Interval == 0).Select(h => h * 60)]),
            ScheduleEvery.Day => (_ => true, [at]),
            ScheduleEvery.Weekdays => (d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday), [at]),
            ScheduleEvery.Week => (d => d.DayOfWeek == s.Day, [at]),
            ScheduleEvery.Month => (d => d.Day == Math.Min(s.DayOfMonth, DateTime.DaysInMonth(d.Year, d.Month)), [at]),
            _ => CronSchedule.TryParse(s.Cron, out var cron, out _) ? (cron!.Matches, cron.Minutes) : (_ => false, [])
        };
    }
}

/// <summary>A five-field cron expression: minute, hour, day of the month, month, day of the week.</summary>
public sealed class CronSchedule
{
    private readonly HashSet<int> _days, _months, _weekdays;
    private readonly bool _anyDay, _anyWeekday;

    private CronSchedule(int[] minutes, HashSet<int> days, bool anyDay, HashSet<int> months, HashSet<int> weekdays, bool anyWeekday)
    {
        Minutes = minutes;
        _days = days;
        _anyDay = anyDay;
        _months = months;
        _weekdays = weekdays;
        _anyWeekday = anyWeekday;
    }

    /// <summary>The minutes of the day it fires at, in order.</summary>
    public int[] Minutes { get; }

    /// <summary>Whether it fires on a day. As cron has it, with both days restricted either one does.</summary>
    public bool Matches(DateOnly day)
    {
        if (!_months.Contains(day.Month))
            return false;
        var byDay = _days.Contains(day.Day);
        var byWeekday = _weekdays.Contains((int)day.DayOfWeek);
        return _anyDay && _anyWeekday ? true : _anyDay ? byWeekday : _anyWeekday ? byDay : byDay || byWeekday;
    }

    /// <summary>Reads an expression; false with why when it isn't one.</summary>
    public static bool TryParse(string? text, out CronSchedule? cron, out string? why)
    {
        cron = null;
        var fields = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (fields.Length != 5)
        {
            why = "A cron expression has five fields: minute, hour, day of the month, month, day of the week.";
            return false;
        }
        string[] names = ["minute", "hour", "day of the month", "month", "day of the week"];
        (int Min, int Max)[] ranges = [(0, 59), (0, 23), (1, 31), (1, 12), (0, 7)];
        var sets = new HashSet<int>[5];
        for (var i = 0; i < 5; i++)
        {
            if (Field(fields[i], ranges[i].Min, ranges[i].Max) is not { } set)
            {
                why = $"The {names[i]} ({fields[i]}) isn't one: numbers {ranges[i].Min}–{ranges[i].Max}, *, lists (1,15), ranges (1-5) and steps (*/10).";
                return false;
            }
            sets[i] = set;
        }
        // 7 is Sunday too.
        if (sets[4].Remove(7))
            sets[4].Add(0);
        cron = new CronSchedule([.. sets[1].Order().SelectMany(h => sets[0].Order().Select(m => h * 60 + m))],
            sets[2], fields[2] == "*", sets[3], sets[4], fields[4] == "*");
        why = null;
        return true;
    }

    private static HashSet<int>? Field(string field, int min, int max)
    {
        var set = new HashSet<int>();
        foreach (var part in field.Split(','))
        {
            var step = 1;
            var range = part;
            if (part.Split('/') is [var r, var s])
            {
                if (!int.TryParse(s, out step) || step < 1)
                    return null;
                range = r;
            }
            int from, to;
            if (range == "*")
                (from, to) = (min, max);
            else if (range.Split('-') is [var a, var b] && int.TryParse(a, out from) && int.TryParse(b, out to)) { }
            else if (int.TryParse(range, out from))
                to = part.Contains('/') ? max : from;
            else
                return null;
            if (from < min || to > max || from > to)
                return null;
            for (var v = from; v <= to; v += step)
                set.Add(v);
        }
        return set;
    }
}
