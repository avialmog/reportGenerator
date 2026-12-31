using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReportGenerator.Core;

/// <summary>
/// סקריפטים של הדוח ב-JavaScript. Parameters רץ לפני ההרצה ומשנה או בודק ערכים, Rows מעבד את כל השורות, ו-Style קובע עיצוב לשורה או לתא.
/// סקריפט של שדה נמצא בשדה עצמו.
/// </summary>
public sealed record ReportScripts(string? Parameters = null, string? Rows = null, string? Style = null)
{
    public static string? Text(string? code) => string.IsNullOrWhiteSpace(code) ? null : code;

    /// <summary>כל הסקריפטים של הדוח ושל השאילתות שבתוכו, עם הסוג שלהם.</summary>
    public static IEnumerable<string> Of(ReportDefinition r) =>
        new[] { ("p", Text(r.Scripts?.Parameters)), ("r", Text(r.Scripts?.Rows)), ("s", Text(r.Scripts?.Style)) }.Concat((r.Fields ?? []).Select(f => ("f", Text(f.Script))))
            .Where(s => s.Item2 is not null).Select(s => $"{s.Item1}:{s.Item2}").Concat((r.Combine?.Parts ?? []).SelectMany(p => Of(p.Report)));
}

/// <summary>צבעים בתבנית ‎#rrggbb.</summary>
public sealed record CellStyle(string? Color = null, string? Background = null, bool Bold = false, bool Italic = false)
{
    public static CellStyle? Merge(CellStyle? row, CellStyle? cell) => row is null ? cell : cell is null ? row : new(cell.Color ?? row.Color, cell.Background ?? row.Background, cell.Bold || row.Bold, cell.Italic || row.Italic);
}
/// <summary>Cells הוא לפי מיקום השדה בתוצאה.</summary>
public sealed record ScriptStyle(CellStyle? All, IReadOnlyDictionary<int, CellStyle> Cells);

/// <summary>מריץ JavaScript בלי גישה לשום דבר מחוץ לסקריפט, ועם הגבלת זמן וזיכרון.</summary>
public interface IScriptEngine
{
    /// <summary>טוען את library, קורא לפונקציה run עם input, ומחזיר את הטקסט שהיא החזירה.</summary>
    string Run(string library, string input, CancellationToken ct);
}

/// <summary>מעביר את נתוני הדוח לסקריפטים ובחזרה.</summary>
public sealed partial class ScriptRunner(IScriptEngine engine)
{
    public const int MaxRows = 200_000, MaxCode = 50_000;
    private const long Exact = 9_007_199_254_740_991; // מעבר לזה מספר ב-JavaScript מאבד ספרות
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>בדיקת כתיב בלבד. kind הוא field, rows, style או parameters.</summary>
    public void Check(string kind, string? code, CancellationToken ct)
    {
        if (kind is not ("field" or "rows" or "style" or "parameters")) throw new ReportException("סוג הסקריפט לא מוכר.");
        if (ReportScripts.Text(code) is null) throw new ReportException("הסקריפט ריק.");
        using var _ = Call("check", w => { w.WriteString("as", kind); Code(w, code!); }, ct);
    }

    /// <summary>
    /// הערכים שאיתם הדוח ירוץ, אחרי סקריפט הפרמטרים. פרמטר חובה וטווח נבדקים רק אחרי הסקריפט, כי הוא יכול להשלים ערך.
    /// </summary>
    public IReadOnlyDictionary<string, string?>? Parameters(ReportDefinition report, IReadOnlyDictionary<string, string?>? supplied, CancellationToken ct)
    {
        if (ReportScripts.Text(report.Scripts?.Parameters) is not { } code) return supplied;
        var all = Combiner.Parameters(report);
        var values = ParameterResolver.Resolve(report with { Parameters = all.Select(p => p with { Required = false, RangeStart = null }).ToList() }, supplied);
        using var d = Call("parameters", w => { Code(w, code); Values(w, all, values); }, ct);
        foreach (var change in d.RootElement.GetProperty("changed").EnumerateObject())
        {
            var p = all.First(x => x.Name == change.Name);
            values[p.Name] = change.Value.ValueKind == JsonValueKind.Object && change.Value.TryGetProperty("a", out var list)
                ? JsonSerializer.Serialize(list.EnumerateArray().Select(v => Plain(Read(v), p.Kind)).Where(v => !string.IsNullOrEmpty(v))) : Plain(Read(change.Value), p.Kind);
        }
        return values;
    }

