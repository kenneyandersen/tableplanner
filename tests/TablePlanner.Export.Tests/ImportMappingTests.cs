using TablePlanner.Core.Model;
using TablePlanner.Core.Validation;
using TablePlanner.Export.Groups;

namespace TablePlanner.Export.Tests;

public class ImportMappingTests
{
    /// <summary>Reads an example the way the wizard does with its guesses: first sheet with rows, guessed header row and roles.</summary>
    private static (GroupFile File, List<ColumnRole> Roles, int HeaderRow) Read(string name)
    {
        var bytes = ImportExamples.All()[name];
        var sheets = ImportMapping.ReadSheets(name, bytes);
        var sheet = sheets.FirstOrDefault(s => s.Rows.Count > 3) ?? sheets[0];
        var headerRow = ImportMapping.GuessHeaderRow(sheet.Rows);
        var data = ImportMapping.WithHeaderAt(sheet.Rows, headerRow);
        var roles = ImportMapping.Guess(data.Header);
        return (ImportMapping.Build(data, roles), roles, headerRow);
    }

    private static EventProject Import(GroupFile file, EventProject? into = null)
    {
        var project = into ?? new EventProject();
        GroupImport.Apply(project, file, GroupImportMode.Merge);
        return project;
    }

    private static Group Named(EventProject project, string name) => project.Setup.Groups.Single(g => g.Name == name);

    [Fact]
    public void Danish_headers_are_recognised()
    {
        var roles = ImportMapping.Guess(["Afdeling", "Team", "Underteam", "Navn", "Kost", "Antal", "Telefon"]);

        Assert.Equal([ColumnRole.Level1, ColumnRole.Level2, ColumnRole.Level3, ColumnRole.PersonName, ColumnRole.DietaryInfo, ColumnRole.People, ColumnRole.Ignore], roles);
    }

    [Fact]
    public void Name_is_the_group_in_a_plain_group_list_and_a_person_next_to_a_group_column()
    {
        Assert.Equal([ColumnRole.GroupName, ColumnRole.People], ImportMapping.Guess(["Name", "People"]));
        Assert.Equal([ColumnRole.GroupName, ColumnRole.PersonName], ImportMapping.Guess(["Gruppe", "Navn"]));
    }

    [Fact]
    public void The_apps_own_export_is_read_as_before()
    {
        var (file, roles, headerRow) = Read("1 groups in the app's format.csv");

        Assert.Equal(1, headerRow);
        Assert.Equal(ColumnRole.GroupName, roles[0]);
        Assert.Empty(file.Errors);
        var project = Import(file);
        var example = Core.ExampleProject.Create();
        Assert.Equal(example.Setup.Groups.Select(g => (g.Name, g.PeopleCount)), project.Setup.Groups.Select(g => (g.Name, g.PeopleCount)));
    }

    [Fact]
    public void People_with_three_levels_make_a_tree_with_names_and_other_groups()
    {
        var (file, _, _) = Read("2 people with 3 levels.xlsx");

        Assert.Empty(file.Errors);
        var project = Import(file);
        var setup = project.Setup;
        Assert.Empty(SetupValidator.Validate(setup).Errors);
        var keyAccounts = Named(project, "Key accounts");
        Assert.Equal("Salg › Nord › Key accounts", setup.PathOf(keyAccounts));
        Assert.Equal(["Anna Holm", "Bo Jensen"], keyAccounts.Members.Select(m => m.Name));
        Assert.Equal("Bo Jensen: vegetar", keyAccounts.DietaryInfo);
        // Carl is in team Nord, which has a subteam, so he goes to Nord's "Fri placering"; Frida, only in Salg, to Salg's.
        Assert.Equal(["Carl Nielsen"], setup.FindByPath(["Salg", "Nord", "Fri placering"])!.Members.Select(m => m.Name));
        Assert.Equal(["Frida Salgschef"], setup.FindByPath(["Salg", "Fri placering"])!.Members.Select(m => m.Name));
        // Økonomi has no teams, so it is a group of its own with 4 people.
        Assert.Equal(4, Named(project, "Økonomi").PeopleCount);
        Assert.Equal(13, setup.Groups.Sum(g => g.PeopleCount));
    }

    [Fact]
    public void Importing_the_updated_list_moves_adds_and_removes_people()
    {
        var project = Import(Read("2 people with 3 levels.xlsx").File);
        var mette = Named(project, "Økonomi").Members.Single(m => m.Name == "Mette Skov").Id;

        Import(Read("2b people with 3 levels, updated.xlsx").File, project);

        Assert.Equal(["Karen Dahl", "Lars Ager"], Named(project, "Økonomi").Members.Select(m => m.Name));
        // Lars brings a guest: 2 named + 1 guest. The group never shrinks by itself, so it stays at 4 (the unnamed seats stay).
        Assert.True(Named(project, "Økonomi").PeopleCount >= 3);
        Assert.Contains("Mette Skov", Named(project, "Event").Members.Select(m => m.Name));
        Assert.NotEqual(mette, Named(project, "Event").Members.Single(m => m.Name == "Mette Skov").Id);
        Assert.Equal(["Dorte Lund", "Erik Bach", "Sofie Lind", "Erik Bach Jr."], Named(project, "Syd").Members.Select(m => m.Name));
    }

