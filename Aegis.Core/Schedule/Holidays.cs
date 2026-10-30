namespace Aegis.Core.Schedule;

/// <summary>
/// US holidays, COMPUTED per date — never stored. That's what keeps them on the calendar "at all times": they
/// recur every year with no seeding, and clearing a day/week can't delete them. MemoryStore overlays them onto
/// the schedule reads (calendar grid, "what's on", week, morning brief).
/// </summary>
public static class Holidays
{
    public static IReadOnlyList<string> On(DateOnly d)
    {
        var list = new List<string>();
        foreach (var (date, name) in ForYear(d.Year))
            if (date == d) list.Add(name);
        return list;
    }

    public static IEnumerable<(DateOnly Date, string Name)> Between(DateOnly from, DateOnly to)
    {
        for (var y = from.Year; y <= to.Year; y++)
            foreach (var h in ForYear(y).Where(h => h.Date >= from && h.Date <= to).OrderBy(h => h.Date))
                yield return h;
    }

    internal static IEnumerable<(DateOnly Date, string Name)> ForYear(int y)
    {
        DateOnly D(int m, int day) => new(y, m, day);
        yield return (D(1, 1), "New Year's Day");
        yield return (Nth(y, 1, DayOfWeek.Monday, 3), "Martin Luther King Jr. Day");
        yield return (D(2, 14), "Valentine's Day");
        yield return (Nth(y, 2, DayOfWeek.Monday, 3), "Presidents' Day");
        yield return (D(3, 17), "St. Patrick's Day");
        yield return (Easter(y), "Easter");
        yield return (Nth(y, 5, DayOfWeek.Sunday, 2), "Mother's Day");
        yield return (Last(y, 5, DayOfWeek.Monday), "Memorial Day");
        yield return (Nth(y, 6, DayOfWeek.Sunday, 3), "Father's Day");
        yield return (D(6, 19), "Juneteenth");
        yield return (D(7, 4), "Independence Day");
        yield return (Nth(y, 9, DayOfWeek.Monday, 1), "Labor Day");
        yield return (D(10, 31), "Halloween");
        yield return (D(11, 11), "Veterans Day");
        yield return (Nth(y, 11, DayOfWeek.Thursday, 4), "Thanksgiving");
        yield return (D(12, 24), "Christmas Eve");
        yield return (D(12, 25), "Christmas");
        yield return (D(12, 31), "New Year's Eve");
    }

    private static DateOnly Nth(int y, int month, DayOfWeek dow, int n)
    {
        var first = new DateOnly(y, month, 1);
        return first.AddDays(((int)dow - (int)first.DayOfWeek + 7) % 7 + 7 * (n - 1));
    }

    private static DateOnly Last(int y, int month, DayOfWeek dow)
    {
        var last = new DateOnly(y, month, DateTime.DaysInMonth(y, month));
        return last.AddDays(-(((int)last.DayOfWeek - (int)dow + 7) % 7));
    }

    // Anonymous Gregorian algorithm (Meeus/Jones/Butcher) — exact for every Gregorian year.
    private static DateOnly Easter(int y)
    {
        int a = y % 19, b = y / 100, c = y % 100, d = b / 4, e = b % 4, f = (b + 8) / 25, g = (b - f + 1) / 3;
        int h = (19 * a + b - d - g + 15) % 30, i = c / 4, k = c % 4, l = (32 + 2 * e + 2 * i - h - k) % 7;
        int m = (a + 11 * h + 22 * l) / 451, month = (h + l - 7 * m + 114) / 31, day = (h + l - 7 * m + 114) % 31 + 1;
        return new DateOnly(y, month, day);
    }
}
