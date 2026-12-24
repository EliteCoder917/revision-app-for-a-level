namespace Revision.Core.Allowance;

/// <summary>Shares a daily request budget equally, rotating who gets the remainder. The server's SQL function is the authority; this mirrors it for tests and display.</summary>
public static class DailyShare
{
    /// <returns>Requests per member in stable membership order, and where tomorrow's remainder starts.</returns>
    public static (int[] shares, int nextStart) Split(int budget, int members, int start)
    {
        if (members <= 0) return ([], start); int each = budget / members, extra = budget % members; start = ((start % members) + members) % members;
        var s = Enumerable.Repeat(each, members).ToArray(); for (int i = 0; i < extra; i++) s[(start + i) % members]++; return (s, (start + extra) % members);
    }
    public static DateTimeOffset NextReset(DateTimeOffset now, TimeSpan at, string zone = "Europe/London")
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById(zone); var local = TimeZoneInfo.ConvertTime(now, tz); var d = local.Date + at; if (d <= local.DateTime) d = d.AddDays(1);
        while (tz.IsInvalidTime(d)) d = d.AddMinutes(30); return new DateTimeOffset(d, tz.GetUtcOffset(d));
    }
}