    /// <summary>
    /// מחשב את שדות הסקריפט, מעבד את השורות וקובע עיצוב. העמודות של result הן לפי סדר השדות בדוח, והשורות המקוריות לא משתנות.
    /// </summary>
    /// <param name="sort">true: התוצאה עוד לא מוינה לפי הדוח.</param>
    /// <param name="values">ערכי הפרמטרים אחרי הבדיקה.</param>
    public (ReportResult Result, IReadOnlyList<string> Warnings) Apply(ReportDefinition report, ReportResult result, bool sort, IReadOnlyDictionary<string, string?> values, CancellationToken ct)
    {
        var fields = report.Fields.Index().Where(f => ReportScripts.Text(f.Item.Script) is not null).ToList();
        var (rowsCode, styleCode) = (ReportScripts.Text(report.Scripts?.Rows), ReportScripts.Text(report.Scripts?.Style));
        var names = DataExporter.Unique(result.Columns.Select(c => c.Header)); var parameters = Combiner.Parameters(report); var warnings = new List<string>();
        void Data(Utf8JsonWriter w, ReportResult r) { Values(w, parameters, values); Rows(w, names, r.Rows); }

        if (fields.Count > 0 && result.Rows.Count > 0)
        {
            using var d = Call("fields", w =>
            {
                w.WriteStartArray("fields");
                foreach (var (i, f) in fields) { w.WriteStartObject(); w.WriteNumber("index", i); Code(w, f.Script!); w.WriteEndObject(); }
                w.WriteEndArray(); Data(w, result);
            }, ct);
            var rows = result.Rows.Select(r => (object?[])r.Clone()).ToList(); // התוצאה המקורית שמורה לשימוש חוזר
            foreach (var ((i, _), column) in fields.Zip(d.RootElement.GetProperty("values").EnumerateArray()))
                foreach (var (n, v) in column.EnumerateArray().Index()) rows[n][i] = Read(v);
            result = Typed(result with { Rows = rows }, fields.Select(f => f.Index), true);
        }

        var ordered = (report.Groups ?? []).Select(g => g.Field).Concat((report.Sorts ?? []).Select(s => s.Field)).Any(i => fields.Any(f => f.Index == i));
        if (sort || ordered) result = LayoutBuilder.Sort(result, report);

        if (rowsCode is not null)
        {
            using var d = Call("rows", w => { Code(w, rowsCode); Data(w, result); }, ct);
            var output = d.RootElement.GetProperty("rows");
            if (output.GetArrayLength() > MaxRows) throw new ReportException($"הסקריפט של השורות החזיר יותר מ-{MaxRows:N0} שורות.");
            var touched = new HashSet<int>(); var rows = new List<object?[]>();
            foreach (var item in output.EnumerateArray())
            {
                var from = item[0].GetInt32(); var row = from >= 0 ? (object?[])result.Rows[from].Clone() : new object?[names.Count];
                foreach (var cell in item[1].EnumerateObject()) { var i = int.Parse(cell.Name, Inv); row[i] = Read(cell.Value); touched.Add(i); }
                rows.Add(row);
            }
            result = Typed(result with { Rows = rows }, touched, false);
            if (d.RootElement.GetProperty("unknown") is var unknown && unknown.GetArrayLength() > 0)
                warnings.Add($"הסקריפט כתב לשדות שלא קיימים בדוח, והם לא מוצגים: {string.Join(", ", unknown.EnumerateArray().Take(5).Select(u => u.GetString()))}. כדי להוסיף עמודה מוסיפים שדה JavaScript.");
            // שורות של אותה קבוצה חייבות להיות ברצף. בתוך כל קבוצה נשאר הסדר של הסקריפט.
            if (report.Groups is { Count: > 0 }) result = LayoutBuilder.Sort(result, report with { Sorts = null });
        }
        if (result.Truncated && (rowsCode is not null || ordered)) warnings.Add("הסקריפט והמיון רצו רק על השורות שנטענו, ולא על כל הנתונים.");

        if (styleCode is not null && result.Rows.Count > 0)
        {
            using var d = Call("style", w => { Code(w, styleCode); Data(w, result); }, ct);
            var styles = new Dictionary<object?[], ScriptStyle>(ReferenceEqualityComparer.Instance);
            foreach (var (n, s) in d.RootElement.GetProperty("styles").EnumerateArray().Index())
                if (s.ValueKind == JsonValueKind.Object) styles[result.Rows[n]] = new ScriptStyle(Style(s.GetProperty("all")), s.GetProperty("cells").EnumerateObject().ToDictionary(c => int.Parse(c.Name, Inv), c => Style(c.Value)!));
            result = result with { Styles = styles };
        }
        return (result, warnings);
    }

