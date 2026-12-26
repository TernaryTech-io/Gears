using Gears.ApiBuilder;
using Gears.Records;

namespace Gears.Core.Tests;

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
    public void Search_follows_Read_and_needs_it()
    {
        // Grants made before search search as they read.
        var access = Access();
        const ApiOperation search = ApiOperation.Read | ApiOperation.Search;
        Assert.True(ModelAccess.Allows(access, "OrderLine", search, ProjectRole.Viewer, ["Audit"]));
        Assert.False(ModelAccess.Allows(access, "OrderLine", search, ProjectRole.Viewer, ["Sales"]));
        // Read without Search: a Table lists the records, a search doesn't find them.
        access.Models["OrderLine"]["Audit"].Search = false;
        Assert.True(ModelAccess.Allows(access, "OrderLine", ApiOperation.Read, ProjectRole.Viewer, ["Audit"]));
        Assert.False(ModelAccess.Allows(access, "OrderLine", search, ProjectRole.Viewer, ["Audit"]));
        Assert.True(ModelAccess.Allows(access, "OrderLine", search, ProjectRole.Viewer, ["Audit", "Finance"]));
        // Search without Read searches nothing, and isn't saved.
        Assert.False(new ModelGrant { Search = true }.Searches);
        var issues = ModelAccess.Validate(new ModelAccessFile { Models = { ["OrderLine"] = new(StringComparer.Ordinal) { ["Audit"] = new() { Search = true } } } }, ["OrderLine"]);
        Assert.Contains("OrderLine: Audit can't Search without Read: searching needs Read too.", issues);
        // Kept only where it differs from Read, and named in the commit message only then.
        var clean = ModelAccess.Clean(access);
        Assert.False(clean.Models["OrderLine"]["Audit"].Search);
        Assert.Null(clean.Models["OrderLine"]["Finance"].Search);
        Assert.Contains("OrderLine: Audit can Read (not Search)", ModelAccess.Describe(Access(), clean));
        Assert.Null(ModelAccess.Clean(new ModelAccessFile { Models = { ["A"] = new(StringComparer.Ordinal) { ["G"] = new() { Read = true, Search = true } } } }).Models["A"]["G"].Search);
    }

    [Fact]
    public void Grants_can_name_a_role_exactly()
    {
        var access = new ModelAccessFile
        {
            Roles = new(StringComparer.Ordinal) { ["Invoice"] = new(StringComparer.Ordinal) { ["viewer"] = new() { Read = true, Update = true } } }
        };
        const ApiOperation search = ApiOperation.Read | ApiOperation.Search;
        // Every Viewer, with no group; it doesn't reach Editors, who now need a grant too.
        Assert.True(ModelAccess.Allows(access, "Invoice", search, ProjectRole.Viewer, []));
        Assert.False(ModelAccess.Allows(access, "Invoice", ApiOperation.Read, ProjectRole.Editor, []));
        Assert.True(ModelAccess.Allows(access, "Invoice", ApiOperation.Delete, ProjectRole.Builder, []));
        // The grant allows Update, but the role is checked beside it: a Viewer never writes (the proxy's own check).
        Assert.True(ModelAccess.Allows(access, "Invoice", ApiOperation.Update, ProjectRole.Viewer, []));
        // Groups and roles together: either one's grant counts.
        access.Models["Invoice"] = new(StringComparer.Ordinal) { ["Finance"] = new() { Read = true } };
        Assert.True(ModelAccess.Allows(access, "Invoice", ApiOperation.Read, ProjectRole.Editor, ["Finance"]));
        Assert.True(ModelAccess.Allows(access, "Invoice", ApiOperation.Read, ProjectRole.Viewer, []));
        Assert.False(ModelAccess.Allows(access, "Invoice", ApiOperation.Read, ProjectRole.Editor, []));

        // Roles are named as the role is; only those below Builder.
        var clean = ModelAccess.Clean(access);
        Assert.Equal(["Viewer"], clean.Roles!["Invoice"].Keys);
        Assert.Empty(ModelAccess.Validate(clean, ["Invoice"]));
        var wrong = ModelAccess.Validate(new ModelAccessFile { Roles = new(StringComparer.Ordinal) { ["Invoice"] = new(StringComparer.Ordinal) { ["Builder"] = new() { Read = true } } } }, ["Invoice"]);
        Assert.Contains(wrong, i => i.Contains("isn't a role a grant can name", StringComparison.Ordinal));
        Assert.Contains("Invoice: every Viewer can Read, Update", ModelAccess.Describe(new(), clean));
        Assert.Contains("Invoice: every Viewer no longer has access", ModelAccess.Describe(clean, new ModelAccessFile { Models = clean.Models }));
        // A file without role grants has none, and writes none.
        Assert.Null(ModelAccess.Clean(Access()).Roles);
        Assert.DoesNotContain("roles", Gears.Views.AppBuilderRules.Serialize(ModelAccess.Clean(Access())));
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
            // Role grants follow too.
            ModelAccess.Write(root, new ModelAccessFile { Roles = new(StringComparer.Ordinal) { ["InvoiceLine"] = new(StringComparer.Ordinal) { ["Viewer"] = new() { Read = true } } } });
            Assert.True(ModelAccess.Rename(root, new Dictionary<string, string> { ["Bill"] = "InvoiceLine" }));
            Assert.Equal(["Bill"], ModelAccess.Read(root).Roles!.Keys);
            ModelAccess.Write(root, read);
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
