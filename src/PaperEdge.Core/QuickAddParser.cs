using System.Globalization;
using System.Text.RegularExpressions;

namespace PaperEdge.Core;

public sealed record QuickAddResult(
    string Title,
    Priority Priority,
    DateOnly? DueDate,
    TimeOnly? DueTime,
    string? ProjectName)
{
    public bool HasTitle => !string.IsNullOrWhiteSpace(Title);
    public bool HasDue => DueDate is not null;
}

/// <summary>
/// Parses lightweight inline markers from a quick-add line:
///   #project   !p0..!p3 (or !0..!3)   @today/@tomorrow/@后天/@周五/@下周X/@MM-DD/@YYYY-MM-DD
/// Date tokens may carry an attached time: @明天18:00, @12-25 09:30 (no internal space), @9点30分.
/// A standalone @HH:mm applies to the date token in the same line, or to today.
/// Markers only count when preceded by whitespace or at the start of the line; unrecognised
/// tokens stay in the title.
/// </summary>
public static partial class QuickAddParser
{
    private const string TrailingPunctuation = ",.;!?，。；！？、";

    [GeneratedRegex(@"(?<!\S)#(?<name>\S+)", RegexOptions.Compiled)]
    private static partial Regex ProjectTokenRegex();

    [GeneratedRegex(@"(?<!\S)![pP]?(?<n>[0-3])[，。；！？、,.;!?]?(?=\s|$)", RegexOptions.Compiled)]
    private static partial Regex PriorityTokenRegex();

