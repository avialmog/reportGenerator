// בדיקות בלי ספריית בדיקות:  dotnet run --project tests/ReportGenerator.Tests
// אם REPORT_TEST_CONNECTION מוגדר, רצות גם בדיקות מול SQL Server אמיתי. הן יוצרות מסד בשם ReportDemo.
using System.Data.Common;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using ReportGenerator.Core;
using ReportGenerator.Core.Letters;
using ReportGenerator.Web;

var failed = 0; var passed = 0;
async Task Test(string name, Func<Task> body)
{
    try { await body(); passed++; }
    catch (Exception e) { failed++; Console.WriteLine($"נכשל: {name}\n   {e.GetType().Name}: {e.Message}"); }
}
Task Sync(string name, Action body) => Test(name, () => { body(); return Task.CompletedTask; });
static void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"צפוי <{expected}>, התקבל <{actual}>"); }
static void Contains(string part, string text) { if (!text.Contains(part)) throw new Exception($"חסר <{part}> בתוך:\n{text}"); }
static void Throws(string part, Action body) { try { body(); } catch (ReportException e) { Contains(part, e.Message); return; } throw new Exception("לא נזרקה שגיאה"); }

static Column Col(string name, string type, bool key = false) => new(name, type, SqlTypes.KindOf(type)!.Value, key);
static ForeignKey Key(string name, string child, string parent, string left, string right) => new(name, "dbo." + child, "dbo." + parent, [new(left, right)]);
static ReportField F(string table, string column, Aggregate a = Aggregate.None, FieldFormat? format = null) => new("dbo." + table, column, null, a, format);

var schema = new DatabaseSchema(
[
    new("dbo", "Customers", false, [Col("CustomerId", "int", true), Col("Name", "nvarchar"), Col("City", "nvarchar")]),
    new("dbo", "Employees", false, [Col("EmployeeId", "int", true), Col("FullName", "nvarchar")]),
    new("dbo", "Categories", false, [Col("CategoryId", "int", true), Col("CategoryName", "nvarchar")]),
    new("dbo", "Products", false, [Col("ProductId", "int", true), Col("CategoryId", "int"), Col("Odd]Name", "nvarchar")]),
    new("dbo", "Orders", false, [Col("OrderId", "int", true), Col("OrderDate", "datetime2"), Col("CustomerId", "int"), Col("CreatedBy", "int"), Col("ApprovedBy", "int")]),
    new("dbo", "OrderLines", false, [Col("OrderId", "int", true), Col("LineNumber", "int", true), Col("ProductId", "int"), Col("LineTotal", "decimal")]),
    new("dbo", "Payments", false, [Col("PaymentId", "int", true), Col("OrderId", "int"), Col("Amount", "decimal")]),
    new("dbo", "CityRegions", false, [Col("CityName", "nvarchar", true), Col("Region", "nvarchar")]),
],
[
    Key("FK_Products_Categories", "Products", "Categories", "CategoryId", "CategoryId"), Key("FK_Orders_Customers", "Orders", "Customers", "CustomerId", "CustomerId"),
    Key("FK_Orders_CreatedBy", "Orders", "Employees", "CreatedBy", "EmployeeId"), Key("FK_Orders_ApprovedBy", "Orders", "Employees", "ApprovedBy", "EmployeeId"),
    Key("FK_OrderLines_Orders", "OrderLines", "Orders", "OrderId", "OrderId"), Key("FK_OrderLines_Products", "OrderLines", "Products", "ProductId", "ProductId"),
    Key("FK_Payments_Orders", "Payments", "Orders", "OrderId", "OrderId"),
]);
ReportQuery Build(ReportDefinition r) => SqlBuilder.Build(schema, r, JoinPlanner.Plan(schema, r), 100);

OutputColumn Out(string h, FieldKind k, FieldFormat? f = null) => new(h, k, f ?? new FieldFormat());

// ---- שילוב שאילתות ----
await Sync("UNION בתוך SQL Server", () =>
{
    var shared = new Dictionary<string, object>();
    PartQuery Part(string name, ReportDefinition r) { var q = SqlBuilder.BuildPart(schema, r, JoinPlanner.Plan(schema, r), shared); return new(name, q.Sql, q.Columns.Select((_, i) => $"c{i}").ToList(), q.Columns.Index().Where(c => !c.Item.Format.Hidden).ToList()); }
    var a = Part("א'ב", new(null, [F("Customers", "CustomerId", Aggregate.None, new(Hidden: true)), F("Customers", "Name")], Filters: [new("dbo.Customers", "City", FilterOperator.Equal, "חיפה")], Sorts: [new(1)]));
    var b = Part("עובדים", new(null, [F("Employees", "FullName")], Filters: [new("dbo.Employees", "FullName", FilterOperator.NotEqual, "x")]));
    Equal("@limit,@p0,@p1", string.Join(",", shared.Keys)); Contains("@p1", b.Sql);
    var sql = Combiner.Sql(new(CombineMode.Union, [], true), [a, b]);
    Contains("SELECT N'א''ב' AS [c0], x.[c1] AS [c1]", sql); Contains("AS x ([c0], [c1])\nUNION\nSELECT", sql); Equal(false, sql.Contains("ORDER BY")); Equal(false, sql.Contains("TOP"));
    Equal(false, Combiner.Sql(new(CombineMode.Except, [], true), [a, b]).Contains("N'א"));
});
await Sync("איחוד בזיכרון", () =>
{
    ReportResult R(params object?[][] rows) => new([Out("עיר", FieldKind.Text), Out("n", FieldKind.Integer), Out("סמוי", FieldKind.Text, new(Hidden: true))], rows.Select(r => (object?[])[.. r, Guid.NewGuid()]).ToList(), false);
    var a = R(["חיפה", 1], ["Aa ", 2], ["Aa", 2], [null, 3L]); var b = R(["aA", 2m], [null, 3]);
    int Count(CombineMode m, bool source = false) => Combiner.InMemory(new(m, [], source), [("א", a), ("ב", b)]).Rows.Count;
    Equal(6, Count(CombineMode.UnionAll)); Equal(3, Count(CombineMode.Union)); Equal(2, Count(CombineMode.Intersect)); Equal(1, Count(CombineMode.Except)); Equal(5, Count(CombineMode.Union, true));
    var all = Combiner.InMemory(new(CombineMode.UnionAll, [], true), [("א", a), ("ב", b)]); Equal("מקור,עיר,n", string.Join(",", all.Columns.Select(c => c.Header))); Equal("ב", (string)all.Rows[^1][0]!);
    Throws("אותו מספר שדות", () => Combiner.InMemory(new(CombineMode.Union, []), [("א", a), ("ב", new([Out("x", FieldKind.Text)], [], false))]));
    Throws("לא מאותו סוג", () => Combiner.InMemory(new(CombineMode.Union, []), [("א", a), ("ב", new([Out("x", FieldKind.Date), Out("y", FieldKind.Integer)], [], false))]));
    Throws("יותר מדי", () => Combiner.InMemory(new(CombineMode.Union, []), [("א", a with { Truncated = true }), ("ב", b)]));
});
await Sync("אילו שאילתות אפשר לשלב, ופרמטרים משותפים", () =>
{
    Equal(true, SqlGuard.CanNest("SELECT a, ROW_NUMBER() OVER (ORDER BY b) FROM t WITH (NOLOCK) -- ORDER BY"));
    foreach (var bad in new[] { "SELECT a FROM t ORDER BY a", "WITH x AS (SELECT 1 a) SELECT a FROM x", "SELECT a FROM t FOR XML PATH", "SELECT 1;", "SELECT 1 OPTION (RECOMPILE)" }) Equal(false, SqlGuard.CanNest(bad));
    var part = new ReportDefinition(null, [F("Orders", "OrderId")], Parameters: [new("Day", Kind: FieldKind.Date)]);
    var r = new ReportDefinition("x", [], Parameters: [new("day", "יום", FieldKind.Date, Required: true)], Combine: new(CombineMode.UnionAll, [new("א", part), new("ב", part with { Parameters = [new("other")] })]));
    Equal("day,other", string.Join(",", Combiner.Parameters(r).Select(p => p.Name))); Equal(true, Combiner.Parts(r)[0].Report.Parameters![0].Required); Equal(false, Combiner.HasProcedure(r));
    Throws("בעצמו שילוב", () => Combiner.Parts(r with { Combine = r.Combine! with { Parts = [new("א", r), new("ב", r)] } })); Throws("לפחות שתי", () => Combiner.Parts(r with { Combine = r.Combine! with { Parts = [new("א", part)] } }));
});
await Sync("כותרות וכמה גיליונות ב-Excel", () =>
{
    var report = new ReportDefinition("מכירות", [], Page: new(Subtitle: "רבעון 4", Footer: "סודי & פנימי"));
    var h = ReportHeading.Of(report, new DateTime(2026, 12, 30, 9, 5, 0), "דנה"); Equal("מכירות", h.Title); Equal("הופק בתאריך 30/12/2026 09:05 על ידי דנה", h.Produced); Equal(null, ReportHeading.Of(report with { Page = new(Date: false) }, DateTime.Now, null).Produced);
    var layout = new ReportLayout([Out("א", FieldKind.Integer)], [new(RowKind.Detail, 0, [7])], false); var m = new MemoryStream();
    XlsxExporter.Write(m, [("דוח", layout), ("דוח", layout), (new string('x', 40), layout)], new(), h);
    using var zip = new ZipArchive(m); string Read(string n) { using var r = new StreamReader(zip.GetEntry(n)!.Open()); var t = r.ReadToEnd(); XDocument.Parse(t); return t; }
    var book = Read("xl/workbook.xml"); Contains("name=\"דוח (2)\" sheetId=\"2\"", book); Contains("רבעון 4 - דוח", Read("xl/worksheets/sheet1.xml"));
    var sheet = Read("xl/worksheets/sheet3.xml"); Contains("&amp;C&amp;P / &amp;N&amp;R סודי &amp;&amp; פנימי", sheet); Contains("ySplit=\"5\" topLeftCell=\"A6\"", sheet); Contains("sheet3.xml", Read("[Content_Types].xml")); Contains("rId3", Read("xl/_rels/workbook.xml.rels"));
});

await Test("התקדמות של בקשה", async () =>
{
    var id = Guid.NewGuid().ToString(); var c = new Microsoft.AspNetCore.Http.DefaultHttpContext(); c.Request.Headers["X-Progress-Id"] = id;
    await RunProgress.Track(c, async () => { await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(RunProgress.Row))); RunProgress.Stage("letters", 5); RunProgress.Step(); Equal("{ Stage = letters, Rows = 3, Done = 1, Total = 5 }", RunProgress.Find(id)!.View.ToString()!); });
    Equal(null, RunProgress.Find(id)); RunProgress.Row();
});

await Test("רצות רק פרוצדורות שלא משנות נתונים", async () =>
{
    static string? Reason(string body, string head = "@x int = 1") => ProcedureGuard.Read($"-- UPDATE t\nCREATE OR ALTER PROC dbo.p {head} AS\n{body}").Reason;
    foreach (var ok in new[]
    {
        "SELECT 'DELETE FROM t', [update] FROM t -- DROP TABLE t", "BEGIN SET NOCOUNT ON; SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; SELECT 1 END",
        "CREATE TABLE #a (Id int); INSERT INTO #a SELECT Id FROM t; INSERT #a VALUES (1); CREATE CLUSTERED INDEX ix ON #a (Id); ALTER TABLE #a DROP COLUMN Id; TRUNCATE TABLE #a; DROP TABLE IF EXISTS #a, #b",
        "DECLARE @t TABLE (a int); INSERT TOP (5) INTO @t SELECT 1; UPDATE @t SET a = 2; DELETE FROM @t; SELECT * INTO #z FROM t",
        "UPDATE x SET a = (SELECT MAX(b) FROM t WHERE t.i = x.i) FROM t2 AS y JOIN #a AS x ON x.i = y.i WHERE x.i > 1", "DELETE x FROM #a x JOIN t ON t.i = x.i",
        // משתני טבלה: כל צורות הכתיבה
        "DECLARE @t AS TABLE (Id int PRIMARY KEY, n int DEFAULT 0, INDEX ix (n)); INSERT @t (Id) VALUES (1); INSERT INTO @t (Id) EXEC dbo.other @x; SELECT * FROM @t", "UPDATE a SET n = 1 FROM @t a JOIN dbo.Orders o ON o.OrderId = a.Id", "UPDATE a SET a.n = o.n FROM dbo.Orders o JOIN @t AS a ON o.i = a.Id",
        "DELETE a FROM @t AS a WHERE EXISTS (SELECT 1 FROM dbo.Orders)", "DELETE TOP (3) @t WHERE Id = 1", "DELETE @t OUTPUT deleted.Id INTO @u", "MERGE INTO @t AS t USING dbo.Orders AS o ON t.Id = o.OrderId WHEN MATCHED THEN UPDATE SET n = 1 WHEN NOT MATCHED THEN INSERT (Id) VALUES (1) WHEN NOT MATCHED BY SOURCE THEN DELETE;",
        "SELECT * FROM a INNER MERGE JOIN b ON a.i = b.i", "DECLARE c CURSOR FOR SELECT a FROM t; OPEN c; FETCH NEXT FROM c INTO @x; CLOSE c",
    }) Equal(null, Reason(ok));
    foreach (var (bad, why) in new[]
    {
        ("UPDATE dbo.Orders SET a = 1", "UPDATE dbo.Orders"), ("UPDATE x SET a = 1 FROM dbo.Orders AS x JOIN #a ON 1 = 1", "UPDATE x"), ("UPDATE x SET a = 1 SELECT * FROM #a x", "UPDATE x"), ("UPDATE x SET a = 1; SELECT * FROM #a x", "UPDATE x"),
        ("UPDATE x SET a = 1 WHERE i IN (1) SELECT * FROM #a x", "UPDATE x"), ("UPDATE dbo.x SET a = 1 FROM #a x", "dbo.x"), ("DELETE TOP (1) FROM [dbo].[Or ders]", "DELETE dbo.Or ders"), ("INSERT Orders VALUES (1)", "INSERT Orders"), ("INSERT INTO ##g VALUES (1)", "##g"),
        ("SELECT * INTO dbo.New FROM t", "INTO dbo.New"), ("INSERT #a OUTPUT inserted.i INTO dbo.Log SELECT 1", "INTO dbo.Log"), ("MERGE dbo.t USING #a ON 1 = 1 WHEN MATCHED THEN DELETE;", "MERGE dbo.t"), ("TRUNCATE TABLE t", "TRUNCATE t"), ("DROP TABLE #a, t", "DROP t"),
        ("CREATE TABLE t (a int)", "CREATE t"), ("CREATE INDEX i ON t (a)", "CREATE"), ("ALTER TABLE t ADD b int", "ALTER t"), ("EXEC('DELETE t')", "דינמי"), ("EXEC sp_executesql N'x'", "דינמי"), ("EXEC sys.sp_executesql N'x'", "דינמי"), ("EXEC @p", "דינמי"), ("EXEC other.dbo.p", "מסד או בשרת אחר"), ("EXEC other..p", "מסד או בשרת אחר"),
        ("DECLARE @t TABLE (i int); INSERT @t SELECT 1; INSERT dbo.Orders SELECT i FROM @t", "INSERT dbo.Orders"), ("UPDATE o SET a = 1 FROM dbo.Orders o JOIN @t t ON t.i = o.i", "UPDATE o"), ("DELETE FROM dbo.Orders OUTPUT deleted.i INTO @t", "DELETE dbo.Orders"), ("MERGE dbo.Orders AS o USING @t AS t ON 1 = 1 WHEN MATCHED THEN DELETE;", "MERGE dbo.Orders"),
        ("BEGIN TRAN; SELECT 1; COMMIT", "טרנזקציה"), ("ROLLBACK", "אי אפשר לנתח"), ("SELECT NEXT VALUE FOR s", "מונה"), ("sp_rename 'a', 'b'", "אי אפשר לנתח"), ("SELECT * FROM OPENROWSET(BULK 'x', SINGLE_CLOB) x", "OPENROWSET"), ("EXECUTE AS LOGIN = 'sa'; SELECT 1", "EXECUTE AS"), ("SELECT 'x", "לנתח"),
    }) Contains(why, Reason(bad) ?? "(מותר)");
    Contains("UPDATE t", Reason("UPDATE t SET a = 1", "(@x AS int, @y int) WITH EXECUTE AS OWNER") ?? "(מותר)"); Equal(null, Reason("SELECT 1", "(@x AS int) WITH RECOMPILE, EXECUTE AS OWNER"));

    var code = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
    {
        ["r.a"] = "CREATE PROC r.a AS EXEC @rc = B; EXEC [dbo].[c] 1", ["r.b"] = "CREATE PROC r.b AS EXEC a; SELECT 1", ["dbo.c"] = "CREATE PROC dbo.c AS SELECT 1", ["dbo.b"] = "CREATE PROC dbo.b AS DELETE t",
        ["dbo.d"] = "CREATE PROC dbo.d AS EXEC b", ["dbo.e"] = "CREATE PROC dbo.e AS EXEC xp_cmdshell 'x'", ["dbo.f"] = null,
    };
    Task<string?> Check(string s, string n) => ProcedureGuard.CheckAsync(s, n, (x, y) => Task.FromResult((code.TryGetValue($"{x}.{y}", out var c), c)));
    Equal(null, await Check("r", "a")); Contains("dbo.b", await Check("dbo", "d") ?? ""); Contains("xp_cmdshell", await Check("dbo", "e") ?? ""); Contains("VIEW DEFINITION", await Check("dbo", "f") ?? "");
    Throws("חסומה", () => new DatabaseSchema([], [], [new("dbo", "x", [], "סיבה")]).GetProcedure("dbo.x"));
});

// ---- הרשאות רוחב ----
await Sync("סינון שורות לפי עובד", () =>
{
    var rule = new RowRule("dbo.Employees.EmployeeId", ["dbo.Employees.EmployeeId", "dbo.orders.createdby"], "SELECT 1");
    var f = RowFilters.Of(schema, rule); Equal("dbo.Employees,dbo.Orders", string.Join(",", f.Direct)); Equal("dbo.OrderLines,dbo.Payments", string.Join(",", f.Inherited)); Equal(true, f.Open.Contains("dbo.Customers"));
    const string list = "IN (SELECT v FROM OPENJSON(@rows) WITH (v bigint '$'))";
    // הטבלה Orders מוסתרת, והסינון דרכה ממשיך לפעול
    var limited = schema.Only(t => t.Id != "dbo.Orders", (_, _) => true).WithRows(f, "[1,2]");
    var lines = new ReportDefinition(null, [F("OrderLines", "LineTotal", Aggregate.Sum)], Filters: [new("dbo.OrderLines", "LineNumber", FilterOperator.Greater, "0")]);
    var q = SqlBuilder.Build(limited, lines, JoinPlanner.Plan(limited, lines), 10);
    Contains($"FROM (SELECT r0.* FROM [dbo].[OrderLines] AS r0 WHERE EXISTS (SELECT 1 FROM [dbo].[Orders] AS r1 WHERE r1.[OrderId] = r0.[OrderId] AND r1.[CreatedBy] {list})) AS t0", q.Sql);
    Equal("@limit,@p1,@rows", string.Join(",", q.Parameters.Keys.Order())); Equal("[1,2]", (string)q.Parameters["@rows"]);
    var full = schema.WithRows(f, "[]"); var joined = new ReportDefinition(null, [F("Customers", "Name"), F("Orders", "OrderId")]);
    foreach (var sql in new[] { SqlBuilder.Build(full, joined, JoinPlanner.Plan(full, joined), 1).Sql, SqlBuilder.BuildCount(full, joined, JoinPlanner.Plan(full, joined)).Sql, SqlBuilder.BuildEditable(full, joined, JoinPlanner.Plan(full, joined)).Sql, SqlBuilder.BuildPart(full, joined, JoinPlanner.Plan(full, joined), []).Sql }) Contains($"(SELECT r0.* FROM [dbo].[Orders] AS r0 WHERE r0.[CreatedBy] {list}) AS t", sql);
    Contains(" AND r0.[ApprovedBy] IN", RowFilters.Of(schema, rule with { Columns = [.. rule.Columns, "dbo.Orders.ApprovedBy"] }).Conditions["dbo.Orders"]);
    Throws("לא קיים במסד", () => RowFilters.Of(schema, rule with { Columns = ["dbo.Orders.Gone"] })); Equal(0, RowFilters.Of(schema, rule with { Columns = ["hr.Other.X"] }).Conditions.Count);
    var user = new UserAccess("דנה", false, new Profile("p", Procedures: ["dbo.x"], AllowSql: true), rule); Equal(false, user.AllowSql); Equal(true, (user with { Rows = null }).AllowSql);
    var withProcedure = new DatabaseSchema([], [], [new("dbo", "x", [])]); Equal(0, user.Filter(withProcedure, new Dictionary<string, string>()).Procedures.Count); Equal(1, (user with { Rows = null }).Filter(withProcedure, new Dictionary<string, string>()).Procedures.Count);
});

await Sync("JSON ו-XML", () =>
{
    var r = new ReportResult([Out("שם לקוח", FieldKind.Text), Out("סכום", FieldKind.Decimal), Out("סכום", FieldKind.Date), Out("1<x>", FieldKind.Boolean), Out("סמוי", FieldKind.Text, new(Hidden: true))],
        [["א \"ב\" <&>\u0001", 12.5m, new DateTime(2026, 12, 30), true, "x"], [null, null, new DateTime(2026, 12, 30, 8, 5, 0), false, "x"]], false);
    string Write(Action<Stream> w) { var m = new MemoryStream(); w(m); return Encoding.UTF8.GetString(m.ToArray()); }
    var json = JsonDocument.Parse(Write(m => DataExporter.Json(m, [("a", r)]))).RootElement; Equal(2, json.GetArrayLength()); Equal(12.5m, json[0].GetProperty("סכום").GetDecimal()); Equal("2026-12-30", json[0].GetProperty("סכום (2)").GetString()); Equal("2026-12-30T08:05:00", json[1].GetProperty("סכום (2)").GetString()); Equal(JsonValueKind.Null, json[1].GetProperty("שם לקוח").ValueKind); Equal(false, json[0].TryGetProperty("סמוי", out _));
    Equal(2, JsonDocument.Parse(Write(m => DataExporter.Json(m, [("a", r), ("a", r)]))).RootElement.GetProperty("a (2)").GetArrayLength());
    var xml = XDocument.Parse(Write(m => DataExporter.Xml(m, "דוח", [("a", r)]))).Root!; Equal("דוח", xml.Attribute("name")!.Value); Equal("א \"ב\" <&>", xml.Element("row")!.Element("שם_לקוח")!.Value); Equal("2026-12-30", xml.Element("row")!.Element("סכום_2")!.Value); Equal("true", xml.Element("row")!.Elements().Last().Value); Equal(false, xml.Elements("row").Last().Elements("שם_לקוח").Any());
    Equal("a,b", string.Join(",", XDocument.Parse(Write(m => DataExporter.Xml(m, null, [("a", r), ("b", r)]))).Root!.Elements("query").Select(q => q.Attribute("name")!.Value)));
});
await Test("שליחת מייל", async () =>
{
    // שרת SMTP קטן שרק קולט הודעה אחת
    using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); listener.Start(); var received = new StringBuilder();
    var server = Task.Run(async () =>
    {
        using var c = await listener.AcceptTcpClientAsync(); using var s = c.GetStream(); using var r = new StreamReader(s); using var w = new StreamWriter(s) { AutoFlush = true, NewLine = "\r\n" };
        await w.WriteLineAsync("220 test"); var data = false;
        while (await r.ReadLineAsync() is { } line)
        {
            received.AppendLine(line);
            if (data) { if (line == ".") { data = false; await w.WriteLineAsync("250 ok"); } continue; }
            if (line == "DATA") data = true; await w.WriteLineAsync(line == "DATA" ? "354 go" : line == "QUIT" ? "221 bye" : "250 ok"); if (line == "QUIT") break;
        }
    });
    var settings = new Dictionary<string, string?> { ["Smtp:Host"] = "127.0.0.1", ["Smtp:Port"] = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port.ToString(), ["Smtp:Ssl"] = "false", ["Smtp:From"] = "reports@example.com", ["Smtp:AllowedDomains:0"] = "example.com" };
    var mailer = new Mailer(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
    Equal(true, await mailer.SendAsync(new(["a@example.com", "b@example.com"], "נושא\r\nBcc: x@evil.com"), "דוח", "גוף ההודעה", "דוח.xlsx", new([1, 2, 3], "x", "application/octet-stream"), default)); await server.WaitAsync(TimeSpan.FromSeconds(10));
    var text = received.ToString(); Contains("RCPT TO:<a@example.com>", text); Contains("RCPT TO:<b@example.com>", text); Contains("AQID", text); Equal(false, text.Contains("\nBcc:")); Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes("גוף ההודעה")), text);
    Throws("לא תקינה", () => mailer.Check(new(["a@example.com, b@example.com"]))); Throws("לא תקינה", () => mailer.Check(new(["x"]))); Throws("רק לכתובות של", () => mailer.Check(new(["a@evil.com"]))); Throws("לפחות כתובת", () => mailer.Check(new([])));
    Throws("לא הוגדרה", () => new Mailer(new ConfigurationBuilder().Build()).Check(new(["a@example.com"])));
});