    [Fact]
    public void Mixed_rows_count_people_parties_and_groups()
    {
        var (file, roles, _) = Read("3 mixed people and groups.csv");

        Assert.Equal([ColumnRole.Level1, ColumnRole.Level2, ColumnRole.PersonName, ColumnRole.People], roles);
        var project = Import(file);
        Assert.Equal(3, Named(project, "Drift").PeopleCount); // Ole, and Pia with a guest
        Assert.Equal(7, Named(project, "Udvikling").PeopleCount); // Rasmus and 6 more
        Assert.Equal(["Rasmus Lynge"], Named(project, "Udvikling").Members.Select(m => m.Name));
        Assert.Equal(8, Named(project, "Leverandører").PeopleCount);
        Assert.Null(Named(project, "Leverandører").ParentId);
    }

    [Fact]
    public void A_messy_sheet_finds_its_header_and_joins_first_and_last_names()
    {
        var sheets = ImportMapping.ReadSheets("x.xlsx", ImportExamples.Messy());
        Assert.Equal(["Info", "Gæster"], sheets.Select(s => s.Name));

        var (file, roles, headerRow) = Read("4 messy sheet.xlsx");

        Assert.Equal(3, headerRow);
        Assert.Equal([ColumnRole.Level1, ColumnRole.Level2, ColumnRole.FirstName, ColumnRole.LastName, ColumnRole.People, ColumnRole.Ignore, ColumnRole.Notes], roles);
        var project = Import(file);
        Assert.Equal(["Ulla Bech", "Viggo Ahl"], Named(project, "Løn").Members.Select(m => m.Name));
        Assert.Equal(3, Named(project, "Løn").PeopleCount);
        Assert.Equal("Tim Krag: Kommer sent", Named(project, "Rekruttering").Notes);
        Assert.Equal(["Winnie Thor"], Named(project, "Ledelse").Members.Select(m => m.Name));
    }

    [Fact]
    public void A_Danish_Excel_csv_keeps_its_letters()
    {
        var (file, roles, _) = Read("5 Danish Excel CSV.csv");

        Assert.Equal([ColumnRole.GroupName, ColumnRole.People, ColumnRole.ContactPerson, ColumnRole.Preference], roles);
        var project = Import(file);
        Assert.Equal("Åse Øster", Named(project, "Søskende Ærø").ContactPerson);
        Assert.Equal([Named(project, "Fætre og kusiner").Id], Named(project, "Søskende Ærø").PreferredGroupIds);
    }

    [Fact]
    public void Errors_on_purpose_are_reported()
    {
        var (file, _, _) = Read("6 errors on purpose.csv");

        Assert.Contains(file.Errors, e => e.Text.Contains("missing"));
        Assert.Contains(file.Errors, e => e.Text.Contains("lots"));
        Assert.Contains(file.Errors, e => e.Text.Contains("already on row"));
        var result = GroupImport.Preview(new EventProject(), file, GroupImportMode.Merge);
        Assert.Contains(result.Warnings, w => w.Text.Contains("Orchestra"));
    }

    [Fact]
    public void A_large_list_of_700_people_is_read()
    {
        var (file, roles, _) = Read("7 large, 700 people.xlsx");

        Assert.Equal(ColumnRole.FirstName, roles[3]);
        Assert.Empty(file.Errors);
        var project = Import(file);
        Assert.Equal(700, project.Setup.Groups.Sum(g => g.PeopleCount));
        Assert.Equal(700, project.Setup.Groups.Sum(g => g.Members.Count));
        Assert.Empty(SetupValidator.Validate(project.Setup).Errors);
        Assert.Equal(5, project.Setup.Groups.Count(g => g.ParentId is null));
    }

    [Fact]
    public void A_person_without_any_group_is_put_in_free_seating()
    {
        var data = ImportMapping.WithHeaderAt(Tabular.CsvFile.ReadRows("Team;Name\n;Ann\nA;Bo\n"u8.ToArray()), 1);

        var file = ImportMapping.Build(data, [ColumnRole.GroupName, ColumnRole.PersonName]);

        // Not left out: Ann goes to "Fri placering" (with anyone else without a group), with a note.
        Assert.Empty(file.Errors);
        var free = file.Groups.Single(g => g.Name == ImportMapping.FreeSeatingGroup);
        Assert.Equal(["Ann"], free.Names);
        Assert.Contains(file.Warnings, w => w.Text.Contains("1 person has no group"));
        Assert.Equal(2, file.Groups.Count);
    }

