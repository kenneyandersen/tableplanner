using System.Globalization;
using TablePlanner.Core.Model;
using TablePlanner.Export.Tabular;

namespace TablePlanner.Export.Groups;

/// <summary>Writes the groups as CSV or Excel, one row per group, with preferences as group names.</summary>
public static class GroupExporter
{
    public static byte[] ToCsv(EventSetup setup) => CsvFile.Write(ToRows(setup));

    public static byte[] ToXlsx(EventSetup setup) =>
        XlsxFile.Write("Groups", ToRows(setup), new HashSet<int> { Columns(setup).IndexOf(GroupColumn.People) });

    /// <summary>The columns written: all of <see cref="GroupColumns.All"/>, but the parent group only with levels and names only when there are any.</summary>
    private static List<GroupColumn> Columns(EventSetup setup) =>
        GroupColumns.All.Where(c => (c != GroupColumn.Parent || setup.HasLevels()) && (c != GroupColumn.Names || setup.Groups.Any(g => g.Members.Count > 0))).ToList();

    /// <summary>
    /// The header row followed by one row per group. With levels, in tree order (each parent group before its
    /// subgroups), parent groups with an empty number of people.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> ToRows(EventSetup setup)
    {
        var columns = Columns(setup);
        var rows = new List<IReadOnlyList<string>> { columns.Select(GroupColumns.Header).ToArray() };
        foreach (var (group, _) in setup.InTreeOrder())
            rows.Add(columns.Select(column => Cell(setup, group, column)).ToArray());
        return rows;
    }

    private static string Cell(EventSetup setup, Group group, GroupColumn column) => column switch
    {
        GroupColumn.Name => group.Name,
        // By name, or by path when the name is used under several parents (the import reads both).
        GroupColumn.Parent => setup.ParentOf(group) is { } parent ? setup.DisplayName(parent) : "",
        GroupColumn.Names => string.Join("; ", group.Members.Select(m => m.Name)),
        GroupColumn.People => setup.HasChildren(group.Id) ? "" : group.PeopleCount.ToString(CultureInfo.InvariantCulture),
        GroupColumn.ContactPerson => group.ContactPerson ?? "",
        GroupColumn.DietaryInfo => group.DietaryInfo ?? "",
        GroupColumn.Colour => group.Colour ?? "",
        GroupColumn.Notes => group.Notes ?? "",
        _ => PreferenceName(setup, group, GroupColumns.PreferenceRank(column)),
    };

    private static string PreferenceName(EventSetup setup, Group group, int rank) =>
        rank <= group.PreferredGroupIds.Count && setup.FindGroup(group.PreferredGroupIds[rank - 1]) is { } preferred ? setup.DisplayName(preferred) : "";

    // ---- One row per person ----

    public static byte[] ToPersonCsv(EventSetup setup) => CsvFile.Write(ToPersonRows(setup));

    public static byte[] ToPersonXlsx(EventSetup setup)
    {
        var rows = ToPersonRows(setup);
        return XlsxFile.Write("People", rows, new HashSet<int> { rows[0].Count - 1 });
    }

    /// <summary>
    /// The header row followed by one row per named person: the group's path in "Level 1" … "Level 3", the person's
    /// name, ID, sign-up time, dietary requirements and allergies. Everyone has a row: a person without a name has an
    /// empty name and 1 in "People" (so the import counts them). Read back by the import wizard (it guesses these
    /// columns); groups' wishes, contact, colour and notes are only in the one-row-per-group export.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> ToPersonRows(EventSetup setup)
    {
        var depth = Math.Max(1, setup.Groups.Count == 0 ? 1 : setup.Groups.Max(setup.LevelOf));
        var rows = new List<IReadOnlyList<string>>
        {
            Enumerable.Range(1, depth).Select(l => $"Level {l}")
                .Concat(["Person", "Person ID", "Signed up", "Dietary requirements", "Allergies", "People"]).ToArray(),
        };
        string[] Row(IReadOnlyList<string> path, string person, string key, string signedUp, string diet, string allergies, string people) =>
            [.. Enumerable.Range(0, depth).Select(i => i < path.Count ? path[i] : ""), person, key, signedUp, diet, allergies, people];

        foreach (var (group, _) in setup.InTreeOrder().Where(x => !setup.HasChildren(x.Group.Id)))
        {
            var path = Core.Editing.GroupPaths.PathOf(setup, group);
            foreach (var person in group.Members)
                rows.Add(Row(path, person.Name, person.Key ?? "",
                    person.RegisteredAt is { } at ? at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "",
                    person.Dietary ?? "", person.Allergies ?? "", ""));
            // Everyone gets a row, also those without a name: an empty name and "1" in People (so the import counts them).
            for (var i = group.Members.Count; i < group.PeopleCount; i++)
                rows.Add(Row(path, "", "", "", "", "", "1"));
        }
        return rows;
    }
}
