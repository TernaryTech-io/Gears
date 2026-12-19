using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ternary.Gears.Records;

namespace Ternary.Gears.Views;

/// <summary>Whether a project has a front-end Application (<c>.gears/application.json</c>). When it doesn't, the Studio hides the App Builder.</summary>
public sealed class AppApplication
{
    /// <summary>Whether the project has an Application. On unless turned off.</summary>
    public bool HasApplication { get; set; } = true;

    /// <summary>
    /// The sites a page's iframes may show (each domain and those under it), checked when a page is
    /// saved; <see langword="null"/> for any. Paths on the app are always allowed.
    /// </summary>
    public List<string>? FrameDomains { get; set; }

    /// <summary>
    /// Whether Gears makes a form and a details module for each model (<see cref="Pages.ModelForms"/>);
    /// <see langword="null"/> for the default: on when the project has an Application.
    /// </summary>
    public bool? MakeForms { get; set; }

    /// <summary>Whether pages' Run script handlers run; <see langword="null"/> for on. Owners turn them off.</summary>
    public bool? Scripts { get; set; }

    /// <summary>How long a script may run, in seconds (1 to <see cref="AppBuilderRules.MaxScriptSeconds"/>); <see langword="null"/> for 5.</summary>
    public int? ScriptSeconds { get; set; }
}

/// <summary>
/// An Application's theme (<c>.gears/theme.json</c>), set in the Theme Designer: its look, as
/// Tabler's theme settings take it, and its layout. Unset values are the defaults.
/// </summary>
public sealed class AppTheme
{
    /// <summary>One of Tabler's named colors (blue, azure, …), or a custom color as <c>#rrggbb</c>.</summary>
    public string? Accent { get; set; }

    /// <summary>sans-serif, serif, monospace or comic.</summary>
    public string? Font { get; set; }

    /// <summary>The base grays: slate, gray, zinc, neutral, stone or mist.</summary>
    public string? Base { get; set; }

    /// <summary>The corner radius: 0, 0.5, 1, 1.5, 2 or 2.5, for Tabler's none, xs, sm, md, lg and xl.</summary>
    public string? Radius { get; set; }

    /// <summary>compact, comfortable or spacious.</summary>
    public string? Density { get; set; }

    /// <summary>Where the navigation goes: left or top.</summary>
    public string? Nav { get; set; }

    /// <summary>Left navigation: whether it folds to icons.</summary>
    public bool? NavFoldable { get; set; }

    /// <summary>Top navigation: whether it stays at the top as the page scrolls.</summary>
    public bool? NavSticky { get; set; }

    /// <summary>Top navigation: whether it floats apart from the page's edges.</summary>
    public bool? NavFloating { get; set; }

    /// <summary>The navigation's background, as <c>#rrggbb</c>; <see langword="null"/> for the theme's own. The same in light and dark mode.</summary>
    public string? NavColor { get; set; }

    /// <summary>The navigation's text color, as <c>#rrggbb</c>; <see langword="null"/> for the theme's own.</summary>
    public string? NavText { get; set; }

    /// <summary>
    /// Whether the Application has a footer: one for every page (a page can turn it off), built in the
    /// Page Builder (<c>.gears/footer.json</c>). Off unless turned on.
    /// </summary>
    public bool? Footer { get; set; }

    /// <summary>The footer's background, as <c>#rrggbb</c>; <see langword="null"/> for the theme's own.</summary>
    public string? FooterColor { get; set; }

    /// <summary>The footer's text color, as <c>#rrggbb</c>; <see langword="null"/> for the theme's own.</summary>
    public string? FooterText { get; set; }

    /// <summary>
    /// default (the content capped and centered, the navigation at the window's edge: Tabler's own
    /// layout, and what an app has until it's set), fluid (the full width) or boxed (the whole page in
    /// a centered box).
    /// </summary>
    public string? Container { get; set; }
}

/// <summary>A page in the Application's menu, with its sub-pages (one level).</summary>
public sealed class AppMenuItem
{
    /// <summary>The page's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Its sub-pages.</summary>
    public List<AppMenuItem> Children { get; set; } = [];
}

/// <summary>
/// The app's built-in Files page (File-Storage-Plan S7 step 6): the File Explorer over the app's
/// storage, with the caller's rules. It's in the menu, hidden and limited to groups as the page
/// named <see cref="AppBuilderRules.FilesPage"/>.
/// </summary>
public sealed class AppFilesPage
{
    /// <summary>Its title in the menu and on the page; none for "Files".</summary>
    public string? Title { get; set; }

