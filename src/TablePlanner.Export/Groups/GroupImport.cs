using TablePlanner.Core.Editing;
using TablePlanner.Core.Model;
using TablePlanner.Core.Serialization;

namespace TablePlanner.Export.Groups;

public enum GroupImportMode
{
    /// <summary>Update groups with the same name, add the others, keep groups that are not in the file.</summary>
    Merge,

    /// <summary>Like <see cref="Merge"/>, but groups that are not in the file are removed.</summary>
    Replace,
}

public enum GroupChangeKind
{
    Added,
    Updated,
    Unchanged,
    Removed,
}

/// <summary>What happens to one group. <see cref="Details"/> lists what changed for an updated group, e.g. "People 4 → 6".</summary>
public sealed record GroupChange(string Name, GroupChangeKind Kind, int PeopleCount, IReadOnlyList<string> Details);

public sealed class GroupImportResult
{
    public GroupImportResult(IReadOnlyList<GroupChange> changes, IReadOnlyList<ImportMessage> errors, IReadOnlyList<ImportMessage> warnings)
    {
        Changes = changes;
        Errors = errors;
        Warnings = warnings;
    }

    public IReadOnlyList<GroupChange> Changes { get; }

    /// <summary>Problems in the file. Rows with errors are skipped.</summary>
    public IReadOnlyList<ImportMessage> Errors { get; }

    public IReadOnlyList<ImportMessage> Warnings { get; }

    public int Count(GroupChangeKind kind) => Changes.Count(c => c.Kind == kind);

    public bool HasChanges => Changes.Any(c => c.Kind != GroupChangeKind.Unchanged);
}

/// <summary>
/// Applies the groups of a file to a project. Groups are matched by their path from the top (ignoring case and extra
/// spaces; by name for a file without parent groups) and keep their IDs, so pins, plans and preferences stay valid.
/// For an existing group, only the columns present in the file are changed.
/// </summary>
public static class GroupImport
{
    /// <summary>What <see cref="Apply"/> would do, without changing the project.</summary>
    public static GroupImportResult Preview(EventProject project, GroupFile file, GroupImportMode mode)
    {
        var copy = ProjectSerializer.Deserialize(ProjectSerializer.Serialize(project)).Project
            ?? throw new InvalidOperationException("The project could not be copied.");
        return Apply(copy, file, mode);
    }

    public static GroupImportResult Apply(EventProject project, GroupFile file, GroupImportMode mode)
    {
        var setup = project.Setup;
        var warnings = file.Warnings.ToList();
        var before = setup.Groups.ToDictionary(g => g.Id, Snapshot.Of);
        var hasParents = file.Columns.Contains(GroupColumn.Parent);

        // Groups are matched by their path from the top (names need only be unique under their parent): e.g. a row
        // "Fri placering" in "Defence › Mobile" is that group, not another "Fri placering". A file without parent groups
        // (one group per row) matches by name where the name is used once.
        var existingByPath = setup.Groups.GroupBy(g => PathKey(GroupPaths.PathOf(setup, g))).ToDictionary(g => g.Key, g => g.First());
        var paths = PathsOf(file, setup);

        // Update or add the groups in the file.
        var imported = new List<(ImportedGroup Row, Group Group)>();
        foreach (var row in file.Groups)
        {
            var path = paths[row];
            var group = existingByPath.GetValueOrDefault(PathKey(path));
            if (group is null && !hasParents && setup.Groups.Where(g => GroupTree.SameName(g.Name, row.Name)).ToList() is [var only])
                group = only;
            if (group is not null)
                Update(group, row, file.Columns);
            else
            {
                group = new Group { Name = row.Name, PeopleCount = row.PeopleCount };
                Update(group, row, file.Columns);
                setup.Groups.Add(group);
            }
            imported.Add((row, group));
        }
        var importedByPath = imported.GroupBy(i => PathKey(paths[i.Row])).ToDictionary(g => g.Key, g => g.First().Group);

        // Remove the groups that are not in the file. A group whose row has errors is kept as it is.
        var removed = new List<GroupChange>();
        if (mode == GroupImportMode.Replace)
        {
            var inFile = imported.Select(i => i.Group.Id).ToHashSet();
            var skipped = file.SkippedNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var group in setup.Groups.Where(g => !inFile.Contains(g.Id)).ToList())
            {
                if (skipped.Contains(group.Name.Trim()))
                {
                    warnings.Add(new(null, $"'{group.Name}' is kept as it is, because its row has errors."));
                    continue;
                }
                SetupOperations.RemoveGroup(project, group.Id);
                removed.Add(new GroupChange(group.Name, GroupChangeKind.Removed, group.PeopleCount, []));
            }
        }

        // The file's names for its levels (its column headings), unless the project has named them already.
        if (file.LevelNames.Any(n => n.Length > 0) && setup.LevelNames.All(string.IsNullOrWhiteSpace))
            setup.LevelNames = [.. file.LevelNames];

