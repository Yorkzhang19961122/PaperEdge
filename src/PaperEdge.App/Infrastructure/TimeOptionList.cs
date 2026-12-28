using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PaperEdge.App.Infrastructure;

/// <summary>15-minute dropdown choices for due times; an existing off-grid time is kept selectable.</summary>
internal static class TimeOptionList
{
    private static readonly string[] IncludeFormats = { "H:mm", "HH:mm" };

    public static IReadOnlyList<string> Default { get; } = BuildDefault();

    public static IReadOnlyList<string> Build(string? existingTime)
    {
        if (string.IsNullOrWhiteSpace(existingTime)) return Default;
        var normalized = existingTime.Trim().Replace('：', ':');
        if (Default.Contains(normalized, StringComparer.Ordinal)) return Default;
        if (!TimeOnly.TryParseExact(normalized, IncludeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return Default;
        }

        var label = parsed.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (Default.Contains(label, StringComparer.Ordinal)) return Default;

        var options = Default.ToList();
        options.Add(label);
        options.Sort(StringComparer.Ordinal);
        return options;
    }

    private static IReadOnlyList<string> BuildDefault()
    {
        var options = new List<string>(96);
        for (var minutes = 0; minutes < 24 * 60; minutes += 15)
        {
            options.Add($"{minutes / 60:00}:{minutes % 60:00}");
        }
        return options;
    }
}
