namespace PaperEdge.Core;

public sealed record SearchResults(IReadOnlyList<TodoItem> Open, IReadOnlyList<TodoItem> Completed)
{
    public int Total => Open.Count + Completed.Count;
    public static SearchResults Empty { get; } = new(Array.Empty<TodoItem>(), Array.Empty<TodoItem>());
}

/// <summary>In-memory full-text search across titles, notes, subtask titles and project names.</summary>
public static class TodoSearch
{
    public static string[] SplitTerms(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<string>();
        return query
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static bool Matches(TodoItem task, string? projectName, IReadOnlyList<string> terms)
    {
        if (terms.Count == 0) return false;

        var haystack = string.Join(
            "\n",
            task.Title,
            task.Notes,
            projectName ?? "",
            string.Join("\n", task.Subtasks.Select(s => s.Title)));

        foreach (var term in terms)
        {
            if (!haystack.Contains(term, StringComparison.OrdinalIgnoreCase)) return false;
        }

        return true;
    }

    public static SearchResults Search(
        IEnumerable<TodoItem> tasks,
        IReadOnlyDictionary<string, string> projectNames,
        string? query,
        DateTimeOffset now)
    {
        var terms = SplitTerms(query);
        if (terms.Length == 0) return SearchResults.Empty;

        var matched = new List<TodoItem>();
        foreach (var task in tasks)
        {
            string? projectName = null;
            if (task.ProjectId is not null) projectNames.TryGetValue(task.ProjectId, out projectName);
            if (Matches(task, projectName, terms)) matched.Add(task);
        }

        var open = new List<TodoItem>();
        foreach (var section in TaskRules.BuildOpenSections(matched, projectId: null, SortMode.Smart, now))
        {
            open.AddRange(section.Tasks);
        }

        var completed = TaskRules.GetCompleted(matched, projectId: null);
        return new SearchResults(open, completed);
    }
}
