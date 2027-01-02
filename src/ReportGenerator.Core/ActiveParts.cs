namespace ReportGenerator.Core;

public static class ActiveParts
{
    /// <summary>
    /// הדוח בלי השדות והתנאים שסומנו כלא פעילים. מיון, קבוצות וסיכומים של שדה לא פעיל יורדים יחד איתו, והשאר מצביעים מחדש על השדות שנשארו.
    /// נקרא לפני כל הרצה. ההגדרה השמורה לא משתנה.
    /// </summary>
    public static ReportDefinition Active(this ReportDefinition report)
    {
        if (report.Combine is { Parts: { } parts } c && parts.Any(p => HasInactive(p.Report)))
            report = Relaxed(report, parts.Select(p => p.Report)) with { Combine = c with { Parts = parts.Select(p => p with { Report = Named(p.Name, () => p.Report.Active()) }).ToList() } };
        if (!HasInactive(report)) return report;
        report = Relaxed(report, [report]);

        var fields = report.Fields ?? []; var kept = fields.Index().Where(f => !f.Item.Disabled).Select(f => f.Index).ToList();
        if (kept.Count == 0 && fields.Count > 0) throw new ReportException("כל השדות בדוח מסומנים כלא פעילים. יש להפעיל לפחות שדה אחד.");
        bool Has(int i) => i < 0 || i >= fields.Count || kept.Contains(i); // הפניה לא תקינה נשארת, כדי שהשגיאה הרגילה תופיע
        int At(int i) => i < 0 ? i : i >= fields.Count ? i : kept.IndexOf(i);
        IReadOnlyList<BandItem>? Items(IReadOnlyList<BandItem>? list) => list?.Where(b => Has(b.Field)).Select(b => b with { Field = At(b.Field) }).ToList();
        if (report.Letter?.By is { } by && !Has(by)) throw new ReportException("השדה שלפיו מחלקים למכתבים מסומן כלא פעיל. יש להפעיל אותו, או לבחור שדה אחר במסך המכתבים.");
        return report with
        {
            Fields = kept.Select(i => fields[i]).ToList(),
            Inactive = fields.Where(f => f.Disabled && f.Script is null).Select(f => f.Column).ToList(),
            Filters = report.Filters?.Where(f => !f.Disabled).ToList(),
            Sorts = report.Sorts?.Where(s => Has(s.Field)).Select(s => s with { Field = At(s.Field) }).ToList(),
            Groups = report.Groups?.Where(g => Has(g.Field)).Select(g => g with { Field = At(g.Field), Header = Items(g.Header), Footer = Items(g.Footer) }).ToList(),
            Totals = Items(report.Totals),
            Gauges = report.Gauges?.Where(g => Has(g.Field) && (g.By is not { } b || Has(b)) && (g.MaxField is not { } m || Has(m))).Select(g => g with { Field = At(g.Field), By = g.By is { } b ? At(b) : null, MaxField = g.MaxField is { } m ? At(m) : null, SeriesBy = g.SeriesBy is { } s && Has(s) ? At(s) : null, Second = g.Second is { } n && Has(n) ? At(n) : null }).ToList(),
            View = report.View is { } v ? v with { Row = v.Row is { } row && Has(row) ? At(row) : null, Column = v.Column is { } col && Has(col) ? At(col) : null, Value = v.Value is { } val && Has(val) ? At(val) : null, Bars = v.Bars?.Where(Has).Select(At).ToList() } : null,
            Letter = report.Letter is { By: { } b } letter ? letter with { By = At(b) } : report.Letter,
        };
    }

    private static bool HasInactive(ReportDefinition r) => r.Fields?.Any(f => f.Disabled) == true || r.Filters?.Any(f => f.Disabled) == true;

    /// <summary>פרמטר חובה שרק תנאים או שדות לא פעילים משתמשים בו לא יכול לעצור את ההרצה.</summary>
    private static ReportDefinition Relaxed(ReportDefinition report, IEnumerable<ReportDefinition> users)
    {
        if (report.Parameters is not { Count: > 0 } all) return report;
        var list = users.Append(report).Distinct().ToList();
        bool Same(string? a, string b) => b.Equals(a, StringComparison.OrdinalIgnoreCase);
        bool By(ReportDefinition r, string p, bool disabled) => r.Filters?.Any(f => f.Disabled == disabled && Same(f.Parameter, p)) == true || r.Fields?.Any(f => f.Disabled == disabled && f.Calc?.Uses(p) == true) == true;
        bool Elsewhere(ReportDefinition r, string p) => r.Procedure?.Arguments?.Any(a => Same(a.Parameter, p)) == true || r.Sql?.Contains("@" + p, StringComparison.OrdinalIgnoreCase) == true || r.Ctes?.Any(c => c.Sql?.Contains("@" + p, StringComparison.OrdinalIgnoreCase) == true) == true || ReportScripts.Of(r).Any(s => s.Contains(p, StringComparison.OrdinalIgnoreCase));
        bool Idle(string p) => list.Any(r => By(r, p, true)) && !list.Any(r => By(r, p, false) || Elsewhere(r, p));
        return report with { Parameters = all.Select(p => p.Required && Idle(p.Name) ? p with { Required = false } : p).ToList() };
    }

    private static T Named<T>(string name, Func<T> action) { try { return action(); } catch (ReportException e) { throw new ReportException($"{name}: {e.Message}"); } }
}
