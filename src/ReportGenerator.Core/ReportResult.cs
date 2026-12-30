namespace ReportGenerator.Core;

/// <summary>התוצאה הגולמית מהמסד: עמודה לכל שדה בדוח, גם אם הוא מוסתר.</summary>
public sealed record ReportResult(IReadOnlyList<OutputColumn> Columns, IReadOnlyList<object?[]> Rows, bool Truncated)
{
    /// <summary>
    /// מתאים תוצאה של פרוצדורה לשדות הדוח לפי שם העמודה. שדה שלא חזר מהפרוצדורה נשאר במקומו, ריק ומוסתר,
    /// כדי שהקבוצות והסיכומים ימשיכו להצביע על השדות הנכונים. עמודות חדשות מתווספות בסוף.
    /// </summary>
    public ReportResult MatchByName(IReadOnlyList<ReportField> fields)
    {
        var order = new List<int>();
        var columns = new List<OutputColumn>();
        foreach (var f in fields)
        {
            var i = Columns.ToList().FindIndex(c => c.Header == f.Column);
            var format = f.Format ?? (i < 0 ? new FieldFormat() : Columns[i].Format);
            order.Add(i);
            columns.Add(new OutputColumn(string.IsNullOrWhiteSpace(f.Header) ? f.Column : f.Header.Trim(),
                i < 0 ? FieldKind.Other : Columns[i].Kind, i < 0 ? format with { Hidden = true } : format));
        }
        for (var i = 0; i < Columns.Count; i++) if (!order.Contains(i)) { order.Add(i); columns.Add(Columns[i]); }
        return this with { Columns = columns, Rows = Rows.Select(r => order.Select(i => i < 0 ? null : r[i]).ToArray()).ToList() };
    }
}
