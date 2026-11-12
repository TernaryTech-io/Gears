using Ternary.Data.Types;
using Ternary.Gears.Converters;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Core.Tests;

public class ConverterSettingsTests
{
    private static ConverterDefinition Money() => new()
    {
        Name = "EU Money", Output = PropertyType.Decimal, Culture = "de-DE",
        Replace = [new() { Find = "€" }, new() { Find = "EUR", With = "" }],
        NumberStyles = ["AllowThousands", "AllowDecimalPoint", "AllowLeadingSign", "AllowLeadingWhite", "AllowTrailingWhite"]
    };

    private static ConverterDefinition Stamp() => new()
    {
        Name = "Long stamp", Output = PropertyType.DateTime, DateStyles = ["AssumeUniversal"],
        DateFormats = ["dd.MM.yyyy HH:mm"], DatePattern = "yyyy-MM-dd HH:mm:ss.fffffff"
    };

    private static ConverterDefinition Names() => new() { Name = "Names", Output = PropertyType.String, Extract = @"^(?<value>[^,]+)", Casing = CasingOption.TitleCase };

    [Fact]
    public void Good_converters_have_no_issues()
        => Assert.Empty(ConverterSettings.Validate(new ConvertersFile { Converters = [Money(), Stamp(), Names()] }));

    [Fact]
    public void Each_setting_is_checked_against_its_output()
    {
        var wrong = new ConvertersFile
        {
            Converters =
            [
                new() { Name = "", Output = PropertyType.Int },
                new() { Name = "Twice", Culture = "xx-NOPE" },
                new() { Name = "twice", Output = PropertyType.String, NumberStyles = ["AllowThousands"], DateStyles = ["AssumeLocal"] },
                new() { Name = "Bad flags", Output = PropertyType.Int, NumberStyles = ["Any", "Sideways"] },
                new() { Name = "Bad text", Output = PropertyType.Int, Extract = "(", Casing = CasingOption.UpperCase },
                new() { Name = "Bad regex", Output = PropertyType.String, Extract = "(unclosed" },
                new() { Name = "Empty find", Output = PropertyType.String, Replace = [new() { Find = "" }] }
            ]
        };
        var issues = ConverterSettings.Validate(wrong);
        Assert.Contains(issues, i => i.Path == "converters[0].name");
        Assert.Contains(issues, i => i.Path == "converters[1].culture");
        Assert.Contains(issues, i => i.Path == "converters[2].name" && i.Message.Contains("another", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Path == "converters[2].numberStyles");
        Assert.Contains(issues, i => i.Path == "converters[2].dateStyles");
        // Composite styles (Any) aren't single flags: the Studio expands them.
        Assert.Equal(2, issues.Count(i => i.Path == "converters[3].numberStyles"));
        Assert.Contains(issues, i => i.Path == "converters[4].extract" && i.Message.Contains("text", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Path == "converters[4].casing");
        Assert.Contains(issues, i => i.Path == "converters[5].extract" && i.Message.Contains("regular expression", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Path == "converters[6].replace[0].find");
    }

    [Fact]
    public void Saving_drops_settings_the_output_does_not_use()
    {
        var mixed = Money();
        mixed.Name = "  Spaced  ";
        mixed.DateFormats = ["yyyy"];
        mixed.Casing = CasingOption.UpperCase;
        mixed.Description = "   ";
        var saved = ConverterSettings.Normalize(new ConvertersFile { Converters = [mixed] }).Converters.Single();
        Assert.Equal("Spaced", saved.Name);
        Assert.Empty(saved.DateFormats);
        Assert.Null(saved.Casing);
        Assert.Null(saved.Description);
        Assert.Equal(5, saved.NumberStyles.Count);
        // The caller's lists aren't shared.
        Assert.NotSame(mixed.Replace, saved.Replace);
    }

    [Fact]
    public void The_file_round_trips_and_says_what_changed()
    {
        var root = Directory.CreateTempSubdirectory("gears-converters").FullName;
        try
        {
            var first = new ConvertersFile { Converters = [Money(), Stamp()] };
            ConverterSettings.Write(root, first);
            var read = ConverterSettings.Read(root);
            Assert.Equal(["EU Money", "Long stamp"], read.Converters.Select(c => c.Name));
            Assert.Equal(PropertyType.Decimal, read.Converters[0].Output);
            Assert.Null(read.Converters[0].Replace[0].With);
            Assert.Equal("", read.Converters[0].Replace[1].With);
            Assert.Contains("\"output\": \"Decimal\"", File.ReadAllText(Path.Combine(root, ConverterSettings.Path)), StringComparison.Ordinal);

            var changed = Stamp();
            changed.DateFormats = ["yyyyMMdd"];
            Assert.Equal(["Added Names", "Removed EU Money", "Changed Long stamp"],
                ConverterSettings.Describe(read, new ConvertersFile { Converters = [changed, Names()] }));
            Assert.Equal(["Reordered"], ConverterSettings.Describe(read, new ConvertersFile { Converters = [Stamp(), Money()] }));
            Assert.Empty(ConverterSettings.Describe(read, ConverterSettings.Read(root)));

            // None left: the file goes.
            ConverterSettings.Write(root, new ConvertersFile());
            Assert.False(File.Exists(Path.Combine(root, ConverterSettings.Path)));
            Assert.Empty(ConverterSettings.Read(root).Converters);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Options_list_single_flags_and_known_cultures()
    {
        Assert.Contains("AllowThousands", ConverterSettings.NumberStyleFlags);
        Assert.DoesNotContain("Any", ConverterSettings.NumberStyleFlags);
        Assert.Contains("AdjustToUniversal", ConverterSettings.DateStyleFlags);
        Assert.Contains(ConverterSettings.Cultures(), c => c.Name == "de-DE");
        Assert.NotNull(ConverterSettings.CultureOf("en-US"));
        Assert.Null(ConverterSettings.CultureOf("xx-NOPE"));
    }
}