    [Fact]
    public void The_level_columns_headings_name_the_levels()
    {
        var data = ImportMapping.WithHeaderAt(Tabular.CsvFile.ReadRows("Afdeling;Team;Navn\nSalg;Nord;Ann\nSalg;Syd;Bo\n"u8.ToArray()), 1);

        var file = ImportMapping.Build(data, [ColumnRole.Level1, ColumnRole.Level2, ColumnRole.PersonName]);
        var project = Import(file);

        Assert.Equal(["Afdeling", "Team"], file.LevelNames);
        Assert.Equal("Afdeling", project.Setup.LevelName(1));
        Assert.Equal("Team", project.Setup.LevelName(2));
    }

    [Fact]
    public void Level_names_the_project_already_has_are_kept_on_import()
    {
        var data = ImportMapping.WithHeaderAt(Tabular.CsvFile.ReadRows("Afdeling;Navn\nSalg;Ann\n"u8.ToArray()), 1);
        var file = ImportMapping.Build(data, [ColumnRole.Level1, ColumnRole.PersonName]);
        var project = new EventProject();
        project.Setup.LevelNames = ["Departments"];

        GroupImport.Apply(project, file, GroupImportMode.Merge);

        Assert.Equal("Departments", project.Setup.LevelName(1));
    }

    [Fact]
    public void Only_the_rows_for_one_party_are_imported_when_filtered_on_its_column()
    {
        // Sign-ups for two parties in one sheet; the "Party" column says which.
        var data = ImportMapping.WithHeaderAt(Tabular.CsvFile.ReadRows(
            "Party;Team;Name\nAarhus;A;Ann\nOdense;A;Bo\naarhus ;B;Cy\nAarhus;B;Di\n"u8.ToArray()), 1);

        var values = ImportMapping.ValuesIn(data, 0);
        var aarhus = ImportMapping.OnlyWhere(data, 0, ["Aarhus"]);
        var file = ImportMapping.Build(aarhus, [ColumnRole.Ignore, ColumnRole.GroupName, ColumnRole.PersonName]);

        Assert.Equal([("Aarhus", 3), ("Odense", 1)], values);
        Assert.Equal(3, aarhus.Rows.Count); // "aarhus " counts too: trimmed, case ignored
        Assert.Equal(3, file.Groups.Sum(g => g.PeopleCount));
        Assert.DoesNotContain(file.Groups.SelectMany(g => g.Names ?? []), n => n == "Bo");
        Assert.Same(data, ImportMapping.OnlyWhere(data, 0, []));
        // Two filters: the party, then the team among those rows.
        var teamB = ImportMapping.OnlyWhere(aarhus, 1, ["B"]);
        Assert.Equal(["Cy", "Di"], teamB.Rows.Select(r => r.Cell(2)));
        Assert.Equal([("A", 1), ("B", 2)], ImportMapping.ValuesIn(aarhus, 1).OrderBy(v => v.Value));
    }

    /// <summary>Sign-ups for two parties; Ann signed up twice, the second time for Odense.</summary>
    private static Tabular.TabularData SignUps() => ImportMapping.WithHeaderAt(Tabular.CsvFile.ReadRows(System.Text.Encoding.UTF8.GetBytes(
        "Tidsstempel;E-mail;Navn;Fest;Hold;Kost;Allergier\n" +
        "2026-11-01 10:00;ann@x.dk;Ann;Aarhus;A;vegetar;\n" +
        "2026-11-02 09:30;bo@x.dk;Bo;Aarhus;A;;nødder\n" +
        "03-11-2026 14:12;ANN@x.dk;Ann Berg;Odense;B;vegan;\n" +
        "2026-11-04 08:00;cy@x.dk;Cy;Aarhus;B;;\n")), 1);

    [Fact]
    public void Ids_times_diets_and_allergies_are_guessed_from_the_headings()
    {
        var roles = ImportMapping.Guess(SignUps().Header);

        // "Fest" (which party) is not a group: it is for filtering, so it is ignored.
        Assert.Equal([ColumnRole.RegisteredAt, ColumnRole.PersonKey, ColumnRole.PersonName, ColumnRole.Ignore, ColumnRole.Level2,
            ColumnRole.DietaryInfo, ColumnRole.Allergies], roles);
    }