// ---- תזמון ----
await Sync("מתי הריצה הבאה", () =>
{
    var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Jerusalem");
    string Next(ScheduleTime s, string after) => TimeZoneInfo.ConvertTimeFromUtc(s.Next(TimeZoneInfo.ConvertTimeToUtc(DateTime.Parse(after), zone), zone), zone).ToString("yyyy-MM-dd HH:mm");
    var daily = new ScheduleTime(Frequency.Daily, "08:00"); Equal("2026-12-30 08:00", Next(daily, "2026-12-30 07:59")); Equal("2026-12-31 08:00", Next(daily, "2026-12-30 08:00"));
    var weekly = new ScheduleTime(Frequency.Weekly, "06:30", [0, 4]); Equal("2026-12-31 06:30", Next(weekly, "2026-12-30 10:00")); Equal("2027-01-03 06:30", Next(weekly, "2026-12-31 06:30")); Equal("בימים ראשון, חמישי, בשעה 06:30", weekly.Describe());
    var monthly = new ScheduleTime(Frequency.Monthly, "23:00", Day: 31); Equal("2027-02-28 23:00", Next(monthly, "2027-01-31 23:00")); Equal("2028-02-29 23:00", Next(monthly, "2028-02-01 00:00"));
    var hourly = new ScheduleTime(Frequency.Hourly, "08:00", Every: 5); Equal("2026-12-30 13:00", Next(hourly, "2026-12-30 08:00")); Equal("2026-12-31 08:00", Next(hourly, "2026-12-30 23:30"));
    // 26/03/2027: בשעה 02:00 עוברים לשעון קיץ
    Equal("2027-03-26 03:30", Next(new(Frequency.Daily, "02:30"), "2027-03-26 00:00")); Equal("2027-03-27 02:30", Next(new(Frequency.Daily, "02:30"), "2027-03-26 03:30"));
    Throws("שעה", () => new ScheduleTime(Frequency.Daily, "25:00").Validate()); Throws("לפחות יום", () => new ScheduleTime(Frequency.Weekly, "08:00", []).Validate()); Throws("בין 1 ל-31", () => new ScheduleTime(Frequency.Monthly, "08:00", Day: 0).Validate()); Throws("בין 1 ל-23", () => new ScheduleTime(Frequency.Hourly, "08:00", Every: 0).Validate());
});
await Sync("שמירת תזמונים, הרשאות וקבצים ישנים", () =>
{
    var folder = Directory.CreateTempSubdirectory().FullName; var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Schedules:File"] = Path.Combine(folder, "s.json"), ["Schedules:Output"] = Path.Combine(folder, "out") }).Build();
    var store = new ScheduleStore(settings, new FakeEnvironment()); UserAccess dana = new("דנה", false, null), avi = new("אבי", false, null);
    var saved = store.Save(new(Guid.Empty, "מכירות", Guid.NewGuid(), new(Frequency.Daily, "08:00"), Keep: 2, Owner: "אבי"), dana); var id = saved.Schedule.Id;
    Equal("דנה", saved.Schedule.Owner); Equal(true, saved.State.Due > DateTime.UtcNow); Equal(0, store.For(avi).Count); Equal(1, store.For(UserAccess.Full).Count);
    foreach (var act in new Action[] { () => store.Delete(id, avi), () => store.Save(saved.Schedule, avi), () => store.Get(id, avi) }) try { act(); throw new Exception("לא נחסם"); } catch (KeyNotFoundException) { }
    Equal("דנה", store.Save(saved.Schedule with { Owner = "x" }, UserAccess.Full).Schedule.Owner);
    var mine = Path.Combine(store.FolderOf(saved.Schedule), "שלי.txt"); File.WriteAllText(mine, "x");
    for (var i = 0; i < 4; i++) store.AddFile(store.Get(id, dana), new([1], "a.xlsx", ""), new DateTime(2026, 12, 30, 8, 0, 0));
    Equal(2, store.Get(id, dana).State.Files!.Count); Equal(true, File.Exists(mine)); Equal(3, Directory.GetFiles(store.FolderOf(saved.Schedule)).Length); Equal(true, File.Exists(store.PathOf(store.Get(id, dana), store.Get(id, dana).State.Files![0])));
    foreach (var bad in new[] { "שלי.txt", "../../s.json" }) try { store.PathOf(store.Get(id, dana), bad); throw new Exception("לא נחסם"); } catch (KeyNotFoundException) { }
    Equal(2, new ScheduleStore(settings, new FakeEnvironment()).Get(id, dana).State.Files!.Count);
    Equal(null, store.Save(saved.Schedule with { Enabled = false }, dana).State.Due); store.Delete(id, dana); Equal(0, store.All.Count); Directory.Delete(folder, true);
});

// ---- קישורים ----
await Sync("טבלאות ביניים מתווספות לבד", () =>
{
    var p = JoinPlanner.Plan(schema, new(null, [F("Customers", "Name"), F("Categories", "CategoryName")]));
    Equal("dbo.Orders,dbo.OrderLines,dbo.Products,dbo.Categories", string.Join(",", p.Steps.Select(s => s.Right)));
    Equal(3, p.Steps.Count(s => s.AddedAutomatically));
});
await Sync("כשיש כמה מפתחות בין טבלאות אפשר לבחור", () =>
{
    var r = new ReportDefinition(null, [F("Orders", "OrderId"), F("Employees", "FullName")]);
    Equal(2, JoinPlanner.Plan(schema, r).Steps[0].Options.Count);
    Contains("t0.[CreatedBy] = t1.[EmployeeId]", Build(r with { Links = [new("dbo.Employees", "dbo.Orders", "FK_Orders_CreatedBy")] }).Sql);
    Throws("לא מקשר", () => Build(r with { Links = [new("dbo.Employees", "dbo.Orders", "FK_Payments_Orders")] }));
});
await Sync("טבלה בלי מפתח דורשת קישור ידני", () =>
{
    var r = new ReportDefinition(null, [F("Customers", "Name"), F("CityRegions", "Region")]);
    Equal("dbo.CityRegions", JoinPlanner.Plan(schema, r).Unlinked.Single());
    Throws("אין מפתח", () => Build(r));
    var linked = r with { Links = [new("dbo.CityRegions", "dbo.Customers", Columns: [new("CityName", "City")], Type: JoinType.Inner)] };
    Contains("INNER JOIN [dbo].[CityRegions] AS t1 ON t0.[City] = t1.[CityName]", Build(linked).Sql);
    Throws("סוגי הנתונים שונים", () => Build(r with { Links = [new("dbo.Customers", "dbo.CityRegions", Columns: [new("CustomerId", "CityName")])] }));
});
await Sync("טבלה בלי קישור, וקישור שמור", () =>
{
    var r = new ReportDefinition(null, [F("Customers", "Name"), F("CityRegions", "Region")]);
    var q = r with { Links = [new("dbo.Customers", "dbo.CityRegions", Type: JoinType.Cross)] };
    Contains("CROSS JOIN [dbo].[CityRegions] AS t1", Build(q).Sql); Contains("בלי שדות קישור", JoinPlanner.Plan(schema, q).Warnings.Single());
    var linked = schema.WithLinks([new("dbo.CityRegions", "dbo.Customers", [new("CityName", "City")]), new("dbo.Nope", "dbo.Customers", [new("A", "City")])]);
    Equal(schema.ForeignKeys.Count + 1, linked.ForeignKeys.Count); Equal("dbo.Customers", linked.ForeignKeys[^1].Child); // CityName הוא מפתח, ולכן CityRegions הוא צד ה"אחד"
    Equal(false, JoinPlanner.Plan(linked, r).Steps.Single().ToMany);
});
await Sync("אזהרה כששורות מוכפלות", () =>
{
    Equal(1, JoinPlanner.Plan(schema, new(null, [F("Orders", "OrderId"), F("OrderLines", "LineTotal"), F("Payments", "Amount")])).Warnings.Count);
    Equal(0, JoinPlanner.Plan(schema, new(null, [F("Customers", "Name"), F("Orders", "OrderId"), F("OrderLines", "LineTotal")])).Warnings.Count);
});

await Sync("אלפי טבלאות בזמן סביר", () =>
{
    var tables = Enumerable.Range(0, 4000).Select(i => new Table("dbo", $"T{i}", false, [Col("Id", "int", true), Col("ParentId", "int")])).ToList();
    var big = new DatabaseSchema(tables, Enumerable.Range(1, 3999).Select(i => Key($"FK{i}", $"T{i}", $"T{i - 1}", "ParentId", "Id")).ToList());
    var clock = System.Diagnostics.Stopwatch.StartNew();
    Equal(3000, JoinPlanner.Plan(big, new(null, [F("T100", "Id"), F("T3100", "Id")])).Steps.Count);
    if (clock.Elapsed.TotalSeconds > 5) throw new Exception($"לקח {clock.Elapsed.TotalSeconds:0.0} שניות");
});

// ---- SQL ----
await Sync("שמות עטופים וערכים עוברים כפרמטרים", () =>
{
    var q = Build(new(null, [F("Products", "Odd]Name")], Filters: [new("dbo.Products", "Odd]Name", FilterOperator.Contains, "50%'; DROP TABLE x--")]));
    Contains("t0.[Odd]]Name] AS [c0]", q.Sql);
    if (q.Sql.Contains("DROP")) throw new Exception("הערך נכנס לשאילתה");
    Equal("%50\\%'; DROP TABLE x--%", (string)q.Parameters["@p0"]);
    Throws("לא קיים", () => Build(new(null, [F("Products", "x] FROM y--")])));
});
await Sync("יום שלם בשדה עם שעה", () =>
{
    var q = Build(new(null, [F("Orders", "OrderId")], Filters: [new("dbo.Orders", "OrderDate", FilterOperator.Equal, "2026-11-12"), new("dbo.Orders", "OrderDate", FilterOperator.LessOrEqual, "2026-11-30")]));
    Contains("(t0.[OrderDate] >= @p0 AND t0.[OrderDate] < @p1)", q.Sql); Contains("t0.[OrderDate] < @p2", q.Sql);
    Equal(new DateTime(2026, 12, 1), (DateTime)q.Parameters["@p2"]);
});
await Sync("קבוצות קודמות למיון, וסיכום במסד מקבץ", () =>
{
    var q = Build(new(null, [F("Customers", "City"), F("Customers", "Name"), F("OrderLines", "LineTotal", Aggregate.Sum)], Sorts: [new(2, true)], Groups: [new(0)]));
    Contains("ORDER BY [c0], [c2] DESC", q.Sql); Contains("GROUP BY t0.[City], t0.[Name]", q.Sql);
});

// ---- פונקציות ----
await Sync("פונקציות על שדות, גם בקיבוץ", () =>
{
    ReportField Fn(string t, string c, Aggregate a, params FieldFunction[] f) => new("dbo." + t, c, null, a, null, f);
    var q = Build(new(null, [Fn("Orders", "OrderDate", Aggregate.None, new("monthStart"), new("year")), Fn("Customers", "Name", Aggregate.None, new("trim"), new("left", "3"), new("ifEmpty", "א\'")), Fn("OrderLines", "LineTotal", Aggregate.Sum, new FieldFunction("round", "1"))]));
    var year = "YEAR(DATEFROMPARTS(YEAR(t0.[OrderDate]), MONTH(t0.[OrderDate]), 1))"; var name = "COALESCE(NULLIF(LEFT(LTRIM(RTRIM(t1.[Name])), 3), N\'\'), N\'א\'\'\')";
    Contains($"    {year} AS [c0],\n    {name} AS [c1],\n    SUM(ROUND(t2.[LineTotal], 1)) AS [c2]", q.Sql); Contains($"GROUP BY {year}, {name}", q.Sql); Equal(FieldKind.Integer, q.Columns[0].Kind);
    Throws("לא מתאימה", () => Build(new(null, [Fn("Orders", "OrderDate", Aggregate.None, new FieldFunction("upper"))])));
    Equal(20, SqlFunctions.All.Count);
    Throws("לא מוכרת", () => Build(new(null, [Fn("Customers", "Name", Aggregate.None, new FieldFunction("xp_cmdshell"))])));
    Throws("מספר שלם", () => Build(new(null, [Fn("Customers", "Name", Aggregate.None, new FieldFunction("left", "3) --"))])));
});

// ---- שדות מחושבים ----
await Sync("נוסחאות", () =>
{
    string Sql(string f) => Formula.Compile(schema, f, (t, c) => c).Sql; FieldKind Kind(string f) => Formula.Compile(schema, f, (t, c) => c).Kind;
    const string q = "[dbo.OrderLines.LineNumber]", m = "[dbo.OrderLines.LineTotal]", n = "[dbo.Customers.Name]", d = "[dbo.Orders.OrderDate]";
    Equal("(CAST(((CAST(LineNumber AS bigint) + 1)) AS bigint) * LineTotal)", Sql($"({q} + 1) * {m}"));
    Equal("(SUM(LineTotal) * 1.0 / NULLIF(CAST(COUNT_BIG(LineNumber) AS bigint), 0))", Sql($"SUM({m}) / COUNT({q})")); Equal(FieldKind.Decimal, Kind($"{q} / 2")); Equal(FieldKind.Integer, Kind($"{q} * 2 - 1"));
    Equal("CASE WHEN (LineTotal > 100 AND Name <> N'ד''ר') THEN N'א' ELSE N'ב' END", Sql($"IF({m} > 100 AND {n} != 'ד''ר', 'א', \"ב\")"));
    Equal("DATEDIFF(day, OrderDate, CAST(GETDATE() AS date))", Sql($"TODAY() - {d}")); Equal(FieldKind.Date, Kind($"{d} + 30")); Contains("OrderDate >= '20261230'", Sql($"{d} >= '2026-12-30'")); Equal(FieldKind.Boolean, Kind($"{m} > 5"));
    foreach (var (bad, why) in new[] { ("", "ריקה"), ("1 +", "באמצע"), ($"{n} * 2", "צריך מספר"), ("[dbo.Orders.Nope]", "לא קיים"), ($"SUM({m}) + {q}", "גם סיכום וגם שדה"), ($"SUM(SUM({m}))", "סיכום בתוך"), ("EXEC('x')", "לא מוכרת"), ("1; DROP TABLE x", "לא מותר"), ($"IF({m} > 1, 'a', 2)", "מאותו סוג"), ($"LEFT({n}, {q})", "קבוע"), ($"{n} = 5", "להשוות"), ("'a", "חסר"), (new string('(', 100) + "1", "מורכבת") })
        Throws(why, () => Sql(bad));
    Equal("N'x''); DROP TABLE y--'", Sql("'x''); DROP TABLE y--'"));
    var r = new ReportDefinition(null, [F("Customers", "Name"), new("", "ממוצע", Formula: $"SUM({m}) / COUNT({q})"), new("", "קבוע", Formula: "1 + 1")], Sorts: [new(1, true)]); var sql = Build(r).Sql;
    Contains("LEFT JOIN [dbo].[OrderLines]", sql); Contains("GROUP BY t0.[Name]\nORDER BY [c1] DESC", sql);
    Throws("כבר יש סיכום", () => Build(new(null, [new("", "x", Aggregate: Aggregate.Sum, Formula: $"SUM({m})")])));
    Throws("לא קיים", () => Build(new(null, [new("", "x", Formula: "[dbo.Customers.Nope]")])));
});

// ---- כמה ערכים, מכתבים וטפסים ----
await Sync("פרמטר עם כמה ערכים", () =>
{
    ReportDefinition R(FieldKind kind, string column, FilterOperator op = FilterOperator.Equal) => new(null, [F("Orders", "OrderId")], Filters: [new("dbo.Orders", column, op, Parameter: "x")], Parameters: [new("x", null, kind, Multiple: true)]);
    ReportQuery Run(ReportDefinition r, string? v) => Build(ParameterResolver.ApplyToFilters(r, ParameterResolver.Resolve(r, new Dictionary<string, string?> { ["x"] = v })));
    var q = Run(R(FieldKind.Integer, "CustomerId"), "[\"1\",2,\"1\"]"); Contains("WHERE t0.[CustomerId] IN (@p0, @p1)", q.Sql); Equal(2L, (long)q.Parameters["@p1"]);
    Contains("NOT IN (@p0)", Run(R(FieldKind.Integer, "CustomerId", FilterOperator.NotEqual), "7").Sql); if (Run(R(FieldKind.Integer, "CustomerId"), "[]").Sql.Contains("WHERE")) throw new Exception("רשימה ריקה לא מסננת");
    Contains("((t0.[OrderDate] >= @p0 AND t0.[OrderDate] < @p1) OR (t0.[OrderDate] >= @p2 AND t0.[OrderDate] < @p3))", Run(R(FieldKind.Month, "OrderDate"), "[\"2026-10\",\"2026-12\"]").Sql);
    Throws("מספר שלם", () => Run(R(FieldKind.Integer, "CustomerId"), "[\"1\",\"x\"]")); Throws("מתאים רק", () => Run(R(FieldKind.Integer, "CustomerId", FilterOperator.Greater), "[1]"));
    var r = R(FieldKind.Integer, "CustomerId"); Contains("(@x IS NULL OR t0.[CustomerId] IN (SELECT value FROM OPENJSON(@x)))", SqlBuilder.BuildEditable(schema, r, JoinPlanner.Plan(schema, r)).Sql);
});
var mail = new ReportResult([Out("לקוח", FieldKind.Text), Out("הזמנה", FieldKind.Integer), Out("סכום", FieldKind.Decimal)], [["אורן & <בניו>", 1, 10.5m], ["אורן & <בניו>", 2, 20m], ["Galim", 3, 5m]], false);
await Sync("מכתבי Word ומיזוג", () =>
{
    var file = WordBuilder.Build(new("כותרת {{מספר מכתב}}", "לכבוד {{לקוח}}", ["הזמנה", "סכום"], ["סכום"], "סיום {{שונה}}"));
    var word = new WordTemplate(file); Equal("מספר מכתב,לקוח,שורה:הזמנה,שורה:סכום,סכום:סכום,שונה", string.Join(",", word.Fields()));
    var data = new LetterData(mail, new Dictionary<string, string> { ["שונה"] = "ספירה:הזמנה" }, DateTime.Today); Equal(0, data.Missing(word.Fields()).Count); Equal("שונה", new LetterData(mail, null, DateTime.Today).Missing(word.Fields()).Single());
    var letters = LetterData.Letters(mail, 0); Equal(2, letters.Count); Equal(3, LetterData.Letters(mail, -1).Count); Equal(1, LetterData.Letters(mail, null).Count);
    string Text(byte[] d) { using var z = new ZipArchive(new MemoryStream(d)); using var s = z.GetEntry("word/document.xml")!.Open(); return string.Join("|", XDocument.Load(s).Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value)); }
    Equal("כותרת 1|לכבוד אורן & <בניו>|הזמנה|סכום|1|10.50|2|20.00|סה״כ|30.50||סיום 2", Text(word.Create(data, letters[0])));
    var all = Text(word.Combine(data, letters)); Contains("סיום 2|כותרת 2|לכבוד Galim|הזמנה|סכום|3|5.00|סה״כ|5.00", all);
    Throws("docx", () => new WordTemplate("nope"u8.ToArray()));
});
await Sync("סדר האותיות ב-PDF", () => { foreach (var (a, b) in new[] { ("שלום abc 123 (x)", "abc 123 (x) םולש"), ("סכום 1,234.50 ₪", "₪ 1,234.50 םוכס"), ("(סניף 5)", "(5 ףינס)"), ("30/12/2026", "30/12/2026"), ("abc", "abc") }) Equal(b, Bidi.Visual(a)); });
await Sync("טופס PDF: מילוי, חיבור וקריאה חוזרת", () =>
{
    // טופס קטן עם שדה טקסט ותיבת סימון, ועם טבלת הפניות שגויה בכוונה
    var pdf = Encoding.Latin1.GetBytes("""
        %PDF-1.4
        1 0 obj <</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[4 0 R 5 0 R]/DA(/Helv 0 Tf 0 g)>>>> endobj
        2 0 obj <</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 300 200]>> endobj
        3 0 obj <</Type/Page/Parent 2 0 R/Annots[4 0 R 5 0 R]>> endobj
        4 0 obj <</Type/Annot/Subtype/Widget/FT/Tx/T(name)/Rect[10 100 200 120]/P 3 0 R>> endobj
        5 0 obj <</Type/Annot/Subtype/Widget/FT/Btn/T(ok)/Rect[10 50 30 70]/P 3 0 R>> endobj
        trailer <</Root 1 0 R>>
        startxref
        99999
        %%EOF
        """);
    var form = new PdfForm(pdf); Equal("name:Text,ok:Check", string.Join(",", form.Fields().Select(f => $"{f.Name}:{f.Kind}")));
    Throws("אינו קובץ PDF", () => new PdfForm("x"u8.ToArray()));
    var path = new[] { "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf") }.FirstOrDefault(File.Exists); if (path is null) return;
    var data = new LetterData(mail, new Dictionary<string, string> { ["name"] = "לקוח", ["ok"] = "" }, DateTime.Today); var writer = new PdfWriter(); var font = new FormFont(new TrueTypeFont(File.ReadAllBytes(path)), writer);
    foreach (var l in LetterData.Letters(mail, 0)) form.Fill(writer, font, n => data.Raw(n, l, 0, out _), n => data.Text(n, l)); font.Finish();
    var m = new MemoryStream(); writer.Write(m); var again = new PdfFile(m.ToArray()); Equal(2, again.Pages().Count); if (m.Length > 200_000) throw new Exception("הגופן לא צומצם");
    Throws("אין שדות", () => new PdfForm(m.ToArray())); var merged = new PdfWriter(); merged.AddPages(again); merged.AddPages(again); Equal(4, merged.PageCount);
});

// ---- שאילתה ערוכה ----
await Sync("רק SELECT אחד מתקבל", () =>
{
    Equal("from,ל", string.Join(",", SqlGuard.Check("WITH x AS (SELECT 1 AS a) -- DELETE\nSELECT [update], 'DROP; it''s', \"set\" /* a /* EXEC */ b */ FROM x WHERE d > @from AND @FROM < @ל AND @@ROWCOUNT = 0;")));
    foreach (var (sql, why) in new[] { ("DELETE FROM t", "להתחיל"), ("SELECT 1; SELECT 2", "אחת בלבד"), ("SELECT 1\nEXEC p", "שורה 2"), ("SELECT * INTO x FROM t", "INTO"), ("SELECT 1 /* x", "לא נסגרה"), ("SELECT 'a", "חסר"),
        ("SELECT (1", "חסר סוגר"), ("SELECT 1)", "בלי פותח"), (" -- רק הערה", "ריקה"), ("SELECT 1 /* */ dRoP TABLE x", "DROP"), ("WITH x AS (SELECT 1 a) UPDATE x SET a = 2", "UPDATE") })
        Throws(why, () => SqlGuard.Check(sql));
});
await Sync("השאילתה לעריכה קריאה ושומרת על הסינון", () =>
{
    var r = new ReportDefinition(null, [F("Customers", "Name"), F("Orders", "OrderId"), new("dbo.Orders", "OrderDate", "Name")], Sorts: [new(2, true), new(0)], Filters: [
        new("dbo.Customers", "Name", FilterOperator.Equal, "ד'ר @p0"), new("dbo.Orders", "OrderDate", FilterOperator.LessOrEqual, Parameter: "עד"), new("dbo.Orders", "OrderId", FilterOperator.Greater, "5")]);
    var (sql, names) = SqlBuilder.BuildEditable(schema, r, JoinPlanner.Plan(schema, r));
    Equal("""
        SELECT
            t0.[Name] AS [Name],
            t1.[OrderId] AS [OrderId],
            t1.[OrderDate] AS [Name (2)]
        FROM [dbo].[Customers] AS t0
        LEFT JOIN [dbo].[Orders] AS t1 ON t0.[CustomerId] = t1.[CustomerId]
        WHERE t0.[Name] = N'ד''ר @p0'
          AND (@עד IS NULL OR t1.[OrderDate] < DATEADD(day, 1, @עד))
          AND t1.[OrderId] > 5
        ORDER BY [Name (2)] DESC, [Name]
        """, sql);
    Equal("עד", SqlGuard.Check(sql).Single());
});

