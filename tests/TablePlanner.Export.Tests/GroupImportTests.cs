using TablePlanner.Core;
using TablePlanner.Core.Editing;
using TablePlanner.Core.Validation;
using TablePlanner.Core.Model;
using TablePlanner.Export.Groups;
using TablePlanner.Export.Tabular;

namespace TablePlanner.Export.Tests;

public class GroupImportTests
{
    /// <summary>Groups A (4) and B (6), where A would like to sit with B, and a table with A pinned to it.</summary>
    private static EventProject Project()
    {
        var a = new Group { Name = "A", PeopleCount = 4, ContactPerson = "Anna", Colour = "#ff0000" };
        var b = new Group { Name = "B", PeopleCount = 6 };
        a.PreferredGroupIds = [b.Id];
        var table = new Table { Number = 101, SeatsPerSide = 5 };
        var project = new EventProject { Name = "Test" };
        project.Setup.Floors.Add(new Floor { Name = "Ground", Number = 1, Tables = [table] });
        project.Setup.Groups.AddRange([a, b]);
        project.Setup.Pins.Add(new Pin { GroupId = a.Id, Scope = PinScope.Table, TableId = table.Id });
        return project;
    }

    private static GroupFile Csv(string text) => GroupFile.Parse(CsvFile.Read(text));

    private static Group Named(EventProject project, string name) => project.Setup.Groups.Single(g => g.Name == name);

    [Fact]
    public void Merge_updates_by_name_and_keeps_ids()
    {
        var project = Project();
        var idOfA = Named(project, "A").Id;

        var result = GroupImport.Apply(project, Csv("Name;People\n a ;5"), GroupImportMode.Merge);

        var a = Named(project, "a");
        Assert.Equal(idOfA, a.Id);
        Assert.Equal(5, a.PeopleCount);
        var change = Assert.Single(result.Changes);
        Assert.Equal(GroupChangeKind.Updated, change.Kind);
        Assert.Equal(["Name 'A' → 'a'", "People 4 → 5"], change.Details);
    }

    [Fact]
    public void Merge_leaves_columns_that_are_not_in_the_file()
    {
        var project = Project();

        GroupImport.Apply(project, Csv("Name;People;Notes\nA;4;hello"), GroupImportMode.Merge);

        var a = Named(project, "A");
        Assert.Equal("hello", a.Notes);
        Assert.Equal("Anna", a.ContactPerson);
        Assert.Equal("#ff0000", a.Colour);
        Assert.Single(a.PreferredGroupIds);
    }

    [Fact]
    public void A_column_in_the_file_with_an_empty_cell_clears_the_value()
    {
        var project = Project();

        GroupImport.Apply(project, Csv("Name;People;Contact person;Colour\nA;4;;"), GroupImportMode.Merge);

        Assert.Null(Named(project, "A").ContactPerson);
        Assert.Null(Named(project, "A").Colour);
    }

    [Fact]
    public void Merge_adds_new_groups_and_keeps_groups_not_in_the_file()
    {
        var project = Project();

        var result = GroupImport.Apply(project, Csv("Name;People\nC;3"), GroupImportMode.Merge);

        Assert.Equal(["A", "B", "C"], project.Setup.Groups.Select(g => g.Name));
        Assert.Equal(GroupChangeKind.Added, Assert.Single(result.Changes).Kind);
        Assert.Single(project.Setup.Pins);
    }

    [Fact]
    public void Replace_removes_groups_not_in_the_file_with_their_pins_and_preferences()
    {
        var project = Project();

        var result = GroupImport.Apply(project, Csv("Name;People\nB;6\nC;3"), GroupImportMode.Replace);

        Assert.Equal(["B", "C"], project.Setup.Groups.Select(g => g.Name));
        Assert.Empty(project.Setup.Pins);
        Assert.Equal(1, result.Count(GroupChangeKind.Removed));
        Assert.Equal(1, result.Count(GroupChangeKind.Added));
        Assert.Equal(1, result.Count(GroupChangeKind.Unchanged));
    }

