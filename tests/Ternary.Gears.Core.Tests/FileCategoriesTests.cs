using Ternary.Gears.Files;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Core.Tests;

/// <summary>File-Storage-Plan S6b step 2: File Categories (<c>.gears/file-categories.json</c>).</summary>
public class FileCategoriesTests
{
    private static FileCategoriesFile File() => new()
    {
        Categories =
        {
            new() { Name = "Legal", Description = "Contracts", FileTypes = ["Contract"] },
            new() { Name = "HR", FileTypes = ["Review", "Timesheet"] }
        }
    };

    [Fact]
    public void A_file_type_is_in_one_category_and_the_system_types_in_reserved_ones()
    {
        var file = File();
        Assert.Equal("Legal", FileCategories.CategoryOf(file, "Contract"));
        Assert.Equal("HR", FileCategories.CategoryOf(file, "Timesheet"));
        Assert.Null(FileCategories.CategoryOf(file, "Invoice"));
        Assert.Equal(FileCategories.Unclassified, FileCategories.CategoryOf(file, null));
        Assert.Equal(FileCategories.Unclassified, FileCategories.CategoryOf(file, "unclassified"));
        Assert.Equal(FileCategories.DataSources, FileCategories.CategoryOf(file, FileCategories.DataSourceFile));
        Assert.True(FileCategories.IsReserved("data sources"));
        Assert.True(FileCategories.IsSystemType("datasourcefile"));
        Assert.False(FileCategories.IsSystemType("Contract"));
    }

    [Fact]
    public void Names_are_checked_and_unique()
    {
        Assert.Empty(FileCategories.Validate(File()));
        var wrong = FileCategories.Validate(new FileCategoriesFile
        {
            Categories = { new() { Name = "Le,gal" }, new() { Name = "Unclassified" }, new() { Name = "HR" }, new() { Name = "hr" }, new() { Name = "" } }
        });
        Assert.Equal(["categories[0].name", "categories[1].name", "categories[3].name", "categories[4].name"], wrong.Select(i => i.Path));
        Assert.Contains("reserved", wrong[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_models_say_which_file_types_each_holds()
    {
        var document = new ModelDocument
        {
            Models =
            [
                new RecordModel { Name = "Lease", OriginalName = "Contract", FileType = true, FileCategory = "legal" },
                new RecordModel { Name = "Review", OriginalName = "Review", FileType = true, FileCategory = "Legal" },
                new RecordModel { Name = "Note", OriginalName = "Note" }
            ]
        };
        // A rename moves the model, a dropped one (Timesheet) goes; the categories stay as they are.
        var next = FileCategories.Options(document, File());
        Assert.Equal(["Lease", "Review"], next.Categories.Single(c => c.Name == "Legal").FileTypes);
        Assert.Empty(next.Categories.Single(c => c.Name == "HR").FileTypes);
        Assert.Equal("Contracts", next.Categories[0].Description);
        Assert.Contains(FileCategories.CompareOptions(File(), document), c => c.Target == "Review" && c.Description.Contains("Legal", StringComparison.Ordinal));

        FileCategories.Apply(document.Models, next);
        Assert.Equal(["Legal", "Legal", null], document.Models.Select(m => m.FileCategory));
    }

    [Fact]
    public void Every_file_type_model_needs_a_category_of_the_projects()
    {
        ModelDocument Of(string name, string? category) => new() { Models = [new RecordModel { Name = name, FileType = true, FileCategory = category }] };
        Assert.Empty(FileCategories.ValidateDocument(Of("Contract", "legal"), File()));
        Assert.Contains("needs a File Category", FileCategories.ValidateDocument(Of("Contract", null), new()).Single().Message, StringComparison.Ordinal);
        Assert.Contains("Choose", FileCategories.ValidateDocument(Of("Contract", " "), File()).Single().Message, StringComparison.Ordinal);
        Assert.Contains("no File Category named Finance", FileCategories.ValidateDocument(Of("Contract", "Finance"), File()).Single().Message, StringComparison.Ordinal);
        Assert.Contains("reserved", FileCategories.ValidateDocument(Of("Contract", "Unclassified"), File()).Single().Message, StringComparison.Ordinal);
        Assert.Equal("models[0].name", FileCategories.ValidateDocument(Of("DataSourceFile", "Legal"), File()).Single().Path);
    }

    [Fact]
    public void The_file_round_trips_and_goes_when_empty()
    {
        var root = Directory.CreateTempSubdirectory("gears-categories-").FullName;
        try
        {
            FileCategories.Write(root, File());
            var read = FileCategories.Read(root);
            Assert.True(FileCategories.Same(File(), read));
            Assert.Equal(["Review", "Timesheet"], read.Categories[1].FileTypes);
            Assert.Equal(["Renamed Legal to Contracts", "Added Finance", "Removed HR"],
                FileCategories.Describe(read, new() { Categories = { new() { Name = "Contracts", Description = "Contracts" }, new() { Name = "Finance" } } },
                    new Dictionary<string, string> { ["Legal"] = "Contracts" }));
            FileCategories.Write(root, new());
            Assert.False(System.IO.File.Exists(Path.Combine(root, FileCategories.Path)));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
