using TablePlanner.Core.Editing;
using TablePlanner.Core.Model;

namespace TablePlanner.Core.Tests;

public class GroupPathsTests
{
    [Theory]
    [InlineData("Mobile (Team Phoenix)", "Defence", "Mobile|Team Phoenix")]
    [InlineData("Insight ( Team Watchdog )", "Defence", "Insight|Team Watchdog")]
    [InlineData("(Cura) Projects and Services", "Healthcare", "Cura|Projects and Services")]
    [InlineData("(Defence) Product Management", "Defence", "Product Management")]
    [InlineData("Insight, DNA", "Defence", "Insight|DNA")]
    [InlineData("GRIT - Service Desk", "GBS", "GRIT|Service Desk")]
    [InlineData("Group MarCom // Content & Engagement team", "GBS", "Group MarCom|Content & Engagement team")]
    [InlineData("P&C/People Services", "GBS", "P&C|People Services")]
    [InlineData("Battlefield Health", "Healthcare", null)]
    [InlineData("Legal & Compliance + Healthcare Sales and Management", "GBS", null)]
    public void Names_holding_two_levels_get_a_suggestion(string name, string parent, string? expected)
    {
        var suggestion = GroupPaths.Suggest(name, parent);

        Assert.Equal(expected, suggestion is { } s ? string.Join("|", s.Parts) : null);
    }

    private static (EventProject Project, Group Defence) Imported()
    {
        // As imported from the user's sheet: business unit › what people wrote.
        var project = new EventProject();
        var defence = SetupOperations.AddGroup(project, "Defence", 0);
        foreach (var (name, people) in new[] { ("Mobile", 4), ("Mobile (Team Phoenix)", 3), ("Mobile / Team Phoenix", 1), ("Insight", 5) })
            SetupOperations.AddGroup(project, name, people, defence.Id);
        return (project, defence);
    }

    private static Group Named(EventProject project, string name) => project.Setup.Groups.Single(g => g.Name == name);

    [Fact]
    public void Moving_a_group_to_a_path_splits_it_and_the_group_with_people_of_its_own_passes_them_on()
    {
        var (project, _) = Imported();

        GroupPaths.MoveTo(project, Named(project, "Mobile (Team Phoenix)").Id, ["Defence", "Mobile", "Team Phoenix"]);

        var setup = project.Setup;
        var mobile = Named(project, "Mobile");
        Assert.Equal(["Fri placering", "Team Phoenix"], setup.ChildrenOf(mobile.Id).Select(g => g.Name).Order());
        Assert.Equal(4, Named(project, "Fri placering").PeopleCount);
        Assert.Equal(3, Named(project, "Team Phoenix").PeopleCount);
        Assert.Equal(0, mobile.PeopleCount);
    }

    [Fact]
    public void Moving_a_group_to_a_path_that_exists_merges_them()
    {
        var (project, _) = Imported();
        GroupPaths.MoveTo(project, Named(project, "Mobile (Team Phoenix)").Id, ["Defence", "Mobile", "Team Phoenix"]);

        var result = GroupPaths.MoveTo(project, Named(project, "Mobile / Team Phoenix").Id, ["Defence", "Mobile", "Team Phoenix"]);

        Assert.Equal("Team Phoenix", result.Name);
        Assert.Equal(4, result.PeopleCount);
        Assert.DoesNotContain(project.Setup.Groups, g => g.Name == "Mobile / Team Phoenix");
        Assert.Empty(Validation.SetupValidator.Validate(project.Setup).Errors);
    }

