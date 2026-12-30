using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

public sealed record RunOutcome(string RunId, ReportLayout Layout, string? Sql, IReadOnlyList<string> Warnings, IReadOnlyDictionary<string, object?> Outputs,
    IReadOnlyList<OutputColumn> SourceColumns);

public sealed class StaleResultException() : Exception("הדוח השתנה או שהתוצאה כבר לא שמורה. יש להריץ אותו שוב.");

/// <summary>
/// מריץ דוח ושומר את התוצאה בזיכרון לזמן קצר. כך שינוי עיצוב לא פונה שוב למסד,
/// וייצוא של פרוצדורה לא מריץ אותה פעם שנייה.
/// </summary>
public sealed class ReportRunner(SqlServerDatabase database, IConfiguration config, IMemoryCache cache)
{
    private sealed record CachedRun(string Signature, ReportResult Raw, IReadOnlyDictionary<string, object?> Outputs, IReadOnlyList<string> Warnings);

    public int PreviewRows => config.GetValue("Reports:PreviewRows", 500);
    public int PrintRows => config.GetValue("Reports:PrintRows", 5000);
    public int ExportRows => config.GetValue("Reports:ExportRows", 100_000);

    /// <param name="runId">הרצה קודמת שאפשר להשתמש בתוצאה שלה, אם הנתונים שהתבקשו לא השתנו.</param>
    /// <param name="cachedOnly">true: לא פונים למסד. אם אין תוצאה שמורה שמתאימה לדוח, נזרקת StaleResultException.</param>
    public async Task<RunOutcome> RunAsync(ReportDefinition report, IReadOnlyDictionary<string, string?>? values, int limit, string? runId, bool cachedOnly, CancellationToken ct)
    {
        report = report with { Fields = report.Fields ?? [] };
        var name = database.Resolve(report.Database);
        var identity = database.Identity(name);
        var schema = await database.GetSchemaAsync(name, false, ct);
        var resolved = ParameterResolver.Resolve(report, values);
        var cached = runId is not null && cache.TryGetValue(runId, out CachedRun? hit) ? hit : null;

        if (report.Procedure is { } call)
        {
            var procedure = schema.GetProcedure(call.Id);
            var arguments = ParameterResolver.BindArguments(procedure, call, resolved);
            var signature = $"{identity}\nexec {procedure.Id}" + JsonSerializer.Serialize(arguments.Select(a => new { a.Parameter.Name, Value = a.Value?.ToString() }));
            if (cached?.Signature != signature)
            {
                if (cachedOnly) throw new StaleResultException();
                var outcome = await database.ExecuteAsync(name, procedure, arguments, ExportRows, ct);
                cached = new CachedRun(signature, outcome.Result, outcome.Outputs,
                    outcome.MoreResultSets ? ["הפרוצדורה החזירה כמה טבלאות תוצאה. מוצגת הראשונה."] : []);
                runId = Store(cached);
            }
            var layout = LayoutBuilder.Build(cached.Raw.MatchByName(report.Fields), report, sortRows: true);
            return new RunOutcome(runId!, layout, null, cached.Warnings, cached.Outputs, cached.Raw.Columns);
        }

        if (report.Sql is not null)
        {
            var parameters = QueryParameters(report, resolved);
            var signature = $"{identity}\nsql {limit}\n{report.Sql}\n" + JsonSerializer.Serialize(parameters.Select(p => new { p.Name, Value = p.Value?.ToString() }));
            if (cached?.Signature != signature)
            {
                if (cachedOnly) throw new StaleResultException();
                await CheckAsync(name, report.Sql, parameters, ct);
                cached = new CachedRun(signature, await database.QueryTextAsync(name, report.Sql, parameters, limit, ct), new Dictionary<string, object?>(), []);
                runId = Store(cached);
            }
            var layout = LayoutBuilder.Build(cached.Raw.MatchByName(report.Fields), report, sortRows: true);
            return new RunOutcome(runId!, layout, report.Sql, cached.Warnings, cached.Outputs, cached.Raw.Columns);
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
        return new RunOutcome(runId!, LayoutBuilder.Build(raw, report, sortRows: false), query.Sql, cached.Warnings, cached.Outputs, query.Columns);
    }

    /// <summary>בדיקה של שאילתה ערוכה בלי להריץ אותה.</summary>
    public Task CheckAsync(ReportDefinition report, CancellationToken ct)
    {
        // בבדיקה אין עדיין ערכים, ולכן פרמטר חובה ריק הוא לא שגיאה
        var optional = report with { Parameters = (report.Parameters ?? []).Select(p => p with { Required = false }).ToList() };
        return CheckAsync(database.Resolve(report.Database), report.Sql ?? "", QueryParameters(optional, ParameterResolver.Resolve(optional, null)), ct);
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
                ?? throw new ReportException($"הפרמטר @{used} מופיע בשאילתה ולא מוגדר בדוח. יש להוסיף אותו בלשונית הפרמטרים.");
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
