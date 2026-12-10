using System.Globalization;

namespace EsSoftware.MacDev;

public static class Format
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Bytes(long bytes)
    {
        double value = bytes;
        var unit = 0;
        while (value >= 1000 && unit < Units.Length - 1)
        {
            value /= 1000;
            unit++;
        }

        var number = unit == 0 ? bytes.ToString(CultureInfo.InvariantCulture) : value.ToString(value >= 100 ? "0" : "0.0", CultureInfo.InvariantCulture);
        return $"{number} {Units[unit]}";
    }

    public static string Span(TimeSpan span)
    {
        span = span.Duration();
        if (span < TimeSpan.FromMinutes(1))
        {
            return "less than a minute";
        }

        if (span < TimeSpan.FromHours(1))
        {
            return Plural((int)span.TotalMinutes, "minute");
        }

        if (span < TimeSpan.FromDays(2))
        {
            return Plural((int)span.TotalHours, "hour");
        }

        return Plural((int)span.TotalDays, "day");
    }

    public static string Relative(DateTimeOffset moment, DateTimeOffset now) =>
        moment > now ? $"in {Span(moment - now)}" : $"{Span(now - moment)} ago";

    public static string Date(DateTimeOffset moment) =>
        moment.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    public static string Plural(int count, string word) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {word}{(count == 1 ? string.Empty : "s")}");
}
