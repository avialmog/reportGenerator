using System.Data.Common;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.FileProviders;
using ReportGenerator.Core;
using ReportGenerator.Core.Letters;

namespace ReportGenerator.Web;

/// <summary>השרת המשותף לאתר ולגרסת הדסקטופ.</summary>
public static class ReportServer
{
    public const string SettingsName = "appsettings.Local.json";
    private const string WindowCookie = "report-window";

    /// <param name="windowKey">מפתח חד-פעמי של חלון הדסקטופ. null באתר.</param>
    public static WebApplication Build(WebApplicationOptions options, string? windowKey = null, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(options); configure?.Invoke(builder);
        var settingsFile = Path.Combine(builder.Environment.ContentRootPath, SettingsName);
        builder.Configuration.AddJsonFile(SettingsName, optional: true, reloadOnChange: true); // הגדרות מקומיות, לא נכנס ל-git
        builder.Configuration.AddEnvironmentVariables().AddCommandLine(options.Args ?? []);
        builder.Configuration["SettingsFile"] = settingsFile;
        builder.Configuration["Desktop"] = windowKey is null ? "false" : "true";
        builder.Services.AddMemoryCache(o => o.SizeLimit = 1_500_000); // סך השורות השמורות
        builder.Services.AddSingleton<SqlServerDatabase>().AddSingleton<SharedParameters>().AddSingleton<DashboardStore>().AddSingleton<ReportStore>().AddSingleton<DictionaryStore>().AddSingleton<UserStore>().AddSingleton<TemplateStore>().AddSingleton<FileStore>().AddSingleton<PdfConverter>().AddSingleton<LetterMaker>().AddSingleton<V8Engine>().AddSingleton<IScriptEngine>(s => s.GetRequiredService<V8Engine>()).AddSingleton<ReportRunner>().AddSingleton<ScheduleStore>().AddSingleton<Scheduler>().AddSingleton<Mailer>();
        builder.Services.AddHostedService(s => s.GetRequiredService<Scheduler>());
        builder.Services.ConfigureHttpJsonOptions(o => Json.Configure(o.SerializerOptions));

        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            (o.Cookie.Name, o.Cookie.HttpOnly, o.Cookie.SameSite) = ("report-user", true, SameSiteMode.Strict);
            (o.ExpireTimeSpan, o.SlidingExpiration) = (TimeSpan.FromHours(10), true);
        });

        var app = builder.Build();
        var users = app.Services.GetRequiredService<UserStore>();
        // בתוכנת Windows המקומית יש משתמש אחד, ולכן אין כניסה. משתמשים מוגדרים רק בשרת משותף.
        bool UsersEnabled() => windowKey is null && users.Enabled;

        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            // טעות בהגדרת הדוח היא לא תקלה בשרת, ולכן לא נרשמת כשגיאה ביומן
            SuppressDiagnosticsCallback = c => c.Exception is ReportException or ForbiddenException or StaleResultException or KeyNotFoundException or OperationCanceledException,
            ExceptionHandler = async context =>
        {
            var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
            var (status, message) = error switch
            {
                ReportException => (400, error.Message),
                ForbiddenException => (403, error.Message),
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
                    context.Response.Redirect("/" + QueryString.Create(context.Request.Query.Where(q => q.Key != "window"))); // הדוח שביקשו לפתוח נשאר בכתובת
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

        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path;
            var access = !UsersEnabled() || path.StartsWithSegments("/api/v1") ? UserAccess.Full
                : users.Access(context.User.Identity?.Name, context.User.FindFirstValue("stamp"));
            if (access is null && path.StartsWithSegments("/api") && path != "/api/me" && path != "/api/login")
            {
                context.Response.StatusCode = 401;
                await context.Response.WriteAsJsonAsync(new { error = "יש להיכנס עם שם משתמש וסיסמה." });
                return;
            }
            context.Items[typeof(UserAccess)] = access;
            await RunProgress.Track(context, next);
        });

        // קובצי הממשק נמצאים בתוך ה-DLL, ולכן אותו ממשק זמין גם לאתר וגם לדסקטופ
        var ui = new EmbeddedFileProvider(typeof(ReportServer).Assembly, "ReportGenerator.Web.wwwroot");
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = ui });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = ui, OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache" });

        static UserAccess Me(HttpContext c) => c.Items[typeof(UserAccess)] as UserAccess ?? throw new InvalidOperationException("הבקשה לא עברה בדיקת משתמש");
        // בתוכנת Windows אין כניסה, ולכן השם הוא של המשתמש במחשב
        string? By(HttpContext c) => Me(c).Name ?? (windowKey is null ? null : Environment.UserName);
        static void DemandAdmin(HttpContext c) { if (!Me(c).IsAdmin) throw new ForbiddenException(); }

        // ---- משתמשים ----
        app.MapGet("/api/me", (HttpContext c, V8Engine scripts) =>
        {
            var me = c.Items[typeof(UserAccess)] as UserAccess;
            return new { UsersEnabled = UsersEnabled(), LoggedIn = me is not null, me?.Name, IsAdmin = me?.IsAdmin ?? false, AllowSql = me?.AllowSql ?? false, AllowScripts = me?.AllowScripts == true && scripts.Enabled, CanHaveUsers = windowKey is null };
        });
        app.MapPost("/api/login", async (LoginRequest r, HttpContext c) =>
        {
            if (!UsersEnabled() || users.Login(r.Name, r.Password) is not { } user) return Results.Json(new { error = "שם המשתמש או הסיסמה לא נכונים." }, statusCode: 401);
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, user.Name), new Claim("stamp", UserStore.Stamp(user))], CookieAuthenticationDefaults.AuthenticationScheme);
            await c.SignInAsync(new ClaimsPrincipal(identity));
            return Results.NoContent();
        });
        app.MapPost("/api/logout", async (HttpContext c) => { await c.SignOutAsync(); return Results.NoContent(); });
        app.MapGet("/api/users", (HttpContext c) =>
        {
            DemandAdmin(c);
            return new { Users = users.Data.Users.Select(u => new { u.Name, u.IsAdmin, u.Profile }), users.Data.Profiles, users.Data.Rows };
        });
        app.MapPost("/api/rows/check", async (RowCheckRequest r, HttpContext c, SqlServerDatabase db, CancellationToken ct) =>
        {
            DemandAdmin(c);
            if (r.Rule.Columns is not { Count: > 0 }) throw new ReportException("יש לבחור לפחות שדה עובד אחד.");
            var filters = await db.FiltersAsync(r.Database, r.Rule, ct);
            var allowed = await db.AllowedAsync(r.Rule, r.User ?? "", ct);
            return new { allowed.Count, Sample = allowed.Take(20).Select(v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)), filters.Direct, filters.Inherited, filters.Open };
        });
        app.MapPut("/api/users", async (UsersEdit edit, HttpContext c, SqlServerDatabase db, CancellationToken ct) =>
        {
            DemandAdmin(c);
            if (windowKey is not null) throw new ReportException("משתמשים מוגדרים רק בשרת משותף.");
            if (edit.Rows is { } rows)
            {
                if (rows.Columns is not { Count: > 0 } || string.IsNullOrWhiteSpace(rows.Key) || string.IsNullOrWhiteSpace(rows.Sql)) throw new ReportException("בהרשאות הרוחב צריך לבחור שדה עובד ולכתוב שאילתה.");
                await db.AllowedAsync(rows, "", ct); // שאילתה שגויה הייתה חוסמת את כל המשתמשים
            }
            users.Save(edit);
            // מי שהגדיר את המנהל הראשון, או החליף לעצמו סיסמה, נשאר בפנים
            var name = Me(c).Name ?? edit.Users.FirstOrDefault(u => u.IsAdmin)?.Name;
            if (users.Data.Users.FirstOrDefault(u => u.Name.Equals(name?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } self)
                await c.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, self.Name), new Claim("stamp", UserStore.Stamp(self))], CookieAuthenticationDefaults.AuthenticationScheme)));
            return Results.NoContent();
        });

        // ---- הממשק ----
        app.MapGet("/api/databases", (SqlServerDatabase db) => new { db.Names, Desktop = windowKey is not null, SettingsFile = settingsFile });

        app.MapGet("/api/schema", async (string? database, bool? refresh, bool? all, HttpContext c, SqlServerDatabase db, ReportRunner runner, CancellationToken ct) =>
        {
            var s = await db.GetSchemaAsync(database, refresh ?? false, Me(c), ct, all ?? false);
            return new { s.Tables, s.ForeignKeys, s.Procedures, FieldFormat.DateFormats, Functions = SqlFunctions.All, FormulaFunctions = Formula.Functions, runner.PreviewRows, runner.PrintRows, runner.ScreenRows, runner.ExportRows };
        });

        app.MapPost("/api/plan", async (ReportDefinition report, HttpContext c, SqlServerDatabase db, CancellationToken ct) =>
            JoinPlanner.Plan((await db.GetSchemaAsync(report.Database, false, Me(c), ct)).WithCtes(report.Ctes), report.Active()));

        // בדיקה של CTE, והעמודות שהוא מחזיר
        app.MapPost("/api/cte", async (CteRequest r, HttpContext c, ReportRunner runner, CancellationToken ct) =>
        {
            if (r.Report is null || r.Name is null) throw new ReportException("חסרה הגדרה של ה-CTE.");
            var (columns, skipped) = await runner.CteColumnsAsync(Me(c), r.Report, r.Name, ct);
            return new { Columns = columns, Skipped = skipped };
        });

        // השאילתה של הדוח בצורה שנוח לקרוא ולערוך
        app.MapPost("/api/sql", async (ReportDefinition report, HttpContext c, SqlServerDatabase db, CancellationToken ct) =>
        {
            var schema = (await db.GetSchemaAsync(report.Database, false, Me(c), ct)).WithCtes(report.Ctes); report = report.Active();
            ParameterResolver.Resolve(report with { Parameters = (report.Parameters ?? []).Select(p => p with { Required = false }).ToList() }, null);
            var (sql, columns) = SqlBuilder.BuildEditable(schema, report, JoinPlanner.Plan(schema, report));
            return new { Sql = sql, Columns = columns };
        });
        app.MapPost("/api/sql/check", async (ReportDefinition report, HttpContext c, ReportRunner runner, CancellationToken ct) =>
        {
            await runner.CheckAsync(Me(c), report, ct);
            return Results.NoContent();
        });

        app.MapPost("/api/formula", async (FormulaRequest r, HttpContext c, SqlServerDatabase db, CancellationToken ct) =>
        {
            var f = Formula.Compile((await db.GetSchemaAsync(r.Database, false, Me(c), ct)).WithCtes(r.Ctes), r.Formula ?? "", (_, column) => SqlBuilder.Quote(column));
            return new { f.Kind, f.IsAggregate };
        });
        app.MapPost("/api/calc", async (CalcRequest r, HttpContext c, SqlServerDatabase db, CancellationToken ct) =>
        {
            if (r.Calc is null || !ReportStore.IsComplete(r.Calc)) throw new ReportException("ההגדרה של השדה לא שלמה.");
            var (kind, sql) = CalcTables.Check((await db.GetSchemaAsync(r.Database, false, Me(c), ct)).WithCtes(r.Ctes), r.Calc, r.Parameters);
            return new { Kind = kind, Sql = sql };
        });
        app.MapPost("/api/script/check", (ScriptCheckRequest r, HttpContext c, IScriptEngine engine, CancellationToken ct) =>
        {
            if (!Me(c).AllowScripts) throw new ReportException("למשתמש הזה אין הרשאה לכתוב סקריפטים.");
            new ScriptRunner(engine).Check(r.Kind, r.Code, ct);
            return Results.NoContent();
        });
        app.MapPost("/api/count", async (RunRequest r, HttpContext c, ReportRunner runner, ReportStore store, CancellationToken ct) =>
        {
            await store.DemandScriptsAsync(r.Report, Me(c), ct);
            var (rows, exact) = await runner.CountAsync(Me(c), r.Report, r.Values, ct);
            return new { Rows = rows, Exact = exact, Confirm = rows > runner.ConfirmRows, Limit = runner.ConfirmRows };
        });
        app.MapPost("/api/choices", (ChoicesRequest r, HttpContext c, ReportRunner runner, CancellationToken ct) => runner.ChoicesAsync(Me(c), r.Report, r.Parameter, ct));

        app.MapGet("/api/progress/{id:guid}", (Guid id) => RunProgress.Find(id.ToString())?.View is { } p ? Results.Ok(p) : Results.NoContent());
        app.MapPost("/api/run", async (RunRequest r, HttpContext c, ReportRunner runner, ReportStore store, CancellationToken ct) =>
        {
            await store.DemandScriptsAsync(r.Report, Me(c), ct);
            var limit = r.ForPrint ? runner.PrintRows : Math.Clamp(r.Rows ?? runner.PreviewRows, 1, Math.Max(runner.ScreenRows, runner.PrintRows));
            return View(await runner.RunAsync(Me(c), r.Report, r.Values, limit, r.RunId, r.CachedOnly, ct, r.BatchId is { Length: > 0 and <= 64 } id ? id : null), limit, By(c));
        });

        app.MapPost("/api/export", async (ExportRequest r, HttpContext c, ReportRunner runner, ReportStore store, CancellationToken ct) =>
        {
            await store.DemandScriptsAsync(r.Report, Me(c), ct);
            var limit = r.PreviewOnly ? Math.Clamp(r.Rows ?? runner.PreviewRows, 1, Math.Max(runner.ScreenRows, runner.PrintRows)) : runner.ExportRows;
            var options = new ExportOptions(r.Headers, r.Totals, Separator(r.Separator), r.Report.Name, r.Charts);
            // ייצוא לא מריץ פרוצדורה פעם שנייה
            var runs = r.Report.Combine?.Mode == CombineMode.Separate
                ? await runner.RunSeparateAsync(Me(c), r.Report, r.Values, limit, r.RunIds, cachedOnly: true, ct)
                : [(r.Report.Name, await runner.RunAsync(Me(c), r.Report, r.Values, limit, r.RunId, cachedOnly: Combiner.HasProcedure(r.Report), ct))];
            return ExportFile(runs, r.Format, r.FileName ?? r.Report.Name, options, r.Heading ? ReportHeading.Of(r.Report, runs.Min(x => x.Run.At), By(c)) : null);
        });

        // ---- קבצים שנטענו כטבלאות ----
        app.MapGet("/api/files", (HttpContext c, FileStore store) => store.List(Me(c)).Select(t => store.View(t, Me(c))));
        app.MapPost("/api/files/read", async (string file, string? part, int? header, Guid? replace, HttpContext c, FileStore store, CancellationToken ct) =>
            await Body(c, ct) is { } bytes ? Results.Ok(store.Preview(bytes, file, part, header, replace, Me(c))) : Results.StatusCode(415)).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(25_000_000));
        app.MapPost("/api/files", async (string file, string? name, string? part, int? header, string? kinds, bool? shared, Guid? replace, HttpContext c, FileStore store, CancellationToken ct) =>
        {
            if (await Body(c, ct) is not { } bytes) return Results.StatusCode(415);
            var (table, bad) = store.Save(bytes, file, name, part, header, kinds, shared, replace, Me(c));
            return Results.Ok(new { table.Id, table.Name, table.Rows, Bad = bad });
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(25_000_000));
        // קובץ ‎.sql: מה יש בו, ואיזה דוח אפשר לבנות ממנו
        app.MapPost("/api/sql/import", async (string file, string? database, HttpContext c, ReportRunner runner, CancellationToken ct) =>
        {
            if (await Body(c, ct) is not { } bytes) return Results.StatusCode(415);
            var (script, reports) = await runner.ImportAsync(Me(c), FileReader.Decode(bytes), database, Path.GetFileNameWithoutExtension(file), ct);
            return Results.Ok(new { Reports = reports, script.Database, Batch = script.Batch is not null, Script = script.Batch is null ? new ReportDefinition(Path.GetFileNameWithoutExtension(file), [], Database: reports[0].Report.Database, Sql: script.Sql, Batch: new()) : null });
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4_000_000));
        app.MapDelete("/api/files/{id:guid}", (Guid id, HttpContext c, FileStore store) => { store.Delete(id, Me(c)); return Results.NoContent(); });
        // הסוג הזה מונע מאתר אחר לשלוח לכאן קובץ מהדפדפן של המשתמש
        static async Task<byte[]?> Body(HttpContext c, CancellationToken ct) { if (c.Request.ContentType != "application/octet-stream") return null; var m = new MemoryStream(); await c.Request.Body.CopyToAsync(m, ct); return m.ToArray(); }

        // ---- מכתבים וטפסים ----
        app.MapGet("/api/templates", (TemplateStore store, PdfConverter converter) => new { Templates = store.List(), CanConvert = converter.Available });
        app.MapPost("/api/templates", async (string? name, Guid? replace, HttpContext c, TemplateStore store, CancellationToken ct) =>
        {
            // הסוג הזה מונע מאתר אחר לשלוח לכאן קובץ מהדפדפן של המשתמש
            if (c.Request.ContentType != "application/octet-stream") return Results.StatusCode(415);
            var m = new MemoryStream(); await c.Request.Body.CopyToAsync(m, ct);
            return Results.Ok(store.Save(name, m.ToArray(), Me(c), replace));
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(25_000_000));
        app.MapPost("/api/templates/build", (BuildTemplateRequest r, HttpContext c, TemplateStore store) => store.Save(r.Name, WordBuilder.Build(r.Draft), Me(c)));
        app.MapGet("/api/templates/{id:guid}/file", (Guid id, TemplateStore store) => { var t = store.Get(id); return Results.File(store.Read(t), "application/octet-stream", $"{t.Name}.{t.Kind.ToString().ToLowerInvariant()}"); });
        app.MapDelete("/api/templates/{id:guid}", (Guid id, HttpContext c, TemplateStore store) => { store.Delete(id, Me(c)); return Results.NoContent(); });
        app.MapPost("/api/letters", async (LettersRequest r, HttpContext c, ReportRunner runner, ReportStore store, LetterMaker maker, CancellationToken ct) =>
        {
            await store.DemandScriptsAsync(r.Report, Me(c), ct);
            var settings = r.Report.Active().Letter ?? throw new ReportException("לא נבחרה תבנית.");
            var run = await runner.RunAsync(Me(c), r.Report, r.Values, runner.ExportRows, r.RunId, cachedOnly: Combiner.HasProcedure(r.Report), ct);
            var file = await maker.CreateAsync(run.Raw, settings, r.FirstOnly, ct);
            return Results.File(file.Content, file.ContentType, file.Name);
        });

        app.MapGet("/api/dictionary", async (string? database, HttpContext c, DictionaryStore store, SqlServerDatabase db, CancellationToken ct) =>
        {
            var words = await store.GetAsync(ct);
            return Me(c).IsAdmin ? words : words.For(await db.GetSchemaAsync(database, false, Me(c), ct));
        });
        // עם BOM, כדי ש-SSMS יקרא את העברית נכון
        app.MapGet("/api/demo.sql", (bool? large) =>
        {
            using var reader = new StreamReader(typeof(ReportServer).Assembly.GetManifestResourceStream(large == true ? "ReportGenerator.Web.demo-large.sql" : "ReportGenerator.Web.demo.sql")!);
            return Results.File([.. System.Text.Encoding.UTF8.GetPreamble(), .. System.Text.Encoding.UTF8.GetBytes(reader.ReadToEnd())], "application/sql", large == true ? "demo-large.sql" : "demo.sql");
        });
        app.MapPut("/api/dictionary", (Descriptions d, HttpContext c, DictionaryStore store, CancellationToken ct) => { DemandAdmin(c); return store.SaveAsync(d, ct); });

        app.MapGet("/api/reports", async (ReportStore store, CancellationToken ct) =>
            (await store.ListAsync(ct)).Select(r => new { r.Id, r.Definition.Name, r.Definition.Database, r.SavedAt, r.Owner }));
        // פרמטרים קבועים: כולם רואים ומסמנים, ורק מנהל משנה
        app.MapGet("/api/parameters", (SharedParameters shared) => shared.All);
        app.MapPut("/api/parameters", (List<ReportParameter> changed, HttpContext c, SharedParameters shared) => { DemandAdmin(c); return shared.Save(changed); });
        app.MapDelete("/api/parameters/{name}", (string name, HttpContext c, SharedParameters shared) => { DemandAdmin(c); return shared.Delete(name); });
        app.MapGet("/api/reports/{id:guid}", (Guid id, ReportStore store, CancellationToken ct) => store.GetAsync(id, ct));
        app.MapGet("/api/reports/{id:guid}/file", async (Guid id, ReportStore store, CancellationToken ct) =>
        {
            var saved = await store.GetAsync(id, ct);
            return Results.File(JsonSerializer.SerializeToUtf8Bytes(saved, Json.Options), "application/octet-stream", ReportStore.CleanName(saved.Definition.Name) + ReportStore.Extension);
        });
        app.MapPost("/api/reports/import", (JsonElement file, HttpContext c, ReportStore store, CancellationToken ct) => store.ImportAsync(file, ct, Me(c)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2_000_000));
        app.MapPost("/api/reports", (ReportDefinition report, HttpContext c, ReportStore store, CancellationToken ct) => store.SaveAsync(null, report, ct, Me(c)));
        app.MapPut("/api/reports/{id:guid}", (Guid id, ReportDefinition report, HttpContext c, ReportStore store, CancellationToken ct) => store.SaveAsync(id, report, ct, Me(c)));
        // הערכים האחרונים שהדוח רץ איתם, לכל משתמש לחוד
        app.MapGet("/api/values/{id:guid}", async (Guid id, string? database, HttpContext c, SqlServerDatabase db, CancellationToken ct) => await db.LastValuesAsync(database, id, By(c) ?? "", ct));
        app.MapPut("/api/values/{id:guid}", async (Guid id, string? database, Dictionary<string, string?> values, HttpContext c, SqlServerDatabase db, ReportStore store, CancellationToken ct) =>
            new { Saved = await db.SaveValuesAsync(database, id, (await store.GetAsync(id, ct)).Definition.Name, By(c) ?? "", values, ct) });
        app.MapPost("/api/values", async (ValuesTableRequest r, HttpContext c, SqlServerDatabase db, CancellationToken ct) => { DemandAdmin(c); await db.CreateValuesTableAsync(r.Database, ct); return Results.NoContent(); });
        app.MapDelete("/api/reports/{id:guid}", async (Guid id, HttpContext c, ReportStore store, CancellationToken ct) => { await store.DeleteAsync(id, ct, Me(c)); return Results.NoContent(); });

        // ---- לוחות מחוונים: כולם רואים, ורק מי שיצר או מנהל משנה ----
        app.MapGet("/api/dashboards", (HttpContext c, DashboardStore store) => store.All.Select(d => new { d.Id, d.Name, d.Owner, Tiles = d.Tiles.Count, CanEdit = DashboardStore.CanEdit(d, Me(c)) }));
        app.MapGet("/api/dashboards/{id:guid}", (Guid id, HttpContext c, DashboardStore store) => store.Get(id) is var d ? new { Dashboard = d, CanEdit = DashboardStore.CanEdit(d, Me(c)) } : null);
        app.MapPost("/api/dashboards", (Dashboard d, HttpContext c, DashboardStore store) => store.Save(d, Me(c)));
        app.MapDelete("/api/dashboards/{id:guid}", (Guid id, HttpContext c, DashboardStore store) => { store.Delete(id, Me(c)); return Results.NoContent(); });
        // כל האריחים של אותו דוח מחושבים מהרצה אחת
        app.MapPost("/api/dashboards/run", async (DashboardRunRequest r, HttpContext c, ReportRunner runner, ReportStore store, CancellationToken ct) =>
        {
            if (r.Tiles is not { Count: > 0 and <= DashboardStore.MaxTiles }) throw new ReportException("אין מה להציג.");
            var plan = DashboardPlan.Of((await store.GetAsync(r.Report, ct)).Definition, r.Database, r.Values, r.Tiles);
            var run = await runner.RunAsync(Me(c), plan.Report, plan.Values, runner.ScreenRows, null, false, ct);
            return new { Run = View(run, r.Tiles.Any(t => t.Show is TileKind.Table or TileKind.View) ? DashboardStore.TileRows : 0, By(c)), Tiles = plan.Results(run) };
        });

        // ---- תזמון ----
        app.MapGet("/api/schedules", async (HttpContext c, ScheduleStore store, Scheduler scheduler, Mailer mailer, ReportStore reports, CancellationToken ct) =>
        {
            var names = (await reports.ListAsync(ct)).ToDictionary(r => r.Id, r => r.Definition.Name);
            return new { scheduler.Enabled, CanMail = mailer.Enabled, Now = Local(DateTime.UtcNow), Items = store.For(Me(c)).OrderBy(e => e.State.Due ?? DateTime.MaxValue).ThenBy(e => e.Schedule.Name).Select(e => ScheduleView(e, scheduler, names.GetValueOrDefault(e.Schedule.ReportId))) };
        });
        app.MapPost("/api/schedules", async (Schedule s, HttpContext c, ScheduleStore store, Scheduler scheduler, Mailer mailer, CancellationToken ct) =>
        {
            if (s.Mail is not null && s.Enabled) mailer.Check(s.Mail);
            var report = await scheduler.PrepareAsync(s, ct); // תזמון עם טעות לא נשמר, במקום להיכשל בלילה
            return ScheduleView(store.Save(s with { Name = s.Name!.Trim() }, Me(c)), scheduler, report.Name);
        });
        app.MapDelete("/api/schedules/{id:guid}", (Guid id, HttpContext c, ScheduleStore store) => { store.Delete(id, Me(c)); return Results.NoContent(); });
        app.MapPost("/api/schedules/{id:guid}/run", (Guid id, HttpContext c, ScheduleStore store, Scheduler scheduler) => scheduler.Start(store.Get(id, Me(c)).Schedule.Id) ? Results.Accepted() : throw new ReportException("התזמון כבר רץ עכשיו."));
        app.MapGet("/api/schedules/{id:guid}/files/{name}", (Guid id, string name, HttpContext c, ScheduleStore store) => Results.File(store.PathOf(store.Get(id, Me(c)), name), "application/octet-stream", name));

        // ---- API חיצוני: הפעלת דוחות שמורים בלבד ----
        app.MapGet("/api/v1/databases", (SqlServerDatabase db) => db.Names);
        app.MapGet("/api/v1/reports", async (ReportStore store, CancellationToken ct) => (await store.ListAsync(ct)).Select(Describe));
        app.MapGet("/api/v1/reports/{id:guid}", async (Guid id, ReportStore store, CancellationToken ct) => Describe(await store.GetAsync(id, ct)));

        // ב-GET הפרמטרים מגיעים בכתובת. פרוצדורה רצה רק ב-POST, כדי שפתיחה של קישור לא תפעיל אותה.
        app.MapGet("/api/v1/reports/{id:guid}/run", async (Guid id, string? format, string? database, HttpRequest request, ReportStore store, ReportRunner runner, CancellationToken ct) =>
        {
            var saved = await store.GetAsync(id, ct);
            if (Combiner.HasProcedure(saved.Definition)) return Results.Json(new { error = "דוח שמריץ פרוצדורה מופעל רק ב-POST." }, statusCode: 405);
            return await RunSaved(saved, format, database, request.Query.Where(q => q.Key.ToLowerInvariant() is not ("format" or "database")).ToDictionary(q => q.Key, q => q.Value.Count > 1 ? JsonSerializer.Serialize(q.Value.ToArray()) : (string?)q.Value.ToString()), runner, ct);
        });
        app.MapPost("/api/v1/reports/{id:guid}/letters", async (Guid id, string? database, ApiRunRequest? body, ReportStore store, ReportRunner runner, LetterMaker maker, CancellationToken ct) =>
        {
            var saved = await store.GetAsync(id, ct);
            var report = Prepare(saved, database, body?.Values(), out var values); var settings = report.Letter ?? throw new ReportException("לדוח הזה לא הוגדרו מכתבים.");
            var file = await maker.CreateAsync((await runner.RunAsync(UserAccess.Full, report, values, runner.ExportRows, null, false, ct)).Raw, settings, false, ct);
            return Results.File(file.Content, file.ContentType, file.Name);
        });
        app.MapPost("/api/v1/reports/{id:guid}/run", async (Guid id, string? format, string? database, string? rows, ApiRunRequest? body, ReportStore store, ReportRunner runner, CancellationToken ct) =>
        {
            var saved = await store.GetAsync(id, ct);
            if (!"table".Equals(format, StringComparison.OrdinalIgnoreCase)) return await RunSaved(saved, format, database, body?.Values(), runner, ct);
            // table: הערכים כבר מעוצבים להצגה, ורק תחילת הדוח אלא אם ביקשו rows=all
            var limit = rows == "all" ? runner.ScreenRows : int.TryParse(rows, out var n) ? Math.Clamp(n, 1, runner.ScreenRows) : runner.PreviewRows;
            var report = Prepare(saved, database, body?.Values(), out var values);
            var runs = report.Combine?.Mode == CombineMode.Separate ? await runner.RunSeparateAsync(UserAccess.Full, report, values, limit, null, false, ct) : [(report.Name, await runner.RunAsync(UserAccess.Full, report, values, limit, null, false, ct))];
            return Results.Ok(new { saved.Id, saved.Definition.Name, Results = runs.Select(r => { var v = View(r.Run, limit, null); return new { r.Name, v.Truncated, v.Shortened, v.Warnings, v.Columns, v.Rows }; }) });
        });
        app.MapGet("/api/v1/reports/{id:guid}/choices/{parameter}", async (Guid id, string parameter, ReportStore store, ReportRunner runner, CancellationToken ct) => await runner.ChoicesAsync(UserAccess.Full, (await store.GetAsync(id, ct)).Definition, parameter, ct));
        // הערכים האחרונים של משתמש. מי שמחזיק במפתח אחראי לשלוח את השם הנכון.
        app.MapGet("/api/v1/reports/{id:guid}/values", async (Guid id, string user, ReportStore store, SqlServerDatabase db, CancellationToken ct) => await db.LastValuesAsync((await store.GetAsync(id, ct)).Definition.Database, id, user, ct));
        app.MapPut("/api/v1/reports/{id:guid}/values", async (Guid id, string user, Dictionary<string, string?> values, ReportStore store, SqlServerDatabase db, CancellationToken ct) => { var d = (await store.GetAsync(id, ct)).Definition; return new { Saved = await db.SaveValuesAsync(d.Database, id, d.Name, user, values, ct) }; });

        return app;

        static string? Local(DateTime? utc) => utc is { } t ? DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime().ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture) : null;
        static object ScheduleView(ScheduleEntry e, Scheduler scheduler, string? report) => new
        {
            e.Schedule, Report = report, Text = e.Schedule.When.Describe(), Running = scheduler.IsRunning(e.Schedule.Id), Next = Local(e.State.Due), Last = Local(e.State.LastAt), e.State.Error, e.State.Note, e.State.Rows, e.State.Sent, Files = e.State.Files ?? [],
        };

        static ReportDefinition Prepare(SavedReport saved, string? database, IReadOnlyDictionary<string, string?>? values, out IReadOnlyDictionary<string, string?>? checkedValues)
        {
            var known = Combiner.Parameters(saved.Definition).Select(p => p.Name).ToHashSet();
            // פרמטר עם שגיאת כתיב היה מתעלם מהסינון ומחזיר יותר מדי נתונים
            if (values?.Keys.FirstOrDefault(k => !known.Contains(k)) is { } unknown) throw new ReportException($"לדוח אין פרמטר בשם {unknown}.");
            checkedValues = values;
            // אותו דוח יכול לרוץ על מסד אחר מזה שנשמר בו
            var report = string.IsNullOrWhiteSpace(database) ? saved.Definition : saved.Definition with { Database = database };
            return report.Active();
        }

        static async Task<IResult> RunSaved(SavedReport saved, string? format, string? database, IReadOnlyDictionary<string, string?>? values, ReportRunner runner, CancellationToken ct)
        {
            var kind = (format ?? "json").ToLowerInvariant();
            if (kind is not ("json" or "rows" or "xml" or "csv" or "xlsx")) throw new ReportException("format יכול להיות json, rows, xml, csv או xlsx.");
            var report = Prepare(saved, database, values, out var checkedValues);
            var separate = report.Combine?.Mode == CombineMode.Separate;
            var runs = separate ? await runner.RunSeparateAsync(UserAccess.Full, report, checkedValues, runner.ExportRows, null, false, ct)
                : [(report.Name, await runner.RunAsync(UserAccess.Full, report, checkedValues, runner.ExportRows, null, false, ct))];
            // כותרות נכנסות לקובץ רק אם נקבעו בדוח, כדי לא לשנות קבצים שתוכנה אחרת כבר קוראת
            if (kind != "json") return ExportFile(runs, kind == "rows" ? "json" : kind, report.Name, new ExportOptions(SheetName: report.Name), report.Page is null ? null : ReportHeading.Of(report, runs.Min(r => r.Run.At), null));
            if (separate) return Results.Ok(new { saved.Id, saved.Definition.Name, Results = runs.Select(r => new { r.Name, r.Run.Layout.Truncated, r.Run.Warnings, r.Run.Outputs, Columns = Columns(r.Run), Rows = Rows(r.Run) }) });
            var run = runs[0].Run;
            return Results.Ok(new { saved.Id, saved.Definition.Name, report.Database, run.Layout.Truncated, run.Warnings, run.Outputs, Columns = Columns(run), Rows = Rows(run) });
            static object Columns(RunOutcome run) => run.Layout.Columns.Select(c => new { c.Header, c.Kind });
            static object Rows(RunOutcome run) => run.Layout.Rows.Select(r => new { r.Kind, r.Level, r.Text, r.Cells });
        }

        static object Describe(SavedReport r) => new
        {
            r.Id, r.Definition.Name, r.Definition.Database, r.SavedAt, Method = !Combiner.HasProcedure(r.Definition) ? "GET, POST" : "POST", Letters = r.Definition.Letter is not null,
            Parameters = Combiner.Parameters(r.Definition).Select(p => new { p.Name, p.Label, p.Category, p.Hint, p.Kind, p.Default, p.Required, p.Min, p.Max, p.MaxLength, p.Multiple, p.RangeStart, p.Choice?.Options, Value = DefaultOf(p), HasChoices = p.Choice is { Options.Count: > 0 } or { Table: not null } or { Sql: not null } }),
        };

        // ברירת מחדל יחסית, כמו "תחילת החודש", כתאריך של היום
        static string? DefaultOf(ReportParameter p) { try { return ParameterResolver.Resolve(new ReportDefinition(null, [], Parameters: [p with { Required = false, RangeStart = null }]), null)[p.Name]; } catch (ReportException) { return p.Default; } }

        static ReportView View(RunOutcome run, int limit, string? by)
        {
            var rows = run.Layout.Rows;
            return new ReportView
            {
                At = run.At.ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture), By = by, RunId = run.RunId, Sql = run.Sql, Warnings = run.Warnings, Outputs = run.Outputs, Truncated = run.Layout.Truncated,
                // בפרוצדורה כל התוצאה נשמרת, והתצוגה מקבלת רק את תחילתה
                Shortened = rows.Count > limit * 2 ? rows.Count : 0,
                SourceColumns = run.SourceColumns.Select(c => new { c.Header, c.Kind, c.Format }),
                Gauges = run.Gauges, Look = run.Look, Sets = run.Sets, Values = run.Values, Kinds = run.Raw.Columns.Select(c => c.Kind), // הסוג של שדה JavaScript ידוע רק אחרי ההרצה
                // Field: המקום ברשימת השדות, כדי שאפשר יהיה לגרור כותרת של עמודה
                Columns = run.Layout.Columns.Select(c => new { c.Header, c.Kind, c.Format.Align, c.Format.Width, Field = run.Raw.Columns.TakeWhile(x => !ReferenceEquals(x, c)).Count() }),
                Rows = rows.Take(limit * 2).Select(r => new { r.Kind, r.Level, r.Text, r.PageBreakAfter, r.Styles, Cells = r.Cells.Select((c, i) => ValueFormatter.Format(c, run.Layout.Columns[i])) }),
            };
        }

        static char Separator(string? s) => s switch { null or "," => ',', ";" => ';', "tab" => '\t', _ => throw new ReportException("המפריד לא מוכר.") };

        static IResult ExportFile(IReadOnlyList<(string? Name, RunOutcome Run)> runs, string format, string? name, ExportOptions options, ReportHeading? heading)
        {
            var file = ExportFiles.Create(runs, format, name, options, heading);
            return Results.File(file.Content, file.ContentType, file.Name);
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

public sealed class ForbiddenException() : Exception("רק מנהל יכול לעשות את זה.");
public sealed record LoginRequest(string? Name, string? Password);
public sealed record RowCheckRequest(RowRule Rule, string? User, string? Database = null);
public sealed record ScriptCheckRequest(string Kind, string? Code);
public sealed record CalcRequest(string? Database, CalcTable? Calc, IReadOnlyList<ReportParameter>? Parameters = null, IReadOnlyList<Cte>? Ctes = null);
public sealed record CteRequest(ReportDefinition? Report, string? Name);
public sealed record FormulaRequest(string? Database, string? Formula, IReadOnlyList<Cte>? Ctes = null);
public sealed record ChoicesRequest(ReportDefinition Report, string Parameter);
public sealed record RunRequest(ReportDefinition Report, Dictionary<string, string?>? Values = null, string? RunId = null, bool CachedOnly = false, bool ForPrint = false, int? Rows = null, string? BatchId = null);
public sealed record DashboardRunRequest(Guid Report, IReadOnlyList<DashboardTile> Tiles, string? Database = null, Dictionary<string, string?>? Values = null);
public sealed record ExportRequest(ReportDefinition Report, string Format, Dictionary<string, string?>? Values = null, string? RunId = null,
    string? FileName = null, bool Headers = true, bool Totals = true, bool PreviewOnly = false, string? Separator = null, int? Rows = null, IReadOnlyList<string?>? RunIds = null, bool Heading = true, bool Charts = true);
public sealed record BuildTemplateRequest(string? Name, LetterDraft Draft);
public sealed record LettersRequest(ReportDefinition Report, Dictionary<string, string?>? Values = null, string? RunId = null, bool FirstOnly = false);

/// <summary>ערך יכול להיות טקסט, מספר, או מערך כשמותר לבחור כמה ערכים.</summary>
/// <summary>תוצאה כמו שהיא מוצגת: כל ערך כבר טקסט בתבנית שלו.</summary>
public sealed class ReportView
{
    public required string At { get; init; } public string? By { get; init; } public required string RunId { get; init; } public string? Sql { get; init; }
    public required object Warnings { get; init; } public required object Outputs { get; init; } public bool Truncated { get; init; } public int Shortened { get; init; }
    public required object SourceColumns { get; init; } public required object Gauges { get; init; } public object? Look { get; init; } public object? Sets { get; init; } public object? Values { get; init; } public required object Kinds { get; init; }
    public required object Columns { get; init; } public required object Rows { get; init; }
}
public sealed record ValuesTableRequest(string? Database);
public sealed record ApiRunRequest(Dictionary<string, JsonElement>? Parameters = null)
{
    public Dictionary<string, string?>? Values() => Parameters?.ToDictionary(p => p.Key, p => p.Value.ValueKind switch { JsonValueKind.Null => null, JsonValueKind.String => p.Value.GetString(), _ => p.Value.GetRawText() });
}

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
