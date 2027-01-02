using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

/// <summary>הרצה של כמה דוחות יחד: כל אחד לחוד, או מאוחדים לתוצאה אחת.</summary>
public sealed partial class ReportRunner
{
    private sealed record Nested(string Database, IReadOnlyList<OutputColumn> Columns, string Sql, List<QueryParameter> Parameters);

    /// <summary>כל השאילתות במקביל, תוצאה לכל אחת. runIds הם ההרצות הקודמות לפי אותו סדר, ו-cachedOnly נוגע רק לפרוצדורות.</summary>
    public async Task<IReadOnlyList<(string? Name, RunOutcome Run)>> RunSeparateAsync(UserAccess access, ReportDefinition report, IReadOnlyDictionary<string, string?>? values, int limit, IReadOnlyList<string?>? runIds, bool cachedOnly, CancellationToken ct)
    {
        values = Inputs(report, values, ct); var batchId = runIds is null ? Guid.NewGuid().ToString("N") : null; // סקריפט שמופיע בכמה חלקים רץ פעם אחת
        return await Task.WhenAll(Combiner.Parts(report).Select(async (p, i) => ((string?)p.Name, await Named(p.Name, () => RunAsync(access, p.Report, values, limit, runIds?.ElementAtOrDefault(i), cachedOnly && p.Report.Procedure is not null, ct, batchId)))));
    }

    private async Task<RunOutcome> RunCombinedAsync(UserAccess access, ReportDefinition report, IReadOnlyDictionary<string, string?>? values, int limit, string? runId, bool cachedOnly, CancellationToken ct)
    {
        var settings = report.Combine!;
        if (settings.Mode == CombineMode.Separate) throw new ReportException("בדוח הזה כל שאילתה מוצגת לחוד, ולכן אין לו תוצאה אחת. כדי לקבל אחת, יש לבחור איחוד.");
        var parts = Combiner.Parts(report);
        var cached = runId is not null && cache.TryGetValue(runId, out CachedRun? hit) ? hit : null;
        string? sql = null;
        if (await NestAsync(access, settings, parts, values, ct) is { } nested)
        {
            // המיון נעשה במסד, כדי שגם תוצאה חלקית תתחיל מהשורות הנכונות
            var names = nested.Columns.Select(c => c.Header).ToList();
            var sorts = (report.Groups ?? []).Select(g => new ReportSort(g.Field, g.Descending)).Concat(report.Sorts ?? []).DistinctBy(s => s.Field)
                .Select(s => (Index: s.Field >= 0 && s.Field < report.Fields.Count ? names.IndexOf(report.Fields[s.Field].Column) : s.Field >= 0 && report.Fields.Count == 0 && s.Field < names.Count ? s.Field : -1, s.Descending)).Where(s => s.Index >= 0).ToList();
            sql = $"SELECT TOP (@limit) *\nFROM (\n{nested.Sql}\n) AS q" + (sorts.Count == 0 ? "" : "\nORDER BY " + string.Join(", ", sorts.Select(s => $"[c{s.Index}]{(s.Descending ? " DESC" : "")}")));
            List<QueryParameter> parameters = [new("limit", limit + 1, "int"), .. nested.Parameters];
            var signature = $"{database.Identity(nested.Database)}\ncombined\n{sql}\n" + Values(parameters);
            if (cached?.Signature != signature)
            {
                if (cachedOnly) throw new StaleResultException();
                cached = new CachedRun(signature, await database.QueryTextAsync(nested.Database, sql, parameters, limit, ct), new Dictionary<string, object?>(), []);
                runId = Store(cached);
            }
            cached = cached with { Raw = cached.Raw with { Columns = nested.Columns } };
        }
        else
        {
            // התוצאה המאוחדת תקפה רק להרשאות שאיתן היא נוצרה
            var rows = await Task.WhenAll(parts.Select(async p => await database.GetSchemaAsync(p.Report.Database, false, access, ct) is var s ? s.RowValues + string.Concat(s.Tables.Select(t => t.File?.Version)) : null));
            var signature = "memory\n" + JsonSerializer.Serialize(new { access, rows }) + string.Concat(parts.Select(p => database.Identity(database.Resolve(p.Report.Database)) + "\n")) + settings.Mode + settings.ShowSource
                + JsonSerializer.Serialize(parts.Select(p => new { p.Name, p.Report.Database, p.Report.Fields, p.Report.Links, p.Report.Filters, p.Report.FilterGroups, p.Report.Procedure, p.Report.Sql, p.Report.Ctes, p.Report.Batch, p.Report.Scripts, Values = ParameterResolver.Resolve(p.Report, Inputs(p.Report, values, ct)) }));
            if (cached?.Signature != signature)
            {
                if (cachedOnly) throw new StaleResultException();
                var batchId = Guid.NewGuid().ToString("N");
                var runs = await Task.WhenAll(parts.Select(p => Named(p.Name, () => RunAsync(access, p.Report with { Groups = null, Totals = null, Sorts = null }, values, ExportRows, null, false, ct, batchId))));
                foreach (var r in runs) cache.Remove(r.RunId); // רק התוצאה המאוחדת נשמרת
                cached = new CachedRun(signature, Combiner.InMemory(settings, parts.Select((p, i) => (p.Name, runs[i].Raw)).ToList()), new Dictionary<string, object?>(),
                    ["השאילתות אוחדו אחרי ההרצה ולא בתוך SQL Server, כי הן ממסדים שונים, או שיש ביניהן פרוצדורה, סקריפט, או שאילתה עם ORDER BY או WITH.", .. runs.SelectMany(r => r.Warnings).Distinct()]);
                runId = Store(cached);
            }
        }
        return Finish(report, new RunOutcome(runId!, null!, sql, cached.Warnings, cached.Outputs, cached.Raw.Columns, cached.Raw.MatchByName(report.Fields, report.Inactive), cached.At), true, values, ct);
    }