    [Fact]
    public void Of_repeated_sign_ups_only_the_latest_counts_before_filtering()
    {
        var data = SignUps();
        ColumnRole[] roles = [ColumnRole.RegisteredAt, ColumnRole.PersonKey, ColumnRole.PersonName, ColumnRole.Level1, ColumnRole.GroupName,
            ColumnRole.DietaryInfo, ColumnRole.Allergies];

        // Only Aarhus: Ann's latest sign-up is for Odense, so she is not imported from her earlier Aarhus one.
        var file = ImportMapping.Build(data, roles, [(3, ["Aarhus"])]);

        var people = file.Groups.SelectMany(g => g.People ?? []).ToList();
        Assert.Equal(["Bo", "Cy"], people.Select(p => p.Name).Order());
        var note = Assert.Single(file.Warnings, w => w.Text.Contains("signed up 2 times"));
        Assert.Contains("'Ann Berg' (ANN@x.dk)", note.Text);
        Assert.Contains("row 2 left out", note.Text);
        Assert.Equal("nødder", people.Single(p => p.Name == "Bo").Allergies);
        Assert.Equal(new DateTime(2026, 11, 2, 9, 30, 0), people.Single(p => p.Name == "Bo").RegisteredAt);
    }

    [Fact]
    public void People_keep_their_id_diet_and_allergies_and_are_recognised_by_id_on_a_new_import()
    {
        var data = SignUps();
        ColumnRole[] roles = [ColumnRole.RegisteredAt, ColumnRole.PersonKey, ColumnRole.PersonName, ColumnRole.Level1, ColumnRole.GroupName,
            ColumnRole.DietaryInfo, ColumnRole.Allergies];
        var project = Import(ImportMapping.Build(data, roles));
        var ann = project.Setup.Groups.SelectMany(g => g.Members).Single(m => m.Key == "ANN@x.dk");
        var appId = ann.Id;

        // A new file where Ann's name is spelt differently: she is the same person (same ID).
        var again = ImportMapping.WithHeaderAt(Tabular.CsvFile.ReadRows(System.Text.Encoding.UTF8.GetBytes(
            "Tidsstempel;E-mail;Navn;Fest;Hold;Kost;Allergier\n2026-11-05 10:00;ann@x.dk;Ann B.;Odense;B;vegan;gluten\n")), 1);
        Import(ImportMapping.Build(again, roles), project);

        var after = project.Setup.Groups.SelectMany(g => g.Members).Single(m => string.Equals(m.Key, "ann@x.dk", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(appId, after.Id);
        Assert.Equal("Ann B.", after.Name);
        Assert.Equal("vegan", after.Dietary);
        Assert.Equal("gluten", after.Allergies);
    }

    [Theory]
    [InlineData("2026-11-03 14:12", 2026, 11, 3, 14, 12)]
    [InlineData("03-11-2026 14:12", 2026, 11, 3, 14, 12)]
    [InlineData("3.11.2026 14:12", 2026, 11, 3, 14, 12)]
    [InlineData("2026-11-03T14:12:00", 2026, 11, 3, 14, 12)]
    [InlineData("46329.591666666667", 2026, 11, 3, 14, 12)] // an Excel serial number
    public void Sign_up_times_are_read_in_the_usual_forms(string text, int y, int mo, int d, int h, int mi)
    {
        var time = ImportMapping.ParseTime(text);

        Assert.NotNull(time);
        Assert.Equal(new DateTime(y, mo, d, h, mi, 0), new DateTime(time.Value.Year, time.Value.Month, time.Value.Day, time.Value.Hour, time.Value.Minute, 0));
    }

    [Fact]
    public void Saved_group_name_rules_split_and_merge_rows_on_import()
    {
        var data = ImportMapping.WithHeaderAt(Tabular.CsvFile.ReadRows(System.Text.Encoding.UTF8.GetBytes(
            "Business unit;Project;Name\nDefence;Mobile (Team Phoenix);Ann\nDefence;Mobile / Team Phoenix;Bo\nGBS;GRIT (og kanel);Cy\nGBS;GRIT;Di\n")), 1);
        Core.Editing.GroupNameRule[] rules =
        [
            new(["Defence", "Mobile (Team Phoenix)"], ["Defence", "Mobile", "Team Phoenix"]),
            new(["Defence", "Mobile / Team Phoenix"], ["Defence", "Mobile", "Team Phoenix"]),
            new(["GBS", "GRIT (og kanel)"], ["GBS", "GRIT"]),
        ];

        var file = ImportMapping.Build(data, [ColumnRole.Level1, ColumnRole.GroupName, ColumnRole.PersonName], nameRules: rules);

        var phoenix = file.Groups.Single(g => g.Name == "Team Phoenix");
        Assert.Equal("Defence › Mobile", phoenix.Parent); // the parent by its path
        Assert.Equal(["Ann", "Bo"], phoenix.Names);
        Assert.Equal(["Cy", "Di"], file.Groups.Single(g => g.Name == "GRIT").Names);
        Assert.Contains(file.Warnings, w => w.Text.Contains("rules moved 3 rows"));
    }
}