    [Fact]
    public void A_name_may_be_used_under_another_parent_and_empty_parents_are_removed()
    {
        var project = new EventProject();
        var defence = SetupOperations.AddGroup(project, "Defence", 0);
        var health = SetupOperations.AddGroup(project, "Healthcare", 0);
        SetupOperations.AddGroup(project, "Headquarters", 6, defence.Id);
        var hq = SetupOperations.AddGroup(project, "Headquarters (Symbology) (Healthcare)", 2, health.Id);

        var moved = GroupPaths.MoveTo(project, hq.Id, ["Healthcare", "Headquarters", "Symbology"]);

        Assert.Equal("Symbology", moved.Name);
        Assert.Equal("Headquarters", project.Setup.ParentOf(moved)!.Name);
        Assert.Empty(Validation.SetupValidator.Validate(project.Setup).Errors);

        // Moving the only group out of a parent removes the parent when it has nobody left.
        GroupPaths.MoveTo(project, moved.Id, ["Healthcare", "Symbology"]);
        Assert.DoesNotContain(project.Setup.Groups, g => g.Name == "Headquarters" && g.ParentId == health.Id);
    }

    [Fact]
    public void Rules_lead_a_path_to_its_new_place_and_a_new_rule_replaces_or_extends_old_ones()
    {
        var phoenix = new GroupNameRule(["Defence", "Mobile (Team Phoenix)"], ["Defence", "Mobile", "Team Phoenix"]);
        var rules = GroupPaths.WithRule([], phoenix);
        rules = GroupPaths.WithRule(rules, new GroupNameRule(["Defence", "Mobile", "Team Phoenix"], ["Defence", "Mobile", "Phoenix"]));

        Assert.Equal(["Defence", "Mobile", "Phoenix"], GroupPaths.Apply(rules, ["defence", "Mobile  (Team Phoenix)"]));
        Assert.Equal(["GBS", "Finance"], GroupPaths.Apply(rules, ["GBS", "Finance"]));
        Assert.Equal(["Healthcare", "Headquarters (Symbology)"], GroupPaths.AsImported(["Healthcare", "Headquarters (Symbology) (Healthcare)"]));
    }

    [Fact]
    public void Merging_a_group_into_another_moves_its_people_wishes_and_seats_and_renames_it()
    {
        var project = new EventProject();
        var table = new Table { Number = 1, SeatsPerSide = 4 };
        project.Setup.Floors.Add(new Floor { Name = "Hall", Number = 1, Tables = [table] });
        var a = SetupOperations.AddGroup(project, "GRIT (og kanel)", 3);
        var b = SetupOperations.AddGroup(project, "GRIT", 5);
        var c = SetupOperations.AddGroup(project, "Finance", 2);
        c.PreferredGroupIds = [a.Id];
        project.CurrentAssignment.Seats.Add(new SeatAssignment(new SeatId(table.Id, 0), a.Id));

        var merged = GroupPaths.MergeInto(project, a.Id, b.Id, "GRIT Operations");

        Assert.Same(b, merged);
        Assert.Equal("GRIT Operations", b.Name);
        Assert.Equal(8, b.PeopleCount);
        Assert.Null(project.Setup.FindGroup(a.Id));
        Assert.Equal([b.Id], c.PreferredGroupIds);
        Assert.Equal(b.Id, project.CurrentAssignment.Seats.Single().GroupId);
        Assert.Empty(Validation.SetupValidator.Validate(project.Setup).Errors);
    }

    [Fact]
    public void Merging_a_group_with_subgroups_into_a_group_with_people_passes_those_people_to_its_free_seating()
    {
        var (project, defence) = Imported();
        var insight = Named(project, "Insight");                 // 5 people of its own
        var mobile = Named(project, "Mobile");
        GroupPaths.MoveTo(project, Named(project, "Mobile (Team Phoenix)").Id, ["Defence", "Mobile", "Team Phoenix"]);

        GroupPaths.MergeInto(project, mobile.Id, insight.Id, "Insight");

        var setup = project.Setup;
        Assert.Equal(["Fri placering", "Team Phoenix"], setup.ChildrenOf(insight.Id).Select(g => g.Name).Order());
        Assert.Equal(5 + 4, setup.ChildrenOf(insight.Id).Single(g => g.Name == "Fri placering").PeopleCount);
        Assert.Empty(Validation.SetupValidator.Validate(setup).Errors);
        Assert.Throws<InvalidOperationException>(() => GroupPaths.MergeInto(project, insight.Id, setup.ChildrenOf(insight.Id).First().Id, "x"));
    }
}
