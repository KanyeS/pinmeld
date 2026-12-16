namespace Pinmeld.Domain.Settings;

/// <summary>
/// A field people add to tasks besides the built-in ones (a customer, a sprint, a story's team): defined once for the
/// whole organisation here, or on one kanban (in the kanban's own document). A task keeps its value under
/// <c>f:{Id}</c> in the kanban's document, whichever defines it.
/// </summary>
/// <param name="Id">Never changes, so renaming keeps the values.</param>
/// <param name="Type">See <see cref="TaskFields.Types"/>.</param>
/// <param name="Options">For a <c>select</c> field, the choices in order; empty otherwise.</param>
public sealed record TaskField(string Id, string Name, string Type, IReadOnlyList<string> Options);

/// <summary>An organisation's own task fields, shown on every kanban in it.</summary>
public sealed record TaskFields(IReadOnlyList<TaskField> Fields)
{
    /// <summary>text, number, date (yyyy-mm-dd), select (one of the options), checkbox, or url.</summary>
    public static readonly IReadOnlyList<string> Types = ["text", "number", "date", "select", "checkbox", "url"];

    public const int MaxFields = 30;
    public const int MaxNameLength = 60;
    public const int MaxOptions = 50;
    public const int MaxOptionLength = 60;
    public const int MaxIdLength = 40;

    /// <summary>
    /// The fields as stored: names and options trimmed, empty options and repeats dropped, missing ids made. An error, and
    /// null, if anything is malformed.
    /// </summary>
    public static TaskFields? Normalize(IReadOnlyList<TaskField>? fields, out string? error)
    {
        error = null;
        var list = new List<TaskField>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields ?? [])
        {
            var name = (field.Name ?? "").Trim();
            var type = (field.Type ?? "").Trim().ToLowerInvariant();
            var id = string.IsNullOrWhiteSpace(field.Id) ? Guid.CreateVersion7().ToString() : field.Id.Trim();
            if (name.Length is 0 or > MaxNameLength)
            {
                error = $"A field needs a name of up to {MaxNameLength} characters.";
                return null;
            }

            if (!Types.Contains(type))
            {
                error = $"\"{name}\": a field's type is one of {string.Join(", ", Types)}.";
                return null;
            }

            if (id.Length > MaxIdLength || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') || !ids.Add(id))
            {
                error = $"\"{name}\": its id is malformed or used twice.";
                return null;
            }

            var options = type == "select"
                ? (field.Options ?? []).Select(o => (o ?? "").Trim()).Where(o => o.Length > 0).Distinct(StringComparer.Ordinal).ToList()
                : [];
            if (options.Count > MaxOptions || options.Any(o => o.Length > MaxOptionLength))
            {
                error = $"\"{name}\": up to {MaxOptions} choices of up to {MaxOptionLength} characters each.";
                return null;
            }

            if (type == "select" && options.Count == 0)
            {
                error = $"\"{name}\": a choice field needs at least one choice.";
                return null;
            }

            list.Add(new TaskField(id, name, type, options));
        }

        if (list.Count > MaxFields)
        {
            error = $"An organisation can have up to {MaxFields} task fields.";
            return null;
        }

        return new TaskFields(list);
    }
}
