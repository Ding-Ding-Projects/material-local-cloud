using System.Globalization;
using System.Text.RegularExpressions;

namespace LocalCloud.Schedules;

/// <summary>A schedule expression: <c>rate(5 minutes)</c> or <c>cron(minute hour day-of-month month day-of-week year)</c>, always in UTC.</summary>
public abstract partial class ScheduleExpression
{
    internal static ScheduleException Invalid(string reason) => new(reason);

    /// <summary>The first time after <paramref name="after"/> that the schedule fires, or null when it never will again.</summary>
    public abstract DateTimeOffset? Next(DateTimeOffset after);

    [GeneratedRegex(@"^rate\((\d+) (minute|minutes|hour|hours|day|days)\)$")]
    private static partial Regex RatePattern();

    [GeneratedRegex(@"^cron\(([^)]*)\)$")]
    private static partial Regex CronPattern();

    public static ScheduleExpression Parse(string text)
    {
        if (text.Length is 0 or > 256) throw Invalid("The expression must be between 1 and 256 characters.");
        if (RatePattern().Match(text) is { Success: true } rate)
        {
            if (!int.TryParse(rate.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 1) throw Invalid("Rate value must be a positive integer.");
            var unit = rate.Groups[2].Value;
            if (value == 1 && unit.EndsWith('s')) throw Invalid("If the value is equal to 1, then the unit must be singular.");
            if (value != 1 && !unit.EndsWith('s')) throw Invalid("If the value is greater than 1, the unit must be plural.");
            var span = unit.StartsWith("minute", StringComparison.Ordinal) ? TimeSpan.FromMinutes(value) : unit.StartsWith("hour", StringComparison.Ordinal) ? TimeSpan.FromHours(value) : TimeSpan.FromDays(value);
            if (span > TimeSpan.FromDays(3650)) throw Invalid("The rate is too long.");
            return new Rate(span);
        }
        if (CronPattern().Match(text) is { Success: true } cron) return Cron.Read(cron.Groups[1].Value);
        throw Invalid("The expression must be rate(value unit) or cron(fields).");
    }

    private sealed class Rate(TimeSpan every) : ScheduleExpression
    {
        public TimeSpan Every => every;
        public override DateTimeOffset? Next(DateTimeOffset after) => after + every;
    }

    /// <summary>The interval of a rate expression, or null for a cron expression.</summary>
    public TimeSpan? Interval => (this as Rate)?.Every;

    private sealed class Cron(Field minute, Field hour, Field dayOfMonth, Field month, Field dayOfWeek, Field year, bool domAny) : ScheduleExpression
    {
        public static Cron Read(string body)
        {
            var parts = body.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 6) throw Invalid("A cron expression has six fields: minutes, hours, day-of-month, month, day-of-week and year.");
            var months = new[] { "JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC" };
            var days = new[] { "SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT" };
            var minute = Field.Read(parts[0], 0, 59, null, "minutes");
            var hour = Field.Read(parts[1], 0, 23, null, "hours");
            var dom = Field.Read(parts[2], 1, 31, null, "day-of-month", allowLast: true);
            var month = Field.Read(parts[3], 1, 12, months, "month");
            var dow = Field.Read(parts[4], 1, 7, days, "day-of-week", allowLast: true);
            var year = Field.Read(parts[5], 1970, 2199, null, "year");
            var domAny = parts[2] == "?";
            var dowAny = parts[4] == "?";
            if (domAny == dowAny) throw Invalid("Support for specifying both a day-of-week AND a day-of-month parameter is not implemented.");
            return new Cron(minute, hour, dom, month, dow, year, domAny);
        }

        public override DateTimeOffset? Next(DateTimeOffset after)
        {
            var start = new DateTime(after.UtcDateTime.Year, after.UtcDateTime.Month, after.UtcDateTime.Day, after.UtcDateTime.Hour, after.UtcDateTime.Minute, 0, DateTimeKind.Utc).AddMinutes(1);
            for (var day = start.Date; day.Year <= 2199 && day < start.Date.AddDays(366 * 9); day = day.AddDays(1))
            {
                if (!year.Has(day.Year) || !month.Has(day.Month) || !DayMatches(day)) continue;
                var from = day == start.Date ? start : day;
                for (var h = from.Hour; h < 24; h++)
                {
                    if (!hour.Has(h)) continue;
                    for (var m = h == from.Hour ? from.Minute : 0; m < 60; m++)
                        if (minute.Has(m)) return new DateTimeOffset(day.AddHours(h).AddMinutes(m), TimeSpan.Zero);
                }
            }
            return null;
        }

        private bool DayMatches(DateTime day)
        {
            var weekday = (int)day.DayOfWeek + 1;
            var last = DateTime.DaysInMonth(day.Year, day.Month);
            if (domAny) return dayOfWeek.Has(weekday) || dayOfWeek.Last && weekday == 7;
            return dayOfMonth.Has(day.Day) || dayOfMonth.Last && day.Day == last;
        }
    }

    private sealed class Field
    {
        private readonly HashSet<int> _values = [];
        public bool Last { get; private set; }
        public bool Has(int v) => _values.Contains(v);

        public static Field Read(string text, int min, int max, string[]? names, string label, bool allowLast = false)
        {
            var field = new Field();
            if (text == "?")
            {
                if (!allowLast) throw Invalid($"The question mark is not allowed in {label}.");
                return field;
            }
            foreach (var part in text.Split(','))
            {
                if (allowLast && part == "L") { field.Last = true; continue; }
                var step = 1;
                var range = part;
                var slash = part.IndexOf('/');
                if (slash >= 0)
                {
                    if (!int.TryParse(part[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out step) || step < 1) throw Invalid($"The step in {label} is not valid.");
                    range = part[..slash];
                }
                int from, to;
                if (range == "*") { from = min; to = max; }
                else if (range.Contains('-'))
                {
                    var pair = range.Split('-');
                    if (pair.Length != 2) throw Invalid($"The range in {label} is not valid.");
                    from = Number(pair[0], min, max, names, label);
                    to = Number(pair[1], min, max, names, label);
                    if (from > to) throw Invalid($"The range in {label} runs backwards.");
                }
                else
                {
                    from = Number(range, min, max, names, label);
                    to = slash >= 0 ? max : from;
                }
                for (var v = from; v <= to; v += step) field._values.Add(v);
            }
            return field;
        }

        private static int Number(string text, int min, int max, string[]? names, string label)
        {
            if (names is not null && Array.IndexOf(names, text.ToUpperInvariant()) is >= 0 and var index) return index + 1;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < min || n > max) throw Invalid($"The value {text} in {label} must be between {min} and {max}.");
            return n;
        }
    }
}

/// <summary>A schedule expression that is not valid. The message says why.</summary>
public sealed class ScheduleException(string message) : Exception(message);