// ---- פרמטרים ----
await Sync("פרמטרים: חובה, ברירת מחדל, וריק שמבטל סינון", () =>
{
    var r = new ReportDefinition(null, [F("Orders", "OrderId")], Filters: [new("dbo.Orders", "OrderDate", FilterOperator.GreaterOrEqual, Parameter: "from")], Parameters: [new("from", "מתאריך", FieldKind.Date, "2026-01-01")]);
    Equal("2026-01-01", ParameterResolver.ApplyToFilters(r, ParameterResolver.Resolve(r, null)).Filters![0].Value);
    Equal(0, ParameterResolver.ApplyToFilters(r, ParameterResolver.Resolve(r, new Dictionary<string, string?> { ["from"] = "" })).Filters!.Count);
    Throws("תאריך", () => ParameterResolver.Resolve(r, new Dictionary<string, string?> { ["from"] = "אתמול" }));
    Throws("יש להזין", () => ParameterResolver.Resolve(r with { Parameters = [new("x", Required: true)] }, null));
});
await Sync("תאריכי ברירת מחדל יחסיים", () =>
{
    string? On(string value) => ParameterResolver.Resolve(new(null, [], Parameters: [new("d", null, FieldKind.Date, value)]), null, new DateTime(2027, 1, 15))["d"];
    Equal("2027-01-15,2027-01-14,2027-01-01,2027-01-31,2026-12-01,2026-12-31,2027-01-01", string.Join(",", new[] { "today", "yesterday", "monthStart", "monthEnd", "lastMonthStart", "lastMonthEnd", "yearStart" }.Select(On)));
    Equal("today", ParameterResolver.Resolve(new(null, [], Parameters: [new("t", null, FieldKind.Text, "today")]), null)["t"]); // רק בשדה תאריך
});
await Sync("מאפיינים של פרמטר", () =>
{
    string? Set(ReportParameter p, string v) => ParameterResolver.Resolve(new(null, [], Parameters: [p]), new Dictionary<string, string?> { [p.Name] = v }, new DateTime(2026, 12, 30))[p.Name];
    var n = new ReportParameter("n", "כמות", FieldKind.Integer, Min: "1", Max: "10"); Equal("10", Set(n, "10")); Throws("הנמוך ביותר הוא 1", () => Set(n, "0")); Throws("הגבוה ביותר הוא 10", () => Set(n, "11"));
    var d = new ReportParameter("d", null, FieldKind.Date, Max: "today"); Equal("2026-12-30T23:00", Set(d, "2026-12-30T23:00")); Throws("30/12/2026", () => Set(d, "2026-12-31"));
    Throws("עד 3", () => Set(new("t", MaxLength: 3), "ארבע"));
    var c = new ReportParameter("c", Choice: new([new("1", "אחת"), new("2")])); Equal("2", Set(c, "2")); Equal(null, Set(c, "")); Throws("מהרשימה", () => Set(c, "3"));
});
await Sync("חודש ותאריך מול שדה מספרי", () =>
{
    var s = new DatabaseSchema([new("dbo", "G", false, [Col("Period", "int"), Col("Day", "int") with { NumberDate = NumberDate.YearMonthDay }, Col("Code", "char"), Col("At", "datetime2"), Col("Mon", "int") with { NumberDate = NumberDate.YearMonth }])], []);
    string Where(string column, FilterOperator op, FieldKind kind, string value)
    {
        var r = new ReportDefinition(null, [new("dbo.G", "Period")], Filters: [new("dbo.G", column, op, Parameter: "x")], Parameters: [new("x", null, kind)]);
        r = ParameterResolver.ApplyToFilters(r, ParameterResolver.Resolve(r, new Dictionary<string, string?> { ["x"] = value }));
        var q = SqlBuilder.Build(s, r, JoinPlanner.Plan(s, r), 1); var sql = q.Sql[(q.Sql.IndexOf("WHERE ") + 6)..];
        foreach (var (k, v) in q.Parameters.Reverse()) sql = sql.Replace(k, v is DateTime d ? d.ToString("yyyy-MM-dd") : v is string t ? $"'{t}'" : $"{v}");
        return sql.Replace("t0.", "");
    }
    Equal("[Period] = 202612", Where("Period", FilterOperator.Equal, FieldKind.Month, "2026-12")); Equal("[Period] = 202612", Where("Period", FilterOperator.Equal, FieldKind.Month, "12/2026"));
    Equal("[Period] <= 20261230", Where("Period", FilterOperator.LessOrEqual, FieldKind.Date, "2026-12-30")); Equal("[Mon] >= 202612", Where("Mon", FilterOperator.GreaterOrEqual, FieldKind.Date, "2026-12-30"));
    Equal("([Day] >= 20260201 AND [Day] <= 20260228)", Where("Day", FilterOperator.Equal, FieldKind.Month, "2026-02")); Equal("[Day] <= 20260228", Where("Day", FilterOperator.LessOrEqual, FieldKind.Month, "2026-02"));
    Equal("[Code] = '202612'", Where("Code", FilterOperator.Equal, FieldKind.Month, "202612"));
    Equal("([At] >= 2026-12-01 AND [At] < 2027-01-01)", Where("At", FilterOperator.Equal, FieldKind.Month, "2026-12")); Equal("[At] < 2027-01-01", Where("At", FilterOperator.LessOrEqual, FieldKind.Month, "2026-12"));
    Throws("חודש ושנה", () => Where("Period", FilterOperator.Equal, FieldKind.Month, "202613"));
    var e = new ReportDefinition(null, [new("dbo.G", "Period")], Filters: [new("dbo.G", "Day", FilterOperator.LessOrEqual, Parameter: "x"), new("dbo.G", "Mon", FilterOperator.Equal, "2026-12", null, FieldKind.Month)], Parameters: [new("x", null, FieldKind.Month)]);
    var text = SqlBuilder.BuildEditable(s, e, JoinPlanner.Plan(s, e)).Sql; Contains("(@x IS NULL OR t0.[Day] <= (YEAR(@x) * 10000 + MONTH(@x) * 100 + 31))", text); Contains("t0.[Mon] = 202612", text);
    var c = Out("", FieldKind.Integer, new(NumberDate: NumberDate.YearMonth)); Equal("12/2026", ValueFormatter.Format(202612, c)); Equal("202613", ValueFormatter.Format(202613, c)); Equal("30/12/2026", ValueFormatter.Format("20261230", Out("", FieldKind.Text, new(NumberDate: NumberDate.YearMonthDay))));
    var p = new Procedure("dbo", "P", [new("@M", "int", FieldKind.Integer, false)]);
    Equal(202612L, (long)ParameterResolver.BindArguments(p, new("dbo.P", [new("@M", Parameter: "x")]), new Dictionary<string, string?> { ["x"] = "2026-12" }, e.Parameters)[0].Value!);
});
await Sync("טווח מ-עד", () =>
{
    string? To(string from, string to, FieldKind k) => ParameterResolver.Resolve(new(null, [], Parameters: [new("a", "תאריך", k), new("b", null, k, RangeStart: "a")]), new Dictionary<string, string?> { ["a"] = from, ["b"] = to })["b"];
    Equal("2026-02-01", To("2026-02-01", "2026-02-01", FieldKind.Date)); Throws("בטווח תאריך", () => To("2026-02-02", "2026-02-01", FieldKind.Date)); Throws("בטווח", () => To("10", "9", FieldKind.Integer)); Equal(null, To("5", "", FieldKind.Integer));
});
await Sync("ספירה לפני הרצה", () =>
{
    var r = new ReportDefinition(null, [F("Customers", "Name"), F("OrderLines", "LineTotal", Aggregate.Sum)], Sorts: [new(0)], Filters: [new("dbo.Customers", "City", FilterOperator.Equal, "חיפה")]);
    var q = SqlBuilder.BuildCount(schema, r, JoinPlanner.Plan(schema, r)); Contains("SELECT COUNT_BIG(*) AS [c0]\nFROM (\nSELECT\n    t0.[Name] AS [c0]", q.Sql); Contains("GROUP BY t0.[Name]\n) AS q", q.Sql);
    if (q.Sql.Contains("ORDER BY") || q.Sql.Contains("TOP")) throw new Exception(q.Sql); Equal("@p0", q.Parameters.Keys.Single());
});
await Sync("מה נכלל במחולל", () =>
{
    var topics = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["dbo.Orders"] = "x", ["dbo.Customers"] = "x" };
    Equal(true, ReferenceEquals(schema, new Catalog().Apply(schema, topics)));
    var c = new Catalog(false, ["dbo.payments"], ["dbo.Customers.City"]).Apply(schema, topics); Equal(schema.Tables.Count - 1, c.Tables.Count); Equal(2, c.GetTable("dbo.Customers").Columns.Count); Equal(schema.ForeignKeys.Count - 1, c.ForeignKeys.Count);
    Equal("dbo.Customers,dbo.Orders", string.Join(",", new Catalog(true).Apply(schema, topics).Tables.Select(t => t.Id)));
});
await Sync("ארגומנטים לפרוצדורה", () =>
{
    var p = new Procedure("dbo", "P", [new("@A", "int", FieldKind.Integer, false), new("@B", "date", FieldKind.Date, false), new("@C", "nvarchar", FieldKind.Text, false), new("@Out", "int", FieldKind.Integer, true)]);
    var b = ParameterResolver.BindArguments(p, new("dbo.P", [new("@A", Parameter: "a"), new("@B", ArgumentMode.Null), new("@C", ArgumentMode.Omit)]), new Dictionary<string, string?> { ["a"] = "7" });
    Equal("@A=7,@B=,@Out=", string.Join(",", b.Select(x => $"{x.Parameter.Name}={x.Value}")));
    Throws("אין פרמטר", () => ParameterResolver.BindArguments(p, new("dbo.P", [new("@X")]), new Dictionary<string, string?>()));
});

// ---- קבוצות וסיכומים ----
var data = new ReportResult([Out("עיר", FieldKind.Text), Out("לקוח", FieldKind.Text), Out("סכום", FieldKind.Decimal), Out("כמות", FieldKind.Integer)],
    [["חיפה", "א", 10.5m, 1], ["אילת", "ב", 4m, 2], ["חיפה", "ג", 20m, 4], ["אילת", null, null, 5]], false);
ReportDefinition Bands(IReadOnlyList<GroupLevel> g, IReadOnlyList<BandItem>? t = null) => new(null, [], Groups: g, Totals: t);
await Sync("סיכומי ביניים וסיכום כללי", () =>
{
    var l = LayoutBuilder.Build(data, Bands([new(0, Footer: [new(2, Summary.Sum), new(3, Summary.Average), new(1, Summary.Count)])], [new(2, Summary.Sum), new(3, Summary.Sum)]), true);
    Equal("לקוח,סכום,כמות", string.Join(",", l.Columns.Select(c => c.Header)));
    Equal("GroupHeader,Detail,Detail,GroupFooter,GroupFooter,GroupFooter,GroupFooter", string.Join(",", l.Rows.Take(7).Select(r => r.Kind)));
    Equal("עיר: אילת", l.Rows[0].Text);
    Equal("סה״כ אילת", l.Rows[3].Text); Equal(4m, (decimal)l.Rows[3].Cells[1]!);
    Equal(3.5m, (decimal)l.Rows[4].Cells[2]!);
    Equal("מספר: אילת", l.Rows[5].Text); Equal(1L, (long)l.Rows[6].Cells[0]!); // ריק לא נספר; העמודה הראשונה תפוסה ולכן הכיתוב בשורה נפרדת
    Equal(34.5m, (decimal)l.Rows[^1].Cells[1]!); Equal(12m, (decimal)l.Rows[^1].Cells[2]!); Equal("סיכום כללי", l.Rows[^1].Text);
});
await Sync("קבוצות מקוננות ושדה בסוף קבוצה", () =>
{
    var l = LayoutBuilder.Build(data, Bands([new(0, true, PageBreak: true), new(1, Header: [new(3, Summary.Sum, "יחידות")], Footer: [new(1)])]), true);
    Equal("עיר: חיפה", l.Rows[0].Text); Equal("לקוח: א  |  יחידות: 1", l.Rows[1].Text); Equal(1, l.Rows[1].Level); Equal("לקוח: א", l.Rows[3].Text);
    Equal(1, l.Rows.Count(r => r.PageBreakAfter));
});
await Sync("סיכום של שדה לא מספרי נדחה", () => Throws("רק לשדה מספרי", () => LayoutBuilder.Build(data, Bands([], [new(1, Summary.Sum)]), true)));
await Sync("עמודה שנעלמה מפרוצדורה לא מזיזה את האחרות", () =>
{
    var m = data.MatchByName([new("", "כמות"), new("", "נמחקה"), new("", "עיר", "ישוב")]);
    Equal("כמות,נמחקה,ישוב,לקוח,סכום", string.Join(",", m.Columns.Select(c => c.Header))); Equal(true, m.Columns[1].Format.Hidden); Equal("חיפה", (string)m.Rows[0][2]!);
});

// ---- עיצוב וייצוא ----
await Sync("עיצוב ערכים", () =>
{
    Equal("1,234.50", ValueFormatter.Format(1234.5m, Out("", FieldKind.Decimal))); Equal("1234", ValueFormatter.Format(1234, Out("", FieldKind.Integer)));
    Equal("1,235", ValueFormatter.Format(1234.5m, Out("", FieldKind.Decimal, new(Decimals: 0)))); Equal("11/2026", ValueFormatter.Format(new DateTime(2026, 11, 2), Out("", FieldKind.Date, new(DateFormat: "MM/yyyy"))));
});
var tricky = new ReportResult([Out("=1+1", FieldKind.Text), Out("מזהה", FieldKind.Integer), Out("מתי", FieldKind.Date), Out("סכום", FieldKind.Decimal)],
    [["=cmd()", 1234567890123456789L, new DateTime(2026, 12, 30, 8, 5, 0), 1234.5m], ["א,\"ב\"\0\n<&", 5L, new DateTime(1753, 1, 1), -2m], [null, null, null, null]], false);
await Sync("CSV", () =>
{
    var s = new MemoryStream(); CsvExporter.Write(s, LayoutBuilder.Build(tricky, Bands([]), false), new());
    Equal("EF-BB-BF", BitConverter.ToString(s.ToArray(), 0, 3)); var text = Encoding.UTF8.GetString(s.ToArray());
    Contains("'=1+1,", text); Contains("'=cmd(),1234567890123456789,2026-12-30 08:05:00,1234.5", text); Contains("\"א,\"\"ב\"\"", text); Contains(",-2\r\n", text);
});
await Sync("XLSX תקין", () =>
{
    var s = new MemoryStream(); XlsxExporter.Write(s, LayoutBuilder.Build(tricky, Bands([], [new(3, Summary.Sum)]), false), new(SheetName: "דוח/2026 & עוד")); s.Position = 0;
    using var zip = new ZipArchive(s);
    var parts = zip.Entries.ToDictionary(e => e.FullName, e => { using var r = e.Open(); return XDocument.Load(r); });
    var cells = parts["xl/worksheets/sheet1.xml"].Descendants().Where(e => e.Name.LocalName == "c").ToList();
    Equal(20, cells.Count); Equal("=cmd()", cells[4].Value); Equal("1234567890123456789", cells[5].Value); Equal("inlineStr", cells[5].Attribute("t")!.Value); Equal("46386.336805555555", cells[6].Value);
    Equal("1232.5", cells[19].Value);
    var styles = parts["xl/styles.xml"].Descendants().Single(e => e.Name.LocalName == "cellXfs").Elements().Count();
    if (cells.Any(c => int.Parse(c.Attribute("s")?.Value ?? "0") >= styles)) throw new Exception("תא מפנה לעיצוב שלא קיים");
});

// ---- מסדי נתונים וקבצים ----
await Sync("בחירת מסד לפי שם", () =>
{
    var d = new SqlServerDatabase(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Archive"] = "a", ["ConnectionStrings:Default"] = "b", ["ConnectionStrings:Empty"] = "" }).Build());
    Equal("Default,Archive", string.Join(",", d.Names)); Equal("Default", d.Resolve(null)); Equal("Archive", d.Resolve("archive"));
    Throws("לא מוגדר", () => d.Resolve("Server=evil"));
    Throws("שמור", () => ParameterResolver.Resolve(new(null, [], Parameters: [new("Database")]), null));
});
await Test("דוחות נשמרים בדיסק כ-JSON ונקלטים מקובץ", async () =>
{
    var folder = Directory.CreateTempSubdirectory().FullName;
    try
    {
        var store = new ReportStore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Reports:Folder"] = folder }).Build(), new FakeEnvironment(), Microsoft.Extensions.Logging.Abstractions.NullLogger<ReportStore>.Instance);
        // פרמטר קבוע: ההגדרה המעודכנת מחליפה את העותק שבדוח, ומחיקה משאירה אותו
        var shared = new SharedParameters(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Reports:Parameters"] = Path.Combine(folder, "shared", "parameters.json") }).Build(), new FakeEnvironment()); Equal("חודש_משכורת,Month,monthStart", string.Join(",", shared.All.Select(p => $"{p.Name},{p.Kind},{p.Default}"))); Equal(0, shared.Delete("חודש_משכורת").Count); // מובנה, ואחרי מחיקה לא חוזר
        shared.Save([new("חברה", Default: "1"), new("מ", Kind: FieldKind.Date), new("עד", Kind: FieldKind.Date, RangeStart: "מ")]);
        var linked = new ReportStore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Reports:Folder"] = Path.Combine(folder, "shared", "reports") }).Build(), new FakeEnvironment(), Microsoft.Extensions.Logging.Abstractions.NullLogger<ReportStore>.Instance, shared);
        ReportDefinition own = new(null, [F("Orders", "OrderId")], Parameters: [new("חברה", Default: "7")]), uses = new("א", [F("Orders", "OrderId")], Parameters: [new("חברה", Shared: true), new("אחר", Default: "9")], Combine: new(CombineMode.Separate, [new("חלק", own with { Parameters = [new("חברה", Shared: true)] }), new("רגיל", own)]));
        var shares = await linked.SaveAsync(null, uses, default); shared.Save([new("חברה", Default: "2")]);
        async Task<string> Defaults() { var d = (await linked.GetAsync(shares.Id, default)).Definition; return string.Join(",", d.Parameters!.Concat(d.Combine!.Parts.SelectMany(p => p.Report.Parameters!)).Select(p => p.Default ?? "-")); }
        Equal("2,9,2,7", await Defaults()); Equal(3, shared.All.Count); Equal(1, shared.Delete("עד").Count); Equal(0, shared.Delete("חברה").Count); Equal("-,9,-,7", await Defaults());
        Throws("לא תקין", () => shared.Save([new("שם עם רווח")])); Throws("ההתחלה", () => shared.Save([new("ב", RangeStart: "א")])); Equal(0, shared.All.Count); Directory.Delete(Path.Combine(folder, "shared"), true);
        var saved = await store.SaveAsync(null, new("מכירות/2026", [F("Orders", "OrderId")], Database: "Archive"), default);
        Equal($"מכירות2026_{saved.Id:N}.rson", Path.GetFileName(Directory.GetFiles(folder).Single()));
        await store.SaveAsync(saved.Id, saved.Definition with { Name = "שם חדש" }, default);
        var file = Directory.GetFiles(folder).Single(); Contains("שם חדש_", file); Contains("\"name\": \"שם חדש\"", File.ReadAllText(file));
        var json = JsonDocument.Parse(File.ReadAllText(file)).RootElement;
        var copy = await store.ImportAsync(json, default);
        Equal("שם חדש (2)", copy.Definition.Name); Equal("Archive", copy.Definition.Database); Equal(false, copy.Id == saved.Id); Equal(2, (await store.ListAsync(default)).Count);
        Equal("שם חדש (3)", (await store.ImportAsync(json.GetProperty("definition"), default)).Definition.Name);
        foreach (var bad in new[] { "[]", "{}", "{\"fields\":[null]}", "{\"fields\":[{\"table\":\"dbo.A\"}]}", "{\"fields\":\"x\"}" })
        {
            var refused = false;
            try { await store.ImportAsync(JsonDocument.Parse(bad).RootElement, default); } catch (ReportException) { refused = true; }
            if (!refused) throw new Exception("נקלט קובץ לא תקין: " + bad);
        }
        File.WriteAllText(Path.Combine(folder, $"x_{Guid.NewGuid():N}.json"), "{ broken"); Equal(3, (await store.ListAsync(default)).Count);
        // דוח מגרסה קודמת, עם הסיומת json: נקרא, והופך ל-rson בשמירה
        var older = Path.ChangeExtension(file, ".json"); File.Move(file, older); Equal("שם חדש", (await store.GetAsync(saved.Id, default)).Definition.Name); Equal(3, (await store.ListAsync(default)).Count);
        await store.SaveAsync(saved.Id, saved.Definition with { Name = "שם חדש" }, default); Equal("True,False", $"{File.Exists(file)},{File.Exists(older)}");
        File.Copy(file, older); Equal(3, (await store.ListAsync(default)).Count); await store.DeleteAsync(saved.Id, default); Equal(2, (await store.ListAsync(default)).Count);
    }
    finally { Directory.Delete(folder, true); }
});

await Test("מילון תיאורים", async () =>
{
    var folder = Directory.CreateTempSubdirectory().FullName;
    try
    {
        var store = new DictionaryStore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Reports:Dictionary"] = Path.Combine(folder, "d.json") }).Build(), new FakeEnvironment());
        Equal(0, (await store.GetAsync(default)).Fields.Count);
        await store.SaveAsync(new(new Dictionary<string, string> { ["dbo.Orders"] = " הזמנות " }, new Dictionary<string, string> { ["City"] = "עיר\nמגורים", ["Empty"] = " " }, new Dictionary<string, string> { ["dbo.Orders"] = "מכירות" }), default);
        var d = await store.GetAsync(default); Equal("הזמנות", d.Tables["dbo.Orders"]); Equal("עיר מגורים", d.Fields.Single().Value); Equal("מכירות", d.Topics!["dbo.orders"]);
        File.WriteAllText(Path.Combine(folder, "d.json"), "{\"fields\":{\"A\":\"א\"}}"); Equal(0, (await store.GetAsync(default)).Tables.Count); // חלק חסר בקובץ שנערך ביד
    }
    finally { Directory.Delete(folder, true); }
});
await Sync("פרופיל מסנן טבלאות, שדות ופרוצדורות", () =>
{
    var full = new DatabaseSchema(schema.Tables, schema.ForeignKeys, [new("dbo", "A", []), new("dbo", "B", [])]);
    var topics = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["dbo.Orders"] = "מכירות", ["dbo.OrderLines"] = "מכירות", ["dbo.Payments"] = "כספים" };
    var user = new UserAccess("u", false, new Profile("p", ["מכירות"], ["dbo.Customers"], ["LineTotal", "dbo.Customers.City"], ["dbo.B"]));
    var seen = user.Filter(full, topics);
    Equal("dbo.Customers,dbo.Orders,dbo.OrderLines", string.Join(",", seen.Tables.Select(t => t.Id))); Equal("dbo.B", seen.Procedures.Single().Id); Equal(false, user.AllowSql);
    foreach (var bad in new[] { F("Payments", "Amount"), F("OrderLines", "LineTotal"), F("Customers", "City") }) Throws("לא קיי", () => JoinSql(seen, new(null, [F("Orders", "OrderId"), bad])));
    Throws("לא קיים", () => JoinSql(seen, new(null, [F("Orders", "OrderId")], Filters: [new("dbo.Customers", "City", FilterOperator.Equal, "x")])));
    JoinSql(seen, new(null, [F("Customers", "Name"), F("OrderLines", "LineNumber")]));
    Equal(0, new UserAccess("x", false, null).Filter(full, topics).Tables.Count); // בלי פרופיל לא רואים כלום
    static string JoinSql(DatabaseSchema s, ReportDefinition r) => SqlBuilder.Build(s, r, JoinPlanner.Plan(s, r), 1).Sql;
});
await Sync("משתמשים וסיסמאות", () =>
{
    var folder = Directory.CreateTempSubdirectory().FullName;
    try
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Reports:Users"] = Path.Combine(folder, "users.json") }).Build();
        var store = new UserStore(config, new FakeEnvironment()); Equal(false, store.Enabled);
        Throws("8 תווים", () => store.Save(new([new("מנהל", true, Password: "short")], []))); Throws("מנהל אחד", () => store.Save(new([new("a", false, "p", "password1")], [new("p")])));
        store.Save(new([new("מנהל", true, Password: "password1"), new("דנה", false, "p", "password2")], [new("p", ["מכירות"])]));
        if (File.ReadAllText(Path.Combine(folder, "users.json")).Contains("password1")) throw new Exception("הסיסמה נשמרה גלויה");
        store = new UserStore(config, new FakeEnvironment());
        Equal(null, store.Login("דנה", "password1")); var dana = store.Login("דנה", "password2")!; var stamp = UserStore.Stamp(dana); Equal("p", store.Access("דנה", stamp)!.Profile!.Name);
        store.Save(new([new("מנהל", true), new("דנה כהן", false, "p", OldName: "דנה")], [new("p")])); Equal(true, store.Login("דנה כהן", "password2") is not null); Equal(null, store.Access("דנה", stamp));
        store.Save(new([new("מנהל", true, Password: "password9")], [])); Equal(null, store.Access("דנה כהן", stamp));
        for (var i = 0; i < 5; i++) store.Login("מנהל", "x"); Throws("יותר מדי", () => store.Login("מנהל", "password9"));
        File.WriteAllText(Path.Combine(folder, "users.json"), "{}"); try { _ = new UserStore(config, new FakeEnvironment()); } catch (InvalidDataException) { return; } throw new Exception("קובץ פגום התקבל");
    }
    finally { Directory.Delete(folder, true); }
});
await Sync("חיבורים של תוכנת Windows", () =>
{
    var folder = Directory.CreateTempSubdirectory().FullName;
    try
    {
        var store = new ConnectionStore(folder, s => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)), s => Encoding.UTF8.GetString(Convert.FromBase64String(s)));
        store.Save([new("א", "srv", "One"), new("ב", "srv", "Two", false, "u", store.Protect("a;b'\"="), true, true), new("ג", "srv", "", false, "u", "לא מוצפן")]);
        if (File.ReadAllText(Path.Combine(folder, "connections.json")).Contains("a;b")) throw new Exception("הסיסמה נשמרה גלויה");
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build(); config["ConnectionStrings:ישן"] = "x";
        Contains("להזין אותה מחדש", store.Apply(config, ["ישן"]).Single());
        var d = new SqlServerDatabase(config); Equal("ב,א", string.Join(",", d.Names));
        var parsed = new DbConnectionStringBuilder { ConnectionString = config.GetConnectionString("ב") }; Equal("a;b'\"=", (string)parsed["Password"]); Equal("Two", (string)parsed["Initial Catalog"]);
        Contains("Integrated Security=True", config.GetConnectionString("א")!);
        Throws("שני חיבורים", () => store.Save([new("x", "s", ""), new("X", "s", "")])); Throws("חסר שם המשתמש".Replace("המשתמש", "משתמש"), () => store.Save([new("x", "s", "", false)]));
        Equal(3, store.Load().Count);
    }
    finally { Directory.Delete(folder, true); }
});

await Test("המרה ל-PDF עם LibreOffice", async () =>
{
    var converter = new PdfConverter(new ConfigurationBuilder().AddInMemoryCollection().Build(), Microsoft.Extensions.Logging.Abstractions.NullLogger<PdfConverter>.Instance);
    if (!converter.Available) { Console.WriteLine("בדיקת ההמרה דולגה: LibreOffice לא מותקן."); return; }
    var word = new WordTemplate(WordBuilder.Build(new(null, "שלום {{לקוח}}", ["סכום"], null, null))); var data = new LetterData(mail, null, DateTime.Today);
    var files = await converter.ConvertAsync(LetterData.Letters(mail, 0).Select(l => word.Create(data, l)).ToList(), default); Equal(2, files.Count);
    var writer = new PdfWriter(); foreach (var f in files) writer.AddPages(new PdfFile(f)); var m = new MemoryStream(); writer.Write(m); Equal(2, new PdfFile(m.ToArray()).Pages().Count);
});