    private async Task<(long? Rows, bool Exact)> CountCombinedAsync(UserAccess access, ReportDefinition report, IReadOnlyDictionary<string, string?>? values, CancellationToken ct)
    {
        var parts = Combiner.Parts(report);
        if (report.Combine!.Mode != CombineMode.Separate && await NestAsync(access, report.Combine, parts, values, ct) is { } nested)
        {
            var counted = await database.QueryTextAsync(nested.Database, $"SELECT COUNT_BIG(*) AS [c0]\nFROM (\n{nested.Sql}\n) AS q", nested.Parameters, 1, ct);
            return (Convert.ToInt64(counted.Rows[0][0]), true);
        }
        var counts = await Task.WhenAll(parts.Select(p => Named(p.Name, () => CountAsync(access, p.Report, values, ct))));
        return counts.All(c => c.Rows is null) ? (null, false) : (counts.Sum(c => c.Rows ?? 0), counts.All(c => c.Exact));
    }

    /// <summary>שאילתה אחת לכל החלקים, או null אם אי אפשר לאחד אותם בתוך SQL Server.</summary>
    private async Task<Nested?> NestAsync(UserAccess access, CombineSettings settings, IReadOnlyList<CombinePart> parts, IReadOnlyDictionary<string, string?>? values, CancellationToken ct)
    {
        var databases = parts.Select(p => database.Resolve(p.Report.Database)).Distinct().ToList();
        if (databases.Count > 1 || parts.Any(p => p.Report.Procedure is not null || p.Report.Batch is not null || ReportScripts.Of(p.Report).Any() || p.Report.Sql is null && p.Report.Ctes is { Count: > 0 } || p.Report.Sql is { } s && !SqlGuard.CanNest(s))) return null;
        var name = databases[0]; var schema = await database.GetSchemaAsync(name, false, access, ct);
        var queries = new List<PartQuery>(); var built = new Dictionary<string, object>(); var written = new List<QueryParameter>();
        foreach (var (title, report) in parts)
        {
            var resolved = ParameterResolver.Resolve(report, values);
            queries.Add(await Named(title, async () =>
            {
                if (report.Sql is not { } text)
                {
                    var filtered = ParameterResolver.ApplyToFilters(report, resolved);
                    var query = SqlBuilder.BuildPart(schema, filtered, JoinPlanner.Plan(schema, filtered), built);
                    return new PartQuery(title, query.Sql, query.Columns.Select((_, i) => $"c{i}").ToList(), query.Columns.Index().Where(c => !c.Item.Format.Hidden).ToList());
                }
                DemandSql(access);
                var parameters = QueryParameters(report, resolved); (text, var files) = FileTypes.Expand(schema, text); parameters.AddRange(Sent(files));
                written.AddRange(parameters.Where(p => !written.Any(w => w.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase))));
                var columns = await ColumnsAsync(name, text, parameters, ct);
                // שורה אחת של מספרים מראה לאן כל עמודה עברה אחרי הסידור לפי השדות של הדוח
                var shaped = new ReportResult(columns, [columns.Select((_, i) => (object?)i).ToArray()], false).MatchByName(report.Fields, report.Inactive);
                return new PartQuery(title, text, columns.Select((_, i) => $"c{i}").ToList(), shaped.Columns.Select((c, i) => (Index: shaped.Rows[0][i] as int? ?? -1, Column: c)).Where(c => c.Index >= 0 && !c.Column.Format.Hidden).ToList());
            }));
        }
        built.Remove("@limit");
        // פרמטר של המשתמש בשם p0 או limit היה מתנגש עם השמות שהבנאי נותן
        written.RemoveAll(p => p.Name.StartsWith(FileRows.Prefix[1..]) && built.ContainsKey("@" + p.Name)); // אותו קובץ כבר נשלח
        if (written.Any(p => built.ContainsKey("@" + p.Name.ToLowerInvariant()) || p.Name.Equals("limit", StringComparison.OrdinalIgnoreCase))) return null;
        var all = Combiner.Columns(settings, queries.Select(q => (q.Name, (IReadOnlyList<OutputColumn>)q.Shown.Select(s => s.Column).ToList())).ToList());
        return new Nested(name, all, Combiner.Sql(settings, queries), [.. built.Select(p => new QueryParameter(p.Key[1..], p.Value, p.Value is DateTime ? "datetime2" : "")), .. written]);
    }

    /// <summary>העמודות נשמרות לזמן קצר, כדי ששינוי עיצוב לא יפנה שוב למסד.</summary>
    private async Task<IReadOnlyList<OutputColumn>> ColumnsAsync(string name, string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken ct)
    {
        var key = "columns\n" + database.Identity(name) + "\n" + string.Join(",", parameters.Select(p => p.Name + p.SqlType)) + "\n" + sql;
        if (cache.TryGetValue(key, out IReadOnlyList<OutputColumn>? known)) return known!;
        await CheckAsync(name, sql, parameters, ct);
        var columns = await database.ColumnsAsync(name, sql, parameters, ct);
        cache.Set(key, columns, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) });
        return columns;
    }

    private static string Values(IEnumerable<QueryParameter> parameters) => JsonSerializer.Serialize(parameters.Where(p => !p.Name.StartsWith(FileRows.Prefix[1..])).Select(p => new { p.Name, Value = p.Value is DateTime d ? d.ToString("O") : Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture), Empty = p.Value is null }));

    /// <summary>כשרצות כמה שאילתות, השגיאה אומרת באיזו מהן היא קרתה.</summary>
    private static async Task<T> Named<T>(string name, Func<Task<T>> action)
    {
        try { return await action(); }
        catch (ReportException e) { throw new ReportException($"{name}: {e.Message}"); }
    }
}
