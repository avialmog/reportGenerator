using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

public sealed record RunOutcome(string RunId, ReportLayout Layout, string? Sql, IReadOnlyList<string> Warnings, IReadOnlyDictionary<string, object?> Outputs,
    IReadOnlyList<OutputColumn> SourceColumns, ReportResult Raw, DateTime At);

public sealed class StaleResultException() : Exception("הדוח השתנה או שהתוצאה כבר לא שמורה. יש להריץ אותו שוב.");

/// <summary>
/// מריץ דוח ושומר את התוצאה בזיכרון לזמן קצר. כך שינוי עיצוב לא פונה שוב למסד,
/// וייצוא של פרוצדורה לא מריץ אותה פעם שנייה.
/// </summary>
public sealed partial class ReportRunner(SqlServerDatabase database, IConfiguration config, IMemoryCache cache)
{
    private sealed record CachedRun(string Signature, ReportResult Raw, IReadOnlyDictionary<string, object?> Outputs, IReadOnlyList<string> Warnings)
    {
        public DateTime At { get; } = DateTime.Now; // תאריך ההפקה הוא הזמן שבו הנתונים נקראו
    }

    public int PreviewRows => config.GetValue("Reports:PreviewRows", 500);
    public int PrintRows => config.GetValue("Reports:PrintRows", 5000);
    public int ExportRows => config.GetValue("Reports:ExportRows", 100_000);

    /// <param name="runId">הרצה קודמת שאפשר להשתמש בתוצאה שלה, אם הנתונים שהתבקשו לא השתנו.</param>
    /// <param name="cachedOnly">true: לא פונים למסד. אם אין תוצאה שמורה שמתאימה לדוח, נזרקת StaleResultException.</param>
    public async Task<RunOutcome> RunAsync(UserAccess access, ReportDefinition report, IReadOnlyDictionary<string, string?>? values, int limit, string? runId, bool cachedOnly, CancellationToken ct)
    {
        report = report with { Fields = report.Fields ?? [] };
        if (report.Combine is not null) return await RunCombinedAsync(access, report, values, limit, runId, cachedOnly, ct);
        var name = database.Resolve(report.Database);
        var identity = database.Identity(name);
        var schema = await database.GetSchemaAsync(name, false, access, ct);
        var resolved = ParameterResolver.Resolve(report, values);
        var cached = runId is not null && cache.TryGetValue(runId, out CachedRun? hit) ? hit : null;

        if (report.Procedure is { } call)
        {
            if (access.Rows is not null) throw new ReportException("המשתמש הזה רואה רק נתונים של עובדים מסוימים, ולכן הוא לא יכול להריץ פרוצדורות. אי אפשר לסנן לפי עובד את מה שפרוצדורה מחזירה.");
            var procedure = schema.GetProcedure(call.Id);
            var arguments = ParameterResolver.BindArguments(procedure, call, resolved, report.Parameters);
            var signature = $"{identity}\nexec {procedure.Id}" + JsonSerializer.Serialize(arguments.Select(a => new { a.Parameter.Name, Value = a.Value?.ToString() }));
            if (cached?.Signature != signature)
            {
                if (cachedOnly) throw new StaleResultException();
                var outcome = await database.ExecuteAsync(name, procedure, arguments, ExportRows, ct);
                cached = new CachedRun(signature, outcome.Result, outcome.Outputs,
                    outcome.MoreResultSets ? ["הפרוצדורה החזירה כמה טבלאות תוצאה. מוצגת הראשונה."] : []);
                runId = Store(cached);
            }
            var matched = LayoutBuilder.Sort(cached.Raw.MatchByName(report.Fields), report);
            var layout = LayoutBuilder.Build(matched, report, sortRows: false);
            return new RunOutcome(runId!, layout, null, cached.Warnings, cached.Outputs, cached.Raw.Columns, matched, cached.At);
        }

        if (report.Sql is not null)
        {
            DemandSql(access);
            var parameters = QueryParameters(report, resolved);
            var signature = $"{identity}\nsql {limit}\n{report.Sql}\n" + JsonSerializer.Serialize(parameters.Select(p => new { p.Name, Value = p.Value?.ToString() }));
            if (cached?.Signature != signature)
            {
                if (cachedOnly) throw new StaleResultException();
                await CheckAsync(name, report.Sql, parameters, ct);
                cached = new CachedRun(signature, await database.QueryTextAsync(name, report.Sql, parameters, limit, ct), new Dictionary<string, object?>(), []);
                runId = Store(cached);
            }
            var matched = LayoutBuilder.Sort(cached.Raw.MatchByName(report.Fields), report);
            var layout = LayoutBuilder.Build(matched, report, sortRows: false);
            return new RunOutcome(runId!, layout, report.Sql, cached.Warnings, cached.Outputs, cached.Raw.Columns, matched, cached.At);
        }

        var filtered = ParameterResolver.ApplyToFilters(report, resolved);
        var plan = JoinPlanner.Plan(schema, filtered);
        var query = SqlBuilder.Build(schema, filtered, plan, limit + 1); // שורה נוספת, כדי לדעת אם יש עוד
        var key = identity + "\n" + query.Sql + JsonSerializer.Serialize(query.Parameters);
        if (cached?.Signature != key)
        {
            if (cachedOnly) throw new StaleResultException();
            cached = new CachedRun(key, await database.QueryAsync(name, query, limit, ct), new Dictionary<string, object?>(), plan.Warnings);
            runId = Store(cached);
        }
        // הכותרות והעיצוב נלקחים מההגדרה הנוכחית ולא מההרצה השמורה
        var raw = cached.Raw with { Columns = query.Columns };
        return new RunOutcome(runId!, LayoutBuilder.Build(raw, report, sortRows: false), query.Sql, cached.Warnings, cached.Outputs, query.Columns, raw, cached.At);
    }