await Sync("טבלת ציר וסיכום שדות", () =>
{
    OutputColumn[] columns = [new("חברה", FieldKind.Text, new()), new("חודש", FieldKind.Integer, new()), new("סכום", FieldKind.Decimal, new())];
    object?[][] rows = [["ב", 10, 10m], ["א", 2, 30m], ["ב", 2, 5m], [null, 2, null], ["ב", 10, 1m]]; var all = new ReportResult(columns, rows, false);
    ResultLook Look(ViewSettings v) => ViewBuilder.Build(all, new(null, [], View: v))!;
    string Show(ResultLook x) => string.Join(" / ", x.Pivot!.Rows.Select(r => $"{r.Name}:{string.Join("|", r.Texts)}={r.Total}").Append($"{string.Join("|", x.Pivot.Totals)}={x.Pivot.Total}"));
    var basic = new ViewSettings(ViewKind.Pivot, 0, 1, 2); var p = Look(basic);
    Equal("2,10", string.Join(",", p.Pivot!.Columns)); Equal("א:30.00|=30.00 / ב:5.00|11.00=16.00 / (ריק):|= / 35.00|11.00=46.00", Show(p)); Equal("סה״כ סכום לפי חברה וחודש", p.Pivot.Title); Equal(3, p.Pivot.Layout.Rows.Count - 1);
    Equal("א:30.00|=30.00 / ב:5.00|5.50=5.33 / (ריק):|= / 17.50|5.50=11.50", Show(Look(basic with { Function = Summary.Average })));
    Equal("א:1|=1 / ב:1|2=3 / (ריק):1|=1 / 3|2=5", Show(Look(basic with { Value = null }))); Equal("2:=3 / 10:=2 / =5", Show(Look(new(ViewKind.Pivot, 1))));
    Equal(1, Look(basic with { Row = null }).Notes!.Count); Equal(1, Look(basic with { Value = 0 }).Notes!.Count); Equal(1, Look(basic with { Column = 9 }).Notes!.Count); Equal(true, ViewBuilder.Build(all, new(null, [], View: new())) is null && ViewBuilder.Build(all, new(null, [])) is null);
    var f = Look(new(ViewKind.Fields)).Fields!; Equal("4|1|2|א|ב|", $"{f[0].Filled}|{f[0].Empty}|{f[0].Distinct}|{f[0].Min}|{f[0].Max}|{f[0].Sum}"); Equal("ב=3,א=1", string.Join(",", f[0].Top.Select(t => $"{t.Text}={t.Count}"))); Equal("46.00|11.50|1.00|30.00", $"{f[2].Sum}|{f[2].Average}|{f[2].Min}|{f[2].Max}");
    var wide = ViewBuilder.Build(new(columns, Enumerable.Range(0, 100).Select(i => new object?[] { "א", i, 1m }).ToList(), false), new(null, [], View: basic))!; Equal(60, wide.Pivot!.Columns.Count); Equal("100.00", wide.Pivot.Total); Equal(1, wide.Notes!.Count);
    Equal(12, ViewBuilder.Build(new(columns, Enumerable.Range(0, 100).Select(i => new object?[] { "א", i, 1m }).ToList(), false), new(null, [], View: new(ViewKind.Fields)))!.Fields![1].Steps!.Count);
    // שדה לא פעיל יוצא מהדוח, והתצוגה ממשיכה להצביע על השדות הנכונים
    ReportDefinition d = new(null, [F("A", "x") with { Disabled = true }, F("A", "y"), F("A", "z")], View: new(ViewKind.Pivot, 1, 0, 2, Bars: [0, 2])); var v = d.Active().View!; Equal("0||1|1", $"{v.Row}|{v.Column}|{v.Value}|{string.Join(",", v.Bars!)}");
    Equal(2, JsonSerializer.Deserialize<ReportDefinition>(JsonSerializer.Serialize(d, Json.Options), Json.Options)!.View!.Value!.Value);
    var run = new RunOutcome("x", LayoutBuilder.Build(all, new(null, []), false), null, [], new Dictionary<string, object?>(), columns, all, DateTime.Now) { Look = p };
    using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(ExportFiles.Create([("שכר", run)], "xlsx", "שכר", new(SheetName: "שכר"), null).Content)); using var book = new StreamReader(zip.GetEntry("xl/workbook.xml")!.Open()); Contains("טבלת ציר", book.ReadToEnd());
});

await Sync("לוחות", () =>
{
    ReportDefinition saved = new("שכר", [F("A", "x") with { Disabled = true }, F("A", "name"), F("A", "total")], Parameters: [new("Month")], Gauges: [new(2), new(0), new(2, By: 1, Kind: ChartKind.Column)], View: new(ViewKind.Pivot, 1)); var id = Guid.NewGuid();
    List<DashboardTile> tiles = [new(id, Chart: 2), new(id, Chart: 1), new(id, TileKind.Number, Field: 0, Column: "total"), new(id, Chart: 2), new(id, TileKind.Number, Field: 0, Column: "x"), new(id, Chart: 9)];
    var plan = DashboardPlan.Of(saved, "אחר", new Dictionary<string, string?> { ["month"] = "5", ["שנה"] = "1" }, tiles);
    Equal("אחר|1|Month=5|", $"{plan.Report.Database}|{plan.Report.Gauges!.Count}|{string.Join(",", plan.Values.Select(x => $"{x.Key}={x.Value}"))}|{plan.Report.View}");
    var all = new ReportResult([new("name", FieldKind.Text, new()), new("total", FieldKind.Decimal, new())], [["א", 1000m], ["ב", 234.5m]], false);
    var run = new RunOutcome("x", LayoutBuilder.Build(all, new(null, []), false), null, [], new Dictionary<string, object?>(), all.Columns, all, DateTime.Now) { Gauges = GaugeBuilder.Build(all, plan.Report) }; var r = plan.Results(run);
    Equal("1,234.50|סה״כ total", $"{r[2].Text}|{r[2].Label}"); Equal(true, r[0].Chart is not null && ReferenceEquals(r[0].Chart, r[3].Chart)); Equal(true, r[1].Error is not null && r[4].Error is not null && r[5].Error is not null);
    Equal(ViewKind.Pivot, DashboardPlan.Of(saved, null, null, [new(id, TileKind.View)]).Report.View!.Kind);

    var folder = Directory.CreateTempSubdirectory().FullName;
    try
    {
        var store = new DashboardStore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Reports:Dashboards"] = Path.Combine(folder, "d.json") }).Build(), new FakeEnvironment());
        var (dana, eli, boss) = (new UserAccess("דנה", false, null), new UserAccess("אלי", false, null), new UserAccess("מנהל", true, null));
        var d = store.Save(new(Guid.Empty, " לוח ", tiles, Refresh: 5), dana); Equal("לוח|דנה|6", $"{d.Name}|{store.Get(d.Id).Owner}|{store.Get(d.Id).Tiles.Count}");
        Throws("רק מי שיצר", () => store.Save(d, eli)); Throws("רק מי שיצר", () => store.Delete(d.Id, eli)); store.Save(d with { Name = "חדש" }, boss); Equal("חדש|דנה", $"{store.Get(d.Id).Name}|{store.Get(d.Id).Owner}");
        Throws("לתת שם", () => store.Save(d with { Name = " " }, dana)); Throws("24", () => store.Save(d with { Tiles = Enumerable.Repeat(tiles[0], 25).ToList() }, dana));
        store.Delete(d.Id, dana); Equal(0, store.All.Count); File.WriteAllText(Path.Combine(folder, "d.json"), "{"); Throws("פגום", () => store.Save(d with { Id = Guid.Empty }, dana));
    }
    finally { Directory.Delete(folder, true); }
});

await Sync("המדריך למשתמש תואם לממשק", () =>
{
    static string Read(string name) { using var r = new StreamReader(typeof(ReportServer).Assembly.GetManifestResourceStream("ReportGenerator.Web.wwwroot." + name)!); return r.ReadToEnd(); }
    var (help, ui) = (Read("help.js"), Read("app.js") + Read("views.js") + Read("dashboard.js") + Read("report.html") + Read("index.html")); help = help[help.IndexOf("const HELP = ")..help.IndexOf("// ---- החלון ----")];
    var ids = Regex.Matches(help, "\\{ id: \"(\\w+)\"").Select(m => m.Groups[1].Value).ToList(); Equal(ids.Count, ids.Distinct().Count());
    Equal("", string.Join(", ", Regex.Matches(help, @"\*\*([^*]+)\*\*").Select(m => m.Groups[1].Value).Distinct().Where(x => !ui.Contains($"\"{x}\"") && !ui.Contains($">{x}<"))));
    Equal("", string.Join(", ", Regex.Matches(help, @"\[\[(\w+)\|").Select(m => m.Groups[1].Value).Distinct().Except(ids)));
});

// ---- קבצים כטבלאות ----
byte[] Utf(string t) => System.Text.Encoding.UTF8.GetBytes(t);
string Shape(FileGrid g) => string.Join("|", g.Names) + " / " + string.Join(" / ", g.Rows.Select(x => string.Join("|", x.Select(v => v ?? "-"))));
byte[] Xlsx(params (string Path, string Xml)[] parts) { var m = new MemoryStream(); using (var z = new System.IO.Compression.ZipArchive(m, System.IO.Compression.ZipArchiveMode.Create, true)) foreach (var (path, xml) in parts) { using var w = new StreamWriter(z.CreateEntry(path).Open()); w.Write(xml); } return m.ToArray(); }
await Sync("קריאת קובץ טקסט", () =>
{
    Equal("שם|סכום / כהן, דנה|1,250.50 / לוי \"יוסי\"|-", Shape(FileReader.Read(Utf("שם,סכום\r\n\"כהן, דנה\",\"1,250.50\"\r\n\"לוי \"\"יוסי\"\"\",\r\n\r\n"), "a.csv")));
    System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    Equal("עיר|קוד / חיפה|01", Shape(FileReader.Read(System.Text.Encoding.GetEncoding(1255).GetBytes("עיר;קוד\nחיפה;01"), "a.txt")));
    var g = FileReader.Read(Utf("דוח שכר\n\nא\tב\tא\n1\t2\t3"), "a.tsv"); Equal("א|ב|א (2) / 1|2|3", Shape(g)); Equal(3, g.Header!.Value);
    Equal("עמודה 1|עמודה 2 / 1|2 / 3|4", Shape(FileReader.Read(Utf("1,2\n3,4"), "a.csv", header: 0)));
    Equal("גובה|הערה / 12\"|x / 13|y", Shape(FileReader.Read(Utf("גובה,הערה\n12\",x\n13,y"), "a.csv")));
    Throws("לא נתמך", () => FileReader.Read([1, 0, 2, 0], "a.bin")); Throws("ריק", () => FileReader.Read([], "a.csv")); Throws("xls", () => FileReader.Read([0xD0, 0xCF, 0x11, 0xE0, 1], "a.xls"));
});
await Sync("קריאת XML ו-JSON", () =>
{
    var xml = Utf("<?xml version='1.0'?><orders><order id='7'><customer><name>אורן</name></customer><line><item>א</item><qty>2</qty></line><line><item>ב</item><qty>3</qty></line></order><order id='8'><customer><name>גל</name></customer><line><item>ג</item><qty>1</qty></line></order></orders>");
    var g = FileReader.Read(xml, "a.xml"); Equal("order,order.line", string.Join(",", g.Parts)); Equal("id|customer.name / 7|אורן / 8|גל", Shape(g));
    Equal("order.id|order.customer.name|item|qty / 7|אורן|א|2 / 7|אורן|ב|3 / 8|גל|ג|1", Shape(FileReader.Read(xml, "a.xml", "order.line")));
    Throws("לא תקין", () => FileReader.Read(Utf("<a><b></a>"), "a.xml")); Throws("לא תקין", () => FileReader.Read(Utf("<!DOCTYPE a [<!ENTITY x 'y'>]><a>&x;</a>"), "a.xml"));
    Equal("id|n.a|tags|ok / 1|2.5|x, y|true / 2|-|-|-", Shape(FileReader.Read(Utf("[{\"id\":1,\"n\":{\"a\":2.5},\"tags\":[\"x\",\"y\"],\"ok\":true},{\"id\":2}]"), "a.json")));
    Equal("a / 1 / 2", Shape(FileReader.Read(Utf("{\"total\":2,\"data\":{\"rows\":[{\"a\":1},{\"a\":2}]}}"), "a.json"))); Equal("a / 1 / 2", Shape(FileReader.Read(Utf("{\"a\":1}\n{\"a\":2}\n"), "a.json"))); Equal("x|y / 1|2", Shape(FileReader.Read(Utf("[[\"x\",\"y\"],[1,2]]"), "a.json")));
    Throws("לא תקין", () => FileReader.Read(Utf("{\"a\":"), "a.json"));
});
await Sync("קריאת Excel", () =>
{
    const string main = "xmlns='http://schemas.openxmlformats.org/spreadsheetml/2006/main'", rel = "xmlns:r='http://schemas.openxmlformats.org/officeDocument/2006/relationships'";
    var book = Xlsx(("xl/workbook.xml", $"<workbook {main} {rel}><sheets><sheet name='ראשון' sheetId='1' r:id='r1'/><sheet name='שני' sheetId='2' r:id='r2'/><sheet name='סודי' state='hidden' sheetId='3' r:id='r2'/></sheets></workbook>"),
        ("xl/_rels/workbook.xml.rels", "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='r1' Target='worksheets/sheet1.xml'/><Relationship Id='r2' Target='/xl/worksheets/sheet2.xml'/></Relationships>"),
        ("xl/sharedStrings.xml", $"<sst {main}><si><t>שם</t></si><si><r><t>דנה</t></r><r><t> לוי</t></r></si></sst>"),
        ("xl/styles.xml", $"<styleSheet {main}><numFmts><numFmt numFmtId='164' formatCode='dd/mm/yyyy'/><numFmt numFmtId='165' formatCode='[h]:mm'/><numFmt numFmtId='166' formatCode='#,##0.00 &quot;ds&quot;'/></numFmts><cellStyleXfs><xf numFmtId='14'/></cellStyleXfs><cellXfs><xf numFmtId='0'/><xf numFmtId='164'/><xf numFmtId='165'/><xf numFmtId='166'/></cellXfs></styleSheet>"),
        ("xl/worksheets/sheet1.xml", $"<worksheet {main}><sheetData><row r='2'><c r='A2' t='s'><v>0</v></c><c r='B2' t='inlineStr'><is><t>תאריך</t></is></c><c r='C2' t='str'><v>שעות</v></c><c r='E2' t='str'><v>סכום</v></c></row><row r='3'><c r='A3' t='s'><v>1</v></c><c r='B3' s='1'><v>46387</v></c><c r='C3' s='2'><v>1.0625</v></c><c r='D3' t='e'><v>#N/A</v></c><c r='E3' s='3'><v>0.30000000000000004</v></c></row></sheetData></worksheet>"),
        ("xl/worksheets/sheet2.xml", $"<worksheet {main}><sheetData><row><c t='b'><v>1</v></c></row></sheetData></worksheet>"));
    var g = FileReader.Read(book, "a.xlsx"); Equal("שם|תאריך|שעות|עמודה 4|סכום / דנה לוי|2026-12-31|25:30|-|0.3", Shape(g)); Equal("ראשון,שני", string.Join(",", g.Parts)); Equal(2, g.Header!.Value);
    Equal("עמודה 1 / true", Shape(FileReader.Read(book, "a.xlsx", "שני", 0))); Throws("לא נמצא", () => FileReader.Read(book, "a.xlsx", "סודי"));
});
await Sync("סוגי העמודות של קובץ", () =>
{
    string Kinds(params string?[] v) => FileTypes.Guess(v).ToString();
    Equal("Integer,Text,Decimal,Decimal,Date,Date,Boolean,Text,Text,Text", string.Join(",", Kinds("1", null, "-20"), Kinds("012", "5"), Kinds("1", "2.5"), Kinds("1,234", "1,234,567.8"), Kinds("31/12/2026", "1.2.26"), Kinds("2026-12-31T10:00:00+02:00", "2026-01-01"), Kinds("true", "FALSE"), Kinds(null, null), Kinds("1", "x"), Kinds("12/31/2026")));
    var grid = FileReader.Read(Utf("קוד,סכום,יום,הערה\n1,\"1,000.25\",31/12/2026,א\nx,2,1/2/2026 08:30,ב"), "a.csv");
    var (columns, text, bad) = FileTypes.Convert(grid, [FieldKind.Integer, FieldKind.Decimal, FieldKind.Date, null]);
    Equal("[[1,1000.25,\"2026-12-31\"],[null,2,\"2026-02-01T08:30:00\"]]", text); Equal(1, bad); Equal("bigint,decimal(28, 2),datetime2(0)", string.Join(",", columns.Select(c => c.Declared)));
});
FileRows Loaded(string text, string name = "a.csv") { var g = FileReader.Read(Utf(text), name); var (c, j, _) = FileTypes.Convert(g, g.Names.Select((_, i) => (FieldKind?)FileTypes.Guess(g.Rows.Select(r => r[i]))).ToList()); return new FileRows("0a1b", c, () => j); }
Table AsTable(string name, FileRows f) => new(FileRows.Schema, name, false, f.Columns.Select(c => new Column(c.Name, c.SqlType, c.Kind, false)).ToList()) { File = f };
await Sync("קובץ בתוך שאילתה", () =>
{
    var withFile = schema.WithFiles([AsTable("יעדים 26", Loaded("לקוח,יעד\n1,100\n2,50"))], new Dictionary<string, NumberDate>(), [new("קובץ.יעדים 26", "dbo.Customers", [new("לקוח", "CustomerId")])]);
    ReportDefinition r = new(null, [F("Customers", "Name"), new("קובץ.יעדים 26", "יעד")], Filters: [new("קובץ.יעדים 26", "יעד", FilterOperator.Greater, "60")]); var plan = JoinPlanner.Plan(withFile, r);
    var q = SqlBuilder.Build(withFile, r, plan, 10); Contains("(SELECT * FROM OPENJSON(@file_0a1b) WITH ([לקוח] bigint '$[0]', [יעד] bigint '$[1]') AS f0)", q.Sql); Equal("[[1,100],[2,50]]", (string)q.Parameters["@file_0a1b"]);
    var (editable, _) = SqlBuilder.BuildEditable(withFile, r, plan); Contains("[קובץ].[יעדים 26] AS t", editable);
    var (sql, files) = FileTypes.Expand(withFile, editable); Equal(1, files.Count); Contains("AS f0) AS t", sql);
    Contains("AS f0) AS [יעדים 26] WHERE", FileTypes.Expand(withFile, "SELECT * FROM קובץ.[יעדים 26] WHERE 1 = 1").Sql); Equal("SELECT * FROM [קובץ].[אחר]", FileTypes.Expand(withFile, "SELECT * FROM [קובץ].[אחר]").Sql);
});
await Test("שמירה, החלפה והרשאות של קבצים", async () =>
{
    var folder = Directory.CreateTempSubdirectory().FullName;
    try
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Files:Folder"] = folder }).Build(); var store = new FileStore(settings, new FakeEnvironment());
        UserAccess dana = new("דנה", false, null), yossi = new("יוסי", false, null);
        var (t, _) = store.Save(Utf("קוד,סכום\n007,5"), "שכר.csv", null, null, null, null, false, null, dana); Equal("שכר", t.Name);
        Equal(1, store.Tables(dana).Count); Equal(0, store.Tables(yossi).Count); Equal(1, store.Tables(UserAccess.Full).Count);
        Throws("רק מי שטען", () => store.Delete(t.Id, yossi)); Throws("כבר קיימת", () => store.Save(Utf("a\n1"), "שכר.csv", null, null, null, null, false, null, yossi));
        var (next, _) = store.Save(Utf("קוד,סכום\n8,6\n9,7"), "חדש.csv", null, null, null, null, true, t.Id, dana); Equal("שכר", next.Name); Equal(FieldKind.Text, next.Columns[0].Kind); Equal(true, next.Version != t.Version);
        Equal("[[\"8\",6],[\"9\",7]]", store.Tables(yossi)[0].File!.Json()); Equal(2, Directory.GetFiles(folder).Length); Equal(1, new FileStore(settings, new FakeEnvironment()).List(yossi).Count);
        store.Delete(t.Id, dana); Equal(0, Directory.GetFiles(folder).Length);
    }
    finally { Directory.Delete(folder, true); }
    await Task.CompletedTask;
});

// ---- תנאים מקוננים ----
ReportFilter Cond(string column, FilterOperator op, string? value = null, int group = 0, string? parameter = null) => new("dbo.Orders", column, op, value, parameter, Group: group);
await Sync("תנאים מקוננים", () =>
{
    ReportDefinition r = new(null, [F("Orders", "OrderId")], Filters: [Cond("OrderId", FilterOperator.Greater, "1"), Cond("OrderId", FilterOperator.Equal, "2", 1), Cond("CustomerId", FilterOperator.Equal, "3", 2), Cond("OrderId", FilterOperator.Less, "9", 2)], FilterGroups: [new(1, 0, GroupMode.Any), new(2, 1)]);
    Contains("WHERE t0.[OrderId] > @p0\n  AND (t0.[OrderId] = @p1 OR (t0.[CustomerId] = @p2 AND t0.[OrderId] < @p3))", Build(r).Sql);
    Contains("WHERE (t0.[OrderId] > @p0 OR (t0", Build(r with { FilterGroups = [new(0, 0, GroupMode.Any), .. r.FilterGroups!] }).Sql);
    Contains("(CASE WHEN (t0.[CustomerId] = @p2 OR t0.[OrderId] < @p3) THEN 0 ELSE 1 END = 1)", Build(r with { FilterGroups = [new(1, 0, GroupMode.Any), new(2, 1, GroupMode.None)] }).Sql);
    foreach (var broken in new FilterGroup[][] { [new(1)], [new(1, 2), new(2, 1)], [new(1), new(1), new(2)], [new(1, 7), new(2)] }) Throws("לא תקינות", () => Build(r with { FilterGroups = broken }));
    // פרמטר ריק מוציא את התנאי מתוך ה"או", ולא הופך את כולו לאמת
    ReportDefinition p = new(null, [F("Orders", "OrderId")], Filters: [Cond("OrderId", FilterOperator.Equal, null, 1, "a"), Cond("CustomerId", FilterOperator.Equal, "3", 1)], Parameters: [new("a", null, FieldKind.Integer)], FilterGroups: [new(1, 0, GroupMode.Any)]);
    Contains("WHERE t0.[CustomerId] = @p0", Build(ParameterResolver.ApplyToFilters(p, ParameterResolver.Resolve(p, null))).Sql);
    Contains("WHERE ((@a IS NOT NULL AND t0.[OrderId] = @a) OR t0.[CustomerId] = 3)", SqlBuilder.BuildEditable(schema, p, JoinPlanner.Plan(schema, p)).Sql);
    var both = p with { Filters = [p.Filters![0], Cond("CustomerId", FilterOperator.Equal, null, 1, "b")], Parameters = [.. p.Parameters!, new("b", null, FieldKind.Integer)] };
    Contains("WHERE ((@a IS NULL AND @b IS NULL) OR ((@a IS NOT NULL AND", SqlBuilder.BuildEditable(schema, both, JoinPlanner.Plan(schema, both)).Sql);
});

await Sync("שדות ותנאים לא פעילים", () =>
{
    ReportDefinition r = new(null, [F("Orders", "OrderId") with { Disabled = true }, F("Customers", "Name"), F("Orders", "OrderDate"), F("Products", "ProductName") with { Disabled = true }], Sorts: [new(0), new(2, true)], Totals: [new(0, Summary.Count), new(1, Summary.Count)],
        Groups: [new(0), new(1, false, [new(2), new(0)], [new(3)])], Letter: new(Guid.Empty, 2), Filters: [Cond("OrderId", FilterOperator.Equal, null, 1) with { Disabled = true }, Cond("CustomerId", FilterOperator.Equal, "3")],
        FilterGroups: [new(1, 0, GroupMode.Any)], Parameters: [new("a", null, FieldKind.Integer, Required: true)]);
    var a = r.Active(); Equal("Name,OrderDate", string.Join(",", a.Fields.Select(f => f.Column))); Equal(1, a.Sorts!.Single().Field); Equal(0, a.Totals!.Single().Field); Equal(1, a.Letter!.By!.Value);
    var g = a.Groups!.Single(); Equal(0, g.Field); Equal(1, g.Header!.Single().Field); Equal(0, g.Footer!.Count);
    var sql = Build(a).Sql; Equal(false, sql.Contains("Products") || sql.Contains("[OrderId] =")); Contains("WHERE t0.[CustomerId] = @p0", sql.Replace("t1.[CustomerId] = @p0", "t0.[CustomerId] = @p0")); Equal(true, ReferenceEquals(a, a.Active()));
    Throws("כל השדות", () => (r with { Fields = r.Fields.Select(f => f with { Disabled = true }).ToList() }).Active()); Throws("למכתבים", () => (r with { Letter = new(Guid.Empty, 0) }).Active());
    // פרמטר חובה שרק תנאי לא פעיל משתמש בו לא עוצר את ההרצה
    var off = Cond("OrderId", FilterOperator.Equal, null, 0, "a") with { Disabled = true }; Equal(false, (r with { Filters = [off] }).Active().Parameters![0].Required);
    Equal(true, (r with { Filters = [off, off with { Disabled = false }] }).Active().Parameters![0].Required);
    // עמודה לא פעילה של פרוצדורה או שאילתה לא חוזרת כעמודה חדשה, וההגדרה נשמרת ונקראת
    var data = new ReportResult([new("א", FieldKind.Integer, new()), new("ב", FieldKind.Integer, new()), new("ג", FieldKind.Integer, new())], [[1, 2, 3]], false);
    var own = new ReportDefinition(null, [new("", "ב", Disabled: true), new("", "א")], Sql: "SELECT 1").Active(); Equal("א,ג", string.Join(",", data.MatchByName(own.Fields, own.Inactive).Columns.Select(c => c.Header)));
    var back = JsonSerializer.Deserialize<ReportDefinition>(JsonSerializer.Serialize(r, Json.Options), Json.Options)!; Equal(true, back.Fields[0].Disabled && back.Filters![0].Disabled);
});

await Sync("תיאור של קוד מביא איתו את הטבלה של הקוד", () =>
{
    ReportDefinition name = new(null, [F("Customers", "Name") with { Via = "dbo.Orders" }]); var plan = JoinPlanner.Plan(schema, name);
    Equal("dbo.Orders", plan.Root); Equal("dbo.Customers", plan.Steps.Single().Right); Equal("dbo.Customers", JoinPlanner.Plan(schema, new(null, [F("Customers", "Name")])).Root);
    var back = JsonSerializer.Deserialize<ReportDefinition>(JsonSerializer.Serialize(name, Json.Options), Json.Options)!; Equal("dbo.Orders", back.Fields[0].Via);
});

