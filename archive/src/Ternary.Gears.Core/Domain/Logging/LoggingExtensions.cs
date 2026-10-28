using Microsoft.Extensions.Logging;
using Spectre.Console;
using Spectre.Console.Rendering;
using Ternary.Gears.Models;
using Ternary.Logging.Core;

namespace Ternary.Gears.Worker;

public static class LoggingExtensions
{

    public static void LogWorkBatch(this ILogger logger, WorkBatch batch, string? message = null)
    {
        //Styles
        var value = new Style(Color.Blue);
        var status = RenderHelper.GetStyleForProcessStatus(batch.Status);

        var grid = new Grid();
        grid.AddColumn(new GridColumn { Alignment = Justify.Right });
        grid.AddColumn(new GridColumn());
        grid.AddRow(
            new Text($"Work Batch:", new Style(Color.Blue, decoration: Decoration.Bold)),
            new Text($"{batch.Step} ({batch.Id})", value));
        grid.AddRow(new Text("Status:"), new ProcessStatusPill("", batch.Status));
        if (message != null)
            grid.AddRow("Message:", message);


        if (batch.Status <= 0)
        {
            grid.AddRow(
                new Text("Work Items:"),
                new Text($"{batch.Items.Count}"));
        }
        else
        {
            grid.AddRow("Stats:", $"Duration {batch.Duration} minutes");
            var completed = new BreakdownChartItem("Completed",
                batch.Items.Where(i => i.Status == ProcessStatus.Completed).Count(),
                Color.Green);
            var failed = new BreakdownChartItem("Failed",
                batch.Items.Where(i => i.Status == ProcessStatus.Error).Count(),
                Color.Red);
            var cancelled = new BreakdownChartItem("Cancelled",
                batch.Items.Where(i => i.Status == ProcessStatus.Cancelled).Count(),
                Color.Yellow);
            var skipped = new BreakdownChartItem("Skipped",
                batch.Items.Where(i => i.Status == ProcessStatus.Skipped).Count(),
                Color.Magenta);
            grid.AddRow(
                new Text("Work Items:"),
                new BreakdownChart()
                    .Width(40)
                    .AddItem(completed)
                    .AddItem(failed)
                    .AddItem(skipped)
                    .AddItem(cancelled));     
            if (batch.ExceptionMessage != null)
                grid.AddRow("Exception:", batch.ExceptionMessage);
            if (batch.ExceptionStack != null)
                grid.AddRow("Stack:", batch.ExceptionStack);
        }
        grid.AddRow(new Text("Correlation Id:"), new Text(batch.CorrelationId.ToString(), Color.Gray));
        logger.Log(LogLevel.Information, [grid]);
    }
}

public static class RenderHelper
{
    public static Style GetStyleForLevel(LogLevel level) => level switch
    {
        LogLevel.Information => new Style(Color.White, Color.Blue, Decoration.Bold),
        LogLevel.Trace => new Style(Color.White, Color.LightSlateGrey, Decoration.Bold),
        LogLevel.Debug => new Style(Color.White, Color.DarkCyan, Decoration.Bold),
        LogLevel.Error => new Style(Color.White, Color.Red, Decoration.Bold),
        LogLevel.Warning => new Style(Color.White, Color.Orange1, Decoration.Bold),
        LogLevel.Critical => new Style(Color.White, Color.Magenta, Decoration.Bold),
        _ => new Style(Color.White, Color.Grey, Decoration.Bold),
    };
    public static string GetTextForLevel(LogLevel level) => level switch
    {
        LogLevel.Information => "Information",
        LogLevel.Trace => "   Trace   ",
        LogLevel.Debug => "   Debug   ",
        LogLevel.Error => "   Error   ",
        LogLevel.Warning => "  Warning  ",
        LogLevel.Critical => " Critical! ",
        _ => " Migrator  "
    };

