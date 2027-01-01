using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

public sealed record RunOutcome(string RunId, ReportLayout Layout, string? Sql, IReadOnlyList<string> Warnings, IReadOnlyDictionary<string, object?> Outputs,
    IReadOnlyList<OutputColumn> SourceColumns, ReportResult Raw, DateTime At)
{
    /// <summary>הערכים שאיתם הדוח רץ, כשסקריפט הפרמטרים יכול לשנות אותם.</summary>
    public IReadOnlyDictionary<string, string?>? Values { get; init; }
    public IReadOnlyList<GaugeSet> Gauges { get; init; } = [];
}

public sealed class StaleResultException() : Exception("הדוח השתנה או שהתוצאה כבר לא שמורה. יש להריץ אותו שוב.");

/// <summary>
/// מריץ דוח ושומר את התוצאה בזיכרון לזמן קצר. כך שינוי עיצוב לא פונה שוב למסד,
/// וייצוא של פרוצדורה לא מריץ אותה פעם שנייה.
/// </summary>
public sealed partial class ReportRunner(SqlServerDatabase database, IConfiguration config, IMemoryCache cache, IScriptEngine? engine = null)
{
    private sealed record CachedRun(string Signature, ReportResult Raw, IReadOnlyDictionary<string, object?> Outputs, IReadOnlyList<string> Warnings)
    {
        public DateTime At { get; } = DateTime.Now; // תאריך ההפקה הוא הזמן שבו הנתונים נקראו
    }

    private readonly ScriptRunner? _scripts = engine is null ? null : new ScriptRunner(engine);
    private ScriptRunner Scripts => _scripts ?? throw new ReportException("הרצת סקריפטים לא זמינה.");

    /// <summary>הערכים אחרי סקריפט הפרמטרים. בלי סקריפט כזה הם חוזרים כמו שהם.</summary>
    public IReadOnlyDictionary<string, string?>? Inputs(ReportDefinition report, IReadOnlyDictionary<string, string?>? values, CancellationToken ct) =>
        ReportScripts.Text(report.Scripts?.Parameters) is null ? values : Scripts.Parameters(report, values, ct);

    /// <summary>השלב האחרון לפני העיצוב: סקריפטים ומיון. הוא רץ על עותק, כדי ששינוי בסקריפט לא ידרוש פנייה חדשה למסד.</summary>
    private RunOutcome Finish(ReportDefinition report, RunOutcome run, bool sort, IReadOnlyDictionary<string, string?>? values, CancellationToken ct)
    {
        var raw = run.Raw; IReadOnlyList<string> notes = [];
        if (report.Fields.Any(f => ReportScripts.Text(f.Script) is not null) || ReportScripts.Text(report.Scripts?.Rows) is not null || ReportScripts.Text(report.Scripts?.Style) is not null)
            (raw, notes) = Scripts.Apply(report, raw, sort, ParameterResolver.Resolve(report with { Parameters = Combiner.Parameters(report) }, values), ct);
        else if (sort) raw = LayoutBuilder.Sort(raw, report);
        return run with { Raw = raw, Layout = LayoutBuilder.Build(raw, report, sortRows: false), Gauges = GaugeBuilder.Build(raw, report), Warnings = [.. run.Warnings, .. notes], Values = ReportScripts.Text(report.Scripts?.Parameters) is null ? null : values };
    }

    public int PreviewRows => config.GetValue("Reports:PreviewRows", 500);
    public int PrintRows => config.GetValue("Reports:PrintRows", 5000);
    /// <summary>הכי הרבה שורות על המסך, כשמבקשים להציג את כולן</summary>
    public int ScreenRows => Math.Max(PreviewRows, config.GetValue("Reports:ScreenRows", 200_000));
    public int ExportRows => config.GetValue("Reports:ExportRows", 1_000_000);

    /// <param name="runId">הרצה קודמת שאפשר להשתמש בתוצאה שלה, אם הנתונים שהתבקשו לא השתנו.</param>
    /// <param name="cachedOnly">true: לא פונים למסד. אם אין תוצאה שמורה שמתאימה לדוח, נזרקת StaleResultException.</param>
    public async Task<RunOutcome> RunAsync(UserAccess access, ReportDefinition report, IReadOnlyDictionary<string, string?>? values, int limit, string? runId, bool cachedOnly, CancellationToken ct)
    {
        report = (report with { Fields = report.Fields ?? [] }).Active();
        values = Inputs(report, values, ct);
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
            return Finish(report, new RunOutcome(runId!, null!, null, cached.Warnings, cached.Outputs, cached.Raw.Columns, cached.Raw.MatchByName(report.Fields, report.Inactive), cached.At), true, values, ct);
        }

