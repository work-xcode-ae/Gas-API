namespace SedraPetrol.Api.Services;

/// <summary>
/// Plans the instalments of a maintenance contract over ALL its years (the annual value is per contract year).
/// The portal builds the same plan for its preview (src/utils/amcPlan.ts): keep both in step.
/// </summary>
public static class AmcPlan
{
    /// <summary>A remainder shorter than this after the last full period (e.g. an end date of exactly start + 1 year) belongs to the last period.</summary>
    public const int MinPeriodDays = 15;

    public record Line(int No, DateOnly PeriodStart, DateOnly PeriodEnd, decimal Amount);

    public static int[] PerYearOptions { get; } = { 1, 2, 4, 12 };

    /// <summary>First days of the periods of <paramref name="stepMonths"/> months inside the contract.</summary>
    public static List<DateOnly> Starts(DateOnly start, DateOnly end, int stepMonths)
    {
        var list = new List<DateOnly> { start };
        for (var k = 1; ; k++)
        {
            var d = start.AddMonths(k * stepMonths);
            if (end.DayNumber - d.DayNumber + 1 < MinPeriodDays) return list;
            list.Add(d);
        }
    }

    public static List<Line> Build(DateOnly start, DateOnly end, decimal annual, int perYear)
    {
        var step = 12 / perYear;
        var each = Math.Round(annual / perYear, 0, MidpointRounding.AwayFromZero);
        var starts = Starts(start, end, step);
        return starts.Select((s, i) =>
        {
            var full = start.AddMonths((i + 1) * step).AddDays(-1);
            var last = i == starts.Count - 1;
            var pEnd = last ? end : full;
            // the last instalment of a year takes the rounding difference
            var amount = i % perYear == perYear - 1 ? annual - each * (perYear - 1) : each;
            // a shorter last period (e.g. a contract of 15 months) is charged by months when it is whole months, else by days
            if (last && end < full && full.DayNumber - end.DayNumber >= MinPeriodDays)
            {
                var whole = Enumerable.Range(1, step).FirstOrDefault(m => start.AddMonths(i * step + m).AddDays(-1) == end);
                amount = Math.Round(whole > 0 ? amount * whole / step : amount * (end.DayNumber - s.DayNumber + 1) / (full.DayNumber - s.DayNumber + 1), 2, MidpointRounding.AwayFromZero);
            }
            return new Line(i + 1, s, pEnd, amount);
        }).ToList();
    }

    /// <summary>Instalments per year of an existing plan (for a renewal): the allowed number nearest to what its first year has.</summary>
    public static int PerYear(DateOnly start, DateOnly end, IReadOnlyCollection<DateOnly> dates)
    {
        var yearEnd = start.AddYears(1);
        var n = dates.Count(d => d < yearEnd);
        if (n == 0) return 1;
        var days = Math.Min(end.DayNumber - start.DayNumber + 1, yearEnd.DayNumber - start.DayNumber);
        var perYear = n * 365.0 / days;
        return PerYearOptions.OrderBy(o => Math.Abs(o - perYear)).First();
    }
}
