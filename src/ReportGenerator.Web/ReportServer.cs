using System.Data.Common;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.FileProviders;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

/// <summary>השרת המשותף לאתר ולגרסת הדסקטופ.</summary>
public static class ReportServer
{
    public const string SettingsName = "appsettings.Local.json";
    private const string WindowCookie = "report-window";

    /// <param name="windowKey">מפתח חד-פעמי של חלון הדסקטופ. null באתר.</param>
    public static WebApplication Build(WebApplicationOptions options, string? windowKey = null)
    {
        var builder = WebApplication.CreateBuilder(options);
        var settingsFile = Path.Combine(builder.Environment.ContentRootPath, SettingsName);
        builder.Configuration.AddJsonFile(SettingsName, optional: true, reloadOnChange: true); // הגדרות מקומיות, לא נכנס ל-git
        builder.Configuration.AddEnvironmentVariables().AddCommandLine(options.Args ?? []);
        builder.Configuration["SettingsFile"] = settingsFile;
        builder.Configuration["Desktop"] = windowKey is null ? "false" : "true";
        builder.Services.AddMemoryCache(o => o.SizeLimit = 500_000); // סך השורות השמורות
        builder.Services.AddSingleton<SqlServerDatabase>().AddSingleton<ReportStore>().AddSingleton<DictionaryStore>().AddSingleton<ReportRunner>();
        builder.Services.ConfigureHttpJsonOptions(o => Json.Configure(o.SerializerOptions));

        var app = builder.Build();

        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            // טעות בהגדרת הדוח היא לא תקלה בשרת, ולכן לא נרשמת כשגיאה ביומן
            SuppressDiagnosticsCallback = c => c.Exception is ReportException or StaleResultException or KeyNotFoundException or OperationCanceledException,
            ExceptionHandler = async context =>
        {
            var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
            var (status, message) = error switch
            {
                ReportException => (400, error.Message),
                StaleResultException => (409, error.Message),
                KeyNotFoundException => (404, error.Message),
                BadHttpRequestException or JsonException => (400, "הבקשה לא תקינה."),
                DbException => (502, "שגיאה ממסד הנתונים: " + error.Message),
                _ => (500, "אירעה שגיאה לא צפויה. הפרטים נרשמו ביומן."),
            };
            context.Response.StatusCode = status;
            await context.Response.WriteAsJsonAsync(new { error = message });
        },
        });

        // הממשק עצמו אינו דורש סיסמה, ולכן הוא זמין רק מהמחשב שעליו הוא רץ. מבחוץ פתוח רק ה-API, עם מפתח.
        app.Use(async (context, next) =>
        {
            var isApi = context.Request.Path.StartsWithSegments("/api/v1");
            var ip = context.Connection.RemoteIpAddress;
            var local = ip is not null && IPAddress.IsLoopback(ip) && context.Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]";
            if (isApi ? !HasApiKey(context) : !(local || app.Configuration.GetValue("Reports:AllowRemoteUi", false)))
            {
                context.Response.StatusCode = isApi ? 401 : 403;
                await context.Response.WriteAsJsonAsync(new { error = isApi ? "חסר מפתח API תקין בכותרת X-Api-Key." : "הממשק זמין רק מהמחשב המקומי." });
                return;
            }
            // בגרסת הדסקטופ רק החלון שהתוכנה פתחה מקבל גישה, ולא משתמשים אחרים באותו מחשב
            if (windowKey is not null && !isApi)
            {
                if (Same(context.Request.Query["window"].ToString(), windowKey))
                {
                    context.Response.Cookies.Append(WindowCookie, windowKey, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict });
                    context.Response.Redirect("/");
                    return;
                }
                if (!Same(context.Request.Cookies[WindowCookie] ?? "", windowKey))
                {
                    context.Response.StatusCode = 403;
                    await context.Response.WriteAsJsonAsync(new { error = "הגישה אפשרית רק מחלון התוכנה." });
                    return;
                }
            }
            await next();
        });

        // קובצי הממשק נמצאים בתוך ה-DLL, ולכן אותו ממשק זמין גם לאתר וגם לדסקטופ
        var ui = new EmbeddedFileProvider(typeof(ReportServer).Assembly, "ReportGenerator.Web.wwwroot");
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = ui });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = ui, OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache" });

        // ---- הממשק ----
        app.MapGet("/api/databases", (SqlServerDatabase db) => new { db.Names, Desktop = windowKey is not null, SettingsFile = settingsFile });

        app.MapGet("/api/schema", async (string? database, bool? refresh, SqlServerDatabase db, ReportRunner runner, CancellationToken ct) =>
        {
            var s = await db.GetSchemaAsync(database, refresh ?? false, ct);
            return new { s.Tables, s.ForeignKeys, s.Procedures, FieldFormat.DateFormats, Functions = SqlFunctions.All, runner.PreviewRows, runner.PrintRows, runner.ExportRows };
        });

        app.MapPost("/api/plan", async (ReportDefinition report, SqlServerDatabase db, CancellationToken ct) =>
            JoinPlanner.Plan(await db.GetSchemaAsync(report.Database, false, ct), report));

        // השאילתה של הדוח בצורה שנוח לקרוא ולערוך
        app.MapPost("/api/sql", async (ReportDefinition report, SqlServerDatabase db, CancellationToken ct) =>
        {
            var schema = await db.GetSchemaAsync(report.Database, false, ct);
            ParameterResolver.Resolve(report with { Parameters = (report.Parameters ?? []).Select(p => p with { Required = false }).ToList() }, null);
            var (sql, columns) = SqlBuilder.BuildEditable(schema, report, JoinPlanner.Plan(schema, report));
            return new { Sql = sql, Columns = columns };
        });
        app.MapPost("/api/sql/check", async (ReportDefinition report, ReportRunner runner, CancellationToken ct) =>
        {
            await runner.CheckAsync(report, ct);
            return Results.NoContent();
        });

        app.MapPost("/api/run", async (RunRequest r, ReportRunner runner, CancellationToken ct) =>
        {
            var limit = r.ForPrint ? runner.PrintRows : runner.PreviewRows;
            return View(await runner.RunAsync(r.Report, r.Values, limit, r.RunId, r.CachedOnly, ct), limit);
        });

        app.MapPost("/api/export", async (ExportRequest r, ReportRunner runner, CancellationToken ct) =>
        {
            var limit = r.PreviewOnly ? runner.PreviewRows : runner.ExportRows;
            var run = await runner.RunAsync(r.Report, r.Values, limit, r.RunId, cachedOnly: r.Report.Procedure is not null, ct); // ייצוא לא מריץ פרוצדורה פעם שנייה
            return ExportFile(run.Layout, r.Format, r.FileName ?? r.Report.Name, new ExportOptions(r.Headers, r.Totals, Separator(r.Separator), r.Report.Name));
        });

        app.MapGet("/api/dictionary", (DictionaryStore store, CancellationToken ct) => store.GetAsync(ct));
        app.MapPut("/api/dictionary", (Descriptions d, DictionaryStore store, CancellationToken ct) => store.SaveAsync(d, ct));

        app.MapGet("/api/reports", async (ReportStore store, CancellationToken ct) =>
            (await store.ListAsync(ct)).Select(r => new { r.Id, r.Definition.Name, r.Definition.Database, r.SavedAt }));
        app.MapGet("/api/reports/{id:guid}", (Guid id, ReportStore store, CancellationToken ct) => store.GetAsync(id, ct));
        app.MapGet("/api/reports/{id:guid}/file", async (Guid id, ReportStore store, CancellationToken ct) =>
        {
            var saved = await store.GetAsync(id, ct);
            return Results.File(JsonSerializer.SerializeToUtf8Bytes(saved, Json.Options), "application/json", ReportStore.CleanName(saved.Definition.Name) + ".json");
        });
        app.MapPost("/api/reports/import", (JsonElement file, ReportStore store, CancellationToken ct) => store.ImportAsync(file, ct))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2_000_000));
        app.MapPost("/api/reports", (ReportDefinition report, ReportStore store, CancellationToken ct) => store.SaveAsync(null, report, ct));
        app.MapPut("/api/reports/{id:guid}", (Guid id, ReportDefinition report, ReportStore store, CancellationToken ct) => store.SaveAsync(id, report, ct));
        app.MapDelete("/api/reports/{id:guid}", (Guid id, ReportStore store) => { store.Delete(id); return Results.NoContent(); });

        // ---- API חיצוני: הפעלת דוחות שמורים בלבד ----
        app.MapGet("/api/v1/databases", (SqlServerDatabase db) => db.Names);
        app.MapGet("/api/v1/reports", async (ReportStore store, CancellationToken ct) => (await store.ListAsync(ct)).Select(Describe));
        app.MapGet("/api/v1/reports/{id:guid}", async (Guid id, ReportStore store, CancellationToken ct) => Describe(await store.GetAsync(id, ct)));

        // ב-GET הפרמטרים מגיעים בכתובת. פרוצדורה יכולה לשנות נתונים, ולכן היא רצה רק ב-POST.
        app.MapGet("/api/v1/reports/{id:guid}/run", async (Guid id, string? format, string? database, HttpRequest request, ReportStore store, ReportRunner runner, CancellationToken ct) =>
        {
            var saved = await store.GetAsync(id, ct);
            if (saved.Definition.Procedure is not null) return Results.Json(new { error = "דוח שמריץ פרוצדורה מופעל רק ב-POST." }, statusCode: 405);
            return await RunSaved(saved, format, database, request.Query.Where(q => q.Key.ToLowerInvariant() is not ("format" or "database")).ToDictionary(q => q.Key, q => (string?)q.Value.ToString()), runner, ct);
        });
        app.MapPost("/api/v1/reports/{id:guid}/run", async (Guid id, string? format, string? database, ApiRunRequest? body, ReportStore store, ReportRunner runner, CancellationToken ct) =>
            await RunSaved(await store.GetAsync(id, ct), format, database, body?.Parameters, runner, ct));

        return app;

        static async Task<IResult> RunSaved(SavedReport saved, string? format, string? database, IReadOnlyDictionary<string, string?>? values, ReportRunner runner, CancellationToken ct)
        {
            var known = (saved.Definition.Parameters ?? []).Select(p => p.Name).ToHashSet();
            // פרמטר עם שגיאת כתיב היה מתעלם מהסינון ומחזיר יותר מדי נתונים
            if (values?.Keys.FirstOrDefault(k => !known.Contains(k)) is { } unknown) throw new ReportException($"לדוח אין פרמטר בשם {unknown}.");
            var kind = (format ?? "json").ToLowerInvariant();
            if (kind is not ("json" or "csv" or "xlsx")) throw new ReportException("format יכול להיות json, csv או xlsx.");

            // אותו דוח יכול לרוץ על מסד אחר מזה שנשמר בו
            var report = string.IsNullOrWhiteSpace(database) ? saved.Definition : saved.Definition with { Database = database };
            var run = await runner.RunAsync(report, values, runner.ExportRows, null, false, ct);
            if (kind != "json") return ExportFile(run.Layout, kind, saved.Definition.Name, new ExportOptions(SheetName: saved.Definition.Name));
            return Results.Ok(new
            {
                saved.Id, saved.Definition.Name, report.Database, run.Layout.Truncated, run.Warnings, run.Outputs,
                Columns = run.Layout.Columns.Select(c => new { c.Header, c.Kind }),
                Rows = run.Layout.Rows.Select(r => new { r.Kind, r.Level, r.Text, r.Cells }),
            });
        }

        static object Describe(SavedReport r) => new
        {
            r.Id, r.Definition.Name, r.Definition.Database, r.SavedAt, Method = r.Definition.Procedure is null ? "GET, POST" : "POST",
            Parameters = (r.Definition.Parameters ?? []).Select(p => new { p.Name, p.Label, p.Kind, p.Default, p.Required }),
        };

        static object View(RunOutcome run, int limit)
        {
            var rows = run.Layout.Rows;
            return new
            {
                run.RunId, run.Sql, run.Warnings, run.Outputs, run.Layout.Truncated,
                // בפרוצדורה כל התוצאה נשמרת, והתצוגה מקבלת רק את תחילתה
                Shortened = rows.Count > limit * 2 ? rows.Count : 0,
                SourceColumns = run.SourceColumns.Select(c => new { c.Header, c.Kind }),
                Columns = run.Layout.Columns.Select(c => new { c.Header, c.Kind, c.Format.Align, c.Format.Width }),
                Rows = rows.Take(limit * 2).Select(r => new { r.Kind, r.Level, r.Text, r.PageBreakAfter, Cells = r.Cells.Select((c, i) => ValueFormatter.Format(c, run.Layout.Columns[i])) }),
            };
        }

        static char Separator(string? s) => s switch { null or "," => ',', ";" => ';', "tab" => '\t', _ => throw new ReportException("המפריד לא מוכר.") };

        static IResult ExportFile(ReportLayout layout, string format, string? name, ExportOptions options)
        {
            var clean = ReportStore.CleanName(name);
            var stream = new MemoryStream();
            switch (format.ToLowerInvariant())
            {
                case "csv": CsvExporter.Write(stream, layout, options); break;
                case "xlsx": XlsxExporter.Write(stream, layout, options); break;
                default: throw new ReportException("סוג הקובץ לא מוכר.");
            }
            stream.Position = 0;
            return format.Equals("csv", StringComparison.OrdinalIgnoreCase)
                ? Results.File(stream, "text/csv; charset=utf-8", clean + ".csv")
                : Results.File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", clean + ".xlsx");
        }

        bool HasApiKey(HttpContext context)
        {
            var given = context.Request.Headers["X-Api-Key"].ToString();
            return app.Configuration.GetSection("Api:Keys").GetChildren().Any(k => k.Value is { Length: >= 16 } v && Same(given, v));
        }

        // השוואה בזמן קבוע, כדי שאי אפשר יהיה לנחש מפתח לפי זמן התשובה
        static bool Same(string a, string b) => CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));
    }
}

public sealed record RunRequest(ReportDefinition Report, Dictionary<string, string?>? Values = null, string? RunId = null, bool CachedOnly = false, bool ForPrint = false);
public sealed record ExportRequest(ReportDefinition Report, string Format, Dictionary<string, string?>? Values = null, string? RunId = null,
    string? FileName = null, bool Headers = true, bool Totals = true, bool PreviewOnly = false, string? Separator = null);
public sealed record ApiRunRequest(Dictionary<string, string?>? Parameters = null);

public static class Json
{
    public static readonly JsonSerializerOptions Options = Configure(new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
    public static JsonSerializerOptions Configure(JsonSerializerOptions o)
    {
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        o.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping; // עברית קריאה; התשובות הן JSON ולא HTML
        return o;
    }
}