    /// <summary>Its Tabler icon in the menu; none for "folders".</summary>
    public string? Icon { get; set; }
}

/// <summary>An Application's menu (<c>.gears/navigation.json</c>), set in the Navigation Builder.</summary>
public sealed class AppNavigation
{
    /// <summary>The pages in order, sub-pages under their parent. Pages not in it follow, by their order.</summary>
    public List<AppMenuItem> Menu { get; set; } = [];

    /// <summary>Pages left out of the menu; they still open by their address.</summary>
    public List<string> Hidden { get; set; } = [];

    /// <summary>
    /// Pages only some User Groups can open, by page name, each with the groups' names. A page not
    /// listed is open to everyone who can use the Application. Groups are matched by name in each
    /// environment (case aside), so the file promotes as it is.
    /// </summary>
    public Dictionary<string, List<string>> Access { get; set; } = [];

    /// <summary>
    /// Pages anyone signed in to Gears can open, to view, by name (Authentication plan AU11): a
    /// shared dashboard, a landing page or a contact form. Off unless a page is listed; a listed
    /// page isn't limited to groups.
    /// </summary>
    public List<string> SignedIn { get; set; } = [];

    /// <summary>The built-in Files page; none when the app hasn't one.</summary>
    public AppFilesPage? Files { get; set; }

    /// <summary>
    /// Whether each page's header is a breadcrumb trail, by the page's place in the menu (a hidden
    /// page by where it sits), ending in its title, in place of the environment and the title.
    /// </summary>
    public bool Breadcrumbs { get; set; }
}

/// <summary>The App Builder's files: where they are, how they're read and written, and what's valid.</summary>
public static class AppBuilderRules
{
    /// <summary>Whether the project has an Application.</summary>
    public const string ApplicationPath = ".gears/application.json";

    /// <summary>The theme.</summary>
    public const string ThemePath = ".gears/theme.json";

    /// <summary>The menu.</summary>
    public const string NavigationPath = ".gears/navigation.json";

    /// <summary>The folder the logo is in, as <c>logo.png</c>, <c>logo.jpg</c> or <c>logo.webp</c>.</summary>
    public const string AssetsFolder = ".gears/assets";

    /// <summary>The logo's smallest and largest side, in pixels.</summary>
    public const int LogoMinSize = 128, LogoMaxSize = 768;

