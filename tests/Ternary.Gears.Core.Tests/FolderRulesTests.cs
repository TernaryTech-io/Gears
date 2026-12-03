using System.Text.Json.Nodes;
using Ternary.Gears.Files;

namespace Ternary.Gears.Core.Tests;

/// <summary>File-Storage-Plan S6b step 6: folder rules in <c>.gears/storage.json</c>.</summary>
public class FolderRulesTests
{
    private static StorageDefinition Storage(params (string Path, string FileType)[] rules) => new()
    {
        Name = "Share",
        Kind = "Path",
        Rules = FolderRules.ToJson([.. rules.Select(r => new FolderRule(r.Path, r.FileType))])
    };

    [Fact]
    public void A_folder_holds_everything_under_it_and_patterns_match_the_whole_path()
    {
        var rules = FolderRules.Of(Storage(("Invoices/", "Invoice"), ("/Contracts/**/*.pdf", "Contract"), ("/*.txt", "Note"), ("/Scans/2026-??/*", "Scan")));
        Assert.Equal("/Invoices", rules[0].Path);
        Assert.Equal("Invoice", FolderRules.TypeFor(rules, "/Invoices/2026/march.pdf"));
        Assert.Equal("Invoice", FolderRules.TypeFor(rules, "/invoices/a.pdf"));
        Assert.Null(FolderRules.TypeFor(rules, "/InvoicesOld/a.pdf"));
        Assert.Equal("Contract", FolderRules.TypeFor(rules, "/Contracts/lease.pdf"));
        Assert.Equal("Contract", FolderRules.TypeFor(rules, "/Contracts/2026/acme/lease.PDF"));
        Assert.Null(FolderRules.TypeFor(rules, "/Contracts/lease.docx"));
        Assert.Equal("Note", FolderRules.TypeFor(rules, "/readme.txt"));
        Assert.Null(FolderRules.TypeFor(rules, "/docs/readme.txt"));
        Assert.Equal("Scan", FolderRules.TypeFor(rules, "/Scans/2026-03/page1.png"));
        Assert.Null(FolderRules.TypeFor(rules, "/Scans/2026-3/page1.png"));
    }

    [Fact]
    public void The_first_matching_rule_wins_per_storage()
    {
        var file = new StorageFile { Storages = [Storage(("/Invoices/Draft", "Draft"), ("/Invoices", "Invoice")), new StorageDefinition { Name = "Other", Kind = "Path" }] };
        var typer = FolderRules.For(file)!;
        Assert.Equal("Draft", typer.TypeFor("share", "/Invoices/Draft/a.pdf"));
        Assert.Equal("Invoice", typer.TypeFor("Share", "/Invoices/a.pdf"));
        Assert.Null(typer.TypeFor("Other", "/Invoices/a.pdf"));
        Assert.Null(typer.TypeFor("", "/Invoices/a.pdf"));
        Assert.Null(FolderRules.For(new StorageFile { Storages = [new StorageDefinition { Name = "Other", Kind = "Path" }] }));
    }

    [Fact]
    public void Rules_name_the_projects_file_types()
    {
        Assert.Empty(FolderRules.Problems(Storage(("/Invoices", "Invoice")), ["Invoice"]));
        Assert.Contains("no file type Bill", FolderRules.Problems(Storage(("/Bills", "Bill")), ["Invoice"]).Single(), StringComparison.Ordinal);
        Assert.Contains("system file type", FolderRules.Problems(Storage(("/Sources", "DataSourceFile")), ["Invoice"]).Single(), StringComparison.Ordinal);
        Assert.Contains("needs a path", FolderRules.Problems(new StorageDefinition { Name = "S", Kind = "Path", Rules = [new JsonObject { ["path"] = " ", ["fileType"] = "Invoice" }] }, ["Invoice"]).Single(),
            StringComparison.Ordinal);
        Assert.Contains("a list of", FolderRules.Problems(new StorageDefinition { Name = "S", Kind = "Path", Rules = [JsonValue.Create(3)] }, ["Invoice"]).Single(), StringComparison.Ordinal);
    }
}
