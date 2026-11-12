using Ternary.Data.Types;
using Ternary.Gears.Converters;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Core.Tests;

public class ConverterRunnerTests
{
    private static ConverterResult Run(ConverterDefinition c, object? value)
    {
        if (c.Name.Length == 0)
            c.Name = "Test";
        Assert.Empty(ConverterSettings.Validate(new ConvertersFile { Converters = [c] }));
        return new ConverterRunner(c).Run(value);
    }

    [Fact]
    public void Characters_are_removed_and_replaced_in_order_then_trimmed()
    {
        var result = Run(new() { Output = PropertyType.String, Replace = [new() { Find = "#" }, new() { Find = "_", With = " " }] }, "  #ada_lovelace#  ");
        Assert.True(result.Success);
        Assert.Equal("ada lovelace", result.Value);
        Assert.Equal(["Came in", "Removed '#'", "Replaced '_' with ' '", "Trimmed"], result.Steps.Select(s => s.Step));
    }

    [Fact]
    public void Empty_values_succeed_as_nothing()
    {
        var c = new ConverterDefinition { Output = PropertyType.Decimal, Replace = [new() { Find = "n/a" }] };
        Assert.Null(Run(c, "n/a").Value);
        Assert.True(Run(c, "  ").Success);
        Assert.True(Run(c, null).Success);
    }

    [Theory]
    [InlineData("de-DE", "1.234,50 €", 1234.50)]
    [InlineData("en-US", "$1,234.50", 1234.50)]
    [InlineData("fr-FR", "1 234,50 €", 1234.50)]
    [InlineData("de-CH", "1’234.50", 1234.50)]
    [InlineData("", "(1,234.50)", -1234.50)]
    public void Numbers_are_read_in_their_culture(string culture, string text, double expected)
    {
        var c = new ConverterDefinition { Output = PropertyType.Decimal, Culture = culture, NumberStyles = ["AllowLeadingWhite", "AllowTrailingWhite", "AllowLeadingSign", "AllowDecimalPoint", "AllowThousands", "AllowCurrencySymbol", "AllowParentheses"] };
        var result = Run(c, text);
        Assert.True(result.Success, result.Problem);
        Assert.Equal((decimal)expected, result.Value);
    }

    [Fact]
    public void Number_styles_decide_what_is_allowed()
    {
        // Without a currency symbol allowed, the euro sign fails, and says why.
        var strict = new ConverterDefinition { Output = PropertyType.Decimal, Culture = "de-DE", NumberStyles = ["AllowDecimalPoint", "AllowThousands"] };
        var failed = Run(strict, "1.234,50 €");
        Assert.False(failed.Success);
        Assert.Contains("de-DE", failed.Problem, StringComparison.Ordinal);
        // The defaults are .NET's own for the type: an Int doesn't take a decimal point.
        Assert.False(Run(new() { Output = PropertyType.Int }, "12.5").Success);
        Assert.Equal(-42, Run(new() { Output = PropertyType.Int }, " -42 ").Value);
        Assert.Equal(255L, Run(new() { Output = PropertyType.Long, NumberStyles = ["AllowHexSpecifier"] }, "FF").Value);
        Assert.Equal(1.5e3, Run(new() { Output = PropertyType.Double }, "1.5e3").Value);
    }