    public int ConfirmRows => config.GetValue("Reports:ConfirmRows", 30_000);

    /// <summary>
    /// כמה רשומות הדוח יחזיר. Exact הוא false בשאילתה ערוכה, שבה הספירה נעצרת מעט אחרי הגבול. בפרוצדורה מוחזר null: אי אפשר לדעת בלי להריץ אותה.
    /// </summary>
    public async Task<(long? Rows, bool Exact)> CountAsync(UserAccess access, ReportDefinition report, IReadOnlyDictionary<string, string?>? values, CancellationToken ct)
    {
        if (report.Combine is not null) return await CountCombinedAsync(access, report, values, ct);
        if (report.Procedure is not null) return (null, false);
        var name = database.Resolve(report.Database);
        var resolved = ParameterResolver.Resolve(report, values);
        if (report.Sql is not null)
        {
            DemandSql(access);
            var parameters = QueryParameters(report, resolved);
            await CheckAsync(name, report.Sql, parameters, ct);
            var counted = await database.CountTextAsync(name, report.Sql, parameters, ConfirmRows, ct);
            return (counted, counted <= ConfirmRows);
        }
        var schema = await database.GetSchemaAsync(name, false, access, ct);
        var filtered = ParameterResolver.ApplyToFilters(report with { Fields = report.Fields ?? [] }, resolved);
        var result = await database.QueryAsync(name, SqlBuilder.BuildCount(schema, filtered, JoinPlanner.Plan(schema, filtered)), 1, ct);
        return (Convert.ToInt64(result.Rows[0][0]), true);
    }

    public const int MaxChoices = 1000;

