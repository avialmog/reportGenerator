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
await Sync("אזהרה כששורות מוכפלות", () =>
{
    Equal(1, JoinPlanner.Plan(schema, new(null, [F("Orders", "OrderId"), F("OrderLines", "LineTotal"), F("Payments", "Amount")])).Warnings.Count);
    Equal(0, JoinPlanner.Plan(schema, new(null, [F("Customers", "Name"), F("Orders", "OrderId"), F("OrderLines", "LineTotal")])).Warnings.Count);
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

// ---- פרמטרים ----
await Sync("פרמטרים: חובה, ברירת מחדל, וריק שמבטל סינון", () =>
{
    var r = new ReportDefinition(null, [F("Orders", "OrderId")], Filters: [new("dbo.Orders", "OrderDate", FilterOperator.GreaterOrEqual, Parameter: "from")], Parameters: [new("from", "מתאריך", FieldKind.Date, "2026-01-01")]);
    Equal("2026-01-01", ParameterResolver.ApplyToFilters(r, ParameterResolver.Resolve(r, null)).Filters![0].Value);
    Equal(0, ParameterResolver.ApplyToFilters(r, ParameterResolver.Resolve(r, new Dictionary<string, string?> { ["from"] = "" })).Filters!.Count);
    Throws("תאריך", () => ParameterResolver.Resolve(r, new Dictionary<string, string?> { ["from"] = "אתמול" }));
    Throws("יש להזין", () => ParameterResolver.Resolve(r with { Parameters = [new("x", Required: true)] }, null));
});
await Sync("ארגומנטים לפרוצדורה", () =>
{
    var p = new Procedure("dbo", "P", [new("@A", "int", FieldKind.Integer, false), new("@B", "date", FieldKind.Date, false), new("@C", "nvarchar", FieldKind.Text, false), new("@Out", "int", FieldKind.Integer, true)]);
    var b = ParameterResolver.BindArguments(p, new("dbo.P", [new("@A", Parameter: "a"), new("@B", ArgumentMode.Null), new("@C", ArgumentMode.Omit)]), new Dictionary<string, string?> { ["a"] = "7" });
    Equal("@A=7,@B=,@Out=", string.Join(",", b.Select(x => $"{x.Parameter.Name}={x.Value}")));
    Throws("אין פרמטר", () => ParameterResolver.BindArguments(p, new("dbo.P", [new("@X")]), new Dictionary<string, string?>()));
});

// ---- קבוצות וסיכומים ----
OutputColumn Out(string h, FieldKind k, FieldFormat? f = null) => new(h, k, f ?? new FieldFormat());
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
        var saved = await store.SaveAsync(null, new("מכירות/2026", [F("Orders", "OrderId")], Database: "Archive"), default);
        Equal($"מכירות2026_{saved.Id:N}.json", Path.GetFileName(Directory.GetFiles(folder).Single()));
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
    }
    finally { Directory.Delete(folder, true); }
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
    var real = await database.GetSchemaAsync(null, false, default);
    await Sync("קריאת המבנה", () => { Equal(8, real.Tables.Count); Equal(7, real.ForeignKeys.Count); Equal(3, real.Procedures.Single().Parameters.Count); Equal(true, real.GetColumn("dbo.Orders", "OrderId").IsKey); });
    async Task<ReportResult> Query(ReportDefinition r, int limit = 100) => await database.QueryAsync(null, SqlBuilder.Build(real, r, JoinPlanner.Plan(real, r), limit + 1), limit, default);
    await Test("דוח עם צירוף, סיכום, קיבוץ ומיון", async () =>
    {
        var r = await Query(new(null, [F("Customers", "Name"), F("OrderLines", "LineTotal", Aggregate.Sum), F("OrderLines", "Quantity", Aggregate.Average)], Sorts: [new(1, true)]));
        Equal(4, r.Rows.Count); Equal("אורן ובניו", (string)r.Rows[0][0]!); Equal(7234m, (decimal)r.Rows[0][1]!);
    });
    await Test("סינון, הגבלת שורות וקישור ידני", async () =>
    {
        Equal(2, (await Query(new(null, [F("Orders", "OrderId")], Filters: [new("dbo.Orders", "OrderDate", FilterOperator.Equal, "2026-11-12")]))).Rows.Count);
        var cut = await Query(new(null, [F("Orders", "OrderId")]), 3); Equal(3, cut.Rows.Count); Equal(true, cut.Truncated);
        Equal(1, (await Query(new(null, [F("Customers", "Name")], Filters: [new("dbo.Customers", "Name", FilterOperator.Contains, "שיווק")]))).Rows.Count);
        Equal(3, (await Query(new(null, [F("Customers", "Name"), F("CityRegions", "Region")], Links: [new("dbo.Customers", "dbo.CityRegions", Columns: [new("City", "CityName")], Type: JoinType.Inner)]))).Rows.Count);
    });
    await Test("פרוצדורה עם פרמטר פלט", async () =>
    {
        var p = real.GetProcedure("dbo.SalesByCustomer");
        var o = await database.ExecuteAsync(null, p, ParameterResolver.BindArguments(p, new(p.Id, [new("@FromDate", Value: "2026-11-01"), new("@MinTotal", ArgumentMode.Null)]), new Dictionary<string, string?>()), 100, default);
        Equal(3, o.Result.Rows.Count); Equal(3, Convert.ToInt32(o.Outputs["@RowsFound"])); Equal("CustomerName", o.Result.Columns[0].Header);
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
