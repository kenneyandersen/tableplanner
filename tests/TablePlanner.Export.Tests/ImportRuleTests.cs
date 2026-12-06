using TablePlanner.Export.Groups;

namespace TablePlanner.Export.Tests;

public class ImportRuleTests
{
    private static readonly string[] Header = ["Tidsstempel", "E-mail", "Navn", "Fest", "Hold"];
    private static readonly ColumnRole[] Roles = [ColumnRole.RegisteredAt, ColumnRole.PersonKey, ColumnRole.PersonName, ColumnRole.Ignore, ColumnRole.GroupName];

    private static ImportRule Saved(DateTime? at = null) =>
        ImportRule.From(Header, Roles, [(3, (IReadOnlyCollection<string>)["Aarhus"])], at ?? new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc));

    [Fact]
    public void A_new_file_with_the_columns_in_another_order_and_one_more_gets_the_same_roles_and_filters()
    {
        string[] next = ["Navn", "Hold", "Allergier", "fest ", "E-mail", "Tidsstempel"];

        var (roles, filters) = Saved().ApplyTo(next);

        Assert.Equal([ColumnRole.PersonName, ColumnRole.GroupName, null, ColumnRole.Ignore, ColumnRole.PersonKey, ColumnRole.RegisteredAt], roles);
        var filter = Assert.Single(filters);
        Assert.Equal(3, filter.Column); // "fest " is "Fest" (case and spaces ignored)
        Assert.Equal(["Aarhus"], filter.Values);
    }

    [Fact]
    public void A_rule_is_offered_only_when_it_knows_at_least_half_of_the_columns_and_the_latest_wins()
    {
        var older = Saved(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));
        var newer = Saved(new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc));

        Assert.Same(newer, ImportRule.BestFor([older, newer], ["Navn", "Hold", "E-mail", "Noget", "Andet"]));
        Assert.Null(ImportRule.BestFor([older, newer], ["Navn", "Noget", "Andet", "Mere", "Sidste"]));
    }

    [Fact]
    public void Rules_are_saved_and_read_back_with_roles_by_name()
    {
        var json = ImportRules.ToJson([Saved()]);
        var back = Assert.Single(ImportRules.FromJson(json));

        Assert.Contains("\"PersonKey\"", json);
        Assert.Equal(Saved().Roles, back.Roles);
        Assert.True(back.IsFor(Header));
        Assert.Equal("Aarhus", back.Filters.Single().Values.Single());
        Assert.Empty(ImportRules.FromJson("not json"));
    }
}
