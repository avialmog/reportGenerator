namespace ReportGenerator.Core;

/// <summary>
/// הופך שאילתת SELECT לדוח של שדות, קישורים וסינון, כאילו נבנה במסך. מה שהמסך לא יודע לבטא בדיוק באותה משמעות נדחה עם הסיבה, והדוח נשאר שאילתה ערוכה.
/// </summary>
public static class SqlImport
{
    /// <summary>מפריד את ה-WITH מהשאילתה הראשית. הרשימה ריקה כשאין WITH.</summary>
    public static (IReadOnlyList<Cte> Ctes, string Main) Split(string sql)
    {
        var t = SqlGuard.Scan(sql).ToList(); var list = new List<Cte>();
        if (t.Count == 0 || !Is(t, 0, "WITH")) return (list, sql);
        var i = 1;
        while (true)
        {
            var name = ScriptReader.Unquote(At(t, i++));
            if (At(t, i) == "(") throw No("רשימת עמודות אחרי השם של ה-CTE");
            if (!Is(t, i++, "AS") || At(t, i) != "(") throw No("המבנה של ה-WITH");
            var open = i; var depth = 0; do { if (At(t, i) == "(") depth++; else if (At(t, i) == ")") depth--; i++; } while (depth > 0 && i < t.Count);
            list.Add(new Cte(name, sql[t[open].End..t[i - 1].Start].Trim('\n', '\r')));
            if (At(t, i) != ",") break; i++;
        }
        return (list, i < t.Count ? sql[t[i].Start..] : "");
    }

    /// <param name="sql">השאילתה הראשית, בלי WITH. ה-CTE כבר נמצאים ב-schema.</param>
    public static ReportDefinition Build(DatabaseSchema schema, string sql, IReadOnlyList<ReportParameter> parameters, IReadOnlyList<Cte>? ctes = null)
    {
        var t = SqlGuard.Scan(sql).ToList(); if (t.Count > 0 && t[^1].Text == ";") t.RemoveAt(t.Count - 1);
        // ---- חלוקה לפסוקיות ----
        var at = new Dictionary<string, int>(); var depth = 0;
        for (var n = 0; n < t.Count; n++)
        {
            if (t[n].Text == "(") depth++; else if (t[n].Text == ")") depth--;
            if (depth > 0) continue;
            var w = t[n].Text.ToUpperInvariant();
            if (w is "UNION" or "INTERSECT" or "EXCEPT" or "HAVING" or "OPTION" or "FOR" or "INTO" or "TOP" or "DISTINCT" or "OFFSET" or "APPLY" or "PIVOT" or "UNPIVOT" or "WINDOW") throw No(w);
            if (w is "SELECT" or "FROM" or "WHERE" or "GROUP" or "ORDER" && !at.TryAdd(w, n)) throw No("כמה פסוקיות " + w);
        }
        if (!at.ContainsKey("SELECT") || at["SELECT"] != 0 || !at.TryGetValue("FROM", out var from)) throw No("שאילתה בלי FROM");
        int After(string w) => at.Values.Where(v => v > at[w]).DefaultIfEmpty(t.Count).Min();

        // ---- FROM ----
        var tables = new List<(string Alias, Table Table)>(); var links = new List<LinkChoice>(); var joins = new List<(string Right, JoinType Type, string? Left)>();
        var (i, end) = (from + 1, After("FROM"));
        (string Alias, Table Table) Source()
        {
            if (At(t, i) == "(") throw No("תת-שאילתה ב-FROM");
            var parts = new List<string> { Name(t, i++) }; while (At(t, i) == "." && i < end) { parts.Add(Name(t, i + 1)); i += 2; }
            if (At(t, i) == "(" && !Is(t, i + 1, "NOLOCK")) throw No("פונקציה ב-FROM");
            if (parts.Count > 2) throw No("טבלה ממסד אחר");
            var table = Find(schema, parts);
            var alias = parts[^1]; if (Is(t, i, "AS")) { alias = Name(t, i + 1); i += 2; } else if (i < end && !Keyword(t, i) && At(t, i) is not ("(" or ",")) alias = Name(t, i++);
            // קריאה בלי נעילה: רק משפיע על המתנה, ולא על המבנה של הדוח
            if (Is(t, i, "WITH")) i++; if (At(t, i) == "(") { if (!Is(t, i + 1, "NOLOCK") || At(t, i + 2) != ")") throw No("רמז (hint) לטבלה"); i += 3; }
            if (tables.Any(x => x.Table.Id == table.Id)) throw No($"הטבלה {table.Id} פעמיים באותה שאילתה");
            if (tables.Any(x => x.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase))) throw No($"הכינוי {alias} פעמיים");
            return (alias, table);
        }
        tables.Add(Source());
        while (i < end)
        {
            if (At(t, i) == ",") throw No("טבלאות עם פסיק במקום JOIN");
            var type = JoinType.Inner;
            if (Is(t, i, "INNER")) i++; else if (Is(t, i, "LEFT")) { type = JoinType.Left; i++; if (Is(t, i, "OUTER")) i++; } else if (Is(t, i, "CROSS")) { type = JoinType.Cross; i++; }
            if (!Is(t, i, "JOIN")) throw No($"{At(t, i).TrimStart('\0')} ב-FROM");
            i++; var right = Source(); tables.Add(right);
            if (type == JoinType.Cross) { links.Add(new(tables[0].Table.Id, right.Table.Id, null, null, JoinType.Cross)); joins.Add((right.Table.Id, type, null)); continue; }
            if (!Is(t, i, "ON")) throw No("JOIN בלי ON");
            i++; string? left = null; var pairs = new List<ColumnPair>();
            do
            {
                var a = Reference(ref i); if (At(t, i) != "=") throw No("קישור שאינו שוויון בין שדות"); i++; var b = Reference(ref i);
                if (a.Table == right.Table) (a, b) = (b, a);
                if (b.Table != right.Table || a.Table == right.Table || left is not null && left != a.Table.Id) throw No("קישור של טבלה אחת לכמה טבלאות");
                left = a.Table.Id; pairs.Add(new(a.Column.Name, b.Column.Name));
            } while (Is(t, i, "AND") && ++i > 0);
            links.Add(new(left!, right.Table.Id, null, pairs, type)); joins.Add((right.Table.Id, type, left));
        }

