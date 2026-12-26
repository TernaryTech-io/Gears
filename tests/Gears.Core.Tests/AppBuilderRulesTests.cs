using Gears.Views;

namespace Gears.Core.Tests;

public class AppBuilderRulesTests
{
    [Fact]
    public void A_page_limited_to_groups_opens_for_their_members_and_Builders()
    {
        var navigation = new AppNavigation { Access = { ["Ledger"] = ["Finance", "Audit"] } };
        Assert.True(AppBuilderRules.CanOpen(navigation, "Home", Records.ProjectRole.Viewer, []));
        Assert.False(AppBuilderRules.CanOpen(navigation, "Ledger", Records.ProjectRole.Editor, ["Sales"]));
        // By name, case aside, the page's too.
        Assert.True(AppBuilderRules.CanOpen(navigation, "ledger", Records.ProjectRole.Viewer, ["audit"]));
        Assert.False(AppBuilderRules.CanOpen(navigation, "LEDGER", Records.ProjectRole.Viewer, []));
        Assert.True(AppBuilderRules.CanOpen(navigation, "Ledger", Records.ProjectRole.Builder, []));
        Assert.True(AppBuilderRules.CanOpen(navigation, "Ledger", Records.ProjectRole.Owner, []));

        // A limit names groups, by their names.
        Assert.Empty(AppBuilderRules.Validate(navigation, ["Home", "Ledger"]));
        Assert.Contains(AppBuilderRules.Validate(new AppNavigation { Access = { ["Ledger"] = [] } }, ["Ledger"]), i => i.Contains("names none"));
        Assert.Contains(AppBuilderRules.Validate(new AppNavigation { Access = { ["Ledger"] = [" Finance"] } }, ["Ledger"]), i => i.Contains("isn't a group's name"));
    }

    [Fact]
    public void A_module_placed_only_on_limited_pages_is_used_only_by_those_who_open_one()
    {
        static Pages.PageDocument Placing(string page, string module) => new()
        {
            Name = page,
            Components = [new() { Id = "m", Type = Pages.ComponentCatalog.Module, Name = "box", Layout = new() { X = 0, Y = 0, W = 12, H = 10 }, Props = { ["module"] = module } }]
        };
        var navigation = new AppNavigation { Access = { ["Ledger"] = ["Finance"], ["Audit"] = ["Audit"] } };
        Pages.PageDocument[] pages = [Placing("Ledger", "Totals"), Placing("Audit", "Totals"), Placing("Home", "Shared"), Placing("Ledger", "Shared")];

        Assert.False(AppBuilderRules.CanUseModule(navigation, pages, "Totals", Records.ProjectRole.Editor, ["Sales"]));
        Assert.True(AppBuilderRules.CanUseModule(navigation, pages, "totals", Records.ProjectRole.Viewer, ["audit"]));
        Assert.True(AppBuilderRules.CanUseModule(navigation, pages, "Totals", Records.ProjectRole.Builder, []));
        // On an open page too, or on none: open to all.
        Assert.True(AppBuilderRules.CanUseModule(navigation, pages, "Shared", Records.ProjectRole.Viewer, []));
        Assert.True(AppBuilderRules.CanUseModule(navigation, pages, "Unplaced", Records.ProjectRole.Viewer, []));
    }

    [Fact]
    public void Theme_takes_Tablers_choices_and_custom_colors()
    {
        Assert.Empty(AppBuilderRules.Validate(new AppTheme { Accent = "green", Font = "serif", Base = "stone", Radius = "1.5", Density = "compact", Nav = "top", Container = "boxed" }));
        // Every container width: default (content capped, navigation at the edge), fluid and boxed.
        Assert.All(new[] { "default", "fluid", "boxed" }, c => Assert.Empty(AppBuilderRules.Validate(new AppTheme { Container = c })));
        Assert.NotEmpty(AppBuilderRules.Validate(new AppTheme { Container = "wide" }));
        Assert.Empty(AppBuilderRules.Validate(new AppTheme { Accent = "#e8590c" }));
        Assert.Empty(AppBuilderRules.Validate(new AppTheme()));
        Assert.Empty(AppBuilderRules.Validate(new AppTheme { NavColor = "#1c3d6e", NavText = "#ffffff", Footer = true, FooterColor = "#0F2A4D", FooterText = "#e8eef7" }));
        var colors = AppBuilderRules.Validate(new AppTheme { NavColor = "navy", NavText = "#fff", FooterColor = "#12345", FooterText = "rgb(0,0,0)" });
        Assert.Equal(4, colors.Count);
        Assert.Contains("The menu's background must be a color as #rrggbb.", colors);
        Assert.Contains("The footer's text color must be a color as #rrggbb.", colors);
        // The Theme Designer sends the theme's own as empty.
        var normalized = AppBuilderRules.Normalize(new AppTheme { NavColor = "", NavText = " ", FooterColor = "#0F2A4D" });
        Assert.Null(normalized.NavColor);
        Assert.Null(normalized.NavText);
        Assert.Equal("#0f2a4d", normalized.FooterColor);

        var issues = AppBuilderRules.Validate(new AppTheme { Accent = "chartreuse", Radius = "3", Nav = "right" });
        Assert.Equal(3, issues.Count);
    }

