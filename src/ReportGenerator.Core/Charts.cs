namespace ReportGenerator.Core;

/// <summary>הנתונים של כל גרף שאינו מד. הציור עצמו נעשה בדפדפן.</summary>
public static partial class GaugeBuilder
{
    /// <summary>שמונה הצבעים שאפשר להבחין ביניהם. סדרה נוספת לא מקבלת צבע חוזר, אלא לא מוצגת.</summary>
    public const int MaxSeries = 8, MaxSlices = 6;
    private const string Empty = "(ריק)", Other = "אחר";
    private static int MaxCategories(ChartKind kind) => kind switch { ChartKind.Bar or ChartKind.StackedBar => 30, ChartKind.Line or ChartKind.Area or ChartKind.Scatter => 400, ChartKind.Radar => 12, _ => 40 };

    private static Chart Chart(ReportResult result, GaugeSettings g)
    {
        OutputColumn Column(int i) => i >= 0 && i < result.Columns.Count ? result.Columns[i] : throw new ReportException("גרף מתייחס לשדה שלא נמצא בדוח.");
        var column = Column(g.Field); var value = g.Function == Summary.Count ? $"{LayoutBuilder.Name(g.Function)} {column.Header}" : column.Header;
        if (g.By is not { } by) throw new ReportException($"בגרף של {value} יש לבחור לפי איזה שדה לחלק אותו.");
        var category = Column(by); var title = string.IsNullOrWhiteSpace(g.Title) ? $"{value} לפי {category.Header}" : g.Title;
        if (g.Function == Summary.Value) throw new ReportException($"בגרף {title} יש לבחור סכום, ממוצע, ספירה, מינימום או מקסימום.");
        if (g.Kind.IsPie() && g.Function is not (Summary.Sum or Summary.Count)) throw new ReportException($"בגרף {title} העוגה מציגה חלקים משלם, ולכן היא מתאימה רק לסכום או לספירה.");
        if ((g.Kind.IsStacked() || g.Kind == ChartKind.Area && g.SeriesBy is not null) && g.Function is not (Summary.Sum or Summary.Count)) throw new ReportException($"בגרף {title} הערכים מוערמים לסכום אחד, ולכן הוא מתאים רק לסכום או לספירה.");
        if (g.Kind is ChartKind.Combo or ChartKind.Scatter && g.Second is null) throw new ReportException($"בגרף {title} יש לבחור שדה נוסף{(g.Kind == ChartKind.Combo ? ", שיוצג כקו" : ", לציר השני")}.");
        if (g.SeriesBy is not null && g.Second is not null) throw new ReportException($"בגרף {title} בוחרים חלוקה לסדרות או שדה נוסף, ולא את שניהם.");
        Numeric(result, g.Field, g.Function, title);
        var secondBy = g.Function == Summary.Count ? Summary.Sum : g.Function; // יעד מול ספירה מסכמים, ולא סופרים
        if (g.Second is { } s2) { Column(s2); Numeric(result, s2, secondBy, title); }
        var notes = new List<string>();

        string Key(object?[] row, int i) => row[i] is null or "" ? Empty : ValueFormatter.Format(row[i], result.Columns[i]);
        var groups = new List<(string Name, object? Raw, List<object?[]> Rows)>(); var at = new Dictionary<string, int>();
        foreach (var row in result.Rows)
        {
            var key = Key(row, by);
            if (!at.TryGetValue(key, out var i)) { at[key] = i = groups.Count; groups.Add((key, row[by], [])); }
            groups[i].Rows.Add(row);
        }

        decimal? Number(List<object?[]> rows, int field, Summary function) => function != Summary.Count && rows.All(r => r[field] is null) ? null : LayoutBuilder.Summarize(rows, field, function, 0, rows.Count) switch
        {
            null => null,
            double d when !double.IsFinite(d) || Math.Abs(d) > 1e27 => null,
            var v => Convert.ToDecimal(v),
        };
        // ציר של קו הוא רצף, ולכן תאריכים ומספרים מסודרים לפי הערך ולא לפי הסדר בדוח
        if (g.Kind.IsContinuous()) { if (category.Kind is FieldKind.Date or FieldKind.Integer or FieldKind.Decimal) groups = groups.OrderBy(x => x.Raw is null or "" ? 1 : 0).ThenBy(x => x.Raw, Comparer<object?>.Create((a, b) => a is null || b is null ? 0 : LayoutBuilder.Compare(a, b))).ToList(); }
        else if (g.ByValue || g.Kind.IsPie()) groups = groups.OrderByDescending(x => Number(x.Rows, g.Field, g.Function) ?? decimal.MinValue).ToList();

        if (g.Kind.IsPie())
        {
            var positive = groups.Where(x => Number(x.Rows, g.Field, g.Function) > 0).ToList();
            var negative = groups.Count(x => Number(x.Rows, g.Field, g.Function) < 0); if (negative > 0) notes.Add(negative == 1 ? "ערך שלילי אחד לא מוצג: אין לו חלק בעוגה." : $"{negative} ערכים שליליים לא מוצגים: אין להם חלק בעוגה.");
            if (positive.Count > MaxSlices) positive = [.. positive.Take(MaxSlices - 1), (positive.Any(x => x.Name == Other) ? "כל השאר" : Other, null, positive.Skip(MaxSlices - 1).SelectMany(x => x.Rows).ToList())];
            groups = positive;
        }
        else if (groups.Count > MaxCategories(g.Kind)) { notes.Add($"מוצגים {MaxCategories(g.Kind)} ערכים מתוך {groups.Count:N0}. כדאי לסנן את הדוח{(g.ByValue ? "" : ", או לסדר את הגרף מהגדול לקטן")}."); groups = groups.Take(MaxCategories(g.Kind)).ToList(); }

        ChartSeries Series(string name, int field, Summary function, Func<object?[], bool>? only)
        {
            var c = result.Columns[field]; var format = function == Summary.Count ? new OutputColumn(c.Header, FieldKind.Integer, new FieldFormat(Thousands: true)) : c;
            var values = groups.Select(x => Number(only is null ? x.Rows : x.Rows.Where(only).ToList(), field, function)).ToList();
            if (only is not null && function == Summary.Count) values = values.Select(v => v == 0 ? null : v).ToList();
            return new(name, values.Select(v => (double?)v).ToList(), values.Select(v => v is { } n ? ValueFormatter.Format(format.Format.Decimals is null ? Math.Round(n, 2) : n, format) : "").ToList()) { Format = XlsxExporter.NumberFormat(format, function == Summary.Count ? 0 : 0m) };
        }
        List<ChartSeries> series;
        if (g.Kind.IsPie() || g.SeriesBy is null && g.Second is null) series = [Series(value, g.Field, g.Function, null)];
        else if (g.Second is { } second) series = [Series(value, g.Field, g.Function, null), Series(result.Columns[second].Header == value ? value + " (2)" : result.Columns[second].Header, second, secondBy, null)];
        else
        {
            var split = g.SeriesBy!.Value; Column(split); var names = result.Rows.GroupBy(r => Key(r, split)).Select((x, i) => (x.Key, i, Size: Math.Abs(Number(x.ToList(), g.Field, g.Function) ?? 0))).ToList();
            if (names.Count > MaxSeries) { notes.Add($"מוצגות {MaxSeries} הסדרות הגדולות מתוך {names.Count:N0}."); names = names.OrderByDescending(x => x.Size).Take(MaxSeries).OrderBy(x => x.i).ToList(); }
            series = names.Select(n => Series(n.Key, g.Field, g.Function, r => Key(r, split) == n.Key)).ToList();
        }
        // שטח, 100% ורדאר מודדים מאפס כלפי מעלה, ואין בהם מקום לערך שלילי
        if (g.Kind is ChartKind.PercentColumn or ChartKind.Radar || g.Kind == ChartKind.Area && series.Count > 1)
        {
            var below = series.Sum(s => s.Values.Count(v => v < 0));
            if (below > 0) { notes.Add(below == 1 ? "ערך שלילי אחד לא מוצג בגרף הזה." : $"{below} ערכים שליליים לא מוצגים בגרף הזה."); series = series.Select(s => s with { Values = s.Values.Select(v => v < 0 ? null : v).ToList(), Texts = s.Texts.Select((t, i) => s.Values[i] < 0 ? "" : t).ToList() }).ToList(); }
        }
        if (g.Kind == ChartKind.Radar && groups.Count is > 0 and < 3) notes.Add("גרף רדאר ברור רק משלושה ערכים ומעלה.");
        return new Chart(g.Kind, title, groups.Select(x => x.Name).ToList(), series, notes);
    }
}