        // ---- SELECT ----
        var fields = new List<ReportField>(); i = 1; var plain = new List<(Table Table, Column Column)>();
        while (i < from)
        {
            if (At(t, i) == "*") { foreach (var (_, x) in tables) All(x); i++; }
            else if (i + 2 < from && At(t, i + 1) == "." && At(t, i + 2) == "*") { All(ByAlias(Name(t, i))); i += 3; }
            else
            {
                var aggregate = Aggregate.None; (Table Table, Column Column) c;
                if (At(t, i + 1) == "(" && !t[i].Text.StartsWith('\0'))
                {
                    var name = At(t, i).ToUpperInvariant();
                    aggregate = name switch { "SUM" => Aggregate.Sum, "COUNT" or "COUNT_BIG" => Aggregate.Count, "AVG" => Aggregate.Average, "MIN" => Aggregate.Min, "MAX" => Aggregate.Max, _ => throw No($"הביטוי {name}(…)") };
                    i += 2;
                    if (At(t, i) == "*")
                    {
                        // שדה מפתח של הטבלה הראשית אף פעם לא ריק, ולכן ספירה שלו היא ספירה של השורות
                        if (tables[0].Table.Columns.FirstOrDefault(x => x.IsKey) is not { } key) throw No("COUNT(*) על טבלה בלי מפתח"); c = (tables[0].Table, key); i++;
                    }
                    else c = Reference(ref i);
                    if (At(t, i++) != ")") throw No($"ביטוי בתוך {name}");
                    if (aggregate == Aggregate.Average && c.Column.Kind == FieldKind.Integer) throw No("ממוצע של מספר שלם, ש-SQL Server חותך לשלם");
                }
                else c = Reference(ref i);
                string? header = null; if (Is(t, i, "AS")) { header = Header(t, i + 1); i += 2; } else if (i < from && At(t, i) != ",") header = Header(t, i++);
                if (i < from && At(t, i) != ",") throw No("ביטוי ברשימת השדות");
                fields.Add(new(c.Table.Id, c.Column.Name, header ?? (aggregate == Aggregate.None ? null : $"{Word(aggregate)} {c.Column.Description ?? c.Column.Name}"), aggregate)); if (aggregate == Aggregate.None) plain.Add(c);
            }
            if (i < from && At(t, i++) != ",") throw No("ביטוי ברשימת השדות");
        }
        void All(Table x) { foreach (var c in x.Columns) { fields.Add(new(x.Id, c.Name)); plain.Add((x, c)); } }

