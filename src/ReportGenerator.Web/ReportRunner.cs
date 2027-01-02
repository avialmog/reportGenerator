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
    /// <summary>הנתונים של תצוגה שאינה השורות עצמן: טבלת ציר או סיכום שדות.</summary>
    public ResultLook? Look { get; init; }
    /// <summary>בסקריפט: כמה שורות יש בכל אחת מהתוצאות שלו.</summary>
    public IReadOnlyList<int>? Sets { get; init; }
}

public sealed record ImportedReport(ReportDefinition Report, string? Why, string? Error);

public sealed class StaleResultException() : Exception("הדוח השתנה או שהתוצאה כבר לא שמורה. יש להריץ אותו שוב.");

/// <summary>
/// מריץ דוח ושומר את התוצאה בזיכרון לזמן קצר. כך שינוי עיצוב לא פונה שוב למסד,
/// וייצוא של פרוצדורה לא מריץ אותה פעם שנייה.
/// </summary>
public sealed partial class ReportRunner(SqlServerDatabase database, IConfiguration config, IMemoryCache cache, IScriptEngine? engine = null)
{
    private sealed record CachedRun(string Signature, ReportResult Raw, IReadOnlyDictionary<string, object?> Outputs, IReadOnlyList<string> Warnings)
    {
        public IReadOnlyList<int>? Sets { get; init; }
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
        return run with { Raw = raw, Layout = LayoutBuilder.Build(raw, report, sortRows: false), Gauges = GaugeBuilder.Build(raw, report), Look = ViewBuilder.Build(raw, report), Warnings = [.. run.Warnings, .. notes], Values = ReportScripts.Text(report.Scripts?.Parameters) is null ? null : values };
    }

    public int PreviewRows => config.GetValue("Reports:PreviewRows", 500);
    public int PrintRows => config.GetValue("Reports:PrintRows", 5000);
    /// <summary>הכי הרבה שורות על המסך, כשמבקשים להציג את כולן</summary>
    public int ScreenRows => Math.Max(PreviewRows, config.GetValue("Reports:ScreenRows", 200_000));
    public int ExportRows => config.GetValue("Reports:ExportRows", 1_000_000);

    /// <param name="runId">הרצה קודמת שאפשר להשתמש בתוצאה שלה, אם הנתונים שהתבקשו לא השתנו.</param>
    /// <param name="cachedOnly">true: לא פונים למסד. אם אין תוצאה שמורה שמתאימה לדוח, נזרקת StaleResultException.</param>
    public async Task<RunOutcome> RunAsync(UserAccess access, ReportDefinition report, IReadOnlyDictionary<string, string?>? values, int limit, string? runId, bool cachedOnly, CancellationToken ct, string? batchId = null)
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

        if (report is { Sql: not null, Batch: { } batch })
        {
            DemandSql(access);
            var (text, _, calls) = SqlScript.Check(report.Sql); var parameters = QueryParameters(report, resolved);
            var (sql, files) = FileTypes.Expand(schema, text);
            var signature = $"{identity}\nbatch {limit} {access.Name}\n{text}\n{string.Concat(files.Select(f => f.Version))}\n" + Values(parameters);
            var own = $"{signature}\nset {batch.ResultSet}";
            if (cached?.Signature != own)
            {
                // אותה הרצה משרתת את כל התוצאות של הסקריפט, וגם מעבר ביניהן לא מריץ אותו שוב
                var all = await BatchAsync(batchId, signature, cachedOnly, () => database.BatchAsync(name, sql, calls, [.. parameters, .. Sent(files)], limit, ct));
                if (all.Count == 0) throw new ReportException("הסקריפט רץ עד הסוף, אבל לא הציג שום תוצאה. מוסיפים SELECT במקום שרוצים להציג.");
                if (batch.ResultSet < 0 || batch.ResultSet >= all.Count) throw new ReportException($"הדוח מציג את תוצאה {batch.ResultSet + 1}, והסקריפט החזיר {(all.Count == 1 ? "תוצאה אחת" : $"{all.Count} תוצאות")}.");
                cached = new CachedRun(own, all[batch.ResultSet], new Dictionary<string, object?>(), []) { Sets = all.Select(x => x.Rows.Count).ToList() };
                runId = Store(cached);
            }
            return Finish(report, new RunOutcome(runId!, null!, text, cached.Warnings, cached.Outputs, cached.Raw.Columns, cached.Raw.MatchByName(report.Fields, report.Inactive), cached.At) { Sets = cached.Sets }, true, values, ct);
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

        schema = schema.WithCtes(report.Ctes);
        var filtered = ParameterResolver.ApplyToFilters(report, resolved);
        var plan = JoinPlanner.Plan(schema, filtered);
        var query = SqlBuilder.Build(schema, filtered, plan, limit + 1); // שורה נוספת, כדי לדעת אם יש עוד
        var written = CteParameters(access, report, resolved, query);
        var key = identity + "\n" + query.Sql + JsonSerializer.Serialize(query.Parameters.Where(p => !p.Key.StartsWith(FileRows.Prefix))) + Values(written);
        if (cached?.Signature != key)
        {
            if (cachedOnly) throw new StaleResultException();
            cached = new CachedRun(key, await QueryAsync(name, query, written, limit, ct), new Dictionary<string, object?>(), plan.Warnings);
            runId = Store(cached);
        }
        // הכותרות והעיצוב נלקחים מההגדרה הנוכחית ולא מההרצה השמורה
        var raw = cached.Raw with { Columns = query.Columns };
        return Finish(report, new RunOutcome(runId!, null!, query.Sql, cached.Warnings, cached.Outputs, query.Columns, raw, cached.At), false, values, ct);
    }