    private JsonDocument Call(string kind, Action<Utf8JsonWriter> write, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer)) { w.WriteStartObject(); w.WriteString("kind", kind); write(w); w.WriteEndObject(); }
        JsonDocument d;
        try { d = JsonDocument.Parse(engine.Run(Library, Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length), ct)); }
        catch (JsonException) { throw new ReportException("הסקריפט החזיר תוצאה לא תקינה."); }
        if (d.RootElement.TryGetProperty("error", out var error)) { var text = error.GetString(); d.Dispose(); throw new ReportException(text ?? "הסקריפט נכשל."); }
        return d;
    }

    private static void Code(Utf8JsonWriter w, string code)
    {
        if (code.Length > MaxCode) throw new ReportException($"הסקריפט ארוך מדי. אפשר עד {MaxCode:N0} תווים.");
        w.WriteString("code", code);
    }

    private static void Rows(Utf8JsonWriter w, List<string> names, IReadOnlyList<object?[]> rows)
    {
        w.WriteStartArray("columns"); foreach (var n in names) w.WriteStringValue(n); w.WriteEndArray();
        w.WriteStartArray("rows");
        foreach (var r in rows) { w.WriteStartArray(); foreach (var v in r) Write(w, v); w.WriteEndArray(); }
        w.WriteEndArray();
    }

    private static void Values(Utf8JsonWriter w, IReadOnlyList<ReportParameter> parameters, IReadOnlyDictionary<string, string?> values)
    {
        w.WriteStartObject("params");
        foreach (var p in parameters)
        {
            w.WritePropertyName(p.Name);
            object? Parsed(string? v) => string.IsNullOrEmpty(v) ? null : ValueParser.Parse(v, p.Kind, "", p.Label ?? p.Name);
            var value = values.GetValueOrDefault(p.Name);
            if (!p.Multiple) { Write(w, Parsed(value)); continue; }
            w.WriteStartObject(); w.WriteStartArray("a"); foreach (var v in ParameterResolver.List(value)) Write(w, Parsed(v)); w.WriteEndArray(); w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter w, object? v)
    {
        switch (v)
        {
            case null: w.WriteNullValue(); break;
            case bool b: w.WriteBooleanValue(b); break;
            case byte or short or int: w.WriteNumberValue(Convert.ToInt32(v, Inv)); break;
            case long l when l is <= Exact and >= -Exact: w.WriteNumberValue(l); break;
            case decimal m: w.WriteNumberValue(m); break;
            case double d: if (double.IsFinite(d)) w.WriteNumberValue(d); else w.WriteNullValue(); break;
            case float f: if (float.IsFinite(f)) w.WriteNumberValue(f); else w.WriteNullValue(); break;
            case DateTime t: w.WriteStartObject(); w.WriteString("d", t.ToString("yyyy-MM-ddTHH:mm:ss.fff", Inv)); w.WriteEndObject(); break;
            default: w.WriteStringValue(Convert.ToString(v, Inv)); break;
        }
    }

    private static object? Read(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.String: return e.GetString();
            case JsonValueKind.Number:
                if (e.TryGetInt64(out var l)) return l;
                var d = e.GetDouble(); return Math.Abs(d) < 1e28 ? (decimal)d : d; // ההמרה מעגלת ל-15 ספרות, וכך 0.1+0.2 הוא 0.3
            case JsonValueKind.Object when e.TryGetProperty("d", out var t) && DateTime.TryParse(t.GetString(), Inv, DateTimeStyles.None, out var date): return date;
            case JsonValueKind.Null: return null;
            default: throw new ReportException("הסקריפט החזיר ערך שאי אפשר להציג בדוח.");
        }
    }

    private static string? Plain(object? v, FieldKind kind) => v switch
    {
        null => null, bool b => b ? "true" : "false",
        DateTime d => d.ToString(kind == FieldKind.Month ? "yyyy-MM" : d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss", Inv),
        _ => Convert.ToString(v, Inv),
    };

    /// <summary>קובע את הסוג של עמודות שהסקריפט כתב, ומאחד סוגים של מספרים כדי שמיון וסיכום יעבדו.</summary>
    private static ReportResult Typed(ReportResult r, IEnumerable<int> touched, bool own)
    {
        var columns = r.Columns.ToList();
        foreach (var i in touched)
        {
            var used = r.Rows.Select(x => x[i]).Where(v => v is not null).ToList(); if (used.Count == 0) continue;
            FieldKind kind;
            if (used.All(v => v is byte or short or int or long or decimal or double or float))
            {
                var whole = used.All(v => v is byte or short or int or long); var floating = used.Any(v => v is double or float);
                if (used.Select(v => v!.GetType()).Distinct().Count() > 1)
                    foreach (var row in r.Rows) if (row[i] is { } v) row[i] = whole ? Convert.ToInt64(v, Inv) : floating ? Convert.ToDouble(v, Inv) : Convert.ToDecimal(v, Inv);
                kind = whole && (own || columns[i].Kind != FieldKind.Decimal) ? FieldKind.Integer : FieldKind.Decimal;
            }
            else kind = used.All(v => v is DateTime) ? FieldKind.Date : used.All(v => v is bool) ? FieldKind.Boolean : used.All(v => v!.GetType() == used[0]!.GetType()) && used[0] is not string ? columns[i].Kind : FieldKind.Text;
            columns[i] = columns[i] with { Kind = kind };
        }
        return r with { Columns = columns };
    }

    private static CellStyle? Style(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        string? Color(string name) => e.TryGetProperty(name, out var v) && v.GetString() is { Length: > 0 } text ? Hex(text) : null;
        bool On(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        return new CellStyle(Color("color"), Color("background"), On("bold"), On("italic"));
    }

    [GeneratedRegex("^#(?:[0-9a-f]{3}|[0-9a-f]{6})$")] private static partial Regex HexPattern();
    private static string Hex(string text)
    {
        var t = text.Trim().ToLowerInvariant();
        if (HexPattern().IsMatch(t)) return t.Length == 7 ? t : $"#{t[1]}{t[1]}{t[2]}{t[2]}{t[3]}{t[3]}";
        var c = System.Drawing.Color.FromName(t.Replace("grey", "gray"));
        if (!c.IsKnownColor || c.IsSystemColor || c.A != 255) throw new ReportException($"הצבע \"{text}\" לא מוכר. כותבים שם של צבע באנגלית, למשל red, או קוד כמו #c62828.");
        return $"#{c.R:x2}{c.G:x2}{c.B:x2}";
    }

    /// <summary>הצד של JavaScript. ערך מוחזר רק אם השתנה, וכך מספרים ארוכים ותאריכים מדויקים לא נפגעים בדרך.</summary>
    private const string Library = """
        globalThis.console ??= {}; for (const n of ["log", "info", "warn", "error", "debug"]) console[n] = () => {};
        globalThis.run = (() => {
          "use strict";
          const { parse, stringify } = JSON, SOURCE = Symbol("source"), two = n => String(n).padStart(2, "0"), has = (o, k) => Object.prototype.hasOwnProperty.call(o, k);
          class Failure extends Error {}
          const decode = v => v === null || typeof v !== "object" ? v : v.a ? v.a.map(decode) : new Date(v.d);
          const date = d => `${String(d.getFullYear()).padStart(4, "0")}-${two(d.getMonth() + 1)}-${two(d.getDate())}T${two(d.getHours())}:${two(d.getMinutes())}:${two(d.getSeconds())}.${String(d.getMilliseconds()).padStart(3, "0")}`;
          const encode = v => {
            if (v === undefined || v === null) return null;
            if (v instanceof Date) return isNaN(v) || v.getFullYear() < 1 || v.getFullYear() > 9999 ? null : { d: date(v) };
            switch (typeof v) { case "number": return Number.isFinite(v) ? v : null; case "string": case "boolean": return v; case "bigint": return String(v); }
            throw new Failure("הסקריפט החזיר אובייקט. אפשר להחזיר טקסט, מספר, תאריך, true או false, או null.");
          };
          const same = (a, b) => a === b || a !== null && b !== null && typeof a === "object" && typeof b === "object" && a.d === b.d;
          // בלי זה, טעות בשם של שדה הייתה נותנת עמודה ריקה בלי הסבר
          const strict = (o, what) => new Proxy(o, { get: (t, k) => { if (typeof k === "string" && !(k in t) && k !== "toJSON" && k !== "then") throw new Failure(`אין ${what} בשם "${k}".`); return t[k]; } });
          const explain = (e, where) => {
            if (e instanceof Failure) return `${where}: ${e.message}`;
            if (!(e instanceof Error)) return String(e);
            if (e.constructor === Error) return e.message; // הודעה שכותב הסקריפט זרק בעצמו
            const at = /<anonymous>:(\d+):\d+/.exec(e.stack || ""), line = at ? Number(at[1]) - 3 : 0;
            return `שגיאה ב${where}${line > 0 ? `, שורת קוד ${line}` : ""}: ${e.name}: ${e.message}`;
          };
          const fail = (e, where) => { const x = new Failure(explain(e, where)); x.final = true; return x; };
          const attempt = (where, f) => { try { return f(); } catch (e) { throw e.final ? e : fail(e, where); } };
          const compile = (names, code, where, value) => attempt(where, () => {
            if (value) { try { return new Function(...names, `"use strict"; return (\n${code.trim().replace(/;+$/, "")}\n)`); } catch (e) { if (!(e instanceof SyntaxError)) throw e; } }
            const f = new Function(...names, `"use strict";\n${code}\n`);
            if (value && !/\breturn\b/.test(code)) throw new Failure("חסר return שמחזיר את הערך.");
            return f;
          });
          const FIELD = ["row", "index", "rows", "params"], ROWS = ["rows", "params", "columns"], STYLE = ["row", "index", "params"], PARAMETERS = ["params"];
          const decodeParams = job => { const p = {}; for (const [k, v] of Object.entries(job.params)) p[k] = decode(v); return p; };
          const paramsOf = job => strict(decodeParams(job), "פרמטר");
          const rowsOf = job => job.rows.map((values, n) => { const r = { [SOURCE]: n }; job.columns.forEach((c, i) => r[c] = decode(values[i])); return strict(r, "שדה"); });
          const LOOK = ["color", "background", "bold", "italic"];
          const look = s => {
            const out = {}; for (const k of Object.keys(s)) if (k !== "cells" && !LOOK.includes(k)) throw new Failure(`המאפיין "${k}" לא מוכר. אפשר: color, background, bold, italic, cells.`);
            if (s.color) out.color = String(s.color); if (s.background) out.background = String(s.background); if (s.bold) out.bold = true; if (s.italic) out.italic = true; return out;
          };
          const jobs = {
            check(job) { const [names, value] = { field: [FIELD, true], rows: [ROWS, false], style: [STYLE, true], parameters: [PARAMETERS, false] }[job.as]; compile(names, job.code, "סקריפט", value); return {}; },
            parameters(job) {
              const where = "סקריפט הפרמטרים", bare = decodeParams(job), f = compile(PARAMETERS, job.code, where);
              return attempt(where, () => {
                const back = f(strict(bare, "פרמטר")); if (back !== undefined && back !== null) { if (typeof back !== "object") throw new Failure("אפשר להחזיר רק אובייקט של ערכים, או לשנות את params."); if (back !== bare) for (const k of Object.keys(back)) bare[k] = back[k]; }
                const changed = {};
                for (const [k, v] of Object.entries(bare)) {
                  if (!has(job.params, k)) throw new Failure(`אין פרמטר בשם "${k}".`);
                  const old = job.params[k], list = old !== null && typeof old === "object" && "a" in old;
                  const now = list ? { a: (v === null || v === undefined ? [] : Array.isArray(v) ? v : [v]).map(encode) } : encode(v);
                  if (list ? stringify(now) !== stringify(old) : !same(now, old)) changed[k] = now;
                }
                return { changed };
              });
            },
            fields(job) {
              const rows = rowsOf(job), params = paramsOf(job);
              return { values: job.fields.map(({ index, code }) => {
                const name = job.columns[index], f = compile(FIELD, code, `השדה "${name}"`, true);
                return rows.map((r, n) => attempt(`השדה "${name}", רשומה ${n + 1}`, () => { const v = encode(f(r, n, rows, params)); r[name] = decode(v); return v; }));
              }) };
            },
            rows(job) {
              const where = "סקריפט השורות", rows = rowsOf(job), f = compile(ROWS, job.code, where), at = new Map(job.columns.map((c, i) => [c, i])), unknown = new Set();
              return attempt(where, () => {
                const back = f(rows, paramsOf(job), [...job.columns]), list = back === undefined || back === null ? rows : back;
                if (!Array.isArray(list)) throw new Failure("צריך להחזיר מערך של שורות, או לשנות את rows.");
                return { rows: list.map(r => {
                  if (r === null || typeof r !== "object") throw new Failure("כל שורה צריכה להיות אובייקט, למשל { \"שם השדה\": ערך }.");
                  const from = r[SOURCE] ?? -1, cells = {};
                  for (const k of Object.keys(r)) { const i = at.get(k); if (i === undefined) { unknown.add(k); continue; } const v = encode(r[k]); if (from < 0 || !same(v, job.rows[from][i])) cells[i] = v; }
                  if (from >= 0) job.columns.forEach((c, i) => { if (!has(r, c)) cells[i] = null; });
                  return [from, cells];
                }), unknown: [...unknown] };
              });
            },
            style(job) {
              const rows = rowsOf(job), params = paramsOf(job), f = compile(STYLE, job.code, "סקריפט העיצוב", true), at = new Map(job.columns.map((c, i) => [c, i]));
              return { styles: rows.map((r, n) => attempt(`סקריפט העיצוב, רשומה ${n + 1}`, () => {
                const s = f(r, n, params); if (!s) return null;
                if (typeof s !== "object") throw new Failure("צריך להחזיר אובייקט, למשל { color: \"red\" }, או null.");
                const all = look(s), cells = {};
                for (const [k, v] of Object.entries(s.cells ?? {})) { if (!v) continue; if (!at.has(k)) throw new Failure(`אין שדה בשם "${k}".`); if (typeof v !== "object") throw new Failure("העיצוב של תא הוא אובייקט, למשל { bold: true }."); cells[at.get(k)] = look(v); }
                return { all, cells };
              })) };
            },
          };
          return text => { try { const job = parse(text); return stringify(jobs[job.kind](job)); } catch (e) { return stringify({ error: e.final ? e.message : explain(e, "הסקריפט") }); } };
        })();
        """;
}
