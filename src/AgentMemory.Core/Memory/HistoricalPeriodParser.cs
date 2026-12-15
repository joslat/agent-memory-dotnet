using System.Globalization;
using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Core.Memory;

/// <summary>Resolves an explicit, completed calendar period for historical recall.</summary>
internal static class HistoricalPeriodParser
{
    internal static TimeWindow? ResolveWindow(string text, DateTimeOffset reference) =>
        Resolve(text, reference) is { Start: { } start, End: { } end }
            ? new TimeWindow { StartUtc = start.ToUniversalTime(), EndUtc = end.ToUniversalTime() }
            : null;

    private const RegexOptions Options =
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture;

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(100);

    private const string Month =
        @"(?:january|february|march|april|may|june|july|august|september|october|november|december|"
        + @"jan|feb|mar|apr|jun|jul|aug|sept?|oct|nov|dec)";
    private const string Weekday = @"(?:mon|tues|wednes|thurs|fri|satur|sun)day";
    private const string Day = @"[0-9]{1,2}(?:st|nd|rd|th)?";
    private const string DayFirst = @"(?:the\s+)?" + Day;
    private const string ExplicitYear = @"(?:,?\s+(?:19|20)[0-9]{2})?";
    private const string RangeJoin = @"\s+(?:and|to|until|till|through|thru|-)\s+";

    // Match the explicit date forms understood by TemporalWindowParser so it receives only the
    // named date or range. In particular its relative periods and event anchors are excluded.
    private const string OnDay =
        @"on\s+(?:(?<weekday>" + Weekday + @"),?\s+)?"
        + @"(?:" + Month + @"\.?\s+" + Day + @"|" + DayFirst + @"(?:\s+of)?\s+" + Month + @"\.?)"
        + ExplicitYear;
    private const string DateRange =
        @"(?:between|from)\s+(?:"
        + Month + @"\.?\s+" + Day + RangeJoin + @"(?:" + Month + @"\.?\s+)?" + Day
        + @"|" + DayFirst + @"(?:\s+(?:of\s+)?" + Month + @"\.?)?" + RangeJoin
        + DayFirst + @"(?:\s+of)?\s+" + Month + @"\.?)" + ExplicitYear;

    private static readonly Regex Period = new(
        @"\b(?:(?<explicit>" + OnDay + @"|" + DateRange + @")"
        + @"|(?<relative>yesterday)|last\s+(?<relative>week|month|year|summer)"
        + @"|(?:back\s+in|in|during)\s+"
        + @"(?:(?<month>" + Month + @")(?:\.?\s+(?<year>[0-9]{4}))?|(?<year>[0-9]{4})))\b",
        Options, Timeout);

    private static readonly Regex OpenOrQualifiedPeriod = new(
        @"\b(?:as\s+of|since|before|after|from|until|till|through|thru|by|around|about|early|late|mid|"
        + @"not|except|excluding|outside(?:\s+of)?|the)\s*\z", Options, Timeout);

    private static readonly Regex PeriodContinuation = new(
        @"\A(?:[-/]|\s*[,./:-]?\s*[0-9]|\s+of\b"
        + @"|\s*[,;]\s*(?:" + Month + @"|" + Weekday + @")\b"
        + @"|\s*[,;]?\s*(?:and|or|to|through|thru|until|till|versus|vs\.?)\s+"
        + @"(?:" + Month + @"|" + Weekday + @"|[0-9]+)\b)", Options, Timeout);

    private static readonly Regex ExplicitDateContinuation = new(@"\A\s+" + Month + @"\b", Options, Timeout);

    // A year immediately followed by a noun can be a quantity in an arbitrary unit.
    private static readonly Regex YearEnding = new(
        @"\A\s*(?:\z|[?!.,;)\]}]|(?:and|or|but|when|where|while|because|which|before|after|during|"
        + @"with|without|for|from|on|at|in|by|as|about|under|I|we|you|he|she|they|it|"
        + @"was|were|did|had|has|have|what|who|why|how)\b)", Options, Timeout);

    private static readonly Regex OtherTemporalReference = new(
        @"\b(?:today|tonight|tomorrow|will|would|going\s+to|upcoming|coming\s+up|"
        + @"(?:day|week|month|quarter|year)s?\s+ago|last\s+(?:weekend|quarter|spring|autumn|fall|winter)|"
        + @"(?:this|next|coming)\s+(?:day|week|weekend|month|quarter|year|spring|summer|autumn|fall|winter|"
        + Month + @"))\b",
        Options, Timeout);