    /// <param name="id">מזהה של הרצה אחת, שכמה בקשות יכולות לשתף. בלעדיו הסקריפט תמיד רץ מחדש.</param>
    private async Task<IReadOnlyList<ReportResult>> BatchAsync(string? id, string signature, bool cachedOnly, Func<Task<IReadOnlyList<ReportResult>>> run)
    {
        if (id is null) return cachedOnly ? throw new StaleResultException() : await run();
        var key = $"batch\n{id}\n{signature}"; Lazy<Task<IReadOnlyList<ReportResult>>>? shared;
        lock (_batches)
            if (!cache.TryGetValue(key, out shared))
            {
                if (cachedOnly) throw new StaleResultException();
                cache.Set(key, shared = new(run), new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15) });
            }
        IReadOnlyList<ReportResult> all;
        try { all = await shared!.Value; } catch { cache.Remove(key); throw; }
        // הגודל ידוע רק אחרי ההרצה. תוצאה ענקית פשוט לא תישמר.
        lock (_batches) if (cache.TryGetValue(key, out _)) cache.Set(key, shared, new MemoryCacheEntryOptions { Size = all.Sum(r => r.Rows.Count) + 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15) });
        return all;
    }
    private readonly object _batches = new();

    /// <summary>הפרמטרים של הדוח שמופיעים בשאילתות ה-CTE. שם שהבנאי משתמש בו בעצמו לא מתקבל.</summary>
    private List<QueryParameter> CteParameters(UserAccess access, ReportDefinition report, IReadOnlyDictionary<string, string?> values, ReportQuery query)
    {
        if (query.Ctes.Count == 0) return [];
        DemandSql(access);
        var all = query.Ctes.SelectMany(sql => QueryParameters(report, values, sql)).DistinctBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (all.FirstOrDefault(p => query.Parameters.Keys.Any(k => k[1..].Equals(p.Name, StringComparison.OrdinalIgnoreCase))) is { } taken) throw new ReportException($"השם @{taken.Name} שמור לתוכנה. יש לתת לפרמטר שם אחר.");
        return all;
    }

    /// <summary>שאילתה עם CTE מכילה טקסט שנכתב ביד, ולכן היא נבדקת ורצה כמו שאילתה ערוכה, בטרנזקציה שלא מאושרת לעולם.</summary>
    private async Task<ReportResult> QueryAsync(string name, ReportQuery query, IReadOnlyList<QueryParameter> written, int limit, CancellationToken ct)
    {
        if (query.Ctes.Count == 0) return await database.QueryAsync(name, query, limit, ct);
        static string TypeOf(object v) => v switch { int => "int", long => "bigint", decimal => "decimal", double => "float", bool => "bit", DateTime => "datetime2", _ => "nvarchar" };
        await CheckAsync(name, query.Sql, [.. query.Parameters.Select(p => new QueryParameter(p.Key[1..], null, TypeOf(p.Value))), .. written], ct);
        var result = await database.QueryTextAsync(name, query.Sql, [.. query.Parameters.Select(p => new QueryParameter(p.Key[1..], p.Value, p.Value is DateTime ? "datetime2" : "")), .. written], limit, ct);
        return result with { Columns = query.Columns };
    }

    /// <summary>בודק CTE אחד בלי להריץ אותו, ומחזיר את העמודות שלו. Skipped: עמודות מסוג שאי אפשר להציג.</summary>
    public async Task<(IReadOnlyList<CteColumn> Columns, IReadOnlyList<string> Skipped)> CteColumnsAsync(UserAccess access, ReportDefinition report, string cte, CancellationToken ct)
    {
        DemandSql(access);
        var optional = report with { Parameters = (report.Parameters ?? []).Select(p => p with { Required = false }).ToList() };
        var name = database.Resolve(report.Database); var query = Ctes.Probe((await database.GetSchemaAsync(name, false, access, ct)).WithCtes(report.Ctes), cte);
        var written = CteParameters(access, optional, ParameterResolver.Resolve(optional, null), query);
        var (columns, error) = await database.DescribeColumnsAsync(name, query.Sql, [.. query.Parameters.Select(p => new QueryParameter(p.Key[1..], null, "nvarchar")), .. written], ct);
        if (error is not null) throw new ReportException("השאילתה לא תקינה: " + error);
        var shown = columns.Where(c => SqlTypes.KindOf(c.SqlType) is not null).ToList();
        if (shown.Count == 0) throw new ReportException("לשאילתה אין עמודות שאפשר להציג בדוח.");
        return (shown, columns.Except(shown).Select(c => c.Name).ToList());
    }

    /// <summary>קורא קובץ ‎.sql ומציע דוח לכל שאילתה שבו. Why: למה הדוח נשאר שאילתה ערוכה ולא נבנה משדות. Error: השאילתה לא תואמת למסד הזה.</summary>
    public async Task<(ScriptFile File, IReadOnlyList<ImportedReport> Reports)> ImportAsync(UserAccess access, string text, string? databaseName, string name, CancellationToken ct)
    {
        DemandSql(access);
        var file = ScriptReader.Read(text);
        var target = file.Database is { } wanted ? database.Names.FirstOrDefault(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase)) ?? databaseName : databaseName;
        if (file.Batch is not null) return (file, [new(new(name, [], Database: target, Sql: file.Sql, Parameters: file.Parameters, Batch: new()), $"הקובץ ירוץ כסקריפט שלם, כי {file.Batch}", null)]);
        var schema = await database.GetSchemaAsync(target, false, access, ct); var list = new List<ImportedReport>();
        foreach (var (i, q) in file.Queries.Index())
        {
            var title = file.Queries.Count == 1 ? name : q.Name ?? $"{name} {i + 1}"; var mine = SqlGuard.Check(q.Sql);
            var parameters = file.Parameters.Where(p => mine.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            try
            {
                var (ctes, main) = SqlImport.Split(q.Sql); var known = new List<Cte>();
                foreach (var c in ctes) { known.Add(c); known[^1] = c with { Columns = (await CteColumnsAsync(access, new(null, [], Database: target, Parameters: parameters, Ctes: known), c.Name, ct)).Columns }; }
                list.Add(new(SqlImport.Build(schema.WithCtes(known), main, parameters, known) with { Name = title, Database = target }, null, null));
            }
            catch (ReportException e)
            {
                var free = new ReportDefinition(title, [], Database: target, Sql: q.Sql, Parameters: parameters); string? error = null;
                try { await CheckAsync(access, free, ct); } catch (ReportException bad) { error = bad.Message; }
                list.Add(new(free, e.Message, error));
            }
        }
        return (file, list);
    }

    public int ConfirmRows => config.GetValue("Reports:ConfirmRows", 30_000);

    /// <summary>
    /// כמה רשומות הדוח יחזיר. Exact הוא false בשאילתה ערוכה, שבה הספירה נעצרת מעט אחרי הגבול. בפרוצדורה מוחזר null: אי אפשר לדעת בלי להריץ אותה.
    /// </summary>
    public async Task<(long? Rows, bool Exact)> CountAsync(UserAccess access, ReportDefinition report, IReadOnlyDictionary<string, string?>? values, CancellationToken ct)
    {
        report = report.Active(); values = Inputs(report, values, ct);
        if (report.Combine is not null) return await CountCombinedAsync(access, report, values, ct);
        if (report.Procedure is not null || report.Batch is not null) return (null, false); // אי אפשר לדעת בלי להריץ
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
        var schema = (await database.GetSchemaAsync(name, false, access, ct)).WithCtes(report.Ctes);
        var filtered = ParameterResolver.ApplyToFilters(report with { Fields = report.Fields ?? [] }, resolved);
        var query = SqlBuilder.BuildCount(schema, filtered, JoinPlanner.Plan(schema, filtered));
        var result = await QueryAsync(name, query, CteParameters(access, report, resolved, query), 1, ct);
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
        if (report.Batch is not null) { var (text, _, calls) = SqlScript.Check(report.Sql); await database.ParseAsync(report.Database, text, calls, parameters, ct); return; }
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

    private List<QueryParameter> QueryParameters(ReportDefinition report, IReadOnlyDictionary<string, string?> values, string? sql = null)
    {
        if (!config.GetValue("Reports:AllowSql", true)) throw new ReportException("הרצת שאילתות ערוכות כבויה בהגדרות השרת.");
        return (sql is null && report.Batch is not null ? SqlScript.Check(report.Sql).Parameters : SqlGuard.Check(sql ?? report.Sql)).Select(used =>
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
