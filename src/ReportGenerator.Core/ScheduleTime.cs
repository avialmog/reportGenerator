using System.Globalization;

namespace ReportGenerator.Core;

public enum Frequency { Hourly, Daily, Weekly, Monthly }

/// <summary>
/// מתי דוח מתוזמן רץ, לפי השעון של השרת. Time היא שעה כמו 08:30. Days: ‏0 הוא יום ראשון. Day הוא היום בחודש, ובחודש קצר יותר הדוח רץ ביום האחרון שלו.
/// ב-Hourly הדוח רץ בשעה Time, ואז כל Every שעות עד סוף היום.
/// </summary>
public sealed record ScheduleTime(Frequency Frequency, string Time, IReadOnlyList<int>? Days = null, int Day = 1, int Every = 1)
{
    private static readonly string[] DayNames = ["ראשון", "שני", "שלישי", "רביעי", "חמישי", "שישי", "שבת"];

    public void Validate()
    {
        if (!TimeOnly.TryParseExact(Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) throw new ReportException("יש להזין שעה, למשל 08:00.");
        if (Frequency == Frequency.Weekly && (Days is not { Count: > 0 } || Days.Any(d => d is < 0 or > 6))) throw new ReportException("יש לבחור לפחות יום אחד בשבוע.");
        if (Frequency == Frequency.Monthly && Day is < 1 or > 31) throw new ReportException("היום בחודש צריך להיות בין 1 ל-31.");
        if (Frequency == Frequency.Hourly && Every is < 1 or > 23) throw new ReportException("מספר השעות צריך להיות בין 1 ל-23.");
    }

    /// <summary>הזמן הבא, ב-UTC, שאחרי after.</summary>
    public DateTime Next(DateTime after, TimeZoneInfo zone)
    {
        Validate();
        var time = TimeOnly.ParseExact(Time, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan();
        for (var day = TimeZoneInfo.ConvertTimeFromUtc(after, zone).Date.AddDays(-1); ; day = day.AddDays(1))
        {
            if (Frequency == Frequency.Weekly && !Days!.Contains((int)day.DayOfWeek)) continue;
            if (Frequency == Frequency.Monthly && day.Day != Math.Min(Day, DateTime.DaysInMonth(day.Year, day.Month))) continue;
            for (var at = day + time; at.Date == day; at = at.AddHours(Every))
            {
                // בלילה שבו עוברים לשעון קיץ יש שעה שלא קיימת, והדוח רץ שעה אחריה
                var utc = TimeZoneInfo.ConvertTimeToUtc(zone.IsInvalidTime(at) ? at.AddHours(1) : at, zone);
                if (utc > after) return utc;
                if (Frequency != Frequency.Hourly) break;
            }
        }
    }

    public string Describe() => Frequency switch
    {
        Frequency.Hourly => (Every == 1 ? "כל שעה" : Every == 2 ? "כל שעתיים" : $"כל {Every} שעות") + $", החל מ-{Time}",
        Frequency.Weekly => (Days!.Distinct().Count() == 1 ? "כל יום " : "בימים ") + string.Join(", ", Days!.Distinct().Order().Select(d => DayNames[d])) + $", בשעה {Time}",
        Frequency.Monthly => $"ב-{Day} בכל חודש, בשעה {Time}",
        _ => $"כל יום, בשעה {Time}",
    };
}