await Sync("שורת הפקודה של הפעלה מבחוץ", () =>
{
    var r = ExternalRun.Parse(["--report", " דוח א ", "--param", "חודש=2026-12", "--param", "@עיר=א=ב", "--param", "x=1", "--param", "X=2", "--param", "ריק=", "--output", "a b.XLSX", "--last"]);
    Equal("דוח א", r.Report); Equal("2026-12|א=ב|[\"1\",\"2\"]|", string.Join("|", r.Values.Values)); Equal("xlsx", r.Format); Equal(true, r.Last && r.Run);
    Equal("csv", ExternalRun.Parse(["--report", "a", "--output", "a.txt", "--format", "CSV"]).Format);
    var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(ExternalRun.Parse(["--report", "א&ב", "--param", "ע ר=a&b=c", "--no-run", "--database", "d"]).Query()); Equal("א&ב", q["report"].ToString()); Equal("a&b=c", q["p.ע ר"].ToString()); Equal("0", q["run"].ToString()); Equal("d", q["database"].ToString()); Equal(false, q.ContainsKey("last"));
    foreach (var (args, why) in new (string[], string)[] { (["--report"], "חסר ערך"), (["--param", "a=1"], "חסר שם"), (["--report", "a", "--param", "b"], "שם=ערך"), (["--report", "a", "--output", "x.doc"], "סוג הקובץ"), (["--report", "a", "--outptu", "x"], "לא מוכרת") }) Throws(why, () => ExternalRun.Parse(args));
});

await Sync("CTE כטבלה של הדוח", () =>
{
    string Sql(ReportDefinition r) { var x = schema.WithCtes(r.Ctes); return SqlBuilder.Build(x, r, JoinPlanner.Plan(x, r), 100).Sql; }
    Cte totals = new("סכומים", "SELECT OrderId, SUM(Amount) AS Total FROM dbo.Payments WHERE Amount > @min GROUP BY OrderId;", [new("OrderId", "int"), new("Total", "decimal"), new("g", "geography")]), other = new("other", "SELECT 1 AS סכומים", [new("סכומים", "int")]);
    var r = new ReportDefinition(null, [F("Orders", "OrderId"), new("CTE.סכומים", "Total")], [new("dbo.Orders", "CTE.סכומים", null, [new("OrderId", "OrderId")], JoinType.Inner)], [new("CTE.סכומים", "Total", FilterOperator.Greater, "5")], Ctes: [other, totals]);
    var sql = Sql(r); Equal(true, sql.StartsWith("WITH [סכומים] AS (\nSELECT OrderId")); Contains("INNER JOIN [סכומים] AS t1 ON t0.[OrderId] = t1.[OrderId]", sql); Equal(false, sql.Contains("other")); Equal(false, sql.Contains(";"));
    // CTE שמשתמש בקודם לו, ו-CTE שפונה לעצמו
    Cte days = new("d", "SELECT 1 AS n UNION ALL SELECT n + 1 FROM d WHERE n < 500", [new("n", "int")]), top = new("top", "SELECT n FROM [d]", [new("n", "int")]);
    sql = Sql(new(null, [new("CTE.top", "n")], Ctes: [days, top])); Contains("WITH [d] AS (", sql); Contains("),\n[top] AS (", sql); Contains("MAXRECURSION", sql);
    var s2 = schema.WithCtes(r.Ctes); Contains("WITH [סכומים]", SqlBuilder.BuildCount(s2, r, JoinPlanner.Plan(s2, r)).Sql); Contains("WITH [סכומים]", SqlBuilder.BuildEditable(s2, r, JoinPlanner.Plan(s2, r)).Sql); SqlGuard.Check(SqlBuilder.BuildEditable(s2, r, JoinPlanner.Plan(s2, r)).Sql);
    Equal(false, Build(new(null, [F("Orders", "OrderId")])).Sql.Contains("WITH"));
    // הטקסט לא יכול לצאת מהסוגריים שעוטפים אותו
    foreach (var (bad, why) in new[] { ("SELECT 1 AS Total) SELECT 1 --", "סוגר"), ("SELECT 1 AS Total; SELECT 2", "SELECT אחת"), ("DELETE t", "להתחיל"), ("SELECT 1 AS Total INTO x", "INTO"), ("WITH a AS (SELECT 1 b) SELECT b FROM a", "בלי WITH"), ("SELECT 1 /* ", "ההערה"), ("SELECT 1 AS Total; -- x", "להסיר") })
        Throws(why, () => Sql(r with { Ctes = [totals with { Sql = bad }] }));
    Throws("לא תקין", () => schema.WithCtes([new("a]", "SELECT 1 x")])); Throws("שתי", () => schema.WithCtes([new("a", ""), new("A", "")]));
    Equal(totals.Name, JsonSerializer.Deserialize<ReportDefinition>(JsonSerializer.Serialize(r, Json.Options), Json.Options)!.Ctes![1].Name);
});

await Sync("סקריפט של כמה פקודות", () =>
{
    var (sql, names, calls) = SqlScript.Check("SET NOCOUNT ON\nGO\nDECLARE @a int = @from, @t TABLE (x int);\nINSERT @t SELECT 1; -- GO\n go \nSELECT 'GO\nGO' AS [GO], @A, @to FROM @t\nEXEC dbo.p @name = @x, @@SPID");
    Equal("from,to,x", string.Join(",", names)); Equal("p", calls.Single().Name); Equal(8, sql.Split('\n').Length); Contains("'GO\nGO'", sql); Equal(false, sql.Contains("\n go "));
    Equal("", string.Join(",", SqlScript.Check("DECLARE @a int = 1, @b decimal(5, 2) SELECT @a, @b SELECT * INTO #x FROM t; DROP TABLE #x").Parameters));
    foreach (var (bad, why) in new[] { ("UPDATE dbo.t SET a = 1", "UPDATE dbo.t"), ("SELECT 1\nGO\nDROP TABLE t", "DROP t"), ("BEGIN TRAN; SELECT 1; COMMIT", "ממילא רץ"), ("EXEC('x')", "דינמי"), ("SELECT 1\nGO 5", "חוזרת"), ("DECLARE @a int\nGO\nDECLARE @a int", "פעמיים"), ("  ;", "ריק"), ("USE x; SELECT 1", "USE"), ("SELECT 'x", "חסר") }) Throws(why, () => SqlScript.Check(bad));
});

await Sync("קריאת קובץ SQL", () =>
{
    var f = ScriptReader.Read("\uFEFFUSE [Pay roll]\r\nGO\r\nSET NOCOUNT ON\r\nDECLARE @from date = '20260131', @n int = 5, @r decimal(5,2) = -1.50, @name nvarchar(50) = N'או''ם', @unused int\r\n-- הזמנות לפי עיר\r\nSELECT OrderId FROM dbo.Orders WHERE OrderDate >= @from AND OrderId > @n;\r\n/* תשלומים */\r\nWITH x AS (SELECT 1 a) SELECT a FROM x UNION ALL SELECT @r\r\nGO\r\nSELECT @name, @new;");
    Equal(null, f.Batch); Equal("Pay roll", f.Database); Equal(3, f.Queries.Count); Equal("הזמנות לפי עיר,תשלומים,", string.Join(",", f.Queries.Select(q => q.Name)));
    Equal("from=2026-01-31,n=5,r=-1.50,name=או'ם,new=", string.Join(",", f.Parameters.Select(p => $"{p.Name}={p.Default}"))); Equal(FieldKind.Date, f.Parameters[0].Kind); Equal(true, f.Queries[1].Sql.StartsWith("WITH x") && f.Queries[1].Sql.EndsWith("@r"));
    f = ScriptReader.Read("USE db\nGO\nDECLARE @d date = GETDATE()\nSELECT Id INTO #a FROM t\nSELECT * FROM #a WHERE x = @p"); Contains("DECLARE", f.Batch ?? ""); Equal("db,p", f.Database + "," + f.Parameters.Single().Name); Equal(true, f.Sql.StartsWith("DECLARE"));
    Contains("INTO", ScriptReader.Read("SELECT 1 a INTO #a; SELECT * FROM #a").Batch ?? ""); Contains("משתנה", ScriptReader.Read("DECLARE @a int; SELECT @a = 1; SELECT @a").Batch ?? "");
    Throws("UPDATE t", () => ScriptReader.Read("SELECT 1; UPDATE t SET a = 1")); Throws("כמה מסדי", () => ScriptReader.Read("USE a; SELECT 1; USE b; SELECT 2")); Throws("ריק", () => ScriptReader.Read(" -- x"));
});

await Sync("דוח מתוך שאילתת SQL", () =>
{
    ReportDefinition Import(string sql, params ReportParameter[] p) => SqlImport.Build(schema, sql, p);
    var r = Import("SELECT c.Name AS [שם לקוח], o.OrderDate, SUM(l.LineTotal) total, COUNT(*) FROM dbo.Orders o WITH (NOLOCK) JOIN Customers AS c ON c.CustomerId = o.CustomerId INNER JOIN OrderLines l ON l.OrderId = o.OrderId WHERE o.OrderDate >= '20260101' AND o.OrderDate < @to AND c.Name LIKE N'%א''%' AND l.LineTotal BETWEEN -1.5 AND 10 AND o.CreatedBy IS NOT NULL AND c.City <> 'x' GROUP BY c.Name, o.OrderDate ORDER BY total DESC, 1;", new ReportParameter("to", null, FieldKind.Date, "2026-12-31"));
    Equal("dbo.Customers.Name:שם לקוח,dbo.Orders.OrderDate:,dbo.OrderLines.LineTotal:total,dbo.Orders.OrderId:מספר OrderId", string.Join(",", r.Fields.Select(f => $"{f.Table}.{f.Column}:{f.Header}")));
    Equal("GreaterOrEqual:20260101,Less:,Contains:א',GreaterOrEqual:-1.5,LessOrEqual:10,IsNotEmpty:,NotEqual:x", string.Join(",", r.Filters!.Select(f => $"{f.Operator}:{f.Value}"))); Equal(true, r.Parameters![0].Required); Equal("2D,0", string.Join(",", r.Sorts!.Select(s => s.Field + (s.Descending ? "D" : ""))));
    Equal(true, r.Links!.All(l => l.Type == JoinType.Inner)); Equal(2, r.Links!.Count);
    // הקישור של ה-SQL גובר על המפתח של המסד
    r = Import("SELECT OrderId, e.FullName FROM Orders LEFT OUTER JOIN Employees e ON e.EmployeeId = ApprovedBy"); Contains("LEFT JOIN [dbo].[Employees] AS t1 ON t0.[ApprovedBy] = t1.[EmployeeId]", Build(r).Sql);
    Equal(3, Import("SELECT * FROM dbo.Customers").Fields.Count); Equal(4, Import("SELECT p.Amount, c.* FROM Customers c CROSS JOIN Payments p").Fields.Count); Equal("Odd]Name", Import("SELECT [Odd]]Name] FROM Products").Fields[0].Column);
    Equal(FieldKind.Integer, Import("SELECT OrderId FROM Orders WHERE OrderId = @x", new ReportParameter("x")).Parameters![0].Kind);
    foreach (var (sql, why) in new[]
    {
        ("SELECT TOP 5 Name FROM Customers", "TOP"), ("SELECT DISTINCT City FROM Customers", "DISTINCT"), ("SELECT City FROM Customers GROUP BY City", "בלי סיכום"), ("SELECT City, COUNT(Name) FROM Customers GROUP BY City, Name", "תואם"), ("SELECT Name FROM Customers UNION SELECT FullName FROM Employees", "UNION"),
        ("SELECT UPPER(Name) FROM Customers", "UPPER"), ("SELECT OrderId + 1 FROM Orders", "ביטוי"), ("SELECT Name FROM Customers WHERE City = 'a' OR City = 'b'", "OR"), ("SELECT Name FROM Customers WHERE (City = 'a')", "הביטוי"), ("SELECT Name FROM Customers WHERE City IS NULL", "ריק"), ("SELECT Name FROM Customers WHERE City IN ('a')", "IN"),
        ("SELECT OrderId FROM Orders WHERE OrderDate <= '20260101'", "שעה"), ("SELECT OrderId FROM Orders WHERE OrderId = CustomerId", "לביטוי"), ("SELECT OrderId FROM Orders WHERE OrderId = 5 + 1", "לביטוי"), ("SELECT a.Name FROM Customers a JOIN Customers b ON a.CustomerId = b.CustomerId", "פעמיים"), ("SELECT Name FROM Customers, Orders", "פסיק"),
        ("SELECT Name FROM Customers c RIGHT JOIN Orders o ON o.CustomerId = c.CustomerId", "RIGHT"), ("SELECT c.Name FROM Customers c JOIN Orders o ON o.CustomerId = c.CustomerId", "שאין ממנה שדה"), ("SELECT o.OrderId, c.Name FROM Customers c LEFT JOIN Orders o ON o.CustomerId = c.CustomerId", "סדר צירוף"), ("SELECT Name FROM nope", "nope"), ("SELECT Nope FROM Customers", "Nope"), ("SELECT CustomerId FROM Customers c JOIN Orders o ON 1 = 1", "הביטוי"),
        ("SELECT Name FROM Customers ORDER BY City", "מיון"), ("SELECT Name FROM other.dbo.Customers", "אחר"), ("SELECT Name FROM (SELECT 1 a) x", "תת-שאילתה"), ("SELECT AVG(OrderId) FROM Orders", "ממוצע"), ("SELECT CASE WHEN 1 = 1 THEN 1 END FROM Orders", "CASE"), ("SELECT 1", "FROM"), ("SELECT Name FROM Customers WHERE Name LIKE 'a_%'", "LIKE"), ("SELECT Name FROM Customers WHERE", "חתוכה"),
    }) Throws(why, () => Import(sql));
    var (ctes, main) = SqlImport.Split("WITH a AS (SELECT (1) AS n), [b c] AS (SELECT n FROM a) SELECT n FROM [b c]"); Equal("a=SELECT (1) AS n,b c=SELECT n FROM a", string.Join(",", ctes.Select(c => $"{c.Name}={c.Sql}"))); Equal("SELECT n FROM [b c]", main);
    var known = ctes.Select(c => c with { Columns = [new("n", "int")] }).ToList(); Equal("CTE.b c", SqlImport.Build(schema.WithCtes(known), main, [], known).Fields[0].Table);
});

await Sync("גרפים", () =>
{
    OutputColumn[] columns = [new("חברה", FieldKind.Text, new()), new("שנה", FieldKind.Integer, new()), new("סכום", FieldKind.Decimal, new()), new("יעד", FieldKind.Decimal, new())];
    Chart Build(GaugeSettings g, params object?[][] rows) => GaugeBuilder.Build(new(columns, rows, false), new(null, [], Gauges: [g]))[0].Chart!;
    object?[][] rows = [["ב", 2026, 10m, 5m], ["א", 2025, 30m, 20m], ["ב", 2025, 5m, 5m], [null, 2025, null, 1m]];
    var basic = new GaugeSettings(2, Summary.Sum, null, 0, Kind: ChartKind.Column);
    var c = Build(basic, rows);
    Equal("סכום לפי חברה", c.Title); Equal("ב,א,(ריק)", string.Join(",", c.Categories)); Equal("15,30,", string.Join(",", c.Series[0].Values));
    Equal("א,ב,(ריק)", string.Join(",", Build(basic with { ByValue = true }, rows).Categories));
    // סדרה לכל ערך: אין נתון זה לא אפס
    c = Build(basic with { SeriesBy = 1 }, rows); Equal("2026,2025", string.Join(",", c.Series.Select(s => s.Name))); Equal(null, c.Series[0].Values[1]); Equal(30.0, c.Series[1].Values[1]);
    c = Build(basic with { Second = 3 }, rows); Equal("סכום,יעד", string.Join(",", c.Series.Select(s => s.Name))); Equal(20.0, c.Series[1].Values[1]);
    Equal("2,1,0", string.Join(",", Build(basic with { Function = Summary.Count }, rows).Series[0].Values));
    // קו מסודר לפי השנה, גם כשהדוח לא
    Equal("2025,2026", string.Join(",", Build(basic with { Kind = ChartKind.Line, By = 1 }, rows).Categories));
    // עוגה: החלקים הקטנים מצורפים, והסכום נשמר
    var many = Enumerable.Range(1, 9).Select(i => new object?[] { "ח" + i, i, (decimal)i, 0m }).Append(["ח0", 0, -4m, 0m]).ToArray();
    c = Build(basic with { Kind = ChartKind.Pie }, many); Equal(6, c.Categories.Count); Equal("אחר", c.Categories[5]); Equal(45.0, c.Series[0].Values.Sum()); Equal(1, c.Notes.Count);
    c = Build(basic with { SeriesBy = 1 }, many); Equal(8, c.Series.Count); Equal(1, c.Notes.Count);
    c = Build(basic, Enumerable.Range(0, 55).Select(i => new object?[] { $"{i}", i, 1m, 1m }).ToArray()); Equal(40, c.Categories.Count); Equal(1, c.Notes.Count);
    Throws("לפי איזה שדה", () => Build(basic with { By = null }, rows)); Throws("עוגה", () => Build(basic with { Kind = ChartKind.Pie, Function = Summary.Average }, rows));
    // מוערמים, שטח, משולב ופיזור
    c = Build(basic with { Kind = ChartKind.StackedColumn, SeriesBy = 1 }, rows); Equal(2, c.Series.Count); Throws("מוערמים", () => Build(basic with { Kind = ChartKind.StackedBar, Function = Summary.Average }, rows));
    c = Build(basic with { Kind = ChartKind.PercentColumn, Second = 3 }, [["א", 1, -4m, 2m], ["ב", 1, 3m, 1m]]); Equal(null, c.Series[0].Values[0]); Equal("", c.Series[0].Texts[0]); Equal(1, c.Notes.Count);
    Equal("2025,2026", string.Join(",", Build(basic with { Kind = ChartKind.Area, By = 1 }, rows).Categories)); Equal(6, Build(basic with { Kind = ChartKind.Doughnut }, many).Categories.Count); Equal(12, Build(basic with { Kind = ChartKind.Radar }, Enumerable.Range(0, 20).Select(i => new object?[] { $"{i}", i, 1m, 1m }).ToArray()).Categories.Count);
    foreach (var k in new[] { ChartKind.Combo, ChartKind.Scatter }) { Throws("שדה נוסף", () => Build(basic with { Kind = k }, rows)); Equal(20.0, Build(basic with { Kind = k, Second = 3 }, rows).Series[1].Values[1]); }
    // דוח שנשמר לפני שהיו גרפים נשאר עם מדים
    Equal(ChartKind.Gauge, JsonSerializer.Deserialize<ReportDefinition>("""{"fields":[],"gauges":[{"field":1,"function":"sum"}]}""", Json.Options)!.Gauges![0].Kind);
});

await Sync("חודש ושנה בשני שדות", () =>
{
    var t = new Table("dbo", "Pay", false, [Col("year1", "int"), Col("month1", "int"), Col("at", "date")]); var pay = new DatabaseSchema([t], []); ReportField[] fields = [F("Pay", "month1")];
    string Sql(FilterOperator op, string? value, ReportParameter? p = null, string month = "month1", Func<ReportDefinition, string>? build = null)
    {
        var r = new ReportDefinition(null, fields, Filters: [new("dbo.Pay", month, op, value, p?.Name, p is null ? FieldKind.Month : null, YearColumn: "year1")], Parameters: p is null ? null : [p]);
        var q = build is not null ? build(r) : SqlBuilder.Build(pay, r, JoinPlanner.Plan(pay, r), 10).Sql; return q[(q.IndexOf("WHERE ") + 6)..].Trim();
    }
    Equal("(t0.[year1] = @p0 / 100 AND t0.[month1] = @p0 % 100)", Sql(FilterOperator.Equal, "2026-12")); Equal("(t0.[year1] * 100 + t0.[month1]) >= @p0", Sql(FilterOperator.GreaterOrEqual, "2026-12"));
    Equal("(@חודש IS NULL OR (t0.[year1] = YEAR(@חודש) AND t0.[month1] = MONTH(@חודש)))", Sql(FilterOperator.Equal, null, new("חודש", Kind: FieldKind.Month), build: r => SqlBuilder.BuildEditable(pay, r, JoinPlanner.Plan(pay, r)).Sql));
    Throws("מספריים", () => Sql(FilterOperator.Equal, "2026-12", month: "at"));
});

await Sync("גרפים ב-Excel", () =>
{
    OutputColumn[] columns = [new("חברה", FieldKind.Text, new()), new("שנה", FieldKind.Integer, new()), new("סכום", FieldKind.Decimal, new()), new("יעד", FieldKind.Decimal, new())];
    var rows = new ReportResult(columns, [["ב & ג", 2026, 1000.5m, 500m], ["א", 2025, 3000m, 2000m], ["ב & ג", 2025, -50m, 5m], [null, 2025, null, 1m]], true);
    var b = new GaugeSettings(2, Summary.Sum, null, 0, Kind: ChartKind.Column);
    ReportDefinition d = new(null, [], Gauges: [b with { SeriesBy = 1 }, b with { Kind = ChartKind.Bar, Second = 3 }, b with { Kind = ChartKind.Line, By = 1 }, b with { Kind = ChartKind.Pie }, b with { Kind = ChartKind.Gauge, MaxField = 3 }]);
    var (layout, sets) = (LayoutBuilder.Build(rows, d, false), GaugeBuilder.Build(rows, d)); IReadOnlyList<GaugeSet> empty = GaugeBuilder.Build(rows with { Rows = [] }, d with { Gauges = [b] });
    Dictionary<string, string> File(ExportOptions o, params IReadOnlyList<GaugeSet>[] charts)
    {
        var m = new MemoryStream(); XlsxExporter.Write(m, charts.Select((_, i) => ((string?)$"דוח {i}", layout)).ToList(), o, null, charts);
        if (Environment.GetEnvironmentVariable("CHARTS_FILE") is { } path && charts.Length == 1 && o.Charts) System.IO.File.WriteAllBytes($"{path}{charts[0].Count}.xlsx", m.ToArray());
        using var zip = new ZipArchive(m); return zip.Entries.ToDictionary(e => e.FullName, e => { using var r = new StreamReader(e.Open()); var t = r.ReadToEnd(); XDocument.Parse(t); return t; });
    }
    var f = File(new(), sets); Equal(7, f.Keys.Count(k => k.StartsWith("xl/charts/"))); Contains("name=\"גרפים\"", f["xl/workbook.xml"]); Contains("drawing2.xml", f["[Content_Types].xml"]);
    // הגרף מפנה לתאים של הגיליון, והערכים הם מספרים
    Contains("!$O$3:$O$5", f["xl/charts/chart2_1.xml"]); Contains("ב &amp; ג", f["xl/charts/chart2_1.xml"]); Contains("<c r=\"O3\" s=", f["xl/worksheets/sheet2.xml"]); Contains("<v>1000.5</v>", f["xl/worksheets/sheet2.xml"]); Contains("הגרף חלקי", f["xl/worksheets/sheet2.xml"]);
    foreach (var (i, kind) in new[] { "barChart", "barChart", "lineChart", "pieChart", "doughnutChart" }.Index()) Contains($"<c:{kind}>", f[$"xl/charts/chart2_{i + 1}.xml"]);
    var d2 = d with { Gauges = [b with { Kind = ChartKind.StackedColumn, SeriesBy = 1 }, b with { Kind = ChartKind.PercentColumn, SeriesBy = 1 }, b with { Kind = ChartKind.StackedBar, Second = 3 }, b with { Kind = ChartKind.Area, SeriesBy = 1 }, b with { Kind = ChartKind.Doughnut }, b with { Kind = ChartKind.Combo, Second = 3 }, b with { Kind = ChartKind.Scatter, Second = 3 }, b with { Kind = ChartKind.Radar, Second = 3 }] }; var sets2 = GaugeBuilder.Build(rows, d2); var f2 = File(new(), sets2);
    foreach (var (i, kind) in new[] { "\"stacked\"", "\"percentStacked\"", "\"bar\"", "areaChart", "doughnutChart", "lineChart", "scatterChart", "radarChart" }.Index()) Contains(kind, f2[$"xl/charts/chart2_{i + 1}.xml"]); Contains("<c:barChart>", f2["xl/charts/chart2_6.xml"]);
    // מה שלא נכנס בגיליון אחד ממשיך בגיליון הבא, עם אותן כותרות, והגרפים לא נכפלים
    var split = new MemoryStream(); XlsxExporter.Write(split, [("דוח", layout)], new(), null, [sets], sheetRows: 3);
    using (var zip = new ZipArchive(split)) { string Part(string n) { using var r = new StreamReader(zip.GetEntry(n)!.Open()); return r.ReadToEnd(); } Equal(3, zip.Entries.Count(e => e.FullName.StartsWith("xl/worksheets/sheet"))); Contains("name=\"דוח (2)\"", Part("xl/workbook.xml")); Contains("name=\"גרפים\"", Part("xl/workbook.xml")); Contains("סכום", Part("xl/worksheets/sheet2.xml")); Equal(2, Regex.Matches(Part("xl/worksheets/sheet2.xml"), "<row").Count); }
    Equal(false, File(new(Charts: false), sets).Keys.Any(k => k.Contains("chart"))); Equal(false, File(new(), [])["xl/workbook.xml"].Contains("גרפים"));
    f = File(new(), sets, [], empty); Contains("גרפים - דוח 0", f["xl/workbook.xml"]); Equal(false, f["xl/workbook.xml"].Contains("גרפים - דוח 1")); Equal(true, f["xl/worksheets/sheet5.xml"].Contains("אין נתונים") && !f["xl/worksheets/sheet5.xml"].Contains("drawing"));
});