        // ---- GROUP BY ----
        var grouped = new HashSet<(string, string)>();
        if (at.TryGetValue("GROUP", out i))
        {
            if (!Is(t, ++i, "BY")) throw No("GROUP"); i++; end = After("GROUP");
            while (i < end) { var c = Reference(ref i); grouped.Add((c.Table.Id, c.Column.Name)); if (i < end && At(t, i++) != ",") throw No("ביטוי ב-GROUP BY"); }
            if (fields.All(f => f.Aggregate == Aggregate.None)) throw No("GROUP BY בלי סיכום");
        }
        if (fields.Any(f => f.Aggregate != Aggregate.None) && !grouped.SetEquals(plain.Select(p => (p.Table.Id, p.Column.Name)))) throw No("GROUP BY שלא תואם לשדות שמוצגים");

        // ---- WHERE ----
        var filters = new List<ReportFilter>(); var kinds = parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        if (at.TryGetValue("WHERE", out i)) { end = After("WHERE"); i++; while (true) { Condition(); if (i >= end) break; if (!Is(t, i++, "AND")) throw No("תנאי עם OR, NOT או ביטוי"); } }

        void Condition()
        {
            var c = Reference(ref i); var text = c.Column.Kind == FieldKind.Text;
            if (Is(t, i, "IS"))
            {
                var not = Is(t, i + 1, "NOT"); i += not ? 2 : 1; if (!Is(t, i++, "NULL")) throw No("תנאי IS");
                if (text) throw No("IS NULL על שדה טקסט, כי במסך \"ריק\" כולל גם טקסט באורך 0");
                filters.Add(new(c.Table.Id, c.Column.Name, not ? FilterOperator.IsNotEmpty : FilterOperator.IsEmpty)); return;
            }
            if (Is(t, i, "BETWEEN")) { i++; Value(c, FilterOperator.GreaterOrEqual); if (!Is(t, i++, "AND")) throw No("BETWEEN"); Value(c, FilterOperator.LessOrEqual); return; }
            if (Is(t, i, "LIKE"))
            {
                i++; if (!text || !ScriptReader.Literal(t, ref i, sql, out var pattern) || pattern is null || Is(t, i, "ESCAPE")) throw No("LIKE עם ביטוי");
                var start = pattern.StartsWith('%'); var inner = pattern.Trim('%');
                if (!pattern.EndsWith('%') || inner.Length == 0 || inner.IndexOfAny(['%', '_', '[']) >= 0) throw No($"התבנית LIKE '{pattern}'");
                filters.Add(new(c.Table.Id, c.Column.Name, start ? FilterOperator.Contains : FilterOperator.StartsWith, inner)); return;
            }
            var op = At(t, i++); if (op is "<" or ">" or "!" && At(t, i) is "=" or ">" && t[i].Start == t[i - 1].End) op += At(t, i++);
            Value(c, op switch { "=" => FilterOperator.Equal, "<>" or "!=" => FilterOperator.NotEqual, ">" => FilterOperator.Greater, ">=" => FilterOperator.GreaterOrEqual, "<" => FilterOperator.Less, "<=" => FilterOperator.LessOrEqual, _ => throw No("תנאי " + op.TrimStart('\0').ToUpperInvariant()) });
        }
        void Value((Table Table, Column Column) c, FilterOperator op)
        {
            // בשדה עם שעה המסך מתייחס ליום שלם, וב-SQL תאריך הוא חצות
            if (c.Column.Kind == FieldKind.Date && c.Column.SqlType != "date" && op is not (FilterOperator.GreaterOrEqual or FilterOperator.Less)) throw No($"השוואה של {c.Column.Name}, שיש בו שעה. במסך \"עד תאריך\" כולל את כל היום");
            if (At(t, i) is { Length: > 1 } v && v[0] == '@')
            {
                i++; if (!kinds.TryGetValue(v[1..], out var p)) throw No($"הפרמטר {v}");
                if (p.Kind != c.Column.Kind) { if (p.Kind != FieldKind.Text || p.Default is not null || c.Column.Kind is FieldKind.Other) throw No($"הפרמטר {v}, שהסוג שלו שונה מהסוג של {c.Column.Name}"); }
                // פרמטר ריק מבטל את הסינון במסך, וב-SQL הוא לא מחזיר שורות. לכן הוא חובה.
                kinds[p.Name] = p with { Kind = c.Column.Kind, Required = true }; filters.Add(new(c.Table.Id, c.Column.Name, op, null, p.Name)); return;
            }
            if (!ScriptReader.Literal(t, ref i, sql, out var value) || string.IsNullOrEmpty(value)) throw No($"השוואה של {c.Column.Name} לביטוי");
            if (i < t.Count && At(t, i) is "+" or "-" or "*" or "/" or "%") throw No($"השוואה של {c.Column.Name} לביטוי");
            try { ValueParser.Parse(value, c.Column.Kind, c.Column.SqlType, c.Column.Name); } catch (ReportException e) { throw No(e.Message); }
            filters.Add(new(c.Table.Id, c.Column.Name, op, value));
        }