    [Fact]
    public void Replace_keeps_a_group_whose_row_has_errors()
    {
        var project = Project();

        var result = GroupImport.Apply(project, Csv("Name;People\nA;lots\nB;6"), GroupImportMode.Replace);

        Assert.Equal(4, Named(project, "A").PeopleCount);
        Assert.Single(result.Errors);
        Assert.Contains(result.Warnings, w => w.Text.Contains("'A' is kept"));
        Assert.Equal(0, result.Count(GroupChangeKind.Removed));
    }

    [Fact]
    public void Preferences_are_resolved_by_name_including_groups_later_in_the_file()
    {
        var project = Project();

        GroupImport.Apply(project, Csv("Name;People;Preference 1;Preference 2\nC;3;d;b\nD;2;C;"), GroupImportMode.Merge);

        Assert.Equal([Named(project, "D").Id, Named(project, "B").Id], Named(project, "C").PreferredGroupIds);
        Assert.Equal([Named(project, "C").Id], Named(project, "D").PreferredGroupIds);
    }

    [Fact]
    public void Preference_columns_replace_the_preferences_of_existing_groups()
    {
        var project = Project();

        var result = GroupImport.Apply(project, Csv("Name;People;Preference 1\nA;4;"), GroupImportMode.Merge);

        Assert.Empty(Named(project, "A").PreferredGroupIds);
        Assert.Equal(["Preferences"], Assert.Single(result.Changes).Details);
    }

    [Fact]
    public void Unknown_self_and_duplicate_preferences_are_left_out()
    {
        var project = Project();

        var result = GroupImport.Apply(project, Csv("Name;People;Preference 1;Preference 2;Preference 3;Preference 4\nA;4;Nobody;A;B;b"), GroupImportMode.Merge);

        Assert.Equal([Named(project, "B").Id], Named(project, "A").PreferredGroupIds);
        Assert.Equal(2, result.Warnings.Count);
        Assert.All(result.Warnings, w => Assert.Equal(2, w.RowNumber));
    }

    [Fact]
    public void Preview_does_not_change_the_project()
    {
        var project = Project();

        var result = GroupImport.Preview(project, Csv("Name;People\nA;9\nC;3"), GroupImportMode.Replace);

        Assert.Equal(1, result.Count(GroupChangeKind.Updated));
        Assert.Equal(1, result.Count(GroupChangeKind.Added));
        Assert.Equal(1, result.Count(GroupChangeKind.Removed));
        Assert.Equal(["A", "B"], project.Setup.Groups.Select(g => g.Name));
        Assert.Equal(4, Named(project, "A").PeopleCount);
    }

    [Fact]
    public void Importing_an_export_into_the_same_project_changes_nothing()
    {
        var project = ExampleProject.Create();
        var file = GroupFile.Read("groups.xlsx", GroupExporter.ToXlsx(project.Setup));

        var result = GroupImport.Apply(project, file, GroupImportMode.Replace);

        Assert.False(result.HasChanges);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("csv")]
    [InlineData("xlsx")]
    public void Export_then_import_into_an_empty_project_recreates_the_groups(string format)
    {
        var source = ExampleProject.Create();
        source.Setup.Groups[0].Notes = "Line 1\nLine 2; \"quoted\"";
        var bytes = format == "csv" ? GroupExporter.ToCsv(source.Setup) : GroupExporter.ToXlsx(source.Setup);
        var target = new EventProject();

        var result = GroupImport.Apply(target, GroupFile.Read($"groups.{format}", bytes), GroupImportMode.Merge);

        Assert.Equal(source.Setup.Groups.Count, result.Count(GroupChangeKind.Added));
        foreach (var (expected, actual) in source.Setup.Groups.Zip(target.Setup.Groups))
        {
            Assert.Equal(expected.Name, actual.Name);
            Assert.Equal(expected.PeopleCount, actual.PeopleCount);
            Assert.Equal(expected.ContactPerson, actual.ContactPerson);
            Assert.Equal(expected.DietaryInfo, actual.DietaryInfo);
            Assert.Equal(expected.Colour, actual.Colour);
            Assert.Equal(expected.Notes, actual.Notes);
            Assert.Equal(
                expected.PreferredGroupIds.Select(id => source.Setup.FindGroup(id)!.Name),
                actual.PreferredGroupIds.Select(id => target.Setup.FindGroup(id)!.Name));
        }
    }

