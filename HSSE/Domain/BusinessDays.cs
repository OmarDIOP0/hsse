namespace HSSE.Domain;

/// <summary>Calcul des échéances SLA en jours ouvrés (lundi → vendredi).</summary>
public static class BusinessDays
{
    public static DateTime Add(DateTime start, int days)
    {
        var result = start;
        var remaining = Math.Max(0, days);
        while (remaining > 0)
        {
            result = result.AddDays(1);
            if (result.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) remaining--;
        }
        return result;
    }
}
