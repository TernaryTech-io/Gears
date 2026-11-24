namespace Ternary.Gears.Automation;

/// <summary>A group of pipelines or workflows, as the Studio lists them: its name, its items in order, and whether it's Gears' own (System).</summary>
public sealed record AutomationGroup(string Name, IReadOnlyList<string> Items, bool System);

/// <summary>A group as the file keeps it.</summary>
public sealed class AutomationGroupEntry
{
    public string Name { get; set; } = string.Empty;
    public List<string> Items { get; set; } = [];
}

/// <summary>The groups file: the pipelines' groups and the workflows', each in order.</summary>
public sealed class AutomationGroupsFile
{
    public List<AutomationGroupEntry> Pipelines { get; set; } = [];
    public List<AutomationGroupEntry> Workflows { get; set; } = [];
}

/// <summary>
/// Pipelines' and workflows' groups (<c>.gears/groups.json</c>): how the Studio's lists are
/// organized, one level deep, each group's items in order; an item in none is listed as
/// ungrouped. Neither the app nor the Worker reads the file, so a change needs no build. Every
/// project has the <see cref="SystemGroup"/>, first: Gears' own pre-built pipelines and workflows
/// go there (later); it can't be renamed or removed, and items aren't moved into or out of it.
/// </summary>
public static class AutomationGroups
{
    /// <summary>The file, beside the pipelines' and workflows' folders.</summary>
    public const string Path = ".gears/groups.json";

    /// <summary>The group Gears keeps for its own.</summary>
    public const string SystemGroup = "System";

    /// <summary>The longest name a group has.</summary>
    public const int MaxName = 50;

    /// <summary>The file's groups; none when it's missing.</summary>
    public static AutomationGroupsFile Parse(string? json) => Views.AppBuilderRules.Parse<AutomationGroupsFile>(json, Path);

    /// <summary>The file in a working copy.</summary>
    public static AutomationGroupsFile Read(string root)
    {
        var file = System.IO.Path.Combine(root, Path);
        return Parse(File.Exists(file) ? File.ReadAllText(file) : null);
    }

    /// <summary>Writes the file to a working copy (removed when it holds no group but the empty System ones).</summary>
    public static void Write(string root, AutomationGroupsFile groups)
    {
        var file = System.IO.Path.Combine(root, Path);
        static bool Empty(List<AutomationGroupEntry> list) => list.All(g => g.Name == SystemGroup && g.Items.Count == 0);
        if (Empty(groups.Pipelines) && Empty(groups.Workflows))
        {
            if (File.Exists(file))
                File.Delete(file);
            return;
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, Views.AppBuilderRules.Serialize(groups));
    }

    /// <summary>One kind's list in the file: <c>pipelines</c> or <c>workflows</c>.</summary>
    public static List<AutomationGroupEntry> Of(AutomationGroupsFile file, string kind)
        => kind == "workflows" ? file.Workflows : file.Pipelines;

    /// <summary>
    /// The groups as the Studio shows them, for the items there are: System first (always), then
    /// the file's groups in their order, each item once (its first group), under the name it has
    /// now; names the file has that are gone are left out.
    /// </summary>
    public static IReadOnlyList<AutomationGroup> Arrange(IEnumerable<AutomationGroupEntry> saved, IReadOnlyCollection<string> names)
    {
        var byName = names.ToDictionary(n => n, StringComparer.OrdinalIgnoreCase);
        HashSet<string> placed = new(StringComparer.OrdinalIgnoreCase);
        List<AutomationGroup> groups = [];
        var entries = saved.ToList();
        var system = entries.FirstOrDefault(g => g.Name == SystemGroup);
        IEnumerable<AutomationGroupEntry> ordered = [system ?? new AutomationGroupEntry { Name = SystemGroup }, .. entries.Where(g => g.Name != SystemGroup)];
        foreach (var entry in ordered)
        {
            if (string.IsNullOrWhiteSpace(entry.Name) || groups.Any(g => g.Name.Equals(entry.Name, StringComparison.OrdinalIgnoreCase)))
                continue;
            List<string> items = [];
            foreach (var item in entry.Items)
                if (byName.TryGetValue(item, out var name) && placed.Add(name))
                    items.Add(name);
            groups.Add(new AutomationGroup(entry.Name, items, entry.Name == SystemGroup));
        }
        return groups;
    }