    public static Style GetStyleForTaskStatus(TaskStatus status) => status switch
    {
        TaskStatus.RanToCompletion => new Style(Color.White, Color.Green, Decoration.Bold),
        TaskStatus.Canceled => new Style(Color.Black, Color.Orange1, Decoration.Bold),
        TaskStatus.Faulted => new Style(Color.Gray, Color.Red, Decoration.Bold),
        _ => new Style(Color.White, Color.Grey, Decoration.Bold),
    };
    //public static Style GetStyleForTestStatus(TestStatus status) => status switch
    //{
    //    TestStatus.Pass => new Style(Color.White, Color.Green, Decoration.Bold),
    //    TestStatus.Fail => new Style(Color.White, Color.Red, Decoration.Bold),
    //    _ => new Style(Color.White, Color.Grey, Decoration.Bold),
    //};
    public static Style GetStyleForProcessStatus(ProcessStatus status) => status switch
    {
        ProcessStatus.NotStarted => new Style(Color.White, Color.Gray, Decoration.Bold),
        ProcessStatus.Delay => new Style(Color.White, Color.DarkSlateGray1, Decoration.Bold),
        ProcessStatus.Incomplete => new Style(Color.White, Color.Orange1, Decoration.Bold),
        ProcessStatus.Cancelled => new Style(Color.White, Color.Orange3, Decoration.Bold),
        ProcessStatus.Error => new Style(Color.White, Color.Red, Decoration.Bold),
        ProcessStatus.Skipped => new Style(Color.White, Color.Yellow1, Decoration.Bold),
        ProcessStatus.Completed => new Style(Color.White, Color.Green, Decoration.Bold),
        _ => new Style(Color.Grey, Color.Black, Decoration.Bold),
    };
}

public sealed class ProcessStatusPill : IRenderable
{
    private readonly string _text;
    private readonly ProcessStatus _status;
    private readonly Style _style;
    /// <summary>
    /// Creates a new pill with the specified text and type.
    /// </summary>
    /// <param name="text">The text to display inside the pill.</param>
    /// <param name="type">The pill type which determines its color scheme.</param>
    public ProcessStatusPill(string text, ProcessStatus status)
    {
        _status = status;
        _text = text;
        _style = RenderHelper.GetStyleForProcessStatus(status);
    }


    /// <summary>
    /// Measures the pill's width in console cells.
    /// </summary>
    public Measurement Measure(RenderOptions options, int maxWidth)
    {
        // Width = text + 2 padding spaces + 2 cap characters
        var width = _text.Length + _status.ToString().Length + 3;
        return new Measurement(width, width);
    }

    /// <summary>
    /// Renders the pill as a sequence of styled segments.
    /// </summary>
    public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        // Use rounded half-circles if Unicode is supported, otherwise spaces
        const string LeftCap = "\uE0B6";
        const string RightCap = "\uE0B4";

        var inverseStyle = new Style(_style.Background);

        if (options.Capabilities.Unicode)
        {
            yield return new Segment(LeftCap, inverseStyle);
            yield return new Segment($"{_status.ToString()}", _style);
            yield return new Segment(RightCap, inverseStyle);
        }
        else
        {
            yield return new Segment($" {_status.ToString()} ", _style);
        }
        yield return new Segment($" {_text}", new Style(Color.White));
    }
}

public sealed class TaskStatusPill : IRenderable
{
    private readonly string _text;
    private readonly TaskStatus _status;
    private readonly Style _style;
    /// <summary>
    /// Creates a new pill with the specified text and type.
    /// </summary>
    /// <param name="text">The text to display inside the pill.</param>
    /// <param name="type">The pill type which determines its color scheme.</param>
    public TaskStatusPill(string text, TaskStatus status)
    {
        _status = status;
        _text = text;
        _style = RenderHelper.GetStyleForTaskStatus(status);
    }


    /// <summary>
    /// Measures the pill's width in console cells.
    /// </summary>
    public Measurement Measure(RenderOptions options, int maxWidth)
    {
        // Width = text + 2 padding spaces + 2 cap characters
        var width = _text.Length + _status.ToString().Length + 3;
        return new Measurement(width, width);
    }