        // ---- ORDER BY ----
        var sorts = new List<ReportSort>();
        if (at.TryGetValue("ORDER", out i))
        {
            if (!Is(t, ++i, "BY")) throw No("ORDER"); i++; end = After("ORDER");
            while (i < end)
            {
                int field;
                if (int.TryParse(At(t, i), out var n)) { field = n - 1; i++; }
                else if (At(t, i + 1) != "." && fields.FindIndex(f => f.Header?.Equals(ScriptReader.Unquote(At(t, i)), StringComparison.OrdinalIgnoreCase) == true) is >= 0 and var named) { field = named; i++; }
                else { var c = Reference(ref i); field = fields.FindIndex(f => f.Aggregate == Aggregate.None && f.Table == c.Table.Id && f.Column == c.Column.Name); }
                if (field < 0 || field >= fields.Count) throw No("מיון לפי שדה שלא מוצג");
                var down = Is(t, i, "DESC"); if (down || Is(t, i, "ASC")) i++; sorts.Add(new(field, down));
                if (i < end && At(t, i++) != ",") throw No("ביטוי ב-ORDER BY");
            }
        }

        var used = parameters.Select(p => kinds[p.Name]).ToList();
        var report = new ReportDefinition(null, fields, links, filters, sorts, used, Ctes: ctes is { Count: > 0 } ? ctes : null);
        // הבנאי בוחר בעצמו את סדר הצירוף, ולכן בודקים שיצאו אותן טבלאות ואותם קישורים
        var plan = JoinPlanner.Plan(schema, report);
        var same = plan.Unlinked.Count == 0 && plan.Steps.Count == joins.Count && joins.All(j => plan.Steps.Any(s => s.Type == j.Type && (s.Right == j.Right && (j.Left is null || s.Left == j.Left) || j.Type == JoinType.Inner && s.Left == j.Right && s.Right == j.Left || j.Type == JoinType.Cross && s.Left == j.Right)));
        if (!same || joins.Any(j => j.Type == JoinType.Left) && plan.Root != tables[0].Table.Id) throw No("טבלה שאין ממנה שדה בדוח, או סדר צירוף ששונה ממה שהדוח היה בונה");
        SqlBuilder.Build(schema, report with { Filters = filters.Select(f => f.Parameter is null ? f : f with { Operator = FilterOperator.IsNotEmpty, Parameter = null }).ToList() }, plan, 1);
        return report;