    [Fact]
    public void Theme_takes_Gears_UI_1_0s_choices_beside_the_0_x_ones_saved_before_it()
    {
        Assert.Empty(AppBuilderRules.Validate(new AppTheme
        {
            Accent = "sky", Font = "figtree", Base = "zinc", Radius = "default", Density = "spacious", Nav = "left", NavVariant = "inset", Container = "fluid"
        }));
        Assert.All(new[] { "neutral", "amber", "emerald", "fuchsia", "rose", "violet", "blue" }, a => Assert.Empty(AppBuilderRules.Validate(new AppTheme { Accent = a })));
        Assert.All(new[] { "inter", "geist", "lora", "merriweather", "geist-mono" }, f => Assert.Empty(AppBuilderRules.Validate(new AppTheme { Font = f })));
        Assert.All(new[] { "mauve", "olive", "taupe" }, b => Assert.Empty(AppBuilderRules.Validate(new AppTheme { Base = b })));
        Assert.All(new[] { "none", "small", "large" }, r => Assert.Empty(AppBuilderRules.Validate(new AppTheme { Radius = r })));
        Assert.All(new[] { "sidebar", "floating", "inset" }, v => Assert.Empty(AppBuilderRules.Validate(new AppTheme { NavVariant = v })));
        // A theme saved by 0.x: its Tabler values still pass (Studio reads them as their nearest).
        Assert.Empty(AppBuilderRules.Validate(new AppTheme { Accent = "azure", Font = "comic", Base = "gray", Radius = "2.5" }));

        var issues = AppBuilderRules.Validate(new AppTheme { Font = "papyrus", Radius = "huge", NavVariant = "sticky", Accent = "azur" });
        Assert.Equal(4, issues.Count);
        // The messages offer 1.0's values, not 0.x's.
        Assert.Contains("The corner radius must be one of none, small, default, large.", issues);
        Assert.Contains("The navigation's style must be one of sidebar, floating, inset.", issues);
        Assert.Contains(issues, i => i.StartsWith("The font must be one of figtree, inter,") && !i.Contains("sans-serif"));
        Assert.Contains(issues, i => i.StartsWith("The accent color must be one of neutral, amber,") && !i.Contains("azure"));
    }

    [Fact]
    public void The_Files_page_is_a_page_named_dollar_files_while_its_on()
    {
        Assert.False(Gears.Pages.PageRules.IsValidPageName(AppBuilderRules.FilesPage));
        var files = new AppNavigation
        {
            Files = new AppFilesPage(), Menu = [new AppMenuItem { Name = "Home" }, new AppMenuItem { Name = AppBuilderRules.FilesPage }],
            Access = { [AppBuilderRules.FilesPage] = ["Finance"] }
        };
        Assert.Empty(AppBuilderRules.Validate(files, ["Home"]));
        Assert.False(AppBuilderRules.CanOpen(files, AppBuilderRules.FilesPage, Records.ProjectRole.Viewer, ["Sales"]));
        Assert.True(AppBuilderRules.CanOpen(files, AppBuilderRules.FilesPage, Records.ProjectRole.Viewer, ["finance"]));
        // Off, it's no page; a title and icon are checked.
        files.Files = null;
        Assert.Contains(AppBuilderRules.Validate(files, ["Home"]), i => i.Contains("no page named $files"));
        files.Files = new AppFilesPage { Title = " ", Icon = "Folder Open" };
        Assert.Equal(2, AppBuilderRules.Validate(files, ["Home"]).Count);
        files.Files = new AppFilesPage { Title = "Documents", Icon = "folder-open" };
        Assert.Empty(AppBuilderRules.Validate(files, ["Home"]));
    }

