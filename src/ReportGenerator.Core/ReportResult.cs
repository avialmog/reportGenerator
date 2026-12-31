namespace ReportGenerator.Core;

/// <summary>התוצאה הגולמית מהמסד: עמודה לכל שדה בדוח, גם אם הוא מוסתר.</summary>
public sealed record ReportResult(IReadOnlyList<OutputColumn> Columns, IReadOnlyList<object?[]> Rows, bool Truncated)
{
    /// <summary>עיצוב שסקריפט קבע, לפי השורה עצמה, כך שהוא נשאר איתה גם בתוך קבוצות.</summary>
    public IReadOnlyDictionary<object?[], ScriptStyle>? Styles { get; init; }

    /// <summary>
    /// מתאים תוצאה של פרוצדורה לשדות הדוח לפי שם העמודה. שדה שלא חזר מהפרוצדורה נשאר במקומו, ריק ומוסתר,
    /// כדי שהקבוצות והסיכומים ימשיכו להצביע על השדות הנכונים. עמודות חדשות מתווספות בסוף.
    /// </summary>
    public ReportResult MatchByName(IReadOnlyList<ReportField> fields, IReadOnlyList<string>? inactive = null)
    {
        var order = new List<int>();
        var columns = new List<OutputColumn>();
        foreach (var f in fields)
        {
            // שדה JavaScript עוד לא חושב, ולכן הוא ריק אבל מוצג
            if (f.Script is not null) { order.Add(-1); columns.Add(new OutputColumn(string.IsNullOrWhiteSpace(f.Header) ? f.Column : f.Header.Trim(), FieldKind.Other, f.Format ?? new FieldFormat())); continue; }
            var i = Columns.ToList().FindIndex(c => c.Header == f.Column);
            var format = f.Format ?? (i < 0 ? new FieldFormat() : Columns[i].Format);
            order.Add(i);
            columns.Add(new OutputColumn(string.IsNullOrWhiteSpace(f.Header) ? f.Column : f.Header.Trim(),
                i < 0 ? FieldKind.Other : Columns[i].Kind, i < 0 ? format with { Hidden = true } : format));
        }
        for (var i = 0; i < Columns.Count; i++) if (!order.Contains(i) && inactive?.Contains(Columns[i].Header) != true) { order.Add(i); columns.Add(Columns[i]); }
        return this with { Columns = columns, Rows = Rows.Select(r => order.Select(i => i < 0 ? null : r[i]).ToArray()).ToList() };
    }
}
