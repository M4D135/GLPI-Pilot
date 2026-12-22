namespace GlpiPilot.Core;

/// <summary>The public holidays of metropolitan France, computed here: no list to update each year, nothing asked of the network.</summary>
public static class WorkingDays
{
    public static string? Holiday(DateOnly day)
    {
        var easter = Easter(day.Year);
        return (day.Month, day.Day) switch
        {
            (1, 1) => "Jour de l’an", (5, 1) => "Fête du travail", (5, 8) => "8 mai", (7, 14) => "Fête nationale", (8, 15) => "Assomption",
            (11, 1) => "Toussaint", (11, 11) => "11 novembre", (12, 25) => "Noël",
            _ => (day.DayNumber - easter.DayNumber) switch { 1 => "Lundi de Pâques", 39 => "Ascension", 50 => "Lundi de Pentecôte", _ => null }
        };
    }
    public static bool IsWeekend(DateOnly day) => day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    // The anonymous Gregorian algorithm (Meeus, Jones, Butcher).
    internal static DateOnly Easter(int year)
    {
        int a = year % 19, b = year / 100, c = year % 100, d = b / 4, e = b % 4, g = (8 * b + 13) / 25, h = (19 * a + b - d - g + 15) % 30;
        int i = c / 4, k = c % 4, l = (32 + 2 * e + 2 * i - h - k) % 7, m = (a + 11 * h + 22 * l) / 451, sum = h + l - 7 * m + 114;
        return new(year, sum / 31, sum % 31 + 1);
    }
}