await Sync("מדים", () =>
{
    var columns = new OutputColumn[] { new("חברה", FieldKind.Text, new()), new("מכירות", FieldKind.Decimal, new(Thousands: true)), new("יעד", FieldKind.Integer, new()) };
    var rows = new ReportResult(columns, [["א", 600m, 1000], ["ב", 90m, 100], ["א", 300m, 1000], ["ג", null, null]], false);
    GaugeSet One(GaugeSettings g, ReportResult? r = null) => GaugeBuilder.Build(r ?? rows, new(null, [], Gauges: [g])).Single(); string Show(GaugeSet s) => string.Join(" / ", s.Gauges.Select(g => $"{g.Group}|{g.Text}|{g.MaxText}|{g.Percent?.ToString(System.Globalization.CultureInfo.InvariantCulture)}|{g.Level}"));
    Equal("|990.00|1,000|99|Good", Show(One(new(1)))); Equal("א|900.00|2,000|45|Bad / ב|90.00|100|90|Good / ג|אין נתונים|אין יעד||None", Show(One(new(1, By: 0, MaxField: 2))));
    Equal("|990.00|500|198|Bad", Show(One(new(1, Max: 500, LowIsGood: true)))); Equal(1.0, One(new(1, Max: 500)).Gauges[0].Position!.Value); Equal("|330.00|500|66|None", Show(One(new(1, Summary.Average, Low: null))));
    Equal("|4|5|80|Good", Show(One(new(0, Summary.Count)))); Equal("מספר חברה", One(new(0, Summary.Count)).Gauges[0].Title); Equal("Good,Middle,Bad", string.Join(",", One(new(1, LowIsGood: true)).Gauges[0].Zones.Select(z => z.Level))); Equal(true, One(new(1), rows with { Truncated = true }).Partial);
    Equal("|אין נתונים|1||None", Show(One(new(1), rows with { Rows = [] }))); Equal(2, One(new(1, By: 0), rows with { Rows = Enumerable.Range(0, 50).Select(i => new object?[] { "x" + i, 1m, 1 }).ToList() }).More);
    Throws("מספרי", () => One(new(0))); Throws("לא נמצא בדוח", () => One(new(7))); Throws("0 ל-100", () => One(new(1, Low: 90, High: 80))); Throws("גדול מההתחלה", () => One(new(1, Max: 0)));
    ReportDefinition r = new(null, [F("Orders", "OrderId") with { Disabled = true }, F("Customers", "Name"), F("Products", "Price")], Gauges: [new(2, By: 1), new(2, By: 0), new(0)]); var g = r.Active().Gauges!.Single(); Equal(1, g.Field); Equal(0, g.By!.Value);
    Equal(3, JsonSerializer.Deserialize<ReportDefinition>(JsonSerializer.Serialize(r, Json.Options), Json.Options)!.Gauges!.Count);
});

// ---- שדות שמסכמים טבלה אחרת ----
ReportField Summed(string name, CalcTable c) => new("", name, Calc: c);
CalcTable lines = new("dbo.OrderLines", CalcFunction.Sum, [new("LineTotal")], [new("OrderId", "dbo.Orders", "OrderId")]);
await Sync("סיכום של טבלה אחרת ב-SQL", () =>
{
    var q = Build(new(null, [F("Orders", "OrderId"), Summed("סך", lines), Summed("שורות", lines with { Function = CalcFunction.Count, Values = null })], Filters: [new("dbo.Orders", "OrderId", FilterOperator.Greater, "5")]));
    Contains("OUTER APPLY (SELECT SUM(s.[LineTotal]) AS [v0], COUNT_BIG(*) AS [v1] FROM [dbo].[OrderLines] AS s WHERE s.[OrderId] = t0.[OrderId]) AS a0", q.Sql);
    Equal(1, Regex.Matches(q.Sql, "OUTER APPLY").Count); Equal(0, Regex.Matches(q.Sql, "JOIN").Count); Contains("a0.[v1] AS [c2]", q.Sql); Equal(FieldKind.Decimal, q.Columns[1].Kind); Equal(FieldKind.Integer, q.Columns[2].Kind);
    // חיבור וחיסור של עמודות, תנאי עם פרמטר, ופריסה לפי ערכים בשאילתה אחת
    var spread = lines with { Values = [new("LineTotal"), new("LineNumber", true)], Conditions = [new("", "LineNumber", FilterOperator.Less, Parameter: "n")], Spread = new("ProductId", ["1", "2"]) };
    ReportDefinition r = new(null, [F("Orders", "OrderId"), Summed("1", spread with { Pick = new(["1"]) }), Summed("2", spread with { Pick = new(["2"]) }), Summed("הפרש", spread with { Pick = new(["2"], ["1"]) })], Parameters: [new("n", null, FieldKind.Integer)]);
    q = Build(ParameterResolver.ApplyToFilters(r, ParameterResolver.Resolve(r, new Dictionary<string, string?> { ["n"] = "9" }))); Equal(1, Regex.Matches(q.Sql, "OUTER APPLY").Count);
    Contains("(ISNULL(s.[LineTotal], 0) - ISNULL(s.[LineNumber], 0))", q.Sql); Contains("s.[LineNumber] < @p", q.Sql); Contains("s.[ProductId] IN (@p", q.Sql); Equal(0, Regex.Matches(Build(ParameterResolver.ApplyToFilters(r, ParameterResolver.Resolve(r, null))).Sql, "<").Count);
    var (sql, names) = SqlBuilder.BuildEditable(schema, r with { Filters = [new("dbo.Orders", "OrderId", FilterOperator.Greater, "5")] }, JoinPlanner.Plan(schema, r)); Equal(4, names.Count); Contains("(@n IS NULL OR s.[LineNumber] < @n)", sql); Contains(") AS a0\nWHERE", sql); if (sql.Contains("@p")) throw new Exception(sql);
    // בדוח מקובץ השדה נכנס ל-GROUP BY, או מסוכם
    Contains("GROUP BY a0.[v0]", Build(new(null, [Summed("סך", lines), F("Orders", "OrderId", Aggregate.Count)])).Sql); Contains("SUM(a0.[v0])", Build(new(null, [F("Orders", "CustomerId"), Summed("סך", lines) with { Aggregate = Aggregate.Sum }])).Sql);
    Throws("מספרי", () => Build(new(null, [Summed("x", lines with { Table = "dbo.Customers", Values = [new("Name")], Keys = [new("CustomerId", "dbo.Orders", "CustomerId")] })]))); Throws("לא מאותו סוג", () => Build(new(null, [Summed("x", lines with { Keys = [new("OrderId", "dbo.Customers", "Name")] })])));
    Throws("לא קיים", () => Build(new(null, [Summed("x", lines with { Values = [new("a] FROM x--")] })])));
});
await Sync("תקופות יחסיות וקבועות", () =>
{
    CalcTable orders = new("dbo.Orders", CalcFunction.Count, null, [new("CustomerId", "dbo.Customers", "CustomerId")]);
    string Range(PeriodBound from, PeriodBound to, string at = "2026-12") { ReportDefinition r = new(null, [F("Customers", "Name"), Summed("x", orders with { Period = new("OrderDate", from, to, BaseParameter: "m") })], Parameters: [new("m", null, FieldKind.Month)]); var q = Build(ParameterResolver.ApplyToFilters(r, ParameterResolver.Resolve(r, new Dictionary<string, string?> { ["m"] = at }))); return string.Join("-", Regex.Matches(q.Sql, "'(\\d{6})01'").Select(m => m.Groups[1].Value)); }
    Equal("202612-202701", Range(new(), new())); Equal("202601-202701", Range(new(Month: 1), new())); Equal("202512-202601", Range(new(YearOffset: -1), new(YearOffset: -1))); Equal("202501-202601", Range(new(Month: 1, YearOffset: -1), new(Month: 12, YearOffset: -1)));
    Equal("202511-202602", Range(new(MonthOffset: -2), new(), "2026-01")); Equal("202403-202405", Range(new(2024, 3), new(2024, 4))); Equal("202402-202403", Range(new(2024), new(2024), "2026-02"));
    Throws("מאוחרת", () => Range(new(), new(MonthOffset: -1))); Throws("צריך ערך", () => Range(new(), new(), "")); Throws("לא תקינה", () => Range(new(Month: 13), new()));
});