    [Fact]
    public void Export_writes_a_header_and_preferences_as_names()
    {
        var project = Project();

        var rows = GroupExporter.ToRows(project.Setup);

        Assert.Equal(["Name", "People", "Contact person", "Dietary info", "Colour", "Notes", "Preference 1", "Preference 2", "Preference 3", "Preference 4", "Preference 5"], rows[0]);
        Assert.Equal(["A", "4", "Anna", "", "#ff0000", "", "B", "", "", "", ""], rows[1]);
    }

    [Theory]
    [InlineData("csv")]
    [InlineData("xlsx")]
    public void Export_then_import_keeps_group_levels(string format)
    {
        var source = Project();
        var c = new Group { Name = "C", PeopleCount = 3 };
        source.Setup.Groups.Add(c);
        var sales = Core.Editing.SetupOperations.GroupInto(source, [Named(source, "A").Id, Named(source, "B").Id], "Sales");
        Core.Editing.SetupOperations.GroupInto(source, [Named(source, "A").Id], "North");
        Named(source, "C").PreferredGroupIds = [sales.Id];
        var bytes = format == "csv" ? GroupExporter.ToCsv(source.Setup) : GroupExporter.ToXlsx(source.Setup);
        var target = new EventProject();

        var result = GroupImport.Apply(target, GroupFile.Read($"groups.{format}", bytes), GroupImportMode.Merge);

        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
        var setup = target.Setup;
        Assert.Equal("Sales › North › A", setup.PathOf(Named(target, "A")));
        Assert.Equal("Sales › B", setup.PathOf(Named(target, "B")));
        Assert.Equal(0, Named(target, "Sales").PeopleCount);
        Assert.Equal(10, setup.PeopleIn(Named(target, "Sales")));
        Assert.Equal([Named(target, "Sales").Id], Named(target, "C").PreferredGroupIds);
        Assert.Empty(Core.Validation.SetupValidator.Validate(setup).Errors);
    }

    [Fact]
    public void Export_writes_the_parent_column_only_with_levels_and_parents_first()
    {
        var project = Project();
        Core.Editing.SetupOperations.GroupInto(project, [Named(project, "B").Id], "Sales");

        var rows = GroupExporter.ToRows(project.Setup);

        Assert.Equal(["Name", "Parent group", "People"], rows[0].Take(3));
        Assert.Equal(["A", "", "4"], rows[1].Take(3));
        Assert.Equal(["Sales", "", ""], rows[2].Take(3));
        Assert.Equal(["B", "Sales", "6"], rows[3].Take(3));
    }

    [Fact]
    public void Import_with_an_unknown_parent_puts_the_group_at_the_top_with_a_warning()
    {
        var project = new EventProject();

        var result = GroupImport.Apply(project, Csv("Name,Parent group,People\nA,Nowhere,4\n"), GroupImportMode.Merge);

        Assert.Null(Named(project, "A").ParentId);
        Assert.Contains(result.Warnings, w => w.Text.Contains("Nowhere"));
    }

