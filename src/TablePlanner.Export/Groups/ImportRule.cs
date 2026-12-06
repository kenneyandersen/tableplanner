namespace TablePlanner.Export.Groups;

/// <summary>A row filter of a saved import rule: the column by its heading, and the values to keep.</summary>
public sealed record RuleFilter(string Column, IReadOnlyList<string> Values);

/// <summary>
/// How a guest list was imported, saved (in the browser, for any project) so the next file with the same columns is
/// read the same way: what each column holds and the row filters, both by column heading, so they still apply when
/// the columns come in another order or a column is added or removed.
/// </summary>
public sealed record ImportRule(IReadOnlyList<string> Columns, IReadOnlyDictionary<string, ColumnRole> Roles, IReadOnlyList<RuleFilter> Filters, DateTime SavedAt)
{
    /// <summary>A rule is offered for a file when at least this share of the file's columns are in it.</summary>
    public const double MinimumMatch = 0.5;

    /// <summary>The rule for these headings, roles and filters (by column index).</summary>
    public static ImportRule From(IReadOnlyList<string> header, IReadOnlyList<ColumnRole> roles,
        IEnumerable<(int Column, IReadOnlyCollection<string> Values)> filters, DateTime savedAt)
    {
        var named = Enumerable.Range(0, header.Count).Where(i => Key(header[i]).Length > 0).ToList();
        return new ImportRule(
            [.. named.Select(i => header[i].Trim())],
            named.Where(i => i < roles.Count).GroupBy(i => Key(header[i])).ToDictionary(g => g.Key, g => roles[g.First()]),
            [.. filters.Where(f => f.Column >= 0 && f.Column < header.Count && f.Values.Count > 0 && Key(header[f.Column]).Length > 0)
                .Select(f => new RuleFilter(header[f.Column].Trim(), [.. f.Values]))],
            savedAt);
    }

    /// <summary>How many of the file's columns the rule knows (by heading, case and spaces ignored).</summary>
    public int Matches(IReadOnlyList<string> header) => header.Count(h => Key(h).Length > 0 && Roles.ContainsKey(Key(h)));

    /// <summary>
    /// The rule applied to a file's headings: the role of each column the rule knows (null for the others, to be
    /// guessed), and the filters on columns the file has.
    /// </summary>
    public (IReadOnlyList<ColumnRole?> Roles, IReadOnlyList<(int Column, IReadOnlyCollection<string> Values)> Filters) ApplyTo(IReadOnlyList<string> header)
    {
        var roles = header.Select(h => Roles.TryGetValue(Key(h), out var role) ? role : (ColumnRole?)null).ToList();
        var filters = Filters
            .Select(f => (Column: header.ToList().FindIndex(h => Key(h) == Key(f.Column)), Values: (IReadOnlyCollection<string>)f.Values))
            .Where(f => f.Column >= 0)
            .ToList();
        return (roles, filters);
    }

    /// <summary>
    /// Of saved rules, the one for these headings: the one that knows most of its columns (at least
    /// <see cref="MinimumMatch"/> of them), the latest if several know as many. Null when none fits.
    /// </summary>
    public static ImportRule? BestFor(IEnumerable<ImportRule> rules, IReadOnlyList<string> header)
    {
        var named = header.Count(h => Key(h).Length > 0);
        if (named == 0)
            return null;
        return rules
            .Select(r => (Rule: r, Matches: r.Matches(header)))
            .Where(x => x.Matches >= named * MinimumMatch && x.Matches > 0)
            .OrderByDescending(x => x.Matches).ThenByDescending(x => x.Rule.SavedAt)
            .Select(x => x.Rule)
            .FirstOrDefault();
    }

    /// <summary>Whether the rule is for exactly these headings (then a new save replaces it).</summary>
    public bool IsFor(IReadOnlyList<string> header) =>
        Columns.Select(Key).Order().SequenceEqual(header.Select(Key).Where(k => k.Length > 0).Order());

    private static string Key(string heading) => string.Join(' ', heading.Split(default(char[]), StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
}

/// <summary>Saved import rules as JSON (roles by name, so a later change to <see cref="ColumnRole"/> does not mix them up).</summary>
public static class ImportRules
{
    private static readonly System.Text.Json.JsonSerializerOptions Options = new()
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public static string ToJson(IEnumerable<ImportRule> rules) => System.Text.Json.JsonSerializer.Serialize(rules.ToList(), Options);

    /// <summary>The saved rules; none when the text is not readable (e.g. saved by an older version).</summary>
    public static List<ImportRule> FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<ImportRule>>(json, Options) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }
}