// ---- סקריפטים ב-JavaScript ----
using var engine = new V8Engine(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Scripts:TimeoutSeconds"] = "2", ["Scripts:MemoryMegabytes"] = "64" }).Build());
var scripts = new ScriptRunner(engine); var none = new Dictionary<string, string?>();
ReportResult Sales() => new([Out("לקוח", FieldKind.Text), Out("סכום", FieldKind.Decimal), Out("תאריך", FieldKind.Date), Out("מזהה", FieldKind.Integer)],
    [["א", 10.10m, new DateTime(2026, 3, 1), 9007199254740993L], ["ב", 250m, new DateTime(2026, 12, 31, 8, 15, 0), 2L], ["א", null, null, 3L]], false);
ReportField[] plain = [new("", "לקוח"), new("", "סכום"), new("", "תאריך"), new("", "מזהה")];
(ReportResult Result, IReadOnlyList<string> Warnings) Scripted(ReportDefinition r) => scripts.Apply(r, Sales().MatchByName(r.Fields), true, ParameterResolver.Resolve(r, null), default);

await Sync("שדה JavaScript", () =>
{
    ReportField J(string name, string code) => new("", name, Script: code);
    var (r, _) = Scripted(new(null, [.. plain, J("כפול", "row[\"סכום\"] * 2"), J("גודל", "if (row[\"סכום\"] > 100) return 'גדול';\nreturn 'קטן';"), J("שנה", "row[\"תאריך\"]?.getFullYear()"), J("מחר", "row['תאריך'] && new Date(row['תאריך'].getTime() + 864e5);"), J("סך", "rows.reduce((a, x) => a + x['סכום'], 0) + index"), J("חלקי", "0.1 + 0.2"), J("על כפול", "row['כפול'] > 100")]));
    Equal(20.2m, (decimal)r.Rows[0][4]!); Equal(500m, Convert.ToDecimal(r.Rows[1][4])); Equal(FieldKind.Decimal, r.Columns[4].Kind); Equal("קטן,גדול,קטן", string.Join(",", r.Rows.Select(x => x[5])));
    Equal(2026L, (long)r.Rows[0][6]!); Equal(null, r.Rows[2][6]); Equal(FieldKind.Integer, r.Columns[6].Kind); Equal(new DateTime(2027, 1, 1, 8, 15, 0), (DateTime)r.Rows[1][7]!); Equal(FieldKind.Date, r.Columns[7].Kind);
    Equal(262.1m, Convert.ToDecimal(r.Rows[2][8])); Equal(0.3m, (decimal)r.Rows[0][9]!); Equal(true, (bool)r.Rows[1][10]!); Equal(FieldKind.Boolean, r.Columns[10].Kind);
    Equal(9007199254740993L, (long)r.Rows[0][3]!); Equal(false, r.Columns[4].Format.Hidden);
    // מיון, קיבוץ וסיכום לפי שדה שהסקריפט חישב
    ReportDefinition grouped = new(null, [.. plain, J("כפול", "row['סכום'] * 2"), J("ג", "row['סכום'] > 100 ? 'גדול' : 'קטן'")], Sorts: [new(4, true)], Groups: [new(5)], Totals: [new(4, Summary.Sum)]);
    var layout = LayoutBuilder.Build(Scripted(grouped).Result, grouped, false); Equal("ג: גדול", layout.Rows[0].Text); Equal(520.2m, Convert.ToDecimal(layout.Rows[^1].Cells[4]));
});
await Sync("סקריפט שמעבד שורות", () =>
{
    ReportDefinition R(string code, params GroupLevel[] groups) => new(null, plain, Groups: groups, Scripts: new(Rows: code));
    var (r, notes) = Scripted(R("return rows.filter(r => r['סכום']).map(r => ({ ...r, 'לקוח': r['לקוח'] + '!' })).reverse();"));
    Equal("ב!,א!", string.Join(",", r.Rows.Select(x => x[0]))); Equal(9007199254740993L, (long)r.Rows[1][3]!); Equal(10.10m, (decimal)r.Rows[1][1]!); Equal(0, notes.Count);
    (r, notes) = Scripted(R("rows[2]['סכום'] = 7; rows.push({ 'לקוח': 'חדש', 'סכום': 1.5, 'טעות': 1 });")); Equal(4, r.Rows.Count); Equal(1.5m, (decimal)r.Rows[3][1]!); Equal(null, r.Rows[3][2]); Equal(typeof(decimal), r.Rows[2][1]!.GetType()); Contains("טעות", notes.Single());
    Equal("א,א,ב", string.Join(",", Scripted(R("rows.reverse()", new GroupLevel(0))).Result.Rows.Select(x => x[0])));
    Equal(0, Scripted(R("return []")).Result.Rows.Count);
    var original = Sales(); scripts.Apply(R("for (const r of rows) r['לקוח'] = 'x'"), original, false, none, default); Equal("א", (string)original.Rows[0][0]!);
});
await Sync("עיצוב מותנה, גם ב-Excel", () =>
{
    ReportDefinition r = new(null, plain, Groups: [new(0)], Scripts: new(Style: "row['סכום'] > 100 ? { background: '#fee', cells: { 'סכום': { color: 'Red', bold: true } } } : null"));
    var layout = LayoutBuilder.Build(Scripted(r).Result, r, false); var row = layout.Rows.Single(x => x.Styles is not null);
    Equal(new CellStyle("#ff0000", "#ffeeee", true), row.Styles![0]!); Equal(new CellStyle(null, "#ffeeee"), row.Styles[1]!);
    var m = new MemoryStream(); XlsxExporter.Write(m, layout, new()); using var zip = new ZipArchive(new MemoryStream(m.ToArray())); using var text = new StreamReader(zip.GetEntry("xl/styles.xml")!.Open()); var xml = text.ReadToEnd();
    Contains("<font><b/><sz val=\"11\"/><color rgb=\"FFFF0000\"/>", xml); Contains("<fgColor rgb=\"FFFFEEEE\"/>", xml); System.Xml.Linq.XDocument.Parse(xml);
    Throws("לא מוכר", () => Scripted(r with { Scripts = new(Style: "({ color: 'url(x)' })") })); Throws("size", () => Scripted(r with { Scripts = new(Style: "({ size: 3 })") }));
});
await Sync("סקריפט פרמטרים", () =>
{
    ReportDefinition R(string code) => new(null, [], Parameters: [new("From", null, FieldKind.Date, Required: true), new("To", null, FieldKind.Date, RangeStart: "From"), new("M", null, FieldKind.Month), new("N", null, FieldKind.Decimal), new("L", null, FieldKind.Integer, Multiple: true)], Scripts: new(Parameters: code));
    var v = scripts.Parameters(R("params.From ??= new Date(params.M.getFullYear(), params.M.getMonth(), 1); return { M: new Date(2026, 0, 1), L: [...params.L, 7] };"), new Dictionary<string, string?> { ["M"] = "2026-12", ["N"] = "1.10", ["L"] = "[1,2]" }, default)!;
    Equal("2026-12-01", v["From"]); Equal("2026-01", v["M"]); Equal("1.10", v["N"]); Equal("[\"1\",\"2\",\"7\"]", v["L"]);
    Throws("רק עד שנה", () => scripts.Parameters(R("if (true) throw new Error('רק עד שנה');"), none, default)); Throws("אין פרמטר בשם \"Frm\"", () => scripts.Parameters(R("params.Frm = 1"), none, default));
    Throws("יש להזין ערך", () => ParameterResolver.Resolve(R("x"), scripts.Parameters(R("params.N = 1"), none, default)));
});
await Sync("טעויות בסקריפט, והגבלות", () =>
{
    ReportDefinition J(string code) => new(null, [.. plain, new("", "ח", Script: code)]);
    Throws("אין שדה בשם \"סכוםם\"", () => Scripted(J("row['סכוםם']"))); Throws("חסר return", () => Scripted(J("const x = 1;"))); Throws("SyntaxError", () => Scripted(J("row[")));
    Throws("רשומה 1, שורת קוד 2: ReferenceError", () => Scripted(J("const a = 1;\nreturn nope + a;"))); Throws("אובייקט", () => Scripted(J("({})")));
    Throws("SyntaxError", () => scripts.Check("rows", "for (", default)); scripts.Check("field", "require('fs')", default);
    // אין גישה לקבצים, לרשת או ל-.NET
    Equal("undefined,undefined,undefined,undefined", (string)Scripted(J("[typeof require, typeof fetch, typeof host, typeof System].join()")).Result.Rows[0][4]!);
    Throws("2 שניות", () => Scripted(J("while (true) {} return 1"))); Throws("נעצר", () => Scripted(J("const a = []; while (true) a.push(new Array(1000).fill(index)); return 1")));
    // סקריפט שממלא את הזיכרון מפיל רק את תהליך העזר, והסקריפט הבא רץ כרגיל
    Throws("נעצר", () => Scripted(J("'x'.repeat(5e8).split('').length"))); Equal(1L, (long)Scripted(J("1")).Result.Rows[0][4]!);
    Parallel.For(0, 12, i => { if ((long)Scripted(J($"{i} + index")).Result.Rows[1][4]! != i + 1) throw new Exception("תוצאה של סקריפט אחר"); });
    using (var stop = new CancellationTokenSource(300)) { var stopped = false; try { scripts.Apply(J("while (true) {} return 1"), Sales().MatchByName(J("1").Fields), false, none, stop.Token); } catch (OperationCanceledException) { stopped = true; } Equal(true, stopped); }
    Throws("כבויה", () => new ScriptRunner(new V8Engine(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Scripts:Enabled"] = "false" }).Build())).Check("field", "1", default));
});
await Sync("סקריפט על 100,000 שורות", () =>
{
    var big = new ReportResult([.. Enumerable.Range(0, 12).Select(i => Out("ש" + i, FieldKind.Other))], [.. Enumerable.Range(0, 100_000).Select(n => (object?[])[n, n * 1.25m, "לקוח מספר " + n, new DateTime(2026, 1, 1).AddMinutes(n), true, null, n, n + 0.5m, "עיר", "רחוב " + n, new DateTime(2026, 1, 1), 7L])], false);
    using var roomy = new V8Engine(new ConfigurationBuilder().Build()); var watch = System.Diagnostics.Stopwatch.StartNew();
    var fields = Enumerable.Range(0, 12).Select(i => new ReportField("", "ש" + i)).Append(new("", "ח", Script: "row['ש0'] * 2")).ToList();
    var r = new ScriptRunner(roomy).Apply(new(null, fields, Scripts: new(Rows: "for (const r of rows) r['ש8'] += '!'", Style: "row['ש0'] % 2 ? { bold: true } : null")), big.MatchByName(fields), false, none, default).Result;
    Equal(199_998L, Convert.ToInt64(r.Rows[^1][12])); Equal("עיר!", (string)r.Rows[^1][8]!); Equal(50_000, r.Styles!.Count); Console.WriteLine($"100,000 שורות עברו שלושה סקריפטים ב-{watch.Elapsed.TotalSeconds:0.0} שניות.");
});
await Test("סקריפט רץ בלי הרשאה רק אם הוא כבר שמור", async () =>
{
    var folder = Directory.CreateTempSubdirectory().FullName;
    try
    {
        var store = new ReportStore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Reports:Folder"] = folder }).Build(), new FakeEnvironment(), Microsoft.Extensions.Logging.Abstractions.NullLogger<ReportStore>.Instance);
        UserAccess writer = new("כותב", false, new Profile("p", AllowScripts: true)), reader = new("קורא", false, new Profile("q"));
        ReportDefinition r = new("א", [F("Orders", "OrderId"), new("", "x", Script: "1")], Scripts: new(Rows: "rows.pop()")), changed = r with { Scripts = new(Rows: "rows.push({})") };
        async Task Refused(Func<Task> a) { try { await a(); } catch (ReportException e) { Contains("הרשאה", e.Message); return; } throw new Exception("לא נחסם"); }
        await Refused(() => store.SaveAsync(null, r, default, reader)); await Refused(() => store.DemandScriptsAsync(r, reader, default));
        await Refused(() => store.ImportAsync(JsonSerializer.SerializeToElement(r, Json.Options), default, reader));
        await store.SaveAsync(null, r, default, writer); await store.DemandScriptsAsync(r, reader, default); await store.SaveAsync(null, r with { Name = "ב" }, default, reader);
        await Refused(() => store.DemandScriptsAsync(changed, reader, default)); await Refused(() => store.DemandScriptsAsync(new("ג", [], Combine: new(CombineMode.UnionAll, [new("1", changed)])), reader, default));
        await Refused(() => store.DemandScriptsAsync(r with { Scripts = new(Parameters: "rows.pop()") }, reader, default));
    }
    finally { Directory.Delete(folder, true); }
});
await Sync("שדה JavaScript ב-SQL", () =>
{
    ReportDefinition r = new(null, [new("", "ח", Script: "1"), F("Customers", "City"), F("Customers", "CustomerId", Aggregate.Count)], Sorts: [new(0), new(1)]); var q = Build(r);
    Contains("NULL AS [c0]", q.Sql); Contains("GROUP BY t0.[City]", q.Sql); Contains("ORDER BY [c1]", q.Sql); Equal(3, q.Columns.Count);
    var (sql, names) = SqlBuilder.BuildEditable(schema, r, JoinPlanner.Plan(schema, r)); Equal(2, names.Count); Contains("ORDER BY [City]", sql); if (sql.Contains("NULL")) throw new Exception(sql);
});

// ---- מול SQL Server אמיתי ----
if (Environment.GetEnvironmentVariable("REPORT_TEST_CONNECTION") is { Length: > 0 } connection)
{
    await using (DbConnection db = new SqlConnection(connection))
    {
        await db.OpenAsync();
        var script = File.ReadAllText(Environment.GetEnvironmentVariable("REPORT_TEST_SCRIPT") ?? "samples/demo.sql");
        foreach (var batch in Regex.Split(script, @"^GO\s*$", RegexOptions.Multiline).Where(b => b.Trim().Length > 0))
        {
            await using var cmd = db.CreateCommand(); cmd.CommandText = batch; await cmd.ExecuteNonQueryAsync();
        }
    }
    var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = connection + ";Initial Catalog=ReportDemo" }).Build();
    var database = new SqlServerDatabase(config);
    var real = await database.GetSchemaAsync(null, false, UserAccess.Full, default);
    await Test("קריאת המבנה מדווחת על התקדמות", async () =>
    {
        var c = new Microsoft.AspNetCore.Http.DefaultHttpContext(); var id = Guid.NewGuid().ToString(); c.Request.Headers["X-Progress-Id"] = id;
        await RunProgress.Track(c, async () =>
        {
            var seen = new HashSet<string>(); var reading = Task.Run(() => database.GetSchemaAsync(null, true, UserAccess.Full, default));
            while (!reading.IsCompleted) { seen.Add(RunProgress.Find(id)!.View.ToString()!); await Task.Yield(); }
            await reading; Equal(true, seen.Any(v => v.Contains("schema-tables") && !v.Contains("Total = 0"))); Contains("Stage = query", RunProgress.Find(id)!.View.ToString()!);
        });
    });
    await Test("מסד הבדיקות הגדול: 10 טבלאות, 1,000 רשומות בכל אחת, ומפתח של ארבעה שדות", async () =>
    {
        await using (DbConnection db = new SqlConnection(connection))
        {
            await db.OpenAsync();
            foreach (var batch in Regex.Split(File.ReadAllText(Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("REPORT_TEST_SCRIPT") ?? "samples/demo.sql")!, "demo-large.sql")), @"^GO\s*$", RegexOptions.Multiline).Where(b => b.Trim().Length > 0))
            { await using var cmd = db.CreateCommand(); cmd.CommandText = batch; await cmd.ExecuteNonQueryAsync(); }
        }
        var large = new SqlServerDatabase(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = connection + ";Initial Catalog=ReportDemoLarge" }).Build());
        var s = await large.GetSchemaAsync(null, false, UserAccess.Full, default); Equal(10, s.Tables.Count); Equal(9, s.ForeignKeys.Count); Equal(6, s.ForeignKeys.Count(k => k.Columns.Count == 4));
        foreach (var t in s.Tables) Equal(1000L, Convert.ToInt64((await large.QueryTextAsync(null, $"SELECT COUNT_BIG(*) FROM {t.Id}", [], 1, default)).Rows[0][0]));
        // שמות בעברית מטבלאות במסד
        await using (DbConnection db = new SqlConnection(connection + ";Initial Catalog=ReportDemoLarge"))
        {
            await db.OpenAsync(); await using var cmd = db.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE dbo.Table_dt (tablename sysname NOT NULL, tablealias nvarchar(100) NULL, keycount int NOT NULL);
                CREATE TABLE dbo.Table_columns (tablename sysname NOT NULL, columnname sysname NOT NULL, [index] int NOT NULL, columnalias nvarchar(100) NULL);
                INSERT INTO dbo.Table_dt VALUES (N'employees', N' עובדים ', 4), (N'dbo.Loans', N'הלוואות', 1), (N'Branches', NULL, 2), (N'missing', N'חסרה', 1);
                INSERT INTO dbo.Table_columns VALUES (N'Employees', N'lastname', 6, N'שם משפחה'), (N'dbo.Loans', N'Amount', 7, N'סכום'), (N'Employees', N'City', 9, N'');
                EXEC sys.sp_addextendedproperty N'MS_Description', N'ישן', N'SCHEMA', N'dbo', N'TABLE', N'Employees';
                EXEC sys.sp_addextendedproperty N'MS_Description', N'סניף מהתיאור', N'SCHEMA', N'dbo', N'TABLE', N'Branches';
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        Equal(null, s.GetTable("dbo.Employees").Description); var named = await large.GetSchemaAsync(null, true, UserAccess.Full, default);
        Equal("עובדים,הלוואות,סניף מהתיאור", string.Join(",", new[] { "Employees", "Loans", "Branches" }.Select(t => named.GetTable("dbo." + t).Description)));
        Equal("שם משפחה", named.GetColumn("dbo.Employees", "LastName").Description); Equal("סכום", named.GetColumn("dbo.Loans", "Amount").Description); Equal(null, named.GetColumn("dbo.Salaries", "Net").Description);
        ReportDefinition r = new(null, [new("dbo.Salaries", "SalaryId"), new("dbo.Employees", "LastName"), new("dbo.Companies", "CompanyName")]);
        Equal(1000, (await large.QueryAsync(null, SqlBuilder.Build(s, r, JoinPlanner.Plan(s, r), 5000), 5000, default)).Rows.Count);
    });
    await Test("בדיקת חיבור", async () => Equal(true, (await SqlServerDatabase.TestAsync(connection, default)).Contains("ReportDemo")));
    await Sync("קריאת המבנה", () => { Equal(10, real.Tables.Count); Equal(8, real.ForeignKeys.Count); Equal(2, real.Procedures.Count); Equal(3, real.GetProcedure("dbo.SalesByCustomer").Parameters.Count); Equal(true, real.GetColumn("dbo.Orders", "OrderId").IsKey); Equal("עיר מגורים", real.GetColumn("dbo.Customers", "City").Description); });
    async Task<ReportResult> Query(ReportDefinition r, int limit = 100) => await database.QueryAsync(null, SqlBuilder.Build(real, r, JoinPlanner.Plan(real, r), limit + 1), limit, default);
    await Test("דוח עם צירוף, סיכום, קיבוץ ומיון", async () =>
    {
        var r = await Query(new(null, [F("Customers", "Name"), F("OrderLines", "LineTotal", Aggregate.Sum), F("OrderLines", "Quantity", Aggregate.Average)], Sorts: [new(1, true)]));
        Equal(4, r.Rows.Count); Equal("אורן ובניו", (string)r.Rows[0][0]!); Equal(7234m, (decimal)r.Rows[0][1]!);
    });
    await Test("סינון, הגבלת שורות וקישור ידני", async () =>
    {
        Equal(2, (await Query(new(null, [F("Orders", "OrderId")], Filters: [new("dbo.Orders", "OrderDate", FilterOperator.Equal, "2026-11-12")]))).Rows.Count);
        var counted = new ReportDefinition(null, [F("Customers", "City"), F("OrderLines", "Quantity", Aggregate.Sum)], Filters: [new("dbo.Orders", "OrderDate", FilterOperator.Less, "2026-12-01")]);
        Equal(2L, (long)(await database.QueryAsync(null, SqlBuilder.BuildCount(real, counted, JoinPlanner.Plan(real, counted)), 1, default)).Rows[0][0]!);
        Equal(51L, await database.CountTextAsync(null, "SELECT object_id FROM sys.all_columns ORDER BY object_id", [], 50, default));
        var cut = await Query(new(null, [F("Orders", "OrderId")]), 3); Equal(3, cut.Rows.Count); Equal(true, cut.Truncated);
        Equal(1, (await Query(new(null, [F("Customers", "Name")], Filters: [new("dbo.Customers", "Name", FilterOperator.Contains, "שיווק")]))).Rows.Count);
        Equal(3, (await Query(new(null, [F("Customers", "Name"), F("CityRegions", "Region")], Links: [new("dbo.Customers", "dbo.CityRegions", Columns: [new("City", "CityName")], Type: JoinType.Inner)]))).Rows.Count);
    });
    await Test("כל הפונקציות רצות על SQL Server", async () =>
    {
        ReportField Fn(string t, string c, SqlFunction s) => new("dbo." + t, c, s.Name, Functions: [new(s.Name, s.Argument == FunctionArgument.None ? null : "2")]);
        var fields = SqlFunctions.All.Select(s => s.Accepts.Contains(FieldKind.Text) ? Fn("Customers", "Name", s) : s.Accepts.Contains(FieldKind.Date) ? Fn("Orders", "OrderDate", s) : Fn("OrderLines", "LineTotal", s)).ToList();
        var r = await Query(new(null, [F("Orders", "OrderId"), .. fields, F("OrderLines", "Quantity", Aggregate.Sum)], Sorts: [new(0)], Filters: [new("dbo.Orders", "OrderId", FilterOperator.Equal, "104")]));
        object? At(string n) => r.Rows[0][r.Columns.ToList().FindIndex(c => c.Header == n)];
        Equal(1, r.Rows.Count); Equal("שלישי", (string)At("weekday")!); Equal(4, Convert.ToInt32(At("quarter"))); Equal(new DateTime(2026, 12, 31), (DateTime)At("monthEnd")!); Equal("נג", (string)At("left")!);
    });
    await Test("כמה ערכים על SQL Server", async () =>
    {
        var r = new ReportDefinition(null, [F("Orders", "OrderId")], Filters: [new("dbo.Orders", "CustomerId", FilterOperator.Equal, Parameter: "x")], Parameters: [new("x", null, FieldKind.Integer, Multiple: true)]);
        Equal(3, (await Query(ParameterResolver.ApplyToFilters(r, ParameterResolver.Resolve(r, new Dictionary<string, string?> { ["x"] = "[1,3]" })))).Rows.Count);
        var (sql, _) = SqlBuilder.BuildEditable(real, r, JoinPlanner.Plan(real, r)); QueryParameter[] p = [new("x", "[\"1\",\"3\"]", "nvarchar")];
        Equal(null, await database.DescribeAsync(null, sql, p, default)); Equal(3, (await database.QueryTextAsync(null, sql, p, 100, default)).Rows.Count);
    });
    await Test("שדות מחושבים על SQL Server", async () =>
    {
        ReportField C(string name, string f) => new("", name, Formula: f);
        var r = await Query(new(null, [F("Orders", "OrderId"), C("a", "[dbo.OrderLines.Quantity] / 3"), C("b", "IF([dbo.OrderLines.LineTotal] > 2000 OR NOT [dbo.OrderLines.Quantity] > 1, 'גבוה', 'נמוך')"), C("c", "[dbo.Customers.Name] & ' / ' & [dbo.Orders.OrderId]"), C("d", "[dbo.Orders.OrderDate] + 1"), C("e", "DAYS([dbo.Orders.OrderDate], '2026-12-30' )".Replace("'2026-12-30' ", "TODAY()")), C("f", "ROUND(ISNULL([dbo.OrderLines.LineTotal], 0) * 0.17, 1)"), C("g", "[dbo.Customers.IsActive] AND [dbo.Orders.OrderDate] >= '2026-12-01'"), C("h", "10 / 0")], Filters: [new("dbo.Orders", "OrderId", FilterOperator.Equal, "104")]));
        var x = r.Rows.Single(); Equal(1.333m, Math.Round((decimal)x[1]!, 3)); Equal("נמוך", (string)x[2]!); Equal("נגב טכנולוגיות / 104", (string)x[3]!); Equal(new DateTime(2026, 12, 2, 8, 15, 0), (DateTime)x[4]!); Equal(217.9m, (decimal)x[6]!); Equal(true, (bool)x[7]!); Equal(null, x[8]);
        var g = await Query(new(null, [F("Customers", "City"), C("avg", "SUM([dbo.OrderLines.LineTotal]) / SUM([dbo.OrderLines.Quantity])")], Filters: [new("dbo.Customers", "City", FilterOperator.Equal, "חיפה")])); Equal(556.46m, Math.Round((decimal)g.Rows.Single()[1]!, 2));
    });
    await Test("חודש מול שדה מספרי", async () =>
    {
        var r = new ReportDefinition(null, [F("MonthlyTargets", "Period"), F("MonthlyTargets", "Target")], Parameters: [new("m", null, FieldKind.Month), new("d", null, FieldKind.Date)],
            Filters: [new("dbo.MonthlyTargets", "Period", FilterOperator.GreaterOrEqual, Parameter: "m"), new("dbo.MonthlyTargets", "ApprovedOn", FilterOperator.LessOrEqual, Parameter: "d")]);
        var values = new Dictionary<string, string?> { ["m"] = "2026-11", ["d"] = "2026-11-30" };
        Equal(3, (await Query(ParameterResolver.ApplyToFilters(r, ParameterResolver.Resolve(r, values)))).Rows.Count);
        var (sql, _) = SqlBuilder.BuildEditable(real, r, JoinPlanner.Plan(real, r)); QueryParameter[] p = [new("m", new DateTime(2026, 11, 1), "datetime2"), new("d", new DateTime(2026, 11, 30), "datetime2")];
        Equal(null, await database.DescribeAsync(null, sql, p, default)); Equal(3, (await database.QueryTextAsync(null, sql, p, 100, default)).Rows.Count);
    });
    await Test("חודש ושנה בשני שדות, על SQL Server", async () =>
    {
        Cte[] ctes = [new("שכר", "SELECT Period / 100 AS year1, Period % 100 AS month1, Target FROM dbo.MonthlyTargets", [new("year1", "int"), new("month1", "int"), new("Target", "decimal")])]; var with = real.WithCtes(ctes);
        foreach (var (op, rows) in new[] { (FilterOperator.Equal, 2), (FilterOperator.NotEqual, 3), (FilterOperator.LessOrEqual, 3), (FilterOperator.Greater, 2) })
        {
            var r = new ReportDefinition(null, [new("CTE.שכר", "Target")], Ctes: ctes, Parameters: [new("חודש", Kind: FieldKind.Month)], Filters: [new("CTE.שכר", "month1", op, Parameter: "חודש", YearColumn: "year1")]);
            var ready = ParameterResolver.ApplyToFilters(r, ParameterResolver.Resolve(r, new Dictionary<string, string?> { ["חודש"] = "2026-11" }));
            Equal(rows, (await database.QueryAsync(null, SqlBuilder.Build(with, ready, JoinPlanner.Plan(with, ready), 100), 100, default)).Rows.Count);
            Equal(rows, (await database.QueryTextAsync(null, SqlBuilder.BuildEditable(with, r, JoinPlanner.Plan(with, r)).Sql, [new("חודש", new DateTime(2026, 11, 1), "datetime2")], 100, default)).Rows.Count);
        }
    });
    await Test("בדיקה והרצה של שאילתה ערוכה", async () =>
    {
        var r = new ReportDefinition(null, [F("Customers", "Name"), F("Orders", "OrderDate"), F("OrderLines", "LineTotal", Aggregate.Sum)], Sorts: [new(2, true)],
            Filters: [new("dbo.Orders", "OrderDate", FilterOperator.LessOrEqual, Parameter: "עד"), new("dbo.Customers", "Name", FilterOperator.Contains, Parameter: "שם"), new("dbo.Orders", "OrderDate", FilterOperator.Greater, "2026-01-01")]);
        var (sql, _) = SqlBuilder.BuildEditable(real, r, JoinPlanner.Plan(real, r));
        QueryParameter[] p = [new("עד", new DateTime(2026, 11, 12), "datetime2"), new("שם", null, "nvarchar")];
        Equal(null, await database.DescribeAsync(null, sql, p, default));
        var result = await database.QueryTextAsync(null, sql, p, 100, default); Equal(3, result.Rows.Count); Equal(4264m, (decimal)result.Rows[0][2]!);
        Contains("Nope", await database.DescribeAsync(null, "SELECT Nope FROM dbo.Customers", [], default) ?? "");
        Equal(true, await database.DescribeAsync(null, "SELECT FROM WHERE", [], default) is not null);
        var cut = await database.QueryTextAsync(null, "SELECT a.object_id FROM sys.all_columns AS a CROSS JOIN sys.all_columns AS b", [], 10, default); Equal(10, cut.Rows.Count); Equal(true, cut.Truncated);
    });
    await Test("ערכים אחרונים והפעלה מבחוץ על SQL Server", async () =>
    {
        var id = Guid.NewGuid(); Dictionary<string, string?> V(params (string, string?)[] v) => v.ToDictionary(x => x.Item1, x => x.Item2);
        static string Text(LastValues v) => string.Join("|", v.Values.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value ?? "-"}"));
        Equal(false, (await database.LastValuesAsync(null, id, "דנה", default)).Enabled); Equal(false, await database.SaveValuesAsync(null, id, "ד", "דנה", V(("א", "1")), default));
        await database.CreateValuesTableAsync(null, default); await database.CreateValuesTableAsync(null, default); // יצירה חוזרת לא נכשלת
        var none = await database.LastValuesAsync(null, id, "דנה", default); Equal(true, none.Enabled && none.At is null && none.Values.Count == 0);
        Equal(true, await database.SaveValuesAsync(null, id, "ד", "דנה", V(("א", "1'; DROP TABLE x --"), ("ב", null), ("ג", "")), default)); await database.SaveValuesAsync(null, id, "ד", "יוסי", V(("א", "9")), default);
        Equal("א=1'; DROP TABLE x --|ב=-|ג=", Text(await database.LastValuesAsync(null, id, "דנה", default))); Equal("א=9", Text(await database.LastValuesAsync(null, id, "יוסי", default)));
        await database.SaveValuesAsync(null, id, "ד", "דנה", V(("ב", "2")), default); Equal("ב=2", Text(await database.LastValuesAsync(null, id, "דנה", default))); Equal(0, (await database.LastValuesAsync(null, Guid.NewGuid(), "דנה", default)).Values.Count);
        Equal(false, (await database.GetSchemaAsync(null, true, UserAccess.Full, default)).Tables.Any(t => t.Name == SqlServerDatabase.ValuesTable));

        // הרצה מלאה משורת הפקודה, עם שרת שלא הופעל
        var folder = Directory.CreateTempSubdirectory().FullName; var output = Path.Combine(folder, "out", "דוח.csv"); var log = Path.Combine(folder, "log.txt");
        Microsoft.AspNetCore.Builder.WebApplication Server() => ReportServer.Build(new Microsoft.AspNetCore.Builder.WebApplicationOptions { ContentRootPath = folder, ApplicationName = typeof(ReportServer).Assembly.GetName().Name, Args = [$"--ConnectionStrings:Default={connection};Initial Catalog=ReportDemo"] });
        SavedReport saved; await using (var app = Server()) saved = await ((ReportStore)app.Services.GetService(typeof(ReportStore))!).SaveAsync(null, new("הזמנות", [F("Orders", "OrderId")], Filters: [new("dbo.Orders", "OrderId", FilterOperator.LessOrEqual, Parameter: "עד")], Sorts: [new(0)], Parameters: [new("עד", null, FieldKind.Integer, "102")]), default);
        int Go(params string[] args) { var code = ExternalRun.SaveToFile([.. args, "--output", output, "--log", log], Server, TextWriter.Null); if (code != 0) Console.WriteLine($"   ({code}) {File.ReadAllText(log).Trim()}"); return code; }
        string Lines() => string.Join(",", File.ReadAllText(output).Split('\n').Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0));
        Equal(0, Go("--report", "הזמנות")); Equal("101,102", Lines()); Equal(0, Go("--report", saved.Id.ToString(), "--param", "עד=103")); Equal("101,102,103", Lines());
        await database.SaveValuesAsync(null, saved.Id, "ה", Environment.UserName, V(("עד", "101"), ("ישן", "x")), default); Equal(0, Go("--report", "הזמנות", "--last")); Equal("101", Lines()); Equal(0, Go("--report", "הזמנות", "--last", "--param", "עד=102")); Equal("101,102", Lines());
        foreach (var (args, why) in new (string[], string)[] { (["--report", "הזמנות", "--param", "עדד=1"], "עדד"), (["--report", "הזמנות", "--param", "עד=x"], "מספר שלם"), (["--report", "אין"], "אין דוח שמור") }) { Equal(1, Go(args)); Contains(why, File.ReadAllText(log)); }
        Equal("101,102", Lines()); Equal(false, File.Exists(output + ".tmp")); // כישלון לא דורס את הקובץ הקודם

        // המנוע של תוכנת ההרצה: אותו API, עם מפתח חד-פעמי ובלי ממשק
        var key = new string('k', 40); await using var engine = await EngineHost.StartAsync(() => ReportServer.Build(new Microsoft.AspNetCore.Builder.WebApplicationOptions { ContentRootPath = folder, ApplicationName = typeof(ReportServer).Assembly.GetName().Name, Args = [$"--ConnectionStrings:Default={connection};Initial Catalog=ReportDemo"] }, new string('w', 40)), key);
        using var http = new HttpClient { BaseAddress = new Uri(engine.Urls.First()) }; Equal(401, (int)(await http.GetAsync("/api/v1/reports")).StatusCode); Equal(403, (int)(await http.GetAsync("/api/reports")).StatusCode); http.DefaultRequestHeaders.Add("X-Api-Key", key);
        async Task<JsonElement> Call(HttpMethod m, string path, object? body = null) { var a = await http.SendAsync(new(m, "/api/v1/reports" + path) { Content = body is null ? null : new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json") }); return JsonDocument.Parse(await a.Content.ReadAsStringAsync()).RootElement; }
        var described = (await Call(HttpMethod.Get, ""))[0].GetProperty("parameters")[0]; Equal("102", described.GetProperty("value").GetString()); Equal(false, described.GetProperty("hasChoices").GetBoolean());
        var table = (await Call(HttpMethod.Post, $"/{saved.Id}/run?format=table&rows=1", new { parameters = new { עד = "103" } })).GetProperty("results")[0]; Equal(1, table.GetProperty("rows").GetArrayLength()); Equal(true, table.GetProperty("truncated").GetBoolean()); Equal("101", table.GetProperty("rows")[0].GetProperty("cells")[0].GetString());
        Equal(3, (await Call(HttpMethod.Post, $"/{saved.Id}/run?format=table&rows=all", new { parameters = new { עד = "103" } })).GetProperty("results")[0].GetProperty("rows").GetArrayLength());
        Equal(true, (await Call(HttpMethod.Put, $"/{saved.Id}/values?user=a", new { עד = "7" })).GetProperty("saved").GetBoolean()); Equal("7", (await Call(HttpMethod.Get, $"/{saved.Id}/values?user=a")).GetProperty("values").GetProperty("עד").GetString());
        Equal(false, engine.Services.GetService(typeof(Scheduler)) is Scheduler { Enabled: true });
    });
    await Test("CTE, סקריפטים וקובץ SQL על SQL Server", async () =>
    {
        var runner = new ReportRunner(database, config, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = 100000 }));
        Task<RunOutcome> Run(ReportDefinition r, Dictionary<string, string?>? v = null, string? batch = null, bool cachedOnly = false) => runner.RunAsync(UserAccess.Full, r, v, 100, null, cachedOnly, default, batch);
        static string Text(ReportResult r) => string.Join("; ", r.Rows.Select(x => string.Join(",", x.Select(v => v is null ? "-" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)))));
        // העמודות מגיעות מהמסד, ואז ה-CTE מתנהג כמו טבלה: קישור, סינון, סיכום וספירה
        ReportParameter min = new("מינימום", null, FieldKind.Decimal, "1", Required: true);
        var cte = new Cte("סכומים", "SELECT OrderId AS [הזמנה], SUM(LineTotal) AS [סכום], GEOGRAPHY::Point(1, 1, 4326) AS g FROM dbo.OrderLines WHERE LineTotal > @מינימום GROUP BY OrderId"); ReportDefinition r = new(null, [], Parameters: [min], Ctes: [cte]);
        var (columns, skipped) = await runner.CteColumnsAsync(UserAccess.Full, r, cte.Name, default); Equal("הזמנה:int,סכום:decimal", string.Join(",", columns.Select(c => c.Name + ":" + c.SqlType))); Equal("g", skipped.Single());
        r = r with { Fields = [F("Orders", "OrderId"), new("CTE.סכומים", "סכום")], Links = [new("dbo.Orders", "CTE.סכומים", null, [new("OrderId", "הזמנה")])], Sorts = [new(0)], Ctes = [cte with { Columns = columns }] };
        const string all = "101,4254.00; 102,-; 103,-; 104,1278.00"; var direct = Text((await Run(new(null, [], Sql: "SELECT o.OrderId, SUM(l.LineTotal) AS s FROM dbo.Orders o LEFT JOIN dbo.OrderLines l ON l.OrderId = o.OrderId AND l.LineTotal > 1 GROUP BY o.OrderId ORDER BY o.OrderId"))).Raw);
        var o = await Run(r); Equal(direct, Text(o.Raw)); Equal(FieldKind.Decimal, o.Raw.Columns[1].Kind); Equal((long)o.Raw.Rows.Count, (await runner.CountAsync(UserAccess.Full, r, null, default)).Rows!.Value); Equal(all.Split(';').Length, o.Raw.Rows.Count);
        Equal(0, (await Run(r with { Filters = [new("CTE.סכומים", "סכום", FilterOperator.Greater, "0")] }, new() { ["מינימום"] = "99999999" })).Raw.Rows.Count);
        // גם אחרי מעבר לעריכה ידנית, וגם CTE שפונה לעצמו יותר מ-100 פעמים
        var x = real.WithCtes(r.Ctes); Equal(direct, Text((await Run(new(null, [], Parameters: [min], Sql: SqlBuilder.BuildEditable(x, r, JoinPlanner.Plan(x, r)).Sql))).Raw));
        Equal("365", Text((await Run(new(null, [new("CTE.ימים", "n", Aggregate: Aggregate.Count)], Ctes: [new("ימים", "SELECT 1 AS n UNION ALL SELECT n + 1 FROM [ימים] WHERE n < 365", [new("n", "int")])]))).Raw));
        foreach (var (sql, why) in new[] { ("SELECT Nope FROM dbo.Orders", "Nope"), ("SELECT COUNT(*) FROM dbo.Orders", "column"), ("DELETE dbo.Orders", "SELECT") }) try { await runner.CteColumnsAsync(UserAccess.Full, new(null, [], Ctes: [new("א", sql)]), "א", default); throw new Exception("לא נכשל: " + sql); } catch (ReportException e) { Contains(why, e.Message); }
        try { await runner.RunAsync(UserAccess.Full with { Rows = new RowRule("a", [], "b") }, r, null, 10, null, false, default); throw new Exception("CTE עקף הרשאות רוחב"); } catch (ReportException) { }
        var both = await Run(new(null, [], Combine: new(CombineMode.UnionAll, [new("א", r), new("ב", r)]))); Equal(o.Raw.Rows.Count * 2, both.Raw.Rows.Count);

        // סקריפט: טבלה זמנית, משתנה, GO וכמה תוצאות
        const string text = "SET NOCOUNT ON\nDECLARE @n int = 100\nSELECT OrderId, OrderId - @n AS d INTO #o FROM dbo.Orders WHERE OrderId <= @עד\nGO\nSELECT COUNT(*) AS c FROM #o\nUPDATE #o SET d = d * 10\nSELECT d FROM #o ORDER BY d DESC\nSELECT NEWID() AS id";
        ReportDefinition s = new("s", [], Sql: text, Batch: new(), Parameters: [new("עד", null, FieldKind.Integer, "103")]);
        o = await Run(s); Equal("3", Text(o.Raw)); Equal("1,3,1", string.Join(",", o.Sets!)); Equal("30; 20; 10", Text((await Run(s with { Batch = new(1) })).Raw)); Equal("20; 10", Text((await Run(s with { Batch = new(1) }, new() { ["עד"] = "102" })).Raw));
        // אותה הרצה לכל התוצאות, והרצה חדשה כשהמזהה אחר
        var id = Text((await Run(s with { Batch = new(2) }, null, "a")).Raw); Equal(id, Text((await Run(s with { Batch = new(2) }, null, "a", true)).Raw)); Equal("3", Text((await Run(s, null, "a", true)).Raw)); Equal(false, id == Text((await Run(s with { Batch = new(2) }, null, "b")).Raw));
        var separate = await runner.RunSeparateAsync(UserAccess.Full, new("x", [], Parameters: s.Parameters, Combine: new(CombineMode.Separate, [new("א", s with { Batch = new(2) }), new("ב", s with { Batch = new(2) })])), null, 100, null, false, default); Equal(Text(separate[0].Run.Raw), Text(separate[1].Run.Raw));
        await runner.CheckAsync(UserAccess.Full, s, default);
        foreach (var (sql, why) in new[] { ("SELECT 1 AS a\nSELEC 2 FROM", "syntax"), ("UPDATE dbo.Orders SET OrderId = 1", "UPDATE"), ("EXEC dbo.nope", "nope") }) try { await runner.CheckAsync(UserAccess.Full, s with { Sql = sql }, default); throw new Exception("לא נכשל: " + sql); } catch (Exception e) when (e is ReportException or Microsoft.Data.SqlClient.SqlException) { Contains(why, e.Message); }
        Equal("1", Text((await Run(new(null, [], Sql: "SELECT 1 AS a"))).Raw)); // החיבור חזר למצב רגיל אחרי הבדיקה
        foreach (var (sql, set, why) in new[] { ("DECLARE @a int = 1", 0, "שום תוצאה"), ("SELECT 1 AS a", 3, "תוצאה אחת") }) try { await Run(new(null, [], Sql: sql, Batch: new(set))); throw new Exception("לא נכשל: " + sql); } catch (ReportException e) { Contains(why, e.Message); }

        // קובץ: דוח שנבנה משדות מחזיר בדיוק מה שהשאילתה מחזירה
        const string file = "USE nope\nGO\nDECLARE @from date = '2026-11-01'\n-- לפי לקוח\nSELECT c.Name, SUM(l.LineTotal) AS total FROM dbo.Orders o JOIN dbo.Customers c ON c.CustomerId = o.CustomerId JOIN dbo.OrderLines l ON l.OrderId = o.OrderId WHERE o.OrderDate >= @from GROUP BY c.Name ORDER BY total DESC;\n-- עם CTE\nWITH t AS (SELECT OrderId, COUNT(*) AS n FROM dbo.OrderLines GROUP BY OrderId) SELECT o.OrderId, t.n FROM dbo.Orders o LEFT JOIN t ON t.OrderId = o.OrderId ORDER BY o.OrderId;\nSELECT TOP 2 Name FROM dbo.Customers ORDER BY Name;\nSELECT Nope FROM dbo.Customers";
        var (read, reports) = await runner.ImportAsync(UserAccess.Full, file, null, "דוח", default); Equal("לפי לקוח,עם CTE,דוח 3,דוח 4", string.Join(",", reports.Select(z => z.Report.Name))); Equal("nope", read.Database);
        Equal("True,True,False,False", string.Join(",", reports.Select(z => z.Why is null))); Equal(null, reports[2].Error); Contains("Nope", reports[3].Error ?? "");
        foreach (var (i, q) in read.Queries.Index().Take(3)) Equal(Text((await Run(new(null, [], Sql: q.Sql, Parameters: reports[i].Report.Parameters))).Raw), Text((await Run(reports[i].Report)).Raw));
        (_, reports) = await runner.ImportAsync(UserAccess.Full, text, null, "ס", default); Equal(true, reports.Single().Report.Batch is not null); Equal("עד", reports[0].Report.Parameters!.Single().Name);
    });
    await Test("שילוב שאילתות על SQL Server", async () =>
    {
        var runner = new ReportRunner(database, config, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = 100000 }));
        Task<RunOutcome> Combined(CombineMode mode, bool source, params ReportDefinition[] parts) => runner.RunAsync(UserAccess.Full, new("x", [], Sorts: [new(0, true)], Combine: new(mode, parts.Select((p, i) => new CombinePart("ש" + i, p)).ToList(), source)), new Dictionary<string, string?> { ["עיר"] = "חיפה" }, 100, null, false, default);
        ReportDefinition cities = new(null, [F("Customers", "City")]), one = new(null, [], Parameters: [new("עיר")], Sql: "SELECT City FROM dbo.Customers WHERE City = @עיר"), ordered = new(null, [], Sql: "SELECT City FROM dbo.Customers ORDER BY City"), unnamed = new(null, [], Sql: "SELECT UPPER(City) FROM dbo.Customers");
        var customers = (await Query(cities)).Rows; var distinct = customers.Select(r => (string?)r[0]).Distinct().Count(); var haifa = customers.Count(r => (string?)r[0] == "חיפה");
        async Task Rows(int n, bool nested, Task<RunOutcome> run) { var r = await run; Equal(n, r.Layout.Rows.Count); Equal(nested, r.Sql is not null); }
        await Rows(customers.Count + haifa, true, Combined(CombineMode.UnionAll, true, cities, one)); await Rows(distinct, true, Combined(CombineMode.Union, false, cities, one)); await Rows(1, true, Combined(CombineMode.Intersect, false, cities, one)); await Rows(distinct - 1, true, Combined(CombineMode.Except, false, cities, one));
        await Rows(distinct, false, Combined(CombineMode.Union, false, cities, ordered)); await Rows(distinct, true, Combined(CombineMode.Union, false, unnamed, cities));
        Equal((long)distinct, (await runner.CountAsync(UserAccess.Full, new("x", [], Combine: new(CombineMode.Union, [new("א", cities), new("ב", unnamed)])), null, default)).Rows);
    });
    await Test("סקריפטים על SQL Server", async () =>
    {
        var runner = new ReportRunner(database, config, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = 100000 }), engine);
        ReportDefinition r = new("x", [F("Orders", "OrderId"), new("", "הפוך", Script: "-row.OrderId")], Sorts: [new(1)], Filters: [new("dbo.Orders", "OrderId", FilterOperator.LessOrEqual, Parameter: "עד")], Parameters: [new("עד", null, FieldKind.Integer, Required: true)], Scripts: new("params.עד ??= 103"));
        Task<RunOutcome> Run(ReportDefinition d, string? id = null, bool cached = false) => runner.RunAsync(UserAccess.Full, d, null, 100, id, cached, default);
        var first = await Run(r); Equal("103,102,101", string.Join(",", first.Raw.Rows.Select(x => x[0]))); Equal("103", first.Values!["עד"]); Equal(3L, (await runner.CountAsync(UserAccess.Full, r, null, default)).Rows);
        // שינוי בסקריפט רץ על התוצאה השמורה, בלי פנייה למסד
        var again = await Run(r with { Scripts = r.Scripts! with { Rows = "return rows.slice(0, 1)" } }, first.RunId, true); Equal(1, again.Raw.Rows.Count); Equal(first.RunId, again.RunId); Equal(3, (await Run(r, first.RunId, true)).Raw.Rows.Count);
        var sql = await Run(new("s", [new("", "City"), new("", "אורך", Script: "row.City.length")], Sql: "SELECT City FROM dbo.Customers WHERE City IS NOT NULL")); Equal(FieldKind.Integer, sql.Raw.Columns[1].Kind); Equal((long)((string)sql.Raw.Rows[0][0]!).Length, (long)sql.Raw.Rows[0][1]!); Equal(1, sql.SourceColumns.Count);
        var both = await Run(new("c", [], Combine: new(CombineMode.UnionAll, [new("א", new(null, [F("Customers", "CustomerId"), new("", "ח", Script: "'א'")])), new("ב", new(null, [F("Customers", "CustomerId"), new("", "ח", Script: "'ב'")]))]))); Equal(null, both.Sql); Equal("אב", string.Concat(both.Raw.Rows.Select(x => x[1]).Distinct()));
    });
    await Test("הדוחות לדוגמה רצים על מסד הדוגמה", async () =>
    {
        var runner = new ReportRunner(database, config, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = 100000 }), engine);
        using var file = JsonDocument.Parse(typeof(ReportServer).Assembly.GetManifestResourceStream("ReportGenerator.Web.wwwroot.samples.json")!); var results = new Dictionary<string, RunOutcome>();
        foreach (var s in file.RootElement.EnumerateArray())
        {
            var id = s.GetProperty("id").GetString()!; foreach (var t in s.GetProperty("uses").EnumerateArray()) real.GetTable(t.GetString()!);
            try { results[id] = await runner.RunAsync(UserAccess.Full, s.GetProperty("report").Deserialize<ReportDefinition>(Json.Options)!, null, 100, null, false, default); } catch (Exception e) { throw new Exception($"{id}: {e.Message}", e); }
            Equal("", string.Join(";", results[id].Warnings));
        }
        string Of(string id, int column) => string.Join(",", results[id].Raw.Rows.Select(r => r[column] is null ? "-" : r[column] is string t ? t : Convert.ToDecimal(r[column]).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));
        Equal("orders 4;customer-sales 4;groups 6;parameters 3;nested 3;paid 4;months 4;previous 5;script 4;sql 3;procedure 4;combine 7", string.Join(";", results.Select(r => $"{r.Key} {r.Value.Raw.Rows.Count}")));
        Equal("7234,2489,1282,-", Of("customer-sales", 3)); Equal("4264,2970,2489,1282", Of("paid", 2)); Equal("4264,-,2489,-", Of("paid", 3)); Equal("2970,1282,0,0", Of("script", 4)); Equal(2, results["script"].Raw.Styles!.Count);
    });
    await Test("קובץ ותנאים מקוננים על SQL Server", async () =>
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Files:Folder"] = folder, ["ConnectionStrings:Default"] = connection + ";Initial Catalog=ReportDemo" }).Build();
            var store = new FileStore(settings, new FakeEnvironment()); var db = new SqlServerDatabase(settings, null, store);
            var runner = new ReportRunner(db, settings, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = 100000 }), engine);
            var (t, _) = store.Save(Utf("לקוח,עיר,יעד,יום,פעיל\n1,חיפה,5000.5,31/12/2026,true\n2,תל אביב,100,1/1/2026,false\n9,,,,"), "יעדים.csv", null, null, null, null, true, null, UserAccess.Full);
            string Rows(RunOutcome o) => string.Join(" / ", o.Raw.Rows.Select(x => string.Join("|", x.Select(v => v switch { null => "-", DateTime d => d.ToString("yyyy-MM-dd"), _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) }))));
            Task<RunOutcome> Run(ReportDefinition r, string? id = null) => runner.RunAsync(UserAccess.Full, r, null, 100, id, false, default);
            const string file = "קובץ.יעדים"; ReportDefinition all = new(null, [new(file, "לקוח"), new(file, "עיר"), new(file, "יעד"), new(file, "יום"), new(file, "פעיל")], Sorts: [new(0)]);
            var first = await Run(all); Equal("1|חיפה|5000.5|2026-12-31|True / 2|תל אביב|100.0|2026-01-01|False / 9|-|-|-|-", Rows(first));
            // קישור למסד, סיכום, וספירה
            ReportDefinition joined = new(null, [F("Customers", "Name"), new(file, "יעד", Aggregate: Aggregate.Sum)], Links: [new("dbo.Customers", file, Columns: [new("CustomerId", "לקוח")], Type: JoinType.Inner)], Sorts: [new(0)]);
            Equal("אורן ובניו|5000.5 / גלים שיווק|100.0", Rows(await Run(joined))); Equal(2L, (await runner.CountAsync(UserAccess.Full, joined, null, default)).Rows);
            // סינון לפי טקסט ותאריך, וסיכום של הקובץ כשדה
            Equal("1", Rows(await Run(new(null, [new(file, "לקוח")], Filters: [new(file, "עיר", FilterOperator.Equal, "חיפה"), new(file, "יום", FilterOperator.Greater, "2026-06-01")]))));
            Equal("אורן ובניו|5000.5 / גלים שיווק|100.0 / לקוח בלי הזמנות|- / נגב טכנולוגיות|-", Rows(await Run(new(null, [F("Customers", "Name"), Summed("יעד", new(file, CalcFunction.Sum, [new("יעד")], [new("לקוח", "dbo.Customers", "CustomerId")]))], Sorts: [new(0)]))));
            // שאילתה ערוכה, ושילוב של שתי שאילתות על אותו קובץ
            ReportDefinition free = new(null, [], Sql: "SELECT c.Name, x.[יעד] FROM dbo.Customers AS c JOIN [קובץ].[יעדים] AS x ON x.[לקוח] = c.CustomerId WHERE x.[יעד] > 1000");
            Equal("אורן ובניו|5000.5", Rows(await Run(free))); await runner.CheckAsync(UserAccess.Full, free, default);
            Equal(4, (await Run(new(null, [], Combine: new(CombineMode.UnionAll, [new("א", new(null, [new(file, "לקוח")])), new("ב", new(null, [], Sql: "SELECT [לקוח] FROM קובץ.יעדים WHERE [לקוח] = 1"))])))).Raw.Rows.Count);
            // אחרי החלפה התוצאה הקודמת לא בשימוש
            store.Save(Utf("לקוח,עיר,יעד,יום,פעיל\n3,אילת,7,1/1/2026,true"), "b.csv", null, null, null, null, true, t.Id, UserAccess.Full); Equal("3|אילת|7|2026-01-01|True", Rows(await Run(all, first.RunId)));
        }
        finally { Directory.Delete(folder, true); }
        // השאילתה הרגילה והשאילתה לעריכה מחזירות אותן שורות, לכל צירוף של פרמטרים ריקים
        var plain = new ReportRunner(database, config, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = 100000 }), engine);
        (int Id, int Customer, int? By)[] known = [(101, 1, 2), (102, 1, 3), (103, 2, null), (104, 3, 1)];
        foreach (var top in Enum.GetValues<GroupMode>()) foreach (var one in Enum.GetValues<GroupMode>()) foreach (var two in Enum.GetValues<GroupMode>())
        {
            ReportDefinition r = new(null, [F("Orders", "OrderId")], Sorts: [new(0)], Filters: [Cond("CustomerId", FilterOperator.Equal, null, 0, "a"), Cond("OrderId", FilterOperator.LessOrEqual, null, 1, "b"), Cond("ApprovedBy", FilterOperator.Equal, null, 2, "c"), Cond("OrderId", FilterOperator.Equal, "104", 2)],
                Parameters: [new("a", null, FieldKind.Integer), new("b", null, FieldKind.Integer), new("c", null, FieldKind.Integer)], FilterGroups: [new(0, 0, top), new(1, 0, one), new(2, 1, two)]);
            var sql = SqlBuilder.BuildEditable(real, r, JoinPlanner.Plan(real, r)).Sql;
            for (var bits = 0; bits < 8; bits++)
            {
                var given = new Dictionary<string, string?> { ["a"] = (bits & 1) > 0 ? "1" : null, ["b"] = (bits & 2) > 0 ? "102" : null, ["c"] = (bits & 4) > 0 ? "2" : null };
                async Task<string> Ids(ReportDefinition d) => string.Join(",", (await plain.RunAsync(UserAccess.Full, d, given, 100, null, false, default)).Raw.Rows.Select(x => x[0]));
                // חישוב עצמאי, ישירות על הנתונים
                bool? Of(GroupMode m, params bool?[] v) { var x = v.OfType<bool>().ToList(); return x.Count == 0 ? null : m == GroupMode.All ? x.All(b => b) : m == GroupMode.Any ? x.Any(b => b) : !x.Any(b => b); }
                var expected = string.Join(",", known.Where(o => Of(top, (bits & 1) > 0 ? o.Customer == 1 : null, Of(one, (bits & 2) > 0 ? o.Id <= 102 : null, Of(two, (bits & 4) > 0 ? o.By == 2 : null, o.Id == 104))) ?? true).Select(o => o.Id));
                Equal($"{top}{one}{two}{bits}: {expected}", $"{top}{one}{two}{bits}: {await Ids(r)}"); Equal($"{sql}: {expected}", $"{sql}: {await Ids(new(null, [], Sql: sql, Parameters: r.Parameters))}");
            }
        }
    });
    await Test("הרצה עם חלקים לא פעילים על SQL Server", async () =>
    {
        var runner = new ReportRunner(database, config, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = 100000 }), engine);
        ReportDefinition r = new(null, [F("Orders", "OrderId"), F("Customers", "City") with { Disabled = true }], Filters: [Cond("OrderId", FilterOperator.Equal, null, 0, "a") with { Disabled = true }], Parameters: [new("a", null, FieldKind.Integer, Required: true)]);
        async Task<string> Shape(ReportDefinition d) { var o = await runner.RunAsync(UserAccess.Full, d, null, 100, null, false, default); return $"{string.Join(",", o.Raw.Columns.Select(c => c.Header))} {o.Raw.Rows.Count}"; }
        Equal("OrderId 4", await Shape(r)); Equal(4L, (await runner.CountAsync(UserAccess.Full, r, null, default)).Rows);
        Equal("Name 4", await Shape(new(null, [new("", "City", Disabled: true)  , new("", "Name")], Sql: "SELECT Name, City FROM dbo.Customers")));
        ReportDefinition a = new(null, [F("Customers", "Name"), F("Customers", "City") with { Disabled = true }]), b = new(null, [new("", "Name"), new("", "City", Disabled: true)], Sql: "SELECT Name, City FROM dbo.Customers");
        Equal("Name 8", await Shape(new(null, [], Combine: new(CombineMode.UnionAll, [new("א", a), new("ב", b)]))));
    });
    await Test("תיאור של קוד על SQL Server", async () =>
    {
        ReportDefinition r = new(null, [F("Customers", "Name") with { Via = "dbo.Orders" }]);
        var runner = new ReportRunner(database, config, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = 100000 }), engine);
        Equal(4, (await runner.RunAsync(UserAccess.Full, r, null, 50, null, false, default)).Raw.Rows.Count); // ארבע הזמנות, ולא רשימת הלקוחות
    });
    await Test("מד על SQL Server", async () =>
    {
        var runner = new ReportRunner(database, config, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = 100000 }), engine);
        ReportDefinition r = new(null, [F("Customers", "Name"), F("OrderLines", "LineTotal", Aggregate.Sum)], Gauges: [new(1, Max: 22010, Low: 20, High: 50), new(1, By: 0)]); var o = await runner.RunAsync(UserAccess.Full, r, null, 100, null, false, default);
        Equal(50.0, o.Gauges[0].Gauges[0].Percent!.Value); Equal(GaugeLevel.Good, o.Gauges[0].Gauges[0].Level); Equal(o.Raw.Rows.Count, o.Gauges[1].Gauges.Count);
        // הקובץ שהמשתמש מוריד כולל את הגרפים
        o = await runner.RunAsync(UserAccess.Full, r with { Gauges = [new(1, By: 0, Kind: ChartKind.Bar)] }, null, 100, null, false, default); var file = ExportFiles.Create([("מכירות", o)], "xlsx", "מכירות", new(), null);
        using var zip = new ZipArchive(new MemoryStream(file.Content)); Equal(1, zip.Entries.Count(e => e.FullName.StartsWith("xl/charts/")));
    });
    await Test("סיכום של טבלה אחרת על SQL Server", async () =>
    {
        var runner = new ReportRunner(database, config, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = 100000 }));
        async Task<string> Run(ReportDefinition r, Dictionary<string, string?>? v = null) => Text((await runner.RunAsync(UserAccess.Full, r, v, 100, null, false, default)).Raw);
        static string Text(ReportResult r) => string.Join("; ", r.Rows.Select(x => string.Join(",", x.Select(c => c is null ? "-" : c is string t ? t : Convert.ToDecimal(c).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)))));
        Equal("101,4264,2; 102,2970,1; 103,2489,2; 104,1282,1", await Run(new(null, [F("Orders", "OrderId"), Summed("סך", lines), Summed("שורות", lines with { Function = CalcFunction.Count, Values = null })], Sorts: [new(0)])));
        // פריסה לחודשים: אוקטובר, נובמבר, דצמבר, הכול, והפרש בין האחרון לראשון
        CalcTable orders = new("dbo.Orders", CalcFunction.Count, null, [new("CustomerId", "dbo.Customers", "CustomerId")], Period: new("OrderDate", new(MonthOffset: -2), new(), BaseParameter: "חודש"), Spread: new());
        ReportDefinition months = new(null, [F("Customers", "CustomerId"), .. new CalcPick?[] { new(["0"]), new(["1"]), new(["2"]), null, new(["2"], ["0"]) }.Select((p, i) => Summed("ח" + i, orders with { Pick = p }))], Sorts: [new(0)], Parameters: [new("חודש", null, FieldKind.Month)]);
        const string expected = "1,1,1,0,2,-1; 2,0,1,0,1,0; 3,0,0,1,1,1; 4,0,0,0,0,0"; var december = new Dictionary<string, string?> { ["חודש"] = "2026-12" }; Equal(expected, await Run(months, december)); Equal(4L, (await runner.CountAsync(UserAccess.Full, months, december, default)).Rows);
        // אותה תוצאה גם אחרי מעבר לעריכה ידנית
        var (sql, _) = SqlBuilder.BuildEditable(real, months, JoinPlanner.Plan(real, months)); Equal(expected, await Run(new(null, [], Sql: sql, Parameters: months.Parameters), december));
        // חודש הבסיס הוא שדה בשורה עצמה: היעד של החודש הקודם, מתחילת השנה, וממוצע חודשי
        CalcTable target = new("dbo.MonthlyTargets", CalcFunction.Sum, [new("Target")], [new("CategoryId", "dbo.MonthlyTargets", "CategoryId")]); CalcPeriod At(PeriodBound from, PeriodBound to) => new("Period", from, to, BaseTable: "dbo.MonthlyTargets", BaseColumn: "Period");
        Equal("202610,1,-,4000,4000; 202611,1,4000,9000,4500; 202611,2,-,3000,3000; 202612,1,5000,15000,5000; 202612,2,3000,6500,3250", await Run(new(null, [F("MonthlyTargets", "Period"), F("MonthlyTargets", "CategoryId"),
            Summed("קודם", target with { Period = At(new(MonthOffset: -1), new(MonthOffset: -1)) }), Summed("מצטבר", target with { Period = At(new(Month: 1), new()) }), Summed("ממוצע", target with { Function = CalcFunction.MonthlyAverage, Period = At(new(Month: 1), new()) })], Sorts: [new(0), new(1)])));
        // פריסה לחודשים כשחודש הבסיס הוא שדה בשורה, גם בשאילתה לעריכה
        var perRow = target with { Period = At(new(MonthOffset: -1), new()), Spread = new() }; ReportDefinition both = new(null, [F("MonthlyTargets", "Period"), F("MonthlyTargets", "CategoryId"), Summed("א", perRow with { Pick = new(["0"]) }), Summed("ב", perRow with { Pick = new(["1"]) }), Summed("ג", perRow with { Pick = new(["1"], ["0"]) }), Summed("ד", perRow with { Function = CalcFunction.MonthlyAverage })], Sorts: [new(0), new(1)]);
        const string spreadByRow = "202610,1,-,4000,4000,4000; 202611,1,4000,5000,1000,4500; 202611,2,-,3000,3000,3000; 202612,1,5000,6000,1000,5500; 202612,2,3000,3500,500,3250"; Equal(spreadByRow, await Run(both)); Equal(spreadByRow, await Run(new(null, [], Sql: SqlBuilder.BuildEditable(real, both, JoinPlanner.Plan(real, both)).Sql)));
        // גם בסיס שהוא תאריך בשורה: כמה הזמנות היו ללקוח בחודש ההזמנה ובחודש שלפניו
        CalcTable near = new("dbo.Orders", CalcFunction.Count, null, [new("CustomerId", "dbo.Orders", "CustomerId")], Period: new("OrderDate", new(MonthOffset: -1), new(), BaseTable: "dbo.Orders", BaseColumn: "OrderDate"), Spread: new());
        Equal("101,0,1; 102,1,1; 103,0,1; 104,0,1", await Run(new(null, [F("Orders", "OrderId"), Summed("קודם", near with { Pick = new(["0"]) }), Summed("החודש", near with { Pick = new(["1"]) })], Sorts: [new(0)])));
        // תאריך מלא כמספר, ופריסה לפי ערכים עם חיסור