    [GeneratedRegex(@"(?<!\S)@(?<token>[^\s@]+)", RegexOptions.Compiled)]
    private static partial Regex DueTokenRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"^(?<date>.*?)(?<h>\d{1,2})[:：](?<m>\d{2})$", RegexOptions.Compiled)]
    private static partial Regex ColonTimeRegex();

    [GeneratedRegex(@"^(?<date>.*?)(?<h>\d{1,2})点(?:(?<m>\d{1,2})分?)?$", RegexOptions.Compiled)]
    private static partial Regex DianTimeRegex();

    [GeneratedRegex(@"^(?<y>\d{4})[-/](?<m>\d{1,2})[-/](?<d>\d{1,2})$", RegexOptions.Compiled)]
    private static partial Regex IsoDateRegex();

    [GeneratedRegex(@"^(?<m>\d{1,2})[-/](?<d>\d{1,2})$", RegexOptions.Compiled)]
    private static partial Regex ShortDateRegex();

    [GeneratedRegex(@"^(?<prefix>下)?(?:周|星期)(?<day>[一二三四五六日天])$", RegexOptions.Compiled)]
    private static partial Regex WeekdayRegex();

    public static QuickAddResult Parse(string? input, DateTimeOffset now)
    {
        var text = (input ?? "").Trim();
        if (text.Length == 0) return new QuickAddResult("", Priority.None, null, null, null);

        var today = DateOnly.FromDateTime(now.DateTime);
        string? projectName = null;
        var priority = Priority.None;
        DateOnly? parsedDate = null;
        TimeOnly? parsedTime = null;

        text = ProjectTokenRegex().Replace(text, match =>
        {
            var name = TrimToken(match.Groups["name"].Value);
            if (name.Length == 0) return match.Value;
            projectName = name;
            return "";
        });

        text = PriorityTokenRegex().Replace(text, match =>
        {
            priority = (Priority)int.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture);
            return "";
        });

        text = DueTokenRegex().Replace(text, match =>
        {
            var token = TrimToken(match.Groups["token"].Value);
            return TryApplyDueToken(token, today, ref parsedDate, ref parsedTime) ? "" : match.Value;
        });

        DateOnly? finalDate = parsedDate;
        if (parsedTime is not null && finalDate is null) finalDate = today;
        if (parsedDate is null && parsedTime is null) finalDate = null;

        var title = WhitespaceRegex().Replace(text, " ").Trim();
        return new QuickAddResult(title, priority, finalDate, finalDate is null ? null : parsedTime, projectName);
    }

    private static string TrimToken(string token)
    {
        var trimmed = token.TrimEnd(TrailingPunctuation.ToCharArray());
        return trimmed.Length == 0 ? token : trimmed;
    }

    private static bool TryApplyDueToken(string token, DateOnly today, ref DateOnly? parsedDate, ref TimeOnly? parsedTime)
    {
        if (token.Length == 0) return false;

        string datePart = token;
        TimeOnly? time = null;
        var hasTime = false;

        var match = ColonTimeRegex().Match(token);
        if (!match.Success) match = DianTimeRegex().Match(token);
        if (match.Success)
        {
            if (!int.TryParse(match.Groups["h"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var hour)) return false;
            var minute = 0;
            if (match.Groups["m"].Success &&
                !int.TryParse(match.Groups["m"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out minute)) return false;
            if (hour > 23 || minute > 59) return false;
            time = new TimeOnly(hour, minute);
            hasTime = true;
            datePart = match.Groups["date"].Value;
        }

        DateOnly? explicitDate = null;
        if (datePart.Length > 0)
        {
            if (!TryParseDatePart(datePart, today, out var date)) return false;
            explicitDate = date;
        }

        if (explicitDate is null && !hasTime) return false;

        if (explicitDate is not null) parsedDate = explicitDate;
        if (hasTime) parsedTime = time;
        return true;
    }

    private static bool TryParseDatePart(string text, DateOnly today, out DateOnly date)
    {
        date = default;
        var value = text.Trim();

        switch (value.ToLowerInvariant())
        {
            case "今天":
            case "today":
                date = today;
                return true;
            case "明天":
            case "tomorrow":
                date = today.AddDays(1);
                return true;
            case "后天":
                date = today.AddDays(2);
                return true;
            case "大后天":
                date = today.AddDays(3);
                return true;
        }

        var weekday = WeekdayRegex().Match(value);
        if (weekday.Success)
        {
            var target = weekday.Groups["day"].Value switch
            {
                "一" => DayOfWeek.Monday,
                "二" => DayOfWeek.Tuesday,
                "三" => DayOfWeek.Wednesday,
                "四" => DayOfWeek.Thursday,
                "五" => DayOfWeek.Friday,
                "六" => DayOfWeek.Saturday,
                _ => DayOfWeek.Sunday,
            };

            if (weekday.Groups["prefix"].Success)
            {
                var daysToNextMonday = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
                if (daysToNextMonday == 0) daysToNextMonday = 7;
                var nextMonday = today.AddDays(daysToNextMonday);
                var offset = ((int)target - (int)DayOfWeek.Monday + 7) % 7;
                date = nextMonday.AddDays(offset);
            }
            else
            {
                var offset = ((int)target - (int)today.DayOfWeek + 7) % 7;
                date = today.AddDays(offset);
            }

            return true;
        }

        var iso = IsoDateRegex().Match(value);
        if (iso.Success)
        {
            if (!TryCreateDate(iso.Groups["y"].Value, iso.Groups["m"].Value, iso.Groups["d"].Value, out date)) return false;
            return true;
        }

        var shortDate = ShortDateRegex().Match(value);
        if (shortDate.Success)
        {
            if (!TryCreateDate(today.Year.ToString(CultureInfo.InvariantCulture), shortDate.Groups["m"].Value, shortDate.Groups["d"].Value, out var candidate))
            {
                return false;
            }

            if (candidate < today)
            {
                if (!TryCreateDate((today.Year + 1).ToString(CultureInfo.InvariantCulture), shortDate.Groups["m"].Value, shortDate.Groups["d"].Value, out candidate))
                {
                    return false;
                }
            }

            date = candidate;
            return true;
        }

        return false;
    }

    private static bool TryCreateDate(string yearText, string monthText, string dayText, out DateOnly date)
    {
        date = default;
        if (!int.TryParse(yearText, NumberStyles.None, CultureInfo.InvariantCulture, out var year) ||
            !int.TryParse(monthText, NumberStyles.None, CultureInfo.InvariantCulture, out var month) ||
            !int.TryParse(dayText, NumberStyles.None, CultureInfo.InvariantCulture, out var day))
        {
            return false;
        }

        if (year < 2000 || year > 2200 || month < 1 || month > 12 || day < 1 || day > 31) return false;
        try
        {
            date = new DateOnly(year, month, day);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }
}
