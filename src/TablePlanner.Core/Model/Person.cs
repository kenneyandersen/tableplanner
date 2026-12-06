namespace TablePlanner.Core.Model;

/// <summary>
/// A named person in a group. Optional: a group's number of people (<see cref="Group.PeopleCount"/>) is what is seated;
/// names say who some (or all) of them are. People are not given seats of their own.
/// </summary>
public sealed class Person
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>
    /// The person's own ID in the guest list, e.g. an e-mail address. Optional; when given, an import recognises the
    /// person by it (rather than by name) and keeps only their latest sign-up.
    /// </summary>
    public string? Key { get; set; }

    /// <summary>When the person signed up (from the guest list). Optional; used to keep the latest of repeated sign-ups.</summary>
    public DateTime? RegisteredAt { get; set; }

    /// <summary>Dietary requirements, e.g. "vegetarian".</summary>
    public string? Dietary { get; set; }

    /// <summary>Allergies, e.g. "nuts"; kept apart from other dietary requirements, as they matter more.</summary>
    public string? Allergies { get; set; }
}