    /// <summary>הערכים שאפשר לבחור לפרמטר.</summary>
    public async Task<IReadOnlyList<ChoiceOption>> ChoicesAsync(UserAccess access, ReportDefinition report, string parameter, CancellationToken ct)
    {
        var p = Combiner.Parameters(report).FirstOrDefault(x => x.Name == parameter) ?? throw new ReportException($"הפרמטר {parameter} לא מוגדר בדוח.");
        var choice = p.Choice;
        if (choice?.Options is { Count: > 0 } options) return options;
        var name = database.Resolve(report.Database);
        ReportResult result;
        if (choice?.Sql is { } sql)
        {
            DemandSql(access);
            if (!config.GetValue("Reports:AllowSql", true)) throw new ReportException("הרצת שאילתות ערוכות כבויה בהגדרות השרת.");
            if (SqlGuard.Check(sql).Count > 0) throw new ReportException("שאילתה של רשימת ערכים לא יכולה להשתמש בפרמטרים.");
            await CheckAsync(name, sql, [], ct);
            result = await database.QueryTextAsync(name, sql, [], MaxChoices, ct);
        }
        else if (choice?.Table is { } table && choice.ValueColumn is { } column)
        {
            var schema = await database.GetSchemaAsync(name, false, access, ct);
            var label = string.IsNullOrEmpty(choice.LabelColumn) ? column : choice.LabelColumn;
            // הספירה גורמת ל-GROUP BY, ולכן כל ערך חוזר פעם אחת
            var list = new ReportDefinition(null, [new(table, column), new(table, label), new(table, column, Aggregate: Aggregate.Count)],
                Filters: [new(table, column, FilterOperator.IsNotEmpty)], Sorts: [new(1)]);
            result = await database.QueryAsync(name, SqlBuilder.Build(schema, list, JoinPlanner.Plan(schema, list), MaxChoices + 1), MaxChoices, ct);
        }
        else return [];
        return result.Rows.Where(r => r[0] is not null).Select(r => new ChoiceOption(Plain(r[0]!), r.Length > 1 && r[1] is not null ? ValueFormatter.Format(r[1], new OutputColumn("", FieldKind.Other, new FieldFormat())) : null)).DistinctBy(o => o.Value).ToList();

        static string Plain(object v) => v switch
        {
            bool b => b ? "true" : "false",
            DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "",
        };
    }

    /// <summary>בדיקה של שאילתה ערוכה בלי להריץ אותה.</summary>
    public Task CheckAsync(UserAccess access, ReportDefinition report, CancellationToken ct)
    {
        DemandSql(access);
        // בבדיקה אין עדיין ערכים, ולכן פרמטר חובה ריק הוא לא שגיאה
        var optional = report with { Parameters = (report.Parameters ?? []).Select(p => p with { Required = false }).ToList() };
        return CheckAsync(database.Resolve(report.Database), report.Sql ?? "", QueryParameters(optional, ParameterResolver.Resolve(optional, null)), ct);
    }

    private static void DemandSql(UserAccess access)
    {
        if (access.Rows is not null) throw new ReportException("המשתמש הזה רואה רק נתונים של עובדים מסוימים, ולכן הוא יכול להריץ רק דוחות שנבנו מטבלאות. אי אפשר לסנן לפי עובד שאילתה שנכתבה ביד.");
        if (!access.AllowSql) throw new ReportException("למשתמש הזה אין הרשאה לערוך ולהריץ שאילתות חופשיות.");
    }

    private async Task CheckAsync(string name, string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken ct)
    {
        if (await database.DescribeAsync(name, sql, parameters, ct) is { } error) throw new ReportException("השאילתה לא תקינה: " + error);
    }

    private List<QueryParameter> QueryParameters(ReportDefinition report, IReadOnlyDictionary<string, string?> values)
    {
        if (!config.GetValue("Reports:AllowSql", true)) throw new ReportException("הרצת שאילתות ערוכות כבויה בהגדרות השרת.");
        return SqlGuard.Check(report.Sql).Select(used =>
        {
            var p = report.Parameters?.FirstOrDefault(x => x.Name.Equals(used, StringComparison.OrdinalIgnoreCase))
                ?? throw new ReportException($"הפרמטר @{used} מופיע בשאילתה ולא מוגדר בדוח. יש להוסיף אותו בלשונית הפרמטרים, או ללחוץ על הרצה והוא יתווסף לבד.");
            if (p.Multiple) return new QueryParameter(p.Name, values[p.Name], "nvarchar"); // בשאילתה: IN (SELECT value FROM OPENJSON(@x))
            var type = QueryParameter.TypeOf(p.Kind);
            return new QueryParameter(p.Name, values[p.Name] is { } v ? ValueParser.Parse(v, p.Kind, type, p.Label ?? p.Name) : null, type);
        }).ToList();
    }

    private string Store(CachedRun run)
    {
        var id = Guid.NewGuid().ToString("N");
        cache.Set(id, run, new MemoryCacheEntryOptions { Size = run.Raw.Rows.Count + 1, SlidingExpiration = TimeSpan.FromMinutes(15), AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1) });
        return id;
    }
}