        // Parent groups (levels) are resolved once all groups exist too, by path. A row with an empty parent goes to the top level.
        if (hasParents)
        {
            foreach (var (row, group) in imported)
            {
                Guid? parentId = null;
                var path = paths[row];
                if (row.Parent is { } parentText && path.Count > 1)
                {
                    var parentPath = path.Take(path.Count - 1).ToList();
                    var parent = importedByPath.GetValueOrDefault(PathKey(parentPath)) ?? existingByPath.GetValueOrDefault(PathKey(parentPath));
                    if (parent is null)
                        warnings.Add(new(row.RowNumber, $"'{row.Name}' belongs to '{parentText}', but there is no such group. It is put at the top level."));
                    else if (!setup.CanMoveUnder(group.Id, parent.Id))
                        warnings.Add(new(row.RowNumber, $"'{row.Name}' cannot go in '{parentText}': a group cannot be inside itself, and there can be at most {GroupTree.MaxLevels} levels. It is put at the top level."));
                    else
                        parentId = parent.Id;
                }
                if (parentId is { } p)
                    SetupOperations.SetParent(project, group.Id, p);
                else
                    group.ParentId = null;
            }
        }

        // Names: the file's list replaces the group's (people with the same name keep their ID). Names given for a parent
        // group go to its "Fri placering" subgroup. The number of people grows if there are more names.
        if (file.Columns.Contains(GroupColumn.Names))
            foreach (var (row, group) in imported)
            {
                var names = row.Names ?? [];
                if (setup.HasChildren(group.Id))
                {
                    if (names.Count > 0)
                    {
                        var holder = SetupOperations.HolderFor(project, group);
                        SetupOperations.AddPeople(project, holder.Id, names.Where(n => !holder.Members.Any(m => string.Equals(m.Name, n, StringComparison.OrdinalIgnoreCase))));
                    }
                    continue;
                }
                // A person from a person row brings their ID, sign-up time, diet and allergies; the same person already in
                // the group (same ID, or else same name) keeps their app ID.
                var old = group.Members.ToList();
                var details = (row.People ?? []).ToList();
                group.Members = names.Select(name =>
                {
                    var detail = details.FirstOrDefault(d => d.Name == name);
                    if (detail is not null)
                        details.Remove(detail);
                    var same = (detail?.Key is { } key ? old.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase)) : null)
                        ?? old.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (same is not null)
                        old.Remove(same);
                    return new Person
                    {
                        Id = same?.Id ?? Guid.NewGuid(),
                        Name = name,
                        Key = detail?.Key ?? same?.Key,
                        RegisteredAt = detail?.RegisteredAt ?? same?.RegisteredAt,
                        Dietary = detail is not null ? detail.Dietary : same?.Dietary,
                        Allergies = detail is not null ? detail.Allergies : same?.Allergies,
                    };
                }).ToList();
                group.PeopleCount = Math.Max(group.PeopleCount, group.Members.Count);
            }

        // Preferences are resolved once all groups exist, so a group may prefer one further down the file. A preference
        // is a group's name, or its path ("Defence › Headquarters") when the name is used under several parents.
        if (file.HasPreferences)
        {
            foreach (var (row, group) in imported)
            {
                var preferred = new List<Guid>();
                foreach (var name in row.Preferences)
                {
                    var other = FindPreferred(setup, group, name, out var ambiguous);
                    if (other is null)
                        warnings.Add(new(row.RowNumber, ambiguous
                            ? $"'{row.Name}' would like to sit with '{name}', but several groups have that name. Write it with its path, e.g. '{GroupPaths.Format(GroupPaths.PathOf(setup, setup.Groups.First(g => GroupTree.SameName(g.Name, name))))}'. It is left out."
                            : $"'{row.Name}' would like to sit with '{name}', but there is no group with that name. It is left out."));
                    else if (other.Id == group.Id)
                        warnings.Add(new(row.RowNumber, $"'{row.Name}' lists itself as a preference. It is left out."));
                    else if (!preferred.Contains(other.Id))
                        preferred.Add(other.Id);
                }
                group.PreferredGroupIds = preferred.Take(Group.MaxPreferences).ToList();
            }
        }

        var changes = imported.Select(i => Describe(i.Group, before.GetValueOrDefault(i.Group.Id))).Concat(removed).ToList();
        return new GroupImportResult(changes, file.Errors, warnings);
    }

    /// <summary>A path as a key: names joined, case and extra spaces ignored.</summary>
    private static string PathKey(IReadOnlyList<string> path) =>
        string.Join("\u0001", path.Select(n => string.Join(' ', n.Split(default(char[]), StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant()));

    /// <summary>
    /// Each row's full path: its parent group as written (a path "Defence › Mobile", or a name: the row in the file
    /// with that name, else the project's group with that name, when there is one) and its own name.
    /// </summary>
    private static Dictionary<ImportedGroup, IReadOnlyList<string>> PathsOf(GroupFile file, EventSetup setup)
    {
        var paths = new Dictionary<ImportedGroup, IReadOnlyList<string>>(ReferenceEqualityComparer.Instance);
        IReadOnlyList<string> Resolve(ImportedGroup row, int depth)
        {
            if (paths.TryGetValue(row, out var known))
                return known;
            IReadOnlyList<string> parentPath = [];
            if (row.Parent is { } text && GroupPaths.Parse(text) is { Count: > 0 } parts)
            {
                if (parts.Count > 1 || depth > GroupTree.MaxLevels)
                    parentPath = parts;
                else if (file.Groups.Where(g => g != row && GroupTree.SameName(g.Name, parts[0])).ToList() is [var parentRow])
                    parentPath = Resolve(parentRow, depth + 1);
                else if (setup.Groups.Where(g => GroupTree.SameName(g.Name, parts[0])).ToList() is [var existing])
                    parentPath = GroupPaths.PathOf(setup, existing);
                else
                    parentPath = parts;
            }
            var path = (IReadOnlyList<string>)[.. parentPath, row.Name];
            paths[row] = path;
            return path;
        }
        foreach (var row in file.Groups)
            Resolve(row, 0);
        return paths;
    }

    /// <summary>
    /// The group a preference names: by path ("Defence › Headquarters"), or by name when one group has it; if several
    /// do, the one nearest <paramref name="from"/> (under the same parent, then the same top group). Null when there is
    /// none, with <paramref name="ambiguous"/> telling whether several groups have the name.
    /// </summary>
    private static Group? FindPreferred(EventSetup setup, Group from, string text, out bool ambiguous)
    {
        ambiguous = false;
        var parts = GroupPaths.Parse(text);
        if (parts.Count > 1)
            return setup.FindByPath(parts);
        var named = setup.Groups.Where(g => g != from && GroupTree.SameName(g.Name, text)).ToList();
        if (named.Count <= 1)
            return named.FirstOrDefault();
        var near = named.Where(g => g.ParentId == from.ParentId).ToList();
        if (near.Count != 1)
            near = named.Where(g => setup.TopOf(g) == setup.TopOf(from)).ToList();
        if (near.Count == 1)
            return near[0];
        ambiguous = true;
        return null;
    }
    private static void Update(Group group, ImportedGroup row, IReadOnlySet<GroupColumn> columns)
    {
        group.Name = row.Name;
        group.PeopleCount = row.PeopleCount;
        if (columns.Contains(GroupColumn.ContactPerson))
            group.ContactPerson = row.ContactPerson;
        if (columns.Contains(GroupColumn.DietaryInfo))
            group.DietaryInfo = row.DietaryInfo;
        if (columns.Contains(GroupColumn.Colour))
            group.Colour = row.Colour;
        if (columns.Contains(GroupColumn.Notes))
            group.Notes = row.Notes;
    }

    private static GroupChange Describe(Group group, Snapshot? before)
    {
        if (before is null)
            return new GroupChange(group.Name, GroupChangeKind.Added, group.PeopleCount, []);

        var details = new List<string>();
        if (before.Name != group.Name)
            details.Add($"Name '{before.Name}' → '{group.Name}'");
        if (before.PeopleCount != group.PeopleCount)
            details.Add($"People {before.PeopleCount} → {group.PeopleCount}");
        if (before.ContactPerson != group.ContactPerson)
            details.Add("Contact person");
        if (before.DietaryInfo != group.DietaryInfo)
            details.Add("Dietary info");
        if (before.Colour != group.Colour)
            details.Add("Colour");
        if (before.Notes != group.Notes)
            details.Add("Notes");
        if (before.Names != NamesKey(group))
            details.Add("Names");
        if (before.ParentId != group.ParentId)
            details.Add("Parent group");
        if (!before.Preferences.SequenceEqual(group.PreferredGroupIds))
            details.Add("Preferences");

        return new GroupChange(group.Name, details.Count == 0 ? GroupChangeKind.Unchanged : GroupChangeKind.Updated, group.PeopleCount, details);
    }


    /// <summary>The group's names in order, for noticing a change.</summary>
    // Names and what is known about each person, so a change of e.g. allergies shows as a change of the group's people.
    private static string NamesKey(Group group) => string.Join('|', group.Members.Select(m => $"{m.Name}/{m.Key}/{m.RegisteredAt:O}/{m.Dietary}/{m.Allergies}"));

    private sealed record Snapshot(string Name, int PeopleCount, string? ContactPerson, string? DietaryInfo, string? Colour, string? Notes, IReadOnlyList<Guid> Preferences, Guid? ParentId, string Names)
    {
        public static Snapshot Of(Group g) =>
            new(g.Name, g.PeopleCount, g.ContactPerson, g.DietaryInfo, g.Colour, g.Notes, g.PreferredGroupIds.ToList(), g.ParentId, NamesKey(g));
    }
}