        Table ByAlias(string alias) => tables.FirstOrDefault(x => x.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase)).Table ?? throw No($"הטבלה {alias}");
        (Table Table, Column Column) Reference(ref int p)
        {
            var parts = new List<string> { Name(t, p++) }; while (At(t, p) == ".") { parts.Add(Name(t, p + 1)); p += 2; }
            if (At(t, p) == "(") throw No($"הביטוי {parts[^1]}(…)");
            if (parts.Count > 2) { var id = string.Join(".", parts.SkipLast(1)); var whole = tables.FirstOrDefault(x => x.Table.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Table ?? throw No($"הטבלה {id}"); return (whole, Column(whole, parts[^1])!); }
            if (parts.Count == 2) { var x = ByAlias(parts[0]); return (x, Column(x, parts[1]) ?? throw No($"השדה {parts[1]}, שלא נמצא בטבלה {x.Id}")); }
            var found = tables.Select(x => (x.Table, Column: Column(x.Table, parts[0]))).Where(x => x.Column is not null).ToList();
            return found.Count == 1 ? (found[0].Table, found[0].Column!) : throw No(found.Count == 0 ? $"השדה {parts[0]}, שלא נמצא בטבלאות" : $"השדה {parts[0]}, שנמצא בכמה טבלאות");
        }
    }

    private static Column? Column(Table t, string name) => t.Columns.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    private static Table Find(DatabaseSchema schema, List<string> parts)
    {
        bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        if (parts.Count == 2) return schema.Tables.FirstOrDefault(t => t.Cte is null && Same(t.Schema, parts[0]) && Same(t.Name, parts[1])) ?? throw No($"הטבלה {string.Join(".", parts)}, שלא נמצאה במסד");
        // שם בלי סכמה הוא קודם כול CTE, ואחר כך טבלה ב-dbo
        return schema.Tables.FirstOrDefault(t => t.Cte is not null && Same(t.Name, parts[0])) ?? schema.Tables.FirstOrDefault(t => Same(t.Schema, "dbo") && Same(t.Name, parts[0])) ?? throw No($"הטבלה {parts[0]}, שלא נמצאה במסד");
    }
    private static string Word(Aggregate a) => a switch { Aggregate.Sum => "סה״כ", Aggregate.Count => "מספר", Aggregate.Average => "ממוצע", Aggregate.Min => "מינימום", _ => "מקסימום" };
    private static string At(List<SqlGuard.Piece> t, int i) => i >= 0 && i < t.Count ? t[i].Text : "";
    private static bool Is(List<SqlGuard.Piece> t, int i, string word) => At(t, i).Equals(word, StringComparison.OrdinalIgnoreCase);
    private static bool Keyword(List<SqlGuard.Piece> t, int i) => At(t, i).ToUpperInvariant() is "INNER" or "LEFT" or "RIGHT" or "FULL" or "CROSS" or "JOIN" or "OUTER" or "ON" or "WITH" or "WHERE" or "GROUP" or "ORDER";
    private static string Name(List<SqlGuard.Piece> t, int i)
    {
        var s = At(t, i); if (s.StartsWith("\0[") || s.StartsWith("\0\"")) return ScriptReader.Unquote(s);
        return s.Length > 0 && (char.IsLetter(s[0]) || s[0] == '_') && !(s.ToUpperInvariant() is "CASE" or "NOT" or "EXISTS" or "NULL" or "CAST" or "CONVERT" && At(t, i + 1) != ".") ? s : throw No(s.Length == 0 ? "שאילתה חתוכה" : $"הביטוי {s.TrimStart('\0')}");
    }
    private static string Header(List<SqlGuard.Piece> t, int i) { var s = At(t, i); return s.StartsWith("\0'") ? s[2..^1].Replace("''", "'") : Name(t, i); }
    private static ReportException No(string what) => new($"יש בה {what}");
}
