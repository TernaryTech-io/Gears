using Ternary.Gears.ApiBuilder;
using Ternary.Gears.Records;

namespace Ternary.Gears.Core.Tests;

/// <summary>File-Storage-Plan S6a step 4: model access per User Group (<c>.gears/model-access.json</c>).</summary>
public class ModelAccessTests
{
    private static ModelAccessFile Access() => new()
    {
        Models =
        {
            ["OrderLine"] = new(StringComparer.Ordinal)
            {
                ["Finance"] = new() { Read = true, Update = true },
                ["Audit"] = new() { Read = true }
            }
        }
    };

    [Fact]
    public void Grants_narrow_roles_below_Builder()
    {
        var access = Access();
        // Not limited: every role, no group needed.
        Assert.True(ModelAccess.Allows(access, "Customer", ApiOperation.Delete, ProjectRole.Editor, []));
        // Limited: a group granting each operation.
        Assert.True(ModelAccess.Allows(access, "OrderLine", ApiOperation.Read, ProjectRole.Viewer, ["audit"]));
        Assert.False(ModelAccess.Allows(access, "OrderLine", ApiOperation.Update, ProjectRole.Editor, ["Audit"]));
        Assert.True(ModelAccess.Allows(access, "OrderLine", ApiOperation.Update, ProjectRole.Editor, ["Audit", "Finance"]));
        Assert.False(ModelAccess.Allows(access, "OrderLine", ApiOperation.Read, ProjectRole.Editor, ["Sales"]));
        // Every operation of a call (an upsert creates or updates).
        Assert.False(ModelAccess.Allows(access, "OrderLine", ApiOperation.Create | ApiOperation.Update, ProjectRole.Editor, ["Finance"]));
        // By the route's name: case and '-' or '_' aside.
        Assert.False(ModelAccess.Allows(access, "order-line", ApiOperation.Read, ProjectRole.Editor, []));
        Assert.True(ModelAccess.Allows(access, "order_line", ApiOperation.Read, ProjectRole.Editor, ["FINANCE"]));
        // Builders and up, and service keys, aren't limited.
        Assert.True(ModelAccess.Allows(access, "OrderLine", ApiOperation.Delete, ProjectRole.Builder, []));
        Assert.True(ModelAccess.Allows(access, "OrderLine", ApiOperation.Delete, ProjectRole.Owner, []));
        Assert.True(ModelAccess.Allows(access, "OrderLine", ApiOperation.Delete, null, []));
    }

    [Fact]
    public void The_file_keeps_only_grants_and_checks_names()
    {
        var access = Access();
        access.Models["OrderLine"]["Sales"] = new();
        access.Models["Customer"] = new(StringComparer.Ordinal) { ["Sales"] = new() };
        var clean = ModelAccess.Clean(access);
        Assert.Equal(["OrderLine"], clean.Models.Keys);
        Assert.Equal(["Audit", "Finance"], clean.Models["OrderLine"].Keys);

        Assert.Empty(ModelAccess.Validate(clean, ["OrderLine", "Customer"]));
        var wrong = ModelAccess.Validate(new ModelAccessFile { Models = { ["Gone"] = new(StringComparer.Ordinal) { ["Fin,ance"] = new() { Read = true } } } }, ["OrderLine"]);
        Assert.Contains("There's no model Gone.", wrong);
        Assert.Contains(wrong, i => i.Contains("isn't a group's name", StringComparison.Ordinal));

        var lines = ModelAccess.Describe(new(), clean);
        Assert.Contains("OrderLine: Finance can Read, Update", lines);
        Assert.Contains("OrderLine: open to every role again", ModelAccess.Describe(clean, new()));
    }

    [Fact]
    public void Grants_follow_a_renamed_model()
    {
        var root = Directory.CreateTempSubdirectory("gears-access-").FullName;
        try
        {
            ModelAccess.Write(root, Access());
            Assert.True(ModelAccess.Rename(root, new Dictionary<string, string> { ["InvoiceLine"] = "OrderLine" }));
            var read = ModelAccess.Read(root);
            Assert.Equal(["InvoiceLine"], read.Models.Keys);
            Assert.False(ModelAccess.Allows(read, "InvoiceLine", ApiOperation.Read, ProjectRole.Editor, []));

            // With nothing limited, the file goes.
            ModelAccess.Write(root, new());
            Assert.False(File.Exists(Path.Combine(root, ModelAccess.Path)));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
