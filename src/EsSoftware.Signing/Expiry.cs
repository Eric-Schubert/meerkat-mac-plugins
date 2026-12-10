using Meerkat.Abstractions;

namespace EsSoftware.Signing;

internal interface IExpiring
{
    string GroupKey { get; }

    DateTimeOffset Expires { get; }

    bool IsRevoked { get; }
}

public enum ExpiryState
{
    Expired,
    Revoked,
    Urgent,
    Soon,
    Fine,
    Older,
    Replaced,
}

internal sealed record Judged<T>(T Item, ExpiryState State, bool Decides)
    where T : IExpiring
{
    public WidgetSeverity? Severity => Expiry.SeverityOf(State);

    public bool IsProblem => Severity is not null;
}

internal static class Expiry
{
    public const int UrgentDays = 7;
    public const int DefaultWarnDays = 30;
    public const int MaximumWarnDays = 365;

    public static IReadOnlyList<Judged<T>> Judge<T>(IEnumerable<T> items, DateTimeOffset now, int warnDays)
        where T : IExpiring =>
        items
            .GroupBy(item => item.GroupKey, StringComparer.Ordinal)
            .SelectMany(group =>
            {
                var newest = group.Where(item => !item.IsRevoked).MaxBy(item => item.Expires) ?? group.MaxBy(item => item.Expires)!;
                return group.Select(item => ReferenceEquals(item, newest)
                    ? new Judged<T>(item, item.IsRevoked ? ExpiryState.Revoked : StateOf(item.Expires, now, warnDays), true)
                    : new Judged<T>(item, item.IsRevoked || item.Expires <= now ? ExpiryState.Replaced : ExpiryState.Older, false));
            })
            .OrderBy(judged => judged.State)
            .ThenBy(judged => judged.Item.Expires)
            .ToList();

    public static ExpiryState StateOf(DateTimeOffset expires, DateTimeOffset now, int warnDays)
    {
        var left = expires - now;
        if (left <= TimeSpan.Zero)
        {
            return ExpiryState.Expired;
        }

        if (left > TimeSpan.FromDays(warnDays))
        {
            return ExpiryState.Fine;
        }

        return left <= TimeSpan.FromDays(UrgentDays) ? ExpiryState.Urgent : ExpiryState.Soon;
    }

    public static WidgetSeverity? SeverityOf(ExpiryState state) => state switch
    {
        ExpiryState.Expired or ExpiryState.Revoked => WidgetSeverity.Error,
        ExpiryState.Urgent or ExpiryState.Soon => WidgetSeverity.Warning,
        _ => null,
    };

    public static int ValidWarnDays(int days) => days is >= 1 and <= MaximumWarnDays ? days : DefaultWarnDays;
}
