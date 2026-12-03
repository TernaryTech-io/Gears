using Ternary.Data;
using Ternary.Gears.Files;
using Ternary.Gears.Records;

namespace Ternary.Gears.Core.Tests;

/// <summary>File-Storage-Plan S6b step 4: File Category grants enforced as catalog rules.</summary>
public class CategoryRulesTests
{
    private static readonly FileCategoriesFile Categories = new()
    {
        Categories = { new() { Name = "HR", FileTypes = ["Review"] }, new() { Name = "Legal", FileTypes = ["Contract"] } }
    };

    private static FilePermissions P(bool see = false, bool add = false, bool change = false, bool move = false, bool delete = false)
        => new(see, add, change, move, delete, false);

    // HR: Finance sees, adds and changes; every Viewer sees. Legal and Unclassified: no grants.
    private static readonly (string, FileGrantView)[] Grants =
    [
        ("HR", new FileGrantView("Finance", GranteeKind.Group, P(see: true, add: true, change: true))),
        ("hr", new FileGrantView("Viewer", GranteeKind.Role, P(see: true)))
    ];

    private static IFileRules Rules(ProjectRole role, params string[] groups) => CategoryRules.For(new FileCaller(role, groups), Categories, Grants);

    private static FileRecord File(string? type) => new() { FileName = $"{type ?? "loose"}.pdf", FileType = type };

    private static FileChange Change(FileAction action, string? type, string? former = null)
        => new(action, "", action == FileAction.Upload ? null : File(former ?? type), null, "u", type);

    [Fact]
    public void Grants_narrow_roles_and_roles_cap_grants()
    {
        var finance = Rules(ProjectRole.Editor, "finance");
        finance.Check(Change(FileAction.Read, "Review"));
        finance.Check(Change(FileAction.Upload, "Review"));
        finance.Check(Change(FileAction.Rename, "Review"));
        Assert.Throws<FileRuleException>(() => finance.Check(Change(FileAction.Delete, "Review")));
        Assert.Throws<FileRuleException>(() => finance.Check(Change(FileAction.Move, "Review")));

        // No group: HR is closed; Legal and Unclassified have no grants, so the role decides.
        var editor = Rules(ProjectRole.Editor);
        Assert.Throws<FileRuleException>(() => editor.Check(Change(FileAction.Read, "Review")));
        editor.Check(Change(FileAction.Delete, "Contract"));
        editor.Check(Change(FileAction.Upload, null));

        // A Viewer sees (by the role's grant), and never writes, granted or not.
        var viewer = Rules(ProjectRole.Viewer, "Finance");
        viewer.Check(Change(FileAction.Read, "Review"));
        viewer.Check(Change(FileAction.Read, "Contract"));
        var refused = Assert.Throws<FileRuleException>(() => viewer.Check(Change(FileAction.Upload, "Review")));
        Assert.Contains("Viewers only see", refused.Message, StringComparison.Ordinal);
        Assert.Throws<FileRuleException>(() => viewer.Check(new FileChange(FileAction.CreateFolder, "", null, null, "u")));

        // Builders, and no caller at all (automation, service keys), aren't limited.
        Assert.Same(FileRules.None, CategoryRules.For(new FileCaller(ProjectRole.Builder, []), Categories, Grants));
        Assert.Same(FileRules.None, CategoryRules.For(null, Categories, Grants));
        // Below Builder nobody purges.
        Assert.Throws<FileRuleException>(() => finance.Check(Change(FileAction.Purge, "Contract")));
    }

    [Fact]
    public void Classifying_leaves_one_category_and_enters_another()
    {
        var finance = Rules(ProjectRole.Editor, "Finance");
        // Unclassified (roles alone) into HR (Finance adds).
        finance.Check(Change(FileAction.ChangeDetails, "Review", former: null));
        // HR to Legal: changes in HR, adds in Legal (roles alone).
        finance.Check(Change(FileAction.ChangeDetails, "Contract", former: "Review"));
        // Someone with no group can't put a file in HR, nor take one out.
        var editor = Rules(ProjectRole.Editor);
        Assert.Throws<FileRuleException>(() => editor.Check(Change(FileAction.ChangeDetails, "Review", former: "Contract")));
        Assert.Throws<FileRuleException>(() => editor.Check(Change(FileAction.ChangeDetails, null, former: "Review")));
    }

    [Fact]
    public void A_copy_needs_see_and_add_and_a_move_to_another_storage_move_and_add()
    {
        // Finance sees and adds HR's reviews (so copies them), but doesn't move them.
        var finance = Rules(ProjectRole.Editor, "Finance");
        finance.Check(Change(FileAction.Copy, "Review") with { To = "Share" });
        var refused = Assert.Throws<FileRuleException>(() => finance.Check(Change(FileAction.Transfer, "Review") with { To = "Share" }));
        Assert.Contains("move", refused.Message, StringComparison.Ordinal);
        // Legal has no grants: the role decides, and an Editor may both.
        var editor = Rules(ProjectRole.Editor);
        editor.Check(Change(FileAction.Copy, "Contract") with { To = "Share" });
        editor.Check(Change(FileAction.Transfer, "Contract") with { To = "Share" });
        // Someone who can't see HR can't copy from it; a Viewer copies nothing.
        Assert.Throws<FileRuleException>(() => editor.Check(Change(FileAction.Copy, "Review") with { To = "Share" }));
        Assert.Throws<FileRuleException>(() => Rules(ProjectRole.Viewer, "Finance").Check(Change(FileAction.Copy, "Review") with { To = "Share" }));
    }

    [Fact]
    public void What_can_be_seen_is_by_type()
    {
        Assert.True(Rules(ProjectRole.Editor, "Finance").Visible("").IsAll);
        var seen = Rules(ProjectRole.Editor).Visible("");
        Assert.False(seen.IsAll);
        Assert.True(seen.Sees("Contract"));
        Assert.True(seen.Sees(null));
        Assert.True(seen.Sees(FileCategories.DataSourceFile));
        Assert.False(seen.Sees("Review"));
    }
}