    private static readonly Regex PastWording = new(
        @"\b(?:did|was|were|had|used\s+to|happened|back\s+in)\b", Options, Timeout);

    private static readonly Regex UncertainMonthWording = new(
        @"['\u2019]d\b|\b(?:plans?|planned|planning|booked|scheduled|due)\b", Options, Timeout);

    /// <summary>Returns the inclusive bounds in <paramref name="now"/>'s offset, when the whole period is past.</summary>
    internal static TemporalWindowQuery? Resolve(string? question, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(question)) return null;

        try
        {
            return BoundedParse.OrElse(() => ResolveCore(question, now), null);
        }
        catch (ArgumentOutOfRangeException)
        {
            // A calendar boundary or its UTC instant can fall outside the representable range.
            return null;
        }
    }

    private static TemporalWindowQuery? ResolveCore(string question, DateTimeOffset now)
    {
        var cue = Period.Match(question);
        if (!cue.Success || cue.NextMatch().Success || OtherTemporalReference.IsMatch(question)) return null;

        var prefix = question.AsSpan(0, cue.Index);
        var suffix = question.AsSpan(cue.Index + cue.Length);
        if (OpenOrQualifiedPeriod.IsMatch(prefix) || PeriodContinuation.IsMatch(suffix)) return null;

        TemporalWindowQuery? window;
        if (cue.Groups["explicit"].Success)
        {
            if (ExplicitDateContinuation.IsMatch(suffix)) return null;
            window = TemporalWindowParser.Resolve(cue.Value, now);
            if (cue.Groups["weekday"] is { Success: true } weekday && window?.Start is { } start &&
                !weekday.Value.Equals(start.DayOfWeek.ToString(), StringComparison.OrdinalIgnoreCase))
                return null;
        }
        else if (cue.Groups["relative"] is { Success: true } relative)
        {
            window = RelativePeriod(relative.Value, now);
        }
        else
        {
            window = NamedPeriod(question, cue, suffix, now);
        }

        return window is { Start: not null, End: { } end, Anchor: null } && end < now ? window : null;
    }

    private static TemporalWindowQuery? NamedPeriod(
        string question, Match cue, ReadOnlySpan<char> suffix, DateTimeOffset now)
    {
        var namedYear = cue.Groups["year"];
        var namedMonth = cue.Groups["month"];
        if (!namedMonth.Success && !YearEnding.IsMatch(suffix)) return null;

        var year = namedYear.Success ? int.Parse(namedYear.Value, CultureInfo.InvariantCulture) : now.Year;
        var month = namedMonth.Success ? MonthNumber(namedMonth.Value) : 1;
        if (!namedYear.Success && month > now.Month)
        {
            if (!PastWording.IsMatch(question) || UncertainMonthWording.IsMatch(question)) return null;
            year--;
        }

        var start = new DateOnly(year, month, 1);
        var next = namedMonth.Success ? start.AddMonths(1) : start.AddYears(1);
        return Window(start, next, now.Offset);
    }

    private static TemporalWindowQuery RelativePeriod(string period, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.DateTime);
        var monday = today.AddDays(-((int)today.DayOfWeek + 6) % 7);
        var month = new DateOnly(today.Year, today.Month, 1);
        var year = new DateOnly(today.Year, 1, 1);
        return period.ToLowerInvariant() switch
        {
            "yesterday" => Window(today.AddDays(-1), today, now.Offset),
            "week" => Window(monday.AddDays(-7), monday, now.Offset),
            "month" => Window(month.AddMonths(-1), month, now.Offset),
            // "Last summer" is June through August of the previous calendar year.
            "summer" => Window(new DateOnly(today.Year - 1, 6, 1), new DateOnly(today.Year - 1, 9, 1), now.Offset),
            _ => Window(year.AddYears(-1), year, now.Offset),
        };
    }

    private static TemporalWindowQuery Window(DateOnly first, DateOnly next, TimeSpan offset) => new()
    {
        Start = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), offset),
        End = new DateTimeOffset(next.ToDateTime(TimeOnly.MinValue), offset).AddTicks(-1),
    };

    private static int MonthNumber(string name) => name.ToLowerInvariant() switch
    {
        "january" or "jan" => 1, "february" or "feb" => 2, "march" or "mar" => 3, "april" or "apr" => 4,
        "may" => 5, "june" or "jun" => 6, "july" or "jul" => 7, "august" or "aug" => 8,
        "september" or "sep" or "sept" => 9, "october" or "oct" => 10, "november" or "nov" => 11,
        "december" or "dec" => 12,
        _ => 0,
    };
}