    /// <summary>
    /// Renders the pill as a sequence of styled segments.
    /// </summary>
    public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        // Use rounded half-circles if Unicode is supported, otherwise spaces
        const string LeftCap = "\uE0B6";
        const string RightCap = "\uE0B4";

        var inverseStyle = new Style(_style.Background);

        if (options.Capabilities.Unicode)
        {
            yield return new Segment(LeftCap, inverseStyle);
            yield return new Segment($"{_status.ToString()}", _style);
            yield return new Segment(RightCap, inverseStyle);
        }
        else
        {
            yield return new Segment($" {_status.ToString()} ", _style);
        }
        yield return new Segment($" {_text}", new Style(Color.White));
    }
}
//public sealed class TestStatusPill : IRenderable
//{
//    private readonly string _text;
//    private readonly TestStatus _status;
//    private readonly Style _style;
//    /// <summary>
//    /// Creates a new pill with the specified text and type.
//    /// </summary>
//    /// <param name="text">The text to display inside the pill.</param>
//    /// <param name="type">The pill type which determines its color scheme.</param>
//    public TestStatusPill(string text, TestStatus status)
//    {
//        _status = status;
//        _text = text;
//        _style = RenderHelper.GetStyleForTestStatus(status);
//    }


//    /// <summary>
//    /// Measures the pill's width in console cells.
//    /// </summary>
//    public Measurement Measure(RenderOptions options, int maxWidth)
//    {
//        // Width = text + 2 padding spaces + 2 cap characters
//        var width = _text.Length + _status.ToString().Length + 3;
//        return new Measurement(width, width);
//    }

//    /// <summary>
//    /// Renders the pill as a sequence of styled segments.
//    /// </summary>
//    public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
//    {
//        // Use rounded half-circles if Unicode is supported, otherwise spaces
//        const string LeftCap = "\uE0B6";
//        const string RightCap = "\uE0B4";

//        var inverseStyle = new Style(_style.Background);

//        if (options.Capabilities.Unicode)
//        {
//            yield return new Segment(LeftCap, inverseStyle);
//            yield return new Segment($"{_status.ToString()}", _style);
//            yield return new Segment(RightCap, inverseStyle);
//        }
//        else
//        {
//            yield return new Segment($" {_status.ToString()} ", _style);
//        }
//        yield return new Segment($" {_text}", new Style(Color.White));
//    }
//}

public sealed class LogPill : IRenderable
{
    public static LogPill New(string text, LogLevel level = LogLevel.Information) => new LogPill(text, level);
    private readonly string _text;
    private readonly LogLevel _level;
    private readonly Style _style;

    /// <summary>
    /// Creates a new pill with the specified text and type.
    /// </summary>
    /// <param name="text">The text to display inside the pill.</param>
    /// <param name="type">The pill type which determines its color scheme.</param>
    public LogPill(string text, LogLevel level)
    {
        _level = level;
        _text = text;
        _style = RenderHelper.GetStyleForLevel(level);
    }

    /// <summary>
    /// Measures the pill's width in console cells.
    /// </summary>
    public Measurement Measure(RenderOptions options, int maxWidth)
    {
        // Width = text + 2 padding spaces + 2 cap characters
        var width = _text.Length + RenderHelper.GetTextForLevel(_level).Length + 3;
        return new Measurement(width, width);
    }

    /// <summary>
    /// Renders the pill as a sequence of styled segments.
    /// </summary>
    public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        // Use rounded half-circles if Unicode is supported, otherwise spaces
        const string LeftCap = "\uE0B6";
        const string RightCap = "\uE0B4";

        var inverseStyle = new Style(_style.Background);

        if (options.Capabilities.Unicode)
        {
            yield return new Segment(LeftCap, inverseStyle);
            yield return new Segment($"{RenderHelper.GetTextForLevel(_level)}", _style);
            yield return new Segment(RightCap, inverseStyle);
        }
        else
        {
            yield return new Segment($" {_level.ToString()} ", _style);
        }
        yield return new Segment($" {_text}", new Style(Color.White));
    }
}