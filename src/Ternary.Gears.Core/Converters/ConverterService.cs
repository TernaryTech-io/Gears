using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Converters;

/// <summary>The project's Converters at a commit.</summary>
/// <param name="Commit">The commit they were read at; <see langword="null"/> before the project has a repository.</param>
/// <param name="Converters">The Converters, in their order.</param>
/// <param name="Uses">The properties that use them (set on the Model Builder's Conversions tab).</param>
public sealed record ConvertersState(string? Commit, IReadOnlyList<ConverterDefinition> Converters, IReadOnlyList<ConverterUse> Uses);

/// <summary>A save: the Converters as they are now, or what's wrong with those given (nothing saved).</summary>
public sealed record ConvertersSave(ConvertersState State, IReadOnlyList<ConverterIssue> Issues);

/// <summary>
/// The Converters' storage (<see cref="ConverterSettings"/>, <c>.gears/converters.json</c>). Like
/// the API Builder's settings, a save commits to Development without a build, and environments
/// get it when promoted.
/// </summary>
public sealed class ConverterService(ProjectWorkspace workspace, BuildQueue queue, EnvironmentService environments, LicenseService licenses)
{
    /// <summary>The Converters at the head of Development; none before the project has a repository.</summary>
    public async Task<ConvertersState> GetAsync(GearsProject project, CancellationToken token = default)
    {
        if (!workspace.Exists(project))
            return new ConvertersState(null, [], []);
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var file = ConverterSettings.Read(workspace.Root(project));
            return new ConvertersState(await workspace.HeadAsync(project, token), file.Converters, file.Uses);
        }
    }

    /// <summary>
    /// Saves <paramref name="converters"/> as the project's Converters, in that order. A renamed
    /// Converter (its <see cref="ConverterDefinition.OriginalName"/>) keeps its properties' uses; a
    /// removed one's uses are dropped. A used Converter's output must still fit its properties.
    /// </summary>
    /// <exception cref="GearsException">The project has no repository yet (<see cref="GearsError.Conflict"/>).</exception>
    public async Task<ConvertersSave> SaveAsync(GearsProject project, GearsUser user, IReadOnlyList<ConverterDefinition> converters, CancellationToken token = default)
    {
        licenses.EnsureWritable();
        if (!workspace.Exists(project))
            throw new GearsException(GearsError.Conflict, "The project has no repository yet. Save its model first.");
        var next = ConverterSettings.Normalize(new ConvertersFile { Converters = [.. converters] });
        var issues = ConverterSettings.Validate(next);
        // From the name each was read with to its name now.
        var renames = converters.Select((c, i) => (c.OriginalName, Name: next.Converters[i].Name))
            .Where(r => r.OriginalName is { Length: > 0 } && r.OriginalName != r.Name)
            .GroupBy(r => r.OriginalName!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);
        using (await queue.LockAsync(project, TimeSpan.FromSeconds(30)))
        {
            var root = workspace.Root(project);
            var head = await workspace.HeadAsync(project, token);
            var current = ConverterSettings.Read(root);
            var (uses, dropped) = ConverterUses.Follow(current.Uses, renames, next.Converters.Select(c => c.Name).ToHashSet(StringComparer.Ordinal));
            next.Uses = uses;
            if (issues.Count == 0)
                issues.AddRange(OutputProblems(project, next));
            if (issues.Count > 0)
                return new ConvertersSave(new ConvertersState(head, current.Converters, current.Uses), issues);
            var lines = Describe(current, next, renames);
            if (dropped > 0)
                lines.Add(dropped == 1 ? "Removed 1 property's use of a removed Converter" : $"Removed {dropped} uses of removed Converters");
            if (lines.Count == 0)
                return new ConvertersSave(new ConvertersState(head, current.Converters, current.Uses), []);
            ConverterSettings.Write(root, next);
            // A Database Data Source's properties run their Converters as generated C# (step 6c): it follows them.
            var code = workspace.WriteDatabaseCode(project, workspace.ReadDataSources(project));
            if (code.Written.Count + code.Deleted.Count > 0)
                lines.Add("Regenerated the Database Data Sources' Converters");
            var title = lines.Count == 1 ? $"Converters: {lines[0]}" : "Save the Converters";
            var message = lines.Count == 1 ? title : $"{title}\n\n{string.Join("\n", lines.Select(l => $"- {l}"))}";
            var commit = await workspace.CommitAsync(project, user, message, null, token);
            // Like the App Builder's files, these need no build or database change.
            if (commit != head && environments.Info(project, EnvironmentSlug.Development).AppliedCommit == head)
                environments.MarkApplied(project, EnvironmentSlug.Development, commit);
            return new ConvertersSave(new ConvertersState(commit, next.Converters, next.Uses), []);
        }
    }

    /// <summary>A rename reads "Renamed A to B" rather than a removal and an addition.</summary>
    private static List<string> Describe(ConvertersFile before, ConvertersFile after, IReadOnlyDictionary<string, string> renames)
    {
        if (renames.Count == 0)
            return ConverterSettings.Describe(before, after);
        var kept = renames.Where(r => before.Converters.Any(c => c.Name == r.Key) && after.Converters.Any(c => c.Name == r.Value))
            .ToDictionary(r => r.Key, r => r.Value, StringComparer.Ordinal);
        // The old list with the renames made, so only real changes are described.
        var renamed = new ConvertersFile
        {
            Converters = [.. before.Converters.Select(c =>
            {
                if (!kept.TryGetValue(c.Name, out var now))
                    return c;
                var copy = ConverterSettings.Normalize(new ConvertersFile { Converters = [c] }).Converters[0];
                copy.Name = now;
                return copy;
            })]
        };
        return [.. kept.Select(r => $"Renamed {r.Key} to {r.Value}"), .. ConverterSettings.Describe(renamed, after)];
    }

    /// <summary>The used Converters whose output no longer fits a property that uses them.</summary>
    private List<ConverterIssue> OutputProblems(GearsProject project, ConvertersFile next)
    {
        if (next.Uses.Count == 0 || !File.Exists(Path.Combine(workspace.Root(project), ProjectWorkspace.SpecPath)))
            return [];
        var document = ExternalDataSources.Split(Datasets.Split(ModelMapper.Read(workspace.ReadSpec(project)), workspace.ReadDatasets(project)), workspace.ReadDataSources(project));
        List<ConverterIssue> issues = [];
        for (var i = 0; i < next.Converters.Count; i++)
        {
            var converter = next.Converters[i];
            var misfits = (from use in next.Uses
                           where use.Converters.Any(c => c.Converter == converter.Name)
                           let property = document.Models.FirstOrDefault(m => m.Name == use.Model)?.Properties.FirstOrDefault(p => p.Name == use.Property)
                           where property is not null && property.Type != converter.Output
                           select $"{use.Model}.{use.Property} ({property.Type})").ToList();
            if (misfits.Count > 0)
                issues.Add(new($"converters[{i}].output", $"It's used by {string.Join(", ", misfits.Take(3))}{(misfits.Count > 3 ? $" and {misfits.Count - 3} more" : "")}: remove it there first, or keep its output."));
        }
        return issues;
    }
}