    [Theory]
    [InlineData("csv")]
    [InlineData("xlsx")]
    public void Export_then_import_keeps_names(string format)
    {
        var source = Project();
        Core.Editing.SetupOperations.AddPeople(source, Named(source, "A").Id, ["Ann Lee", "Bo; Jr"]);
        var bytes = format == "csv" ? GroupExporter.ToCsv(source.Setup) : GroupExporter.ToXlsx(source.Setup);
        var target = new EventProject();

        GroupImport.Apply(target, GroupFile.Read($"groups.{format}", bytes), GroupImportMode.Merge);

        // A semicolon separates names, so "Bo; Jr" comes back as two people (and the group grows to fit them).
        Assert.Equal(["Ann Lee", "Bo", "Jr"], Named(target, "A").Members.Select(m => m.Name));
        Assert.Equal(4, Named(target, "A").PeopleCount);
        Assert.Empty(Named(target, "B").Members);
    }

    [Fact]
    public void Import_of_names_keeps_ids_raises_the_number_and_counts_a_row_without_people()
    {
        var project = Project();
        Core.Editing.SetupOperations.AddPeople(project, Named(project, "A").Id, ["Ann"]);
        var annId = Named(project, "A").Members[0].Id;

        var result = GroupImport.Apply(project, Csv("Name,People,Names\nA,2,Ann; Bo; Cy\nC,,Dee; Eve\n"), GroupImportMode.Merge);

        var a = Named(project, "A");
        Assert.Equal(annId, a.Members[0].Id);
        Assert.Equal(3, a.PeopleCount);
        Assert.Equal(2, Named(project, "C").PeopleCount);
        Assert.Contains(result.Changes, c => c.Name == "A" && c.Details.Contains("Names"));
    }

    [Fact]
    public void Names_given_for_a_parent_group_go_to_its_other_group()
    {
        var project = new EventProject();

        GroupImport.Apply(project, Csv("Name,Parent group,People,Names\nSales,,,Dana\nTeam,Sales,4,\n"), GroupImportMode.Merge);

        var other = project.Setup.FindByPath(["Sales", "Fri placering"])!;
        Assert.Equal(["Dana"], other.Members.Select(m => m.Name));
        Assert.Empty(Named(project, "Sales").Members);
        Assert.Empty(Core.Validation.SetupValidator.Validate(project.Setup).Errors);
    }

    /// <summary>"Headquarters" under both Defence and Healthcare, each with its own "Fri placering"; Sales prefers Defence's.</summary>
    private static EventProject SameNamesUnderTwoParents()
    {
        var project = new EventProject();
        var defence = SetupOperations.AddGroup(project, "Defence", 0);
        var health = SetupOperations.AddGroup(project, "Healthcare", 0);
        var hqDefence = SetupOperations.AddGroup(project, "Headquarters", 6, defence.Id);
        SetupOperations.AddGroup(project, "Headquarters", 4, health.Id);
        SetupOperations.AddGroup(project, "Team Halo", 5, hqDefence.Id);
        SetupOperations.AddPeople(project, defence.Id, ["Ann"]); // to Defence's "Fri placering"
        SetupOperations.AddPeople(project, health.Id, ["Bo"]);   // to Healthcare's
        var sales = SetupOperations.AddGroup(project, "Sales", 3);
        sales.PreferredGroupIds = [project.Setup.FindByPath(["Defence", "Headquarters", "Team Halo"])!.Id];
        sales.PreferredGroupIds.Add(project.Setup.FindByPath(["Healthcare", "Headquarters"])!.Id);
        return project;
    }

    [Fact]
    public void The_same_name_may_be_used_under_different_parents_but_not_twice_under_one()
    {
        var project = SameNamesUnderTwoParents();

        Assert.Empty(SetupValidator.Validate(project.Setup).Errors);
        // Defence's, Healthcare's, and Defence › Headquarters' own (its 6 people, now it has Team Halo).
        Assert.Equal(3, project.Setup.Groups.Count(g => g.Name == GroupTree.FreeSeatingName));
        Assert.Equal("Defence › Headquarters", project.Setup.DisplayName(project.Setup.FindByPath(["Defence", "Headquarters"])!));
        Assert.Equal("Sales", project.Setup.DisplayName(project.Setup.FindByPath(["Sales"])!));

        SetupOperations.AddGroup(project, "headquarters ", 2, project.Setup.FindByPath(["Defence"])!.Id);
        Assert.Contains(SetupValidator.Validate(project.Setup).Errors, e => e.Code == IssueCode.GroupNameDuplicate);
    }