        if (report.Sql is not null)
        {
            DemandSql(access);
            var parameters = QueryParameters(report, resolved);
            var (sql, files) = FileTypes.Expand(schema, report.Sql);
            var signature = $"{identity}\nsql {limit}\n{report.Sql}\n{string.Concat(files.Select(f => f.Version))}\n" + JsonSerializer.Serialize(parameters.Select(p => new { p.Name, Value = p.Value?.ToString() }));
            if (cached?.Signature != signature)
            {
                if (cachedOnly) throw new StaleResultException();
                parameters.AddRange(Sent(files));
                await CheckAsync(name, sql, parameters, ct);
                cached = new CachedRun(signature, await database.QueryTextAsync(name, sql, parameters, limit, ct), new Dictionary<string, object?>(), []);
                runId = Store(cached);
            }
            return Finish(report, new RunOutcome(runId!, null!, report.Sql, cached.Warnings, cached.Outputs, cached.Raw.Columns, cached.Raw.MatchByName(report.Fields, report.Inactive), cached.At), true, values, ct);
        }

        var filtered = ParameterResolver.ApplyToFilters(report, resolved);
        var plan = JoinPlanner.Plan(schema, filtered);
        var query = SqlBuilder.Build(schema, filtered, plan, limit + 1); // שורה נוספת, כדי לדעת אם יש עוד
        var key = identity + "\n" + query.Sql + JsonSerializer.Serialize(query.Parameters.Where(p => !p.Key.StartsWith(FileRows.Prefix)));
        if (cached?.Signature != key)
        {
            if (cachedOnly) throw new StaleResultException();
            cached = new CachedRun(key, await database.QueryAsync(name, query, limit, ct), new Dictionary<string, object?>(), plan.Warnings);
            runId = Store(cached);
        }
        // הכותרות והעיצוב נלקחים מההגדרה הנוכחית ולא מההרצה השמורה
        var raw = cached.Raw with { Columns = query.Columns };
        return Finish(report, new RunOutcome(runId!, null!, query.Sql, cached.Warnings, cached.Outputs, query.Columns, raw, cached.At), false, values, ct);
    }

    public int ConfirmRows => config.GetValue("Reports:ConfirmRows", 30_000);

    /// <summary>
    /// כמה רשומות הדוח יחזיר. Exact הוא false בשאילתה ערוכה, שבה הספירה נעצרת מעט אחרי הגבול. בפרוצדורה מוחזר null: אי אפשר לדעת בלי להריץ אותה.
    /// </summary>
    public async Task<(long? Rows, bool Exact)> CountAsync(UserAccess access, ReportDefinition report, IReadOnlyDictionary<string, string?>? values, CancellationToken ct)
    {
        report = report.Active(); values = Inputs(report, values, ct);
        if (report.Combine is not null) return await CountCombinedAsync(access, report, values, ct);
        if (report.Procedure is not null) return (null, false);
        var name = database.Resolve(report.Database);
        var resolved = ParameterResolver.Resolve(report, values);
        if (report.Sql is not null)
        {
            DemandSql(access);
            var parameters = QueryParameters(report, resolved);
            var (sql, files) = FileTypes.Expand(await database.GetSchemaAsync(name, false, access, ct), report.Sql); parameters.AddRange(Sent(files));
            await CheckAsync(name, sql, parameters, ct);
            var counted = await database.CountTextAsync(name, sql, parameters, ConfirmRows, ct);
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
            var (text, files) = FileTypes.Expand(await database.GetSchemaAsync(name, false, access, ct), sql); var sent = Sent(files).ToList();
            await CheckAsync(name, text, sent, ct);
            result = await database.QueryTextAsync(name, text, sent, MaxChoices, ct);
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
    public async Task CheckAsync(UserAccess access, ReportDefinition report, CancellationToken ct)
    {
        DemandSql(access);
        // בבדיקה אין עדיין ערכים, ולכן פרמטר חובה ריק הוא לא שגיאה
        var optional = report with { Parameters = (report.Parameters ?? []).Select(p => p with { Required = false }).ToList() };
        var parameters = QueryParameters(optional, ParameterResolver.Resolve(optional, null));
        var (sql, files) = FileTypes.Expand(await database.GetSchemaAsync(report.Database, false, access, ct), report.Sql ?? "");
        await CheckAsync(database.Resolve(report.Database), sql, [.. parameters, .. Sent(files)], ct);
    }

    /// <summary>השורות של קבצים שנטענו, כפרמטרים של השאילתה.</summary>
    private static IEnumerable<QueryParameter> Sent(IEnumerable<FileRows> files) => files.Select(f => new QueryParameter(f.Parameter[1..], f.Json(), "nvarchar"));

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
                ?? throw new ReportException($"הפרמטר @{used} מופיע בשאילתה ולא מוגדר בדוח. יש להוסיף אותו במסך הפרמטרים, או ללחוץ על הרצה והוא יתווסף לבד.");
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