    [Fact]
    public void Exact_formats_are_tried_in_order_and_styles_apply()
    {
        var c = new ConverterDefinition { Output = PropertyType.DateTime, DateFormats = ["dd.MM.yyyy HH:mm", "yyyyMMdd"], DateStyles = ["AssumeUniversal", "AdjustToUniversal"] };
        var first = Run(c, "31.12.2026 23:59");
        Assert.Equal(new DateTime(2026, 12, 31, 23, 59, 0, DateTimeKind.Utc), first.Value);
        Assert.Equal(DateTimeKind.Utc, ((DateTime)first.Value!).Kind);
        Assert.Equal(new DateTime(2026, 12, 31), Run(c, "20261231").Value);
        // With formats given, nothing else is tried.
        var other = Run(c, "2026-12-31");
        Assert.False(other.Success);
        Assert.Contains("exact formats", other.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Values_with_a_zone_are_kept_in_utc_whatever_the_server_zone()
    {
        // Assume universal alone: .NET would give the server's local time; the engine keeps UTC.
        var universal = new ConverterDefinition { Output = PropertyType.DateTime, DateFormats = ["dd.MM.yyyy HH:mm"], DateStyles = ["AssumeUniversal"] };
        var read = (DateTime)Run(universal, "31.12.2026 23:59").Value!;
        Assert.Equal((DateTimeKind.Utc, new DateTime(2026, 12, 31, 23, 59, 0)), (read.Kind, new DateTime(read.Ticks)));
        // So does the date pattern.
        var pattern = (DateTime)Run(new() { Output = PropertyType.DateTime, DatePattern = "dd.MM.yyyy hh:mm", DateStyles = ["AssumeUniversal"] }, "31.12.2026 23:59").Value!;
        Assert.Equal(read, pattern);
        Assert.Equal(DateTimeKind.Utc, pattern.Kind);
        // A value written with its offset becomes UTC.
        var offset = (DateTime)Run(new() { Output = PropertyType.DateTime }, "2026-12-31T23:59:00+02:00").Value!;
        Assert.Equal((DateTimeKind.Utc, new DateTime(2026, 12, 31, 21, 59, 0)), (offset.Kind, new DateTime(offset.Ticks)));
        // Without a zone, it's kept as written.
        Assert.Equal(DateTimeKind.Unspecified, ((DateTime)Run(new() { Output = PropertyType.DateTime, DateFormats = ["dd.MM.yyyy HH:mm"] }, "31.12.2026 23:59").Value!).Kind);
    }

    [Fact]
    public void Dates_without_formats_are_read_as_the_culture_writes_them()
    {
        Assert.Equal(new DateOnly(2026, 3, 4), Run(new() { Output = PropertyType.Date, Culture = "de-DE" }, "4.3.2026").Value);
        Assert.Equal(new DateOnly(2026, 4, 3), Run(new() { Output = PropertyType.Date, Culture = "en-US" }, "4/3/2026").Value);
        Assert.Equal(new TimeOnly(23, 59), Run(new() { Output = PropertyType.Time }, "23:59").Value);
    }

    [Fact]
    public void The_date_pattern_reads_what_dotnet_does_not()
    {
        // Nine fractional digits: more than a DateTime holds, so .NET's exact formats can't read them.
        var precise = new ConverterDefinition { Output = PropertyType.DateTime, DatePattern = "yyyy-MM-dd HH:mm:ss.fffffffff" };
        var result = Run(precise, "2026-12-31 23:59:58.123456789");
        Assert.True(result.Success, result.Problem);
        Assert.Equal(new DateTime(2026, 12, 31, 23, 59, 58).AddTicks(1234567), result.Value);
        Assert.Equal("Read with the date pattern yyyy-MM-dd HH:mm:ss.fffffffff", result.Steps[^1].Step);
        // A short fraction too.
        Assert.Equal(new DateTime(2026, 12, 31, 23, 59, 58, 500), Run(precise, "2026-12-31 23:59:58.5").Value);

        // Words around the date, a 12-hour clock, and month names.
        Assert.Equal(new DateTime(2026, 12, 31, 23, 59, 0), Run(new() { Output = PropertyType.DateTime, DatePattern = "M/d/yyyy h:mm tt" }, "Delivered 12/31/2026 11:59 pm sharp").Value);
        Assert.Equal(new DateTime(2026, 12, 31, 0, 5, 0), Run(new() { Output = PropertyType.DateTime, DatePattern = "M/d/yyyy h:mm tt" }, "12/31/2026 12:05 am").Value);
        Assert.Equal(new DateOnly(2026, 12, 31), Run(new() { Output = PropertyType.Date, DatePattern = "d MMM yyyy" }, "31 Dec 2026").Value);
        Assert.Equal(new DateOnly(2026, 12, 31), Run(new() { Output = PropertyType.Date, DatePattern = "yyyyMMdd" }, "ref 20261231").Value);
        Assert.Equal(new DateOnly(2026, 12, 31), Run(new() { Output = PropertyType.Date, DatePattern = "dd/MM/yy" }, "31/12/26").Value);

        // A match that isn't a real date fails and says so; no match falls through to "doesn't fit".
        var notReal = Run(new() { Output = PropertyType.Date, DatePattern = "yyyy-MM-dd" }, "2026-02-30");
        Assert.False(notReal.Success);
        Assert.Contains("isn't a real date", notReal.Problem, StringComparison.Ordinal);
        Assert.Contains("doesn't fit", Run(new() { Output = PropertyType.Date, DatePattern = "yyyy-MM-dd" }, "soon").Problem, StringComparison.Ordinal);
        // Exact formats come first; the pattern after.
        var both = new ConverterDefinition { Output = PropertyType.Date, DateFormats = ["dd.MM.yyyy"], DatePattern = "yyyy-MM-dd" };
        Assert.Equal(new DateOnly(2026, 12, 31), Run(both, "31.12.2026").Value);
        Assert.Equal(new DateOnly(2026, 12, 31), Run(both, "on 2026-12-31").Value);
    }

    [Fact]
    public void Text_is_extracted_and_cased()
    {
        var c = new ConverterDefinition { Output = PropertyType.String, Extract = "^(?<value>[^,]+)", Casing = CasingOption.TitleCase };
        Assert.Equal("Lovelace", Run(c, "LOVELACE, Ada").Value);
        Assert.Equal("Ada", Run(new() { Output = PropertyType.String, Extract = @"Name: (\w+)" }, "Name: Ada").Value);
        Assert.Equal("Ada-1815", Run(new() { Output = PropertyType.String, Extract = @"\w+-\d+" }, "id Ada-1815 (x)").Value);
        var missed = Run(new() { Output = PropertyType.String, Extract = @"\d+" }, "none");
        Assert.False(missed.Success);
        Assert.Contains("extract pattern", missed.Problem, StringComparison.Ordinal);
        Assert.Equal("ADA_LOVELACE", Run(new() { Output = PropertyType.String, Casing = CasingOption.MacroCase }, "Ada Lovelace").Value);
    }

    [Fact]
    public void Booleans_and_guids_are_read()
    {
        var yes = new ConverterDefinition { Output = PropertyType.Bool };
        Assert.Equal(true, Run(yes, "Yes").Value);
        Assert.Equal(false, Run(yes, "0").Value);
        Assert.False(Run(yes, "maybe").Success);
        var id = Guid.NewGuid();
        Assert.Equal(id, Run(new() { Output = PropertyType.Guid }, $"{{{id}}}").Value);
    }

    [Fact]
    public void Typed_values_are_taken_as_they_come()
    {
        // A workbook gives numbers and dates already typed.
        Assert.Equal(12.5m, Run(new() { Output = PropertyType.Decimal }, 12.5d).Value);
        Assert.Equal(12, Run(new() { Output = PropertyType.Int }, 12d).Value);
        Assert.Equal(new DateOnly(2026, 12, 31), Run(new() { Output = PropertyType.Date }, new DateTime(2026, 12, 31, 8, 0, 0)).Value);
        // A number with a fraction isn't a whole number: it's read as text, and fails as one.
        Assert.False(Run(new() { Output = PropertyType.Int }, 12.5d).Success);
        Assert.Equal("12.5", Run(new() { Output = PropertyType.String }, 12.5d).Value);
    }

    [Fact]
    public void Values_are_shown_the_same_in_every_culture()
    {
        Assert.Equal("1234.5", Run(new() { Output = PropertyType.Decimal, Culture = "de-DE" }, "1234,5").Shown);
        Assert.Equal("2026-12-31", Run(new() { Output = PropertyType.Date, DateFormats = ["dd.MM.yyyy"] }, "31.12.2026").Shown);
        Assert.Equal("2026-12-31T23:59:00.0000000Z",
            Run(new() { Output = PropertyType.DateTime, DateFormats = ["dd.MM.yyyy HH:mm"], DateStyles = ["AssumeUniversal", "AdjustToUniversal"] }, "31.12.2026 23:59").Shown);
    }

    [Fact]
    public void Settings_dotnet_refuses_are_caught_when_saved()
    {
        var issues = ConverterSettings.Validate(new ConvertersFile
        {
            Converters =
            [
                new() { Name = "Hex decimal", Output = PropertyType.Decimal, NumberStyles = ["AllowHexSpecifier"] },
                new() { Name = "Hex with point", Output = PropertyType.Int, NumberStyles = ["AllowHexSpecifier", "AllowDecimalPoint"] },
                new() { Name = "Both zones", Output = PropertyType.DateTime, DateStyles = ["AssumeLocal", "AssumeUniversal"] },
                new() { Name = "Unknown letter", Output = PropertyType.Date, DatePattern = "yyyy-MM-dd Q" },
                new() { Name = "No parts", Output = PropertyType.Date, DatePattern = "--" }
            ]
        });
        Assert.Contains(issues, i => i.Path == "converters[0].numberStyles" && i.Message.Contains("whole numbers", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Path == "converters[1].numberStyles" && i.Message.Contains("white space", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Path == "converters[2].dateStyles");
        Assert.Contains(issues, i => i.Path == "converters[3].datePattern" && i.Message.Contains("'Q'", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Path == "converters[4].datePattern");
    }
}