    [Fact]
    public void Exported_groups_with_the_same_names_under_different_parents_import_back_into_the_same_groups()
    {
        var project = SameNamesUnderTwoParents();
        var ids = project.Setup.Groups.ToDictionary(g => project.Setup.PathOf(g), g => g.Id);

        var file = GroupFile.Read("groups.csv", GroupExporter.ToCsv(project.Setup));
        var result = GroupImport.Apply(project, file, GroupImportMode.Replace);

        Assert.Empty(file.Errors);
        Assert.Empty(result.Warnings);
        Assert.Equal(ids, project.Setup.Groups.ToDictionary(g => project.Setup.PathOf(g), g => g.Id));
        Assert.All(result.Changes, c => Assert.Equal(GroupChangeKind.Unchanged, c.Kind));
        var sales = project.Setup.FindByPath(["Sales"])!;
        Assert.Equal([ids["Defence › Headquarters › Team Halo"], ids["Healthcare › Headquarters"]], sales.PreferredGroupIds);
    }

    [Fact]
    public void A_wish_naming_a_group_used_under_several_parents_asks_for_its_path()
    {
        var project = SameNamesUnderTwoParents();

        var result = GroupImport.Apply(project, Csv("Name,People,Preference 1\nSales,3,Headquarters\n"), GroupImportMode.Merge);

        Assert.Contains(result.Warnings, w => w.Text.Contains("several groups have that name") && w.Text.Contains("Headquarters"));
    }

    [Fact]
    public void Groups_exported_one_row_per_person_import_back_through_the_wizard_into_the_same_groups_and_people()
    {
        var project = SameNamesUnderTwoParents();
        var halo = project.Setup.FindByPath(["Defence", "Headquarters", "Team Halo"])!;
        SetupOperations.AddPeople(project, halo.Id, ["Cy", "Di"]);
        halo.Members[0].Key = "cy@x.dk";
        halo.Members[0].RegisteredAt = new DateTime(2026, 11, 3, 14, 12, 0);
        halo.Members[0].Allergies = "nuts";
        halo.Members[1].Dietary = "vegan";

        var rows = GroupExporter.ToPersonRows(project.Setup);
        var data = new TabularData(rows[0], [.. rows.Skip(1).Select((r, i) => new TabularRow(i + 2, r))]);
        var file = ImportMapping.Build(data, ImportMapping.Guess(data.Header));
        var copy = new EventProject();
        GroupImport.Apply(copy, file, GroupImportMode.Merge);

        Assert.Equal(["Level 1", "Level 2", "Level 3", "Person", "Person ID", "Signed up", "Dietary requirements", "Allergies", "People"], rows[0]);
        // A row for everyone, named or not.
        Assert.Equal(project.Setup.Groups.Where(g => !project.Setup.HasChildren(g.Id)).Sum(g => g.PeopleCount), rows.Count - 1);
        Assert.Empty(file.Errors);
        string Shape(EventSetup s) => string.Join("; ", s.InTreeOrder().Where(x => !s.HasChildren(x.Group.Id))
            .Select(x => $"{s.PathOf(x.Group)}={x.Group.PeopleCount}:{string.Join(",", x.Group.Members.Select(m => m.Name))}").Order());
        Assert.Equal(Shape(project.Setup), Shape(copy.Setup));
        var cy = copy.Setup.FindByPath(["Defence", "Headquarters", "Team Halo"])!.Members.Single(m => m.Name == "Cy");
        Assert.Equal(("cy@x.dk", "nuts"), (cy.Key, cy.Allergies));
        Assert.Equal(new DateTime(2026, 11, 3, 14, 12, 0), cy.RegisteredAt);
    }
}