    /// <summary>The largest logo file, in bytes.</summary>
    public const int LogoMaxBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Whether a file is one only the Studio and the app runtime read (the App Builder's: pages,
    /// the footer, menu, theme, logo, the Application setting; and the API Builder's, which Gears' proxy
    /// reads), so a running app needn't restart for it.
    /// </summary>
    public static bool IsRuntimeOnly(string path)
        => path.StartsWith(Pages.PageRules.Folder + "/", StringComparison.Ordinal) || path.StartsWith(AssetsFolder + "/", StringComparison.Ordinal)
            || path is NavigationPath or ThemePath or ApplicationPath or ApiBuilder.ApiSettings.Path or Pages.FooterRules.Path;

    /// <summary>How deep the menu goes: pages and their sub-pages.</summary>
    public const int MenuDepth = 2;

    /// <summary>
    /// The built-in Files page's name in the menu, the hidden pages and the groups' limits. No page
    /// can be named it: page names start with a letter or digit.
    /// </summary>
    public const string FilesPage = "$files";

    /// <summary>The Files page's title when none is set.</summary>
    public const string FilesTitle = "Files";

    /// <summary>The Files page's icon when none is set.</summary>
    public const string FilesIcon = "folders";

    /// <summary>The longest title the Files page may have.</summary>
    public const int FilesTitleLength = 80;

    private static readonly HashSet<string> Accents = ["blue", "azure", "indigo", "purple", "pink", "red", "orange", "yellow", "lime", "green", "teal", "cyan"];
    private static readonly HashSet<string> Fonts = ["sans-serif", "serif", "monospace", "comic"];
    private static readonly HashSet<string> Bases = ["slate", "gray", "zinc", "neutral", "stone", "mist"];
    private static readonly HashSet<string> Radii = ["0", "0.5", "1", "1.5", "2", "2.5"];
    private static readonly HashSet<string> Densities = ["compact", "comfortable", "spacious"];
    private static readonly HashSet<string> Navs = ["left", "top"];
    private static readonly HashSet<string> Containers = ["default", "fluid", "boxed"];

    /// <summary>How the files are written: camelCase, indented, without empty values.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Reads one of the files; a missing (or empty) one is the defaults.</summary>
    /// <exception cref="GearsException">It isn't valid JSON for <typeparamref name="T"/>.</exception>
    public static T Parse<T>(string? json, string path) where T : new()
    {
        if (string.IsNullOrWhiteSpace(json))
            return new T();
        try
        {
            return JsonSerializer.Deserialize<T>(json, Json) ?? new T();
        }
        catch (JsonException e)
        {
            throw new GearsException(GearsError.Validation, $"{path} isn't valid: {e.Message}");
        }
    }

    /// <summary>Writes one of the files.</summary>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json) + "\n";

    /// <summary>The longest a script may run, in seconds; and how long when it isn't set.</summary>
    public const int MaxScriptSeconds = 30, DefaultScriptSeconds = 5;

    /// <summary>The most domains iframes may be limited to.</summary>
    public const int MaxFrameDomains = 100;

    /// <summary>The Application's settings in a working copy (the defaults when there's no file).</summary>
    public static AppApplication ReadApplication(string root)
    {
        var file = Path.Combine(root, ApplicationPath);
        return Parse<AppApplication>(File.Exists(file) ? File.ReadAllText(file) : null, ApplicationPath);
    }

    /// <summary>What's wrong with the sites iframes may show: each a domain such as example.com, at most <see cref="MaxFrameDomains"/>.</summary>
    public static List<string> ValidateFrameDomains(IReadOnlyCollection<string> domains)
    {
        List<string> issues = [];
        if (domains.Count > MaxFrameDomains)
            issues.Add($"Iframes can be limited to at most {MaxFrameDomains} sites.");
        foreach (var domain in domains.Where(d => !Pages.PageRules.IsDomain(d)))
            issues.Add($"{domain} isn't a domain, such as example.com (no https:// or path).");
        return issues;
    }

    /// <summary>Makes empty colors unset (the theme's own), as the Theme Designer sends them.</summary>
    public static AppTheme Normalize(AppTheme theme)
    {
        static string? Color(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
        theme.NavColor = Color(theme.NavColor);
        theme.NavText = Color(theme.NavText);
        theme.FooterColor = Color(theme.FooterColor);
        theme.FooterText = Color(theme.FooterText);
        return theme;
    }

    /// <summary>What's wrong with a theme; empty when it's valid.</summary>
    public static List<string> Validate(AppTheme theme)
    {
        List<string> issues = [];
        void Check(string? value, HashSet<string> allowed, string what)
        {
            if (value is not null && !allowed.Contains(value))
                issues.Add($"{what} must be one of {string.Join(", ", allowed)}.");
        }
        if (theme.Accent is { } accent && !Accents.Contains(accent) && !IsHexColor(accent))
            issues.Add("The accent color must be one of Tabler's named colors or a color as #rrggbb.");
        Check(theme.Font, Fonts, "The font");
        Check(theme.Base, Bases, "The theme base");
        Check(theme.Radius, Radii, "The corner radius");
        Check(theme.Density, Densities, "The density");
        Check(theme.Nav, Navs, "The navigation");
        Check(theme.Container, Containers, "The container");
        foreach (var (color, what) in new[] { (theme.NavColor, "The menu's background"), (theme.NavText, "The menu's text color"),
            (theme.FooterColor, "The footer's background"), (theme.FooterText, "The footer's text color") })
            if (color is not null && !IsHexColor(color))
                issues.Add($"{what} must be a color as #rrggbb.");
        return issues;
    }

    /// <summary>What's wrong with a menu for <paramref name="pages"/>; empty when it's valid.</summary>
    public static List<string> Validate(AppNavigation navigation, IReadOnlyCollection<string> pages)
    {
        List<string> issues = [];
        var known = pages.ToHashSet(StringComparer.Ordinal);
        if (navigation.Files is { } files)
        {
            known.Add(FilesPage);
            if (files.Title is { } title && (title.Trim().Length == 0 || title.Length > FilesTitleLength))
                issues.Add($"The Files page's title must be 1 to {FilesTitleLength} characters.");
            if (files.Icon is { } icon && !System.Text.RegularExpressions.Regex.IsMatch(icon, "^[a-z0-9]+(-[a-z0-9]+)*$"))
                issues.Add($"The Files page's icon \"{icon}\" isn't an icon's name.");
        }
        HashSet<string> seen = new(StringComparer.Ordinal);
        void Walk(List<AppMenuItem> items, int depth, string? parent)
        {
            foreach (var item in items)
            {
                if (!known.Contains(item.Name))
                    issues.Add($"There's no page named {item.Name}.");
                else if (!seen.Add(item.Name))
                    issues.Add($"{item.Name} is in the menu more than once.");
                if (item.Children.Count == 0)
                    continue;
                if (depth >= MenuDepth)
                    issues.Add($"{item.Name} is a sub-page of {parent}, so it can't have sub-pages of its own.");
                else
                    Walk(item.Children, depth + 1, item.Name);
            }
        }
        Walk(navigation.Menu, 1, null);
        issues.AddRange(navigation.Hidden.Where(n => !known.Contains(n)).Select(n => $"There's no page named {n} to hide."));
        issues.AddRange(navigation.Access.Keys.Where(n => !known.Contains(n)).Select(n => $"There's no page named {n} to limit."));
        issues.AddRange(navigation.SignedIn.Where(n => !known.Contains(n) || n == FilesPage).Select(n => n == FilesPage
            ? "The Files page can't be opened by everyone signed in."
            : $"There's no page named {n} to open to everyone signed in."));
        issues.AddRange(navigation.SignedIn.Where(navigation.Access.ContainsKey).Select(n => $"{n} is open to everyone signed in, so it can't be limited to groups too."));
        foreach (var (page, groups) in navigation.Access)
        {
            if (groups is not { Count: > 0 })
                issues.Add($"{page} is limited to groups, but names none. Open it to everyone, or name its groups.");
            else
                issues.AddRange(groups.Where(g => !Projects.GroupService.IsName(g)).Select(g => $"{page}'s group \"{g}\" isn't a group's name."));
        }
        return issues;
    }

    /// <summary>
    /// Whether someone may open a page (File-Storage-Plan S6a step 3): Builders and up always may;
    /// anyone else when the page is open to everyone signed in (AU11), isn't limited, or they're
    /// in one of its groups (by name, case aside). Someone who's only signed in
    /// (<see cref="Projects.AppAudience.SignedIn"/>) opens only the pages open to everyone.
    /// </summary>
    /// <param name="navigation">The menu at the environment's commit.</param>
    /// <param name="page">The page's name.</param>
    /// <param name="role">Their role on the project.</param>
    /// <param name="groups">Their User Groups in the environment.</param>
    /// <param name="audience">How someone who isn't on the project opens the app; <see langword="null"/> for a member.</param>
    public static bool CanOpen(AppNavigation navigation, string page, ProjectRole role, IReadOnlyCollection<string> groups, Projects.AppAudience? audience = null)
        => audience != Projects.AppAudience.SignedIn && role >= ProjectRole.Builder
            || navigation.SignedIn.Contains(page, StringComparer.OrdinalIgnoreCase)
            || audience != Projects.AppAudience.SignedIn
                && (navigation.Access.FirstOrDefault(a => string.Equals(a.Key, page, StringComparison.OrdinalIgnoreCase)).Value is not { Count: > 0 } allowed
                    || allowed.Any(g => groups.Contains(g, StringComparer.OrdinalIgnoreCase)));

    /// <summary>
    /// Whether someone may use a module (its data items), File-Storage-Plan S6a step 3b: when a page
    /// they may open places it, or no page does. A module placed only on pages limited to groups
    /// they aren't in is theirs no more than those pages are.
    /// </summary>
    /// <param name="pages">The pages at the environment's commit.</param>
    /// <param name="audience">How someone who isn't on the project opens the app: someone only signed in uses only modules a page open to everyone places.</param>
    public static bool CanUseModule(AppNavigation navigation, IEnumerable<Pages.PageDocument> pages, string module, ProjectRole role, IReadOnlyCollection<string> groups,
        Projects.AppAudience? audience = null)
    {
        if (audience is null && role >= ProjectRole.Builder)
            return true;
        var placing = pages.Where(p => Pages.PageRules.All(p).Any(c => c.Component.Type == Pages.ComponentCatalog.Module
            && string.Equals(c.Component.Props.GetValueOrDefault("module")?.GetValue<string>(), module, StringComparison.OrdinalIgnoreCase))).ToList();
        return placing.Count == 0 && audience != Projects.AppAudience.SignedIn || placing.Any(p => CanOpen(navigation, p.Name, role, groups, audience));
    }

    /// <summary>Points the menu at a renamed page.</summary>
    public static void RenamePage(AppNavigation navigation, string from, string to)
    {
        foreach (var item in Items(navigation.Menu).Where(i => i.Name == from))
            item.Name = to;
        navigation.Hidden = [.. navigation.Hidden.Select(n => n == from ? to : n)];
        if (navigation.Access.Remove(from, out var groups))
            navigation.Access[to] = groups;
        navigation.SignedIn = [.. navigation.SignedIn.Select(n => n == from ? to : n)];
    }

    /// <summary>Takes a deleted page out of the menu; its sub-pages move up to its place.</summary>
    public static void RemovePage(AppNavigation navigation, string name)
    {
        static List<AppMenuItem> Without(List<AppMenuItem> items, string name)
            => [.. items.SelectMany(i => i.Name == name ? Without(i.Children, name) : [new AppMenuItem { Name = i.Name, Children = Without(i.Children, name) }])];
        navigation.Menu = Without(navigation.Menu, name);
        navigation.Hidden.Remove(name);
        navigation.Access.Remove(name);
        navigation.SignedIn.Remove(name);
    }

    private static IEnumerable<AppMenuItem> Items(IEnumerable<AppMenuItem> items) => items.SelectMany(i => Items(i.Children).Prepend(i));

    private static bool IsHexColor(string value)
        => value.Length == 7 && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);

    #region Logo

    /// <summary>A logo's format and size.</summary>
    /// <param name="Extension">The file extension it's stored with: png, jpg or webp.</param>
    /// <param name="ContentType">Its media type.</param>
    public sealed record ImageInfo(string Extension, string ContentType, int Width, int Height);

    /// <summary>
    /// Checks a logo: a PNG, JPEG or WebP image, square, between <see cref="LogoMinSize"/> and
    /// <see cref="LogoMaxSize"/> pixels a side, and at most <see cref="LogoMaxBytes"/>.
    /// </summary>
    /// <exception cref="GearsException">It isn't such an image (<see cref="GearsError.Validation"/>).</exception>
    public static ImageInfo CheckLogo(ReadOnlySpan<byte> image)
    {
        if (image.Length > LogoMaxBytes)
            throw new GearsException(GearsError.Validation, $"The logo is {image.Length / 1024} KB; it must be at most {LogoMaxBytes / 1024 / 1024} MB.");
        var info = ReadImage(image)
            ?? throw new GearsException(GearsError.Validation, "The logo must be a PNG, JPG or WebP image.");
        if (info.Width != info.Height)
            throw new GearsException(GearsError.Validation, $"The logo is {info.Width}×{info.Height}; it must be square.");
        if (info.Width < LogoMinSize || info.Width > LogoMaxSize)
            throw new GearsException(GearsError.Validation, $"The logo is {info.Width}×{info.Height}; it must be {LogoMinSize}×{LogoMinSize} to {LogoMaxSize}×{LogoMaxSize}.");
        return info;
    }

    /// <summary>The media type for a logo's extension.</summary>
    public static string ContentTypeOf(string extension) => extension switch
    {
        "png" => "image/png",
        "jpg" => "image/jpeg",
        "webp" => "image/webp",
        _ => "application/octet-stream"
    };

    /// <summary>A PNG, JPEG or WebP image's format and size, read from its header; <see langword="null"/> for anything else.</summary>
    public static ImageInfo? ReadImage(ReadOnlySpan<byte> data)
    {
        // PNG: the signature, then the IHDR chunk with the width and height.
        if (data.Length >= 24 && data[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return new("png", "image/png", BinaryPrimitives.ReadInt32BigEndian(data[16..]), BinaryPrimitives.ReadInt32BigEndian(data[20..]));

        // JPEG: walk the segments to a start-of-frame marker, which holds the height and width.
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8)
        {
            var at = 2;
            while (at + 9 < data.Length)
            {
                if (data[at] != 0xFF) return null;
                var marker = data[at + 1];
                var length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
                var isFrame = marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC);
                if (isFrame)
                    return new("jpg", "image/jpeg", BinaryPrimitives.ReadUInt16BigEndian(data[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(data[(at + 5)..]));
                at += 2 + length;
            }
            return null;
        }

        // WebP: a RIFF file whose first chunk is VP8 (lossy), VP8L (lossless) or VP8X (extended).
        if (data.Length >= 30 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8))
        {
            var chunk = data[12..16];
            if (chunk.SequenceEqual("VP8 "u8))
                return new("webp", "image/webp", BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(data[28..]) & 0x3FFF);
            if (chunk.SequenceEqual("VP8L"u8))
            {
                var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[21..]);
                return new("webp", "image/webp", (int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
            }
            if (chunk.SequenceEqual("VP8X"u8))
                return new("webp", "image/webp", 1 + (data[24] | data[25] << 8 | data[26] << 16), 1 + (data[27] | data[28] << 8 | data[29] << 16));
        }
        return null;
    }

    #endregion
}