    [Fact]
    public void Menu_names_pages_once_two_levels_deep()
    {
        string[] pages = ["Orders", "Open orders", "Customers", "Settings"];
        var good = new AppNavigation
        {
            Menu = [new() { Name = "Orders", Children = [new() { Name = "Open orders" }] }, new() { Name = "Customers" }],
            Hidden = ["Settings"],
            Access = new() { ["Customers"] = ["Sales"] }
        };
        Assert.Empty(AppBuilderRules.Validate(good, pages));

        var bad = new AppNavigation
        {
            Menu =
            [
                new() { Name = "Orders", Children = [new() { Name = "Open orders", Children = [new() { Name = "Customers" }] }] },
                new() { Name = "Orders" },
                new() { Name = "Gone" }
            ],
            Hidden = ["Missing"]
        };
        var issues = AppBuilderRules.Validate(bad, pages);
        Assert.Contains(issues, i => i.Contains("can't have sub-pages", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Contains("more than once", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Contains("no page named Gone", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Contains("Missing", StringComparison.Ordinal));
    }

    [Fact]
    public void Renamed_and_deleted_pages_follow_in_the_menu()
    {
        var navigation = new AppNavigation
        {
            Menu = [new() { Name = "Orders", Children = [new() { Name = "Open orders" }, new() { Name = "Returns" }] }, new() { Name = "Settings" }],
            Hidden = ["Returns"],
            Access = new() { ["Returns"] = ["Sales"] }
        };

        AppBuilderRules.RenamePage(navigation, "Returns", "Refunds");
        Assert.Equal("Refunds", navigation.Menu[0].Children[1].Name);
        Assert.Equal(["Refunds"], navigation.Hidden);
        Assert.True(navigation.Access.ContainsKey("Refunds"));

        // Deleting a page with sub-pages moves them up to its place.
        AppBuilderRules.RemovePage(navigation, "Orders");
        Assert.Equal(["Open orders", "Refunds", "Settings"], navigation.Menu.Select(i => i.Name));
    }

    [Theory]
    [InlineData("png", 256, 256)]
    [InlineData("jpg", 300, 300)]
    [InlineData("webp", 200, 200)]
    public void Image_sizes_are_read_from_their_headers(string format, int width, int height)
    {
        var info = AppBuilderRules.ReadImage(Image(format, width, height));
        Assert.Equal((format, width, height), (info?.Extension, info?.Width, info?.Height));
    }

    [Fact]
    public void Logos_must_be_square_and_the_right_size()
    {
        Assert.Equal("png", AppBuilderRules.CheckLogo(Image("png", 512, 512)).Extension);
        Assert.Contains("square", Assert.Throws<GearsException>(() => AppBuilderRules.CheckLogo(Image("png", 512, 256))).Message);
        Assert.Contains("128", Assert.Throws<GearsException>(() => AppBuilderRules.CheckLogo(Image("png", 64, 64))).Message);
        Assert.Contains("768", Assert.Throws<GearsException>(() => AppBuilderRules.CheckLogo(Image("jpg", 1024, 1024))).Message);
        Assert.Contains("PNG", Assert.Throws<GearsException>(() => AppBuilderRules.CheckLogo("GIF89a........"u8.ToArray())).Message);
    }

    /// <summary>The header of an image: enough of the file for its format and size to be read.</summary>
    internal static byte[] Image(string format, int width, int height)
    {
        var bytes = new List<byte>();
        switch (format)
        {
            case "png":
                bytes.AddRange([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R']);
                bytes.AddRange(BigEndian(width)); bytes.AddRange(BigEndian(height));
                bytes.AddRange([8, 6, 0, 0, 0]);
                break;
            case "jpg":
                // SOI, an APP0 segment to step over, then a baseline frame (SOF0).
                bytes.AddRange([0xFF, 0xD8, 0xFF, 0xE0, 0, 16, .. new byte[14]]);
                bytes.AddRange([0xFF, 0xC0, 0, 17, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, .. new byte[9]]);
                break;
            case "webp":
                // VP8X: the canvas size, minus one, in three bytes each.
                bytes.AddRange("RIFF"u8.ToArray()); bytes.AddRange([0, 0, 0, 0]); bytes.AddRange("WEBPVP8X"u8.ToArray());
                bytes.AddRange([10, 0, 0, 0, 0, 0, 0, 0]);
                bytes.AddRange([(byte)(width - 1), (byte)((width - 1) >> 8), 0, (byte)(height - 1), (byte)((height - 1) >> 8), 0]);
                break;
        }
        return [.. bytes];
    }

    private static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
}
