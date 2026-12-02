using System.Globalization;

namespace HSSE.Infrastructure;

/// <summary>
/// Les dates sont stockées en UTC et affichées à l'heure de Dakar (Africa/Dakar, UTC+0), au format français.
/// </summary>
public static class DakarTime
{
    public static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    private static readonly TimeZoneInfo Zone = FindZone();

    private static TimeZoneInfo FindZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Africa/Dakar");
        }
        catch (TimeZoneNotFoundException)
        {
            // Image sans base tzdata : Dakar est à UTC+0 toute l'année, sans heure d'été.
            return TimeZoneInfo.Utc;
        }
    }

    public static DateTime Now => ToDakar(DateTime.UtcNow);

    public static DateTime ToDakar(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    /// <summary>« lun. 12 oct. »</summary>
    public static string ShortDay(DateTime utc) => ToDakar(utc).ToString("ddd d MMM", French);

    /// <summary>« 12 octobre 2026 »</summary>
    public static string LongDate(DateTime utc) => ToDakar(utc).ToString("d MMMM yyyy", French);

    /// <summary>« 12/10/2026 à 14:05 »</summary>
    public static string DateTimeText(DateTime utc) => ToDakar(utc).ToString("dd/MM/yyyy 'à' HH:mm", French);

    /// <summary>« il y a 3 min », « hier », « dans 5 jours »…</summary>
    public static string Relative(DateTime utc, DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var delta = now - utc;
        var future = delta < TimeSpan.Zero;
        var span = future ? -delta : delta;

        string text;
        if (span < TimeSpan.FromSeconds(45)) return "à l'instant";
        if (span < TimeSpan.FromMinutes(60)) text = $"{Math.Max(1, (int)span.TotalMinutes)} min";
        else if (span < TimeSpan.FromHours(24)) text = $"{(int)span.TotalHours} h";
        else if (span < TimeSpan.FromDays(2)) return future ? "demain" : "hier";
        else if (span < TimeSpan.FromDays(31)) text = $"{(int)span.TotalDays} jours";
        else return LongDate(utc);

        return future ? $"dans {text}" : $"il y a {text}";
    }
}