var dated = real.WithDates(new Dictionary<string, NumberDate> { ["ApprovedOn"] = NumberDate.YearMonthDay }); ReportDefinition approved = new(null, [F("Categories", "CategoryId"), Summed("אושרו", new("dbo.MonthlyTargets", CalcFunction.Count, null, [new("CategoryId", "dbo.Categories", "CategoryId")], Period: new("ApprovedOn", new(2026, 9), new(2026, 12))))], Sorts: [new(0)]);
        Equal("1,3; 2,2", Text(await database.QueryAsync(null, SqlBuilder.Build(dated, approved, JoinPlanner.Plan(dated, approved), 100), 99, default)));
        var products = lines with { Values = [new("LineTotal"), new("Quantity", true)], Spread = new("ProductId", ["1", "2"]) };
        Equal("101,1698,2556,4254; 102,-,-,-; 103,-,-,-; 104,-,1278,1278", await Run(new(null, [F("Orders", "OrderId"), Summed("1", products with { Pick = new(["1"]) }), Summed("2", products with { Pick = new(["2"]) }), Summed("הכול", products)], Sorts: [new(0)])));
        // הרשאות רוחב חלות גם על הטבלה המסוכמת, למרות שהיא לא מצורפת לדוח
        var access = new UserAccess("דנה", false, new Profile("p", Tables: ["dbo.Orders", "dbo.Employees", "dbo.Customers"]), new RowRule("dbo.Employees.EmployeeId", ["dbo.Employees.EmployeeId", "dbo.Orders.CreatedBy"], "SELECT EmployeeId FROM dbo.UserEmployees WHERE UserName = @user"));
        Equal("1,1; 2,1; 3,0; 4,0", Text((await runner.RunAsync(access, new(null, [F("Customers", "CustomerId"), Summed("הזמנות", orders with { Period = null, Spread = null })], Sorts: [new(0)]), null, 100, null, false, default)).Raw));
        try { await runner.RunAsync(access, new(null, [F("Orders", "OrderId"), Summed("סך", lines)]), null, 100, null, false, default); throw new Exception("טבלה חסומה נקראה"); } catch (ReportException e) { Contains("לא קיימת", e.Message); }
        var union = await runner.RunAsync(UserAccess.Full, new("u", [], Combine: new(CombineMode.UnionAll, [new("א", months), new("ב", months)])), december, 100, null, false, default); Equal(8, union.Raw.Rows.Count); Equal(true, union.Sql is not null);
    });
    await Test("הרשאות רוחב על SQL Server", async () =>
    {
        var rule = new RowRule("dbo.Employees.EmployeeId", ["dbo.Employees.EmployeeId", "dbo.Orders.CreatedBy"], "SELECT EmployeeId FROM dbo.UserEmployees WHERE UserName = @user"); var tables = new Profile("p", Tables: ["dbo.Orders", "dbo.OrderLines", "dbo.Employees", "dbo.Customers"]);
        async Task<ReportResult> As(string user, ReportDefinition r) { var s = await database.GetSchemaAsync(null, false, new UserAccess(user, false, tables, rule), default); return await database.QueryAsync(null, SqlBuilder.Build(s, r, JoinPlanner.Plan(s, r), 100), 99, default); }
        ReportDefinition orders = new(null, [F("Orders", "OrderId")], Sorts: [new(0)]), total = new(null, [F("OrderLines", "LineTotal", Aggregate.Sum)]);
        Equal("101,103", string.Join(",", (await As("דנה", orders)).Rows.Select(r => r[0]))); Equal(6753m, (decimal)(await As("דנה", total)).Rows[0][0]!); Equal("102,104", string.Join(",", (await As("יוסי", orders)).Rows.Select(r => r[0]))); Equal(0, (await As("אחר", orders)).Rows.Count);
        try { await database.AllowedAsync(rule with { Sql = "SELECT Nope FROM dbo.UserEmployees" }, "x", default); throw new Exception("לא נכשל"); } catch (ReportException e) { Contains("הרשאות הרוחב", e.Message); }
    });
    await Test("פרוצדורה עם פרמטר פלט", async () =>
    {
        var p = real.GetProcedure("dbo.SalesByCustomer");
        var o = await database.ExecuteAsync(null, p, ParameterResolver.BindArguments(p, new(p.Id, [new("@FromDate", Value: "2026-11-01"), new("@MinTotal", ArgumentMode.Null)]), new Dictionary<string, string?>()), 100, default);
        Equal(3, o.Result.Rows.Count); Equal(3, Convert.ToInt32(o.Outputs["@RowsFound"])); Equal("CustomerName", o.Result.Columns[0].Header);
        Equal(null, p.Blocked); Throws("UPDATE dbo.Orders", () => real.GetProcedure("dbo.MoveOrdersToToday"));
        // גם אם המבנה השמור ישן, הבדיקה שלפני ההרצה עוצרת אותה
        try { await database.ExecuteAsync(null, new("dbo", "MoveOrdersToToday", []), [], 100, default); throw new Exception("הפרוצדורה לא נחסמה"); } catch (ReportException e) { Contains("חסומה", e.Message); }
    });
}
else Console.WriteLine("הבדיקות מול SQL Server דולגו: REPORT_TEST_CONNECTION לא מוגדר.");

Console.WriteLine($"עברו {passed}, נכשלו {failed}.");
return failed == 0 ? 0 : 1;

sealed class FakeEnvironment : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
{
    public string ContentRootPath { get; set; } = Path.GetTempPath();
    public string EnvironmentName { get; set; } = "Test";
    public string ApplicationName { get; set; } = "Test";
    public string WebRootPath { get; set; } = "";
    public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = null!;
}
