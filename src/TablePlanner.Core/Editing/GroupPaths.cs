using TablePlanner.Core.Model;

namespace TablePlanner.Core.Editing;

/// <summary>
/// A rule for a group's place, saved from cleaning up group names (on the Groups page) and used on the next import:
/// the group at <see cref="From"/> (its path from the top, as imported) goes to <see cref="To"/>. E.g. "Defence ›
/// Mobile (Team Phoenix)" → "Defence › Mobile › Team Phoenix", or "GBS › GRIT (og kanel)" → "GBS › GRIT".
/// </summary>
public sealed record GroupNameRule(IReadOnlyList<string> From, IReadOnlyList<string> To);

/// <summary>
/// Paths of groups ("Defence › Mobile › Team Phoenix"): reading and writing them, suggesting how a name that holds two
/// levels splits ("Mobile (Team Phoenix)"), moving a group to a path (which renames, moves, splits or merges it) and
/// rules that do the same on a later import.
/// </summary>
public static class GroupPaths
{
    public const string Separator = " › ";

    /// <summary>The names in a path typed as "A › B › C" (or with "&gt;"), trimmed, empty ones left out.</summary>
    public static IReadOnlyList<string> Parse(string text) =>
        [.. text.Split(['›', '>'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    public static string Format(IEnumerable<string> path) => string.Join(Separator, path);

    /// <summary>The group's path from the top, e.g. ["Defence", "Mobile (Team Phoenix)"].</summary>
    public static IReadOnlyList<string> PathOf(EventSetup setup, Group group) =>
        [.. setup.AncestorsOf(group).AsEnumerable().Reverse().Select(g => g.Name).Append(group.Name)];

    /// <summary>
    /// The path as it would be in a guest list: names made unique by the import ("X (Parent)" when X is used under
    /// another parent too) get their plain name back, so a rule saved from it matches the next import.
    /// </summary>
    public static IReadOnlyList<string> AsImported(IReadOnlyList<string> path) =>
        [.. path.Select((name, i) => i > 0 && name.EndsWith($" ({path[i - 1]})", StringComparison.OrdinalIgnoreCase)
            ? name[..^($" ({path[i - 1]})".Length)].TrimEnd() : name)];

    /// <summary>The kinds of names that hold two levels, for suggestions.</summary>
    public enum SplitKind
    {
        /// <summary>"Mobile (Team Phoenix)": the part in brackets is the subgroup. Also "(Cura) Projects and Services".</summary>
        Brackets,

        /// <summary>"Insight, DNA".</summary>
        Comma,

        /// <summary>"GRIT - Service Desk", "Group MarCom // Content", "P&amp;C/People Services", "Team: Group MarCom".</summary>
        Dash,
    }

    /// <summary>
    /// How a group's name might split into two levels, or null. A part equal to the parent's name is dropped
    /// ("(Defence) Product Management" under Defence is just "Product Management").
    /// </summary>
    public static (SplitKind Kind, IReadOnlyList<string> Parts)? Suggest(string name, string? parentName)
    {
        name = name.Trim();
        IReadOnlyList<string>? parts = null;
        SplitKind kind;
        if (System.Text.RegularExpressions.Regex.Match(name, @"^(?<a>[^()]+?)\s*\(\s*(?<b>[^()]+?)\s*\)$") is { Success: true } trailing)
            (kind, parts) = (SplitKind.Brackets, [trailing.Groups["a"].Value, trailing.Groups["b"].Value]);
        else if (System.Text.RegularExpressions.Regex.Match(name, @"^\(\s*(?<a>[^()]+?)\s*\)\s*(?<b>[^()]+)$") is { Success: true } leading)
            (kind, parts) = (SplitKind.Brackets, [leading.Groups["a"].Value, leading.Groups["b"].Value.Trim()]);
        else if (name.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) is { Length: 2 } comma)
            (kind, parts) = (SplitKind.Comma, comma);
        else if (System.Text.RegularExpressions.Regex.Split(name, @"\s+-\s+|\s*//\s*|\s*/\s*|:\s+") is { Length: 2 } dash
                 && dash.All(p => p.Trim().Length > 0))
            (kind, parts) = (SplitKind.Dash, [.. dash.Select(p => p.Trim())]);
        else
            return null;

        var kept = parts.Where(p => parentName is null || !Same(p, parentName)).ToList();
        if (kept.Count == 0 || (kept.Count == 1 && Same(kept[0], name)))
            return null;
        return (kind, kept);
    }

    /// <summary>
    /// Moves a group to a path (from the top): the groups above it are found by name or made, and the group is renamed
    /// to the last name. If a group already has that path, the two are merged (people, numbers, names, wishes, seats).
    /// Parent groups left empty are removed. Returns the group now at the path.
    /// </summary>
    public static Group MoveTo(EventProject project, Guid groupId, IReadOnlyList<string> path)
    {
        var setup = project.Setup;
        var group = setup.FindGroup(groupId) ?? throw new ArgumentException("Unknown group.", nameof(groupId));
        if (path.Count == 0)
            throw new ArgumentException("A path needs at least one name.", nameof(path));
        if (path.Count > GroupTree.MaxLevels)
            throw new InvalidOperationException($"'{Format(path)}' has more than {GroupTree.MaxLevels} levels.");
        var oldParent = setup.ParentOf(group);
        var inside = setup.DescendantsOf(groupId).Select(g => g.Id).Append(groupId).ToHashSet();

        // The groups above it: found by name under each other (or made).
        Group? parent = null;
        foreach (var name in path.Take(path.Count - 1))
        {
            var found = ChildNamed(setup, parent, name, inside);
            if (found is null)
            {
                // Made at the top and then moved under its parent, so a parent that had people of its own passes them
                // to its "Fri placering" subgroup (a parent group has none).
                found = new Group { Name = UniqueName(setup, name, parent), PeopleCount = 0 };
                setup.Groups.Add(found);
                if (parent is not null)
                    SetupOperations.SetParent(project, found.Id, parent.Id);
            }
            parent = found;
        }

        Group result;
        if (ChildNamed(setup, parent, path[^1], inside) is { } existing)
        {
            Merge(project, group, existing);
            result = existing;
        }
        else
        {
            if (!Same(group.Name, path[^1]))
                group.Name = UniqueName(setup, path[^1], parent, group);
            if (group.ParentId != parent?.Id)
                SetupOperations.SetParent(project, group.Id, parent?.Id);
            result = group;
        }
        RemoveIfEmpty(project, oldParent);
        return result;
    }

    /// <summary>
    /// Merges one group into another (e.g. by dragging it onto it on the Groups page): its people, numbers, names, notes,
    /// wishes, seats and subgroups go to <paramref name="intoId"/>, which gets <paramref name="name"/> (made unique
    /// among its siblings). Returns the merged group. Throws when a group would be merged into itself or a group of its own.
    /// </summary>
    public static Group MergeInto(EventProject project, Guid fromId, Guid intoId, string name)
    {
        var setup = project.Setup;
        var from = setup.FindGroup(fromId) ?? throw new ArgumentException("Unknown group.", nameof(fromId));
        var into = setup.FindGroup(intoId) ?? throw new ArgumentException("Unknown group.", nameof(intoId));
        if (fromId == intoId || setup.DescendantsOf(fromId).Any(g => g.Id == intoId))
            throw new InvalidOperationException($"'{from.Name}' cannot be merged into a group of its own.");
        var oldParent = setup.ParentOf(from);
        if (!string.IsNullOrWhiteSpace(name) && !Same(into.Name, name))
            into.Name = UniqueName(setup, name.Trim(), setup.ParentOf(into), into);
        Merge(project, from, into);
        RemoveIfEmpty(project, oldParent);
        return into;
    }

    /// <summary>Puts <paramref name="from"/> into <paramref name="into"/>: people, numbers, names, notes, wishes, seats, subgroups.</summary>
    private static void Merge(EventProject project, Group from, Group into)
    {
        var setup = project.Setup;
        foreach (var child in setup.ChildrenOf(from.Id).ToList())
            SetupOperations.SetParent(project, child.Id, into.Id); // a bottom group with people passes them to its "Fri placering"
        // Subgroups with the same name (e.g. both had a "Fri placering", or both a "Team Phoenix") become one.
        foreach (var same in setup.ChildrenOf(into.Id).GroupBy(c => Normal(c.Name).ToLowerInvariant()).Where(g => g.Count() > 1).ToList())
            foreach (var extra in same.Skip(1))
                Merge(project, extra, same.First());
        if (from.PeopleCount > 0 || from.Members.Count > 0)
        {
            // People go to the group itself, or to its "Fri placering" subgroup when it is a parent.
            var holder = setup.HasChildren(into.Id) ? SetupOperations.HolderFor(project, into) : into;
            holder.PeopleCount += Math.Max(from.PeopleCount, from.Members.Count);
            holder.Members.AddRange(from.Members);
            holder.DietaryInfo = string.Join("; ", new[] { holder.DietaryInfo, from.DietaryInfo }.Where(t => !string.IsNullOrWhiteSpace(t)));
            holder.Notes = string.Join("; ", new[] { holder.Notes, from.Notes }.Where(t => !string.IsNullOrWhiteSpace(t)));
            if (holder.DietaryInfo.Length == 0) holder.DietaryInfo = null;
            if (holder.Notes?.Length == 0) holder.Notes = null;
            holder.ContactPerson ??= from.ContactPerson;
            foreach (var preferred in from.PreferredGroupIds.Where(p => p != holder.Id && !holder.PreferredGroupIds.Contains(p)))
                if (holder.PreferredGroupIds.Count < Group.MaxPreferences)
                    holder.PreferredGroupIds.Add(preferred);
            project.CurrentAssignment.Seats = [.. project.CurrentAssignment.Seats.Select(s => s.GroupId == from.Id ? s with { GroupId = holder.Id } : s)];
            foreach (var other in setup.Groups)
                for (var i = 0; i < other.PreferredGroupIds.Count; i++)
                    if (other.PreferredGroupIds[i] == from.Id)
                        other.PreferredGroupIds[i] = holder.Id;
        }
        from.Members = [];
        from.PeopleCount = 0;
        SetupOperations.RemoveGroup(project, from.Id);
        foreach (var other in setup.Groups)
            other.PreferredGroupIds = [.. other.PreferredGroupIds.Distinct().Where(p => p != other.Id)];
    }

    /// <summary>A parent group left without subgroups and people (after its groups moved away) is removed.</summary>
    private static void RemoveIfEmpty(EventProject project, Group? group)
    {
        while (group is not null && project.Setup.Groups.Contains(group) && !project.Setup.HasChildren(group.Id)
               && group.PeopleCount <= 0 && group.Members.Count == 0)
        {
            var parent = project.Setup.ParentOf(group);
            SetupOperations.RemoveGroup(project, group.Id);
            group = parent;
        }
    }

    /// <summary>The child of <paramref name="parent"/> (or a top-level group) called <paramref name="name"/>, also as "name (Parent)" (how older imports made names unique).</summary>
    private static Group? ChildNamed(EventSetup setup, Group? parent, string name, IReadOnlySet<Guid> except) =>
        setup.Groups.FirstOrDefault(g => g.ParentId == parent?.Id && !except.Contains(g.Id)
            && (Same(g.Name, name) || (parent is not null && Same(g.Name, $"{name} ({parent.Name})"))));

    /// <summary>The name, or "name 2", … when another group under the same parent has it (names are unique among siblings).</summary>
    private static string UniqueName(EventSetup setup, string name, Group? parent, Group? self = null)
    {
        bool Taken(string n) => setup.Groups.Any(g => g != self && g.ParentId == parent?.Id && Same(g.Name, n));
        if (!Taken(name))
            return name;
        for (var n = 2; ; n++)
            if (!Taken($"{name} {n}"))
                return $"{name} {n}";
    }

    // ---- Rules ----

    /// <summary>A path after the rules: the rule for it (by names, case and spaces ignored), followed on if that leads to another rule.</summary>
    public static IReadOnlyList<string> Apply(IReadOnlyList<GroupNameRule> rules, IReadOnlyList<string> path)
    {
        for (var step = 0; step < 10; step++)
        {
            var rule = rules.FirstOrDefault(r => SamePath(r.From, path));
            if (rule is null || SamePath(rule.To, path))
                return path;
            path = rule.To;
        }
        return path;
    }

    /// <summary>The rules with a new one added: it replaces one for the same path, and rules leading to its start now lead to its end.</summary>
    public static List<GroupNameRule> WithRule(IEnumerable<GroupNameRule> rules, GroupNameRule rule)
    {
        var list = rules.Where(r => !SamePath(r.From, rule.From))
            .Select(r => SamePath(r.To, rule.From) ? r with { To = rule.To } : r)
            .Where(r => !SamePath(r.From, r.To))
            .ToList();
        if (!SamePath(rule.From, rule.To))
            list.Add(rule);
        return list;
    }

    public static bool SamePath(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
        a.Count == b.Count && a.Zip(b).All(x => Same(x.First, x.Second));

    private static bool Same(string a, string b) => string.Equals(Normal(a), Normal(b), StringComparison.OrdinalIgnoreCase);

    private static string Normal(string name) => string.Join(' ', name.Split(default(char[]), StringSplitOptions.RemoveEmptyEntries));
}