    /// <summary>
    /// What's wrong with a new arrangement of one kind's groups (<paramref name="groups"/>, as the
    /// Studio sends them) against what it was (<paramref name="before"/>): a group without a name,
    /// or one taken twice; an item that doesn't exist, or in two groups; and the System group
    /// renamed, removed or its items changed. Empty when it's fine.
    /// </summary>
    public static IEnumerable<string> Problems(IReadOnlyList<AutomationGroupEntry> groups, IReadOnlyList<AutomationGroup> before, IReadOnlyCollection<string> names)
    {
        HashSet<string> seenGroups = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenItems = new(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var name = group.Name?.Trim() ?? string.Empty;
            if (name.Length is 0 or > MaxName)
                yield return $"A group's name has 1 to {MaxName} characters.";
            else if (name.Equals("Ungrouped", StringComparison.OrdinalIgnoreCase) || (name.Equals(SystemGroup, StringComparison.OrdinalIgnoreCase) && name != SystemGroup))
                yield return $"'{name}' can't be a group's name.";
            else if (!seenGroups.Add(name))
                yield return $"There are two groups named {name}.";
            foreach (var item in group.Items ?? [])
            {
                if (!names.Contains(item, StringComparer.OrdinalIgnoreCase))
                    yield return $"There's nothing named {item} to put in {name}.";
                else if (!seenItems.Add(item))
                    yield return $"{item} is in two groups.";
            }
        }
        var system = before.FirstOrDefault(g => g.System)?.Items ?? [];
        var sent = groups.FirstOrDefault(g => g.Name == SystemGroup);
        if (sent is null)
            yield return $"The {SystemGroup} group stays: it's Gears' own.";
        else if (!sent.Items.SequenceEqual(system, StringComparer.OrdinalIgnoreCase))
            yield return $"Items aren't moved into or out of the {SystemGroup} group: it's Gears' own.";
    }

    /// <summary>Follows a rename in one kind's groups (an item keeps its place). Returns whether the file changed.</summary>
    public static bool Rename(string root, string kind, string from, string to)
    {
        var file = Read(root);
        var changed = false;
        foreach (var group in Of(file, kind))
            for (var i = 0; i < group.Items.Count; i++)
                if (group.Items[i].Equals(from, StringComparison.OrdinalIgnoreCase))
                {
                    group.Items[i] = to;
                    changed = true;
                }
        if (changed)
            Write(root, file);
        return changed;
    }

    /// <summary>Puts one of Gears' own items (a storage's Index pipeline) in the System group, last. Returns whether the file changed.</summary>
    public static bool AddToSystem(string root, string kind, string name)
    {
        var file = Read(root);
        var list = Of(file, kind);
        if (list.Any(g => g.Items.Contains(name, StringComparer.OrdinalIgnoreCase)))
            return false;
        var system = list.FirstOrDefault(g => g.Name == SystemGroup);
        if (system is null)
            list.Insert(0, system = new AutomationGroupEntry { Name = SystemGroup });
        system.Items.Add(name);
        Write(root, file);
        return true;
    }

    /// <summary>Takes a deleted item out of one kind's groups. Returns whether the file changed.</summary>
    public static bool Remove(string root, string kind, string name)
    {
        var file = Read(root);
        var changed = false;
        foreach (var group in Of(file, kind))
            changed |= group.Items.RemoveAll(i => i.Equals(name, StringComparison.OrdinalIgnoreCase)) > 0;
        if (changed)
            Write(root, file);
        return changed;
    }
}
