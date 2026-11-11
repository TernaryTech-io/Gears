using System.Text;
using System.Text.RegularExpressions;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Views;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Pages;

/// <summary>A file kept with the pages: its name, size, type and when it was last changed.</summary>
public sealed record PageFile(string Name, long Size, string ContentType, DateTime Updated);

/// <summary>
/// Files kept with the project's pages (images and PDFs a Builder places on them), in
/// <c>.gears/assets/pages/</c>: committed to Development like the pages and the logo (no build;
/// a running app needn't restart), deployed and promoted with them, and read at each
/// environment's commit. What a file is comes from its content, not its name: PNG, JPEG, WebP,
/// GIF, SVG (refused with scripts, event handlers or embedded pages) or PDF, at most
/// <see cref="MaxBytes"/>, since they live in git.
/// </summary>
public sealed partial class PageFileService(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses)
{
    /// <summary>Where the files are, in the repository.</summary>
    public const string Folder = AppBuilderRules.AssetsFolder + "/pages";

    /// <summary>The largest file, in bytes.</summary>
    public const int MaxBytes = 10 * 1024 * 1024;

    /// <summary>The most files.</summary>
    public const int MaxFiles = 500;

    /// <summary>The files, at the head of Development, by name.</summary>
    public IReadOnlyList<PageFile> List(GearsProject project)
    {
        if (!workspace.Exists(project))
            return [];
        var folder = Path.Combine(workspace.Root(project), Folder);
        if (!Directory.Exists(folder))
            return [];
        return [.. new DirectoryInfo(folder).GetFiles()
            .Where(f => KindOf(f.Extension.TrimStart('.')) is not null)
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => new PageFile(f.Name, f.Length, KindOf(f.Extension.TrimStart('.'))!, f.LastWriteTimeUtc))];
    }

    /// <summary>
    /// Saves a file under <paramref name="name"/> (replacing one there), committed to Development.
    /// Its extension is made to match its content (a JPEG named <c>.png</c> is saved as <c>.jpg</c>).
    /// </summary>
    /// <returns>The file as saved.</returns>
    /// <exception cref="GearsException">The name, size or content isn't one a page file can have (<see cref="GearsError.Validation"/>).</exception>
    public async Task<PageFile> SaveAsync(GearsProject project, GearsUser user, string name, byte[] content, CancellationToken token = default)
    {
        var extension = Check(content);
        var saved = $"{StemOf(name)}.{extension}";
        await ChangeAsync(project, user, root =>
        {
            var folder = Path.Combine(root, Folder);
            Directory.CreateDirectory(folder);
            if (!File.Exists(Path.Combine(folder, saved)) && Directory.GetFiles(folder).Length >= MaxFiles)
                throw new GearsException(GearsError.Validation, $"Pages can keep at most {MaxFiles} files. Delete some first.");
            File.WriteAllBytes(Path.Combine(folder, saved), content);
            return $"Save the page file {saved}";
        }, token);
        return List(project).First(f => f.Name == saved);
    }

    /// <summary>Deletes a file, committed to Development. Pages that show it show a placeholder instead.</summary>
    /// <exception cref="GearsException">There's no such file (<see cref="GearsError.NotFound"/>).</exception>
    public Task DeleteAsync(GearsProject project, GearsUser user, string name, CancellationToken token = default)
        => ChangeAsync(project, user, root =>
        {
            var path = Path.Combine(root, Folder, SafeName(name));
            if (!File.Exists(path))
                throw new GearsException(GearsError.NotFound, $"There's no page file {name}.");
            File.Delete(path);
            return $"Delete the page file {Path.GetFileName(path)}";
        }, token);

    /// <summary>
    /// A file as <paramref name="environment"/> has it: Development's at its head, another's at the
    /// commit it runs. <see langword="null"/> when it has none by that name.
    /// </summary>
    public async Task<(byte[] Bytes, string ContentType)?> ReadAsync(GearsProject project, EnvironmentSlug environment, string name,
        CancellationToken token = default)
    {
        var file = SafeName(name);
        if (KindOf(Path.GetExtension(file).TrimStart('.')) is not { } type || !workspace.Exists(project))
            return null;
        if (environment.IsDevelopment)
        {
            var path = Path.Combine(workspace.Root(project), Folder, file);
            return File.Exists(path) ? (await File.ReadAllBytesAsync(path, token), type) : null;
        }
        if (environments.Info(project, environment).AppliedCommit is not { } commit)
            return null;
        return await workspace.ReadBytesAtAsync(project, commit, $"{Folder}/{file}", token) is { } bytes ? (bytes, type) : null;
    }

    /// <summary>The content type of a page file's extension; <see langword="null"/> for one a page file can't have.</summary>
    public static string? KindOf(string extension) => extension.ToLowerInvariant() switch
    {
        "png" => "image/png",
        "jpg" => "image/jpeg",
        "webp" => "image/webp",
        "gif" => "image/gif",
        "svg" => "image/svg+xml",
        "pdf" => "application/pdf",
        _ => null
    };

    /// <summary>What a file is, by its content: its extension; refused when it isn't an image or PDF a page can show.</summary>
    /// <exception cref="GearsException">It's empty, too large, not a page file, or an unsafe SVG.</exception>
    public static string Check(byte[] content)
    {
        if (content.Length == 0)
            throw new GearsException(GearsError.Validation, "The file is empty.");
        if (content.Length > MaxBytes)
            throw new GearsException(GearsError.Validation, $"The file is {content.Length / 1024 / 1024.0:0.#} MB; files kept with pages must be at most {MaxBytes / 1024 / 1024} MB. Larger ones belong in File Storage.");
        if (AppBuilderRules.ReadImage(content) is { } image)
            return image.Extension;
        var span = content.AsSpan();
        if (span.StartsWith("GIF87a"u8) || span.StartsWith("GIF89a"u8))
            return "gif";
        if (span.StartsWith("%PDF-"u8))
            return "pdf";
        var text = Encoding.UTF8.GetString(content[..Math.Min(content.Length, 4096)]).TrimStart('﻿').TrimStart();
        if ((text.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) || text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
            && Encoding.UTF8.GetString(content) is var svg && svg.Contains("<svg", StringComparison.OrdinalIgnoreCase))
        {
            if (UnsafeSvg().IsMatch(svg))
                throw new GearsException(GearsError.Validation, "This SVG has scripts, event handlers, links to code or embedded pages, which pages don't allow. Export it as a plain SVG, or as PNG.");
            return "svg";
        }
        throw new GearsException(GearsError.Validation, "Pages keep PNG, JPEG, WebP, GIF and SVG images, and PDFs.");
    }

    /// <summary>A file name's stem: letters, digits, spaces, dots, dashes and underscores, at most 100 characters.</summary>
    /// <exception cref="GearsException">Nothing usable is left.</exception>
    public static string StemOf(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(Path.GetFileName(name.Replace('\\', '/')));
        var clean = Unsafe().Replace(stem, "-").Trim(' ', '.', '-');
        if (clean.Length == 0)
            throw new GearsException(GearsError.Validation, "Give the file a name.");
        return clean.Length > 100 ? clean[..100].TrimEnd(' ', '.', '-') : clean;
    }

    /// <summary>A file name as stored: the stem cleaned, the extension kept (lower case).</summary>
    private static string SafeName(string name) => $"{StemOf(name)}{Path.GetExtension(name).ToLowerInvariant()}";

    [GeneratedRegex(@"[^\p{L}\p{N} ._-]+")]
    private static partial Regex Unsafe();

    [GeneratedRegex(@"<\s*script|<\s*foreignObject|<\s*iframe|<\s*embed|<\s*object|\son[a-z]+\s*=|javascript:|data:text/html", RegexOptions.IgnoreCase)]
    private static partial Regex UnsafeSvg();

    /// <summary>Changes the files under the project lock and commits them; Development stays applied if it was (no build).</summary>
    private async Task ChangeAsync(GearsProject project, GearsUser user, Func<string, string> change, CancellationToken token)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var before = await workspace.HeadAsync(project, token);
            var message = change(workspace.Root(project));
            var commit = await workspace.CommitAsync(project, user, message, null, token);
            if (commit != before && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == before)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
        }
    }
}
