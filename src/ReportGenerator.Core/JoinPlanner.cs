namespace ReportGenerator.Core;

/// <summary>צירוף של טבלה אחת (Right) אל טבלה שכבר נמצאת בדוח (Left).</summary>
public sealed record JoinStep(string Left, string Right, string? ForeignKey, IReadOnlyList<ColumnPair> Columns,
    JoinType Type, bool ToMany, bool AddedAutomatically, IReadOnlyList<ForeignKey> Options);

public sealed record JoinPlan(string Root, IReadOnlyList<JoinStep> Steps, IReadOnlyList<string> Unlinked, IReadOnlyList<string> Warnings);

/// <summary>מוצא איך לחבר את הטבלאות של השדות שנבחרו, דרך המפתחות הזרים ובמסלול הקצר ביותר.</summary>
public static class JoinPlanner
{
    private sealed record Edge(string To, string? Name, IReadOnlyList<ColumnPair> Columns, bool ToMany);

    public static JoinPlan Plan(DatabaseSchema schema, ReportDefinition report)
    {
        // גם טבלה שמופיעה רק בסינון חייבת להיות מחוברת
        var wanted = report.Fields.Where(f => f.Script is null).SelectMany(f => f.Calc is not null ? f.Calc.OuterTables() : f.Formula is null ? (string.IsNullOrEmpty(f.Via) ? new[] { f.Table } : [f.Via, f.Table]) : Formula.Tables(schema, f.Formula)).Concat((report.Filters ?? []).Select(f => f.Table)).Distinct().ToList();
        if (wanted.Count == 0) throw new ReportException("יש לבחור לפחות שדה אחד מטבלה.");
        foreach (var t in wanted) schema.GetTable(t);

        var choices = new Dictionary<(string, string), LinkChoice>();
        foreach (var c in report.Links ?? [])
        {
            Validate(schema, c);
            choices[Pair(c.Left, c.Right)] = c;
        }

        var root = wanted[0];
        var joined = new List<string> { root };
        var steps = new List<JoinStep>();
        var pending = wanted.Skip(1).ToList();

        while (pending.Count > 0)
        {
            // בכל סיבוב מחברים את הטבלה הקרובה ביותר למה שכבר מחובר, כדי שסדר הבחירה לא ייצור מסלולים ארוכים
            var path = ShortestPath(schema, choices, joined, pending);
            if (path is null) break;
            foreach (var (from, edge) in path)
            {
                choices.TryGetValue(Pair(from, edge.To), out var choice);
                steps.Add(new JoinStep(from, edge.To, edge.Name, edge.Columns, choice?.Type ?? JoinType.Left, edge.ToMany,
                    !wanted.Contains(edge.To), KeysBetween(schema, from, edge.To).ToList()));
                joined.Add(edge.To);
                pending.Remove(edge.To);
            }
        }
        return new JoinPlan(root, steps, pending, Warnings(steps));
    }

    private static List<(string From, Edge Edge)>? ShortestPath(DatabaseSchema schema,
        Dictionary<(string, string), LinkChoice> choices, List<string> joined, List<string> targets)
    {
        var cameFrom = new Dictionary<string, (string From, Edge Edge)?>();
        var queue = new Queue<string>();
        foreach (var t in joined) { cameFrom[t] = null; queue.Enqueue(t); }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (targets.Contains(current))
            {
                var path = new List<(string, Edge)>();
                for (var at = cameFrom[current]; at is { } step; at = cameFrom[step.From]) path.Insert(0, step);
                return path;
            }
            foreach (var edge in EdgesFrom(schema, choices, current))
                if (cameFrom.TryAdd(edge.To, (current, edge))) queue.Enqueue(edge.To);
        }
        return null;
    }

    private static IEnumerable<Edge> EdgesFrom(DatabaseSchema schema, Dictionary<(string, string), LinkChoice> choices, string table)
    {
        var neighbours = schema.KeysOf(table).Where(k => k.Child != k.Parent)
            .Select(k => k.Child == table ? k.Parent : k.Child)
            .Concat(choices.Keys.Where(p => p.Item1 == table || p.Item2 == table).Select(p => p.Item1 == table ? p.Item2 : p.Item1))
            .Distinct().Order(StringComparer.Ordinal);

        foreach (var other in neighbours)
        {
            choices.TryGetValue(Pair(table, other), out var choice);
            if (choice?.Type == JoinType.Cross) { yield return new Edge(other, null, [], true); continue; }
            if (choice?.Columns is { Count: > 0 } manual)
            {
                var pairs = choice.Left == table ? manual : manual.Select(p => new ColumnPair(p.Right, p.Left)).ToList();
                // קישור ידני הוא "אחד" רק אם הוא מכסה את כל המפתח הראשי של הצד השני
                var keys = schema.GetTable(other).Columns.Where(c => c.IsKey).Select(c => c.Name).ToList();
                var toOne = keys.Count > 0 && keys.All(k => pairs.Any(p => p.Right == k));
                yield return new Edge(other, null, pairs, !toOne);
                continue;
            }
            var key = KeysBetween(schema, table, other).FirstOrDefault(k => choice?.ForeignKey is null || k.Name == choice.ForeignKey);
            if (key is null) continue;
            var fromChild = key.Child == table;
            yield return new Edge(other, key.Name, fromChild ? key.Columns : key.Columns.Select(p => new ColumnPair(p.Right, p.Left)).ToList(), !fromChild);
        }
    }

    private static IEnumerable<ForeignKey> KeysBetween(DatabaseSchema schema, string a, string b) =>
        schema.KeysOf(a).Where(k => (k.Child == a && k.Parent == b) || (k.Child == b && k.Parent == a)).OrderBy(k => k.Name, StringComparer.Ordinal);

    private static void Validate(DatabaseSchema schema, LinkChoice c)
    {
        schema.GetTable(c.Left); schema.GetTable(c.Right);
        if (c.Left == c.Right) throw new ReportException("אי אפשר לקשר טבלה לעצמה.");
        if (c.ForeignKey is not null && KeysBetween(schema, c.Left, c.Right).All(k => k.Name != c.ForeignKey))
            throw new ReportException($"המפתח {c.ForeignKey} לא מקשר בין {c.Left} ל-{c.Right}.");
        foreach (var p in c.Columns ?? [])
        {
            var left = schema.GetColumn(c.Left, p.Left); var right = schema.GetColumn(c.Right, p.Right);
            if (Family(left.Kind) != Family(right.Kind))
                throw new ReportException($"אי אפשר לקשר בין {c.Left}.{p.Left} ל-{c.Right}.{p.Right}: סוגי הנתונים שונים.");
        }
    }

    private static string Family(FieldKind k) => k is FieldKind.Integer or FieldKind.Decimal ? "number" : k.ToString();

    private static List<string> Warnings(List<JoinStep> steps)
    {
        // שתי הסתעפויות נפרדות של "אחד לרבים" מכפילות שורות זו בזו, ואז סכומים יוצאים גדולים מדי
        if (steps.FirstOrDefault(s => s.Type == JoinType.Cross) is { } cross)
            return [$"הטבלה {cross.Right} מחוברת בלי שדות קישור: כל שורה בה מופיעה מול כל השורות של הטבלאות האחרות. זה מתאים רק לטבלה עם מעט שורות."];
        // אין בעיה רק כשכל צירופי ה"רבים" נמצאים על מסלול אחד, כלומר כולם בדרך אל העמוק שבהם
        var parent = steps.ToDictionary(s => s.Right, s => s.Left);
        var depth = new Dictionary<string, int>();
        foreach (var s in steps) depth[s.Right] = depth.GetValueOrDefault(s.Left) + 1; // הצעדים מסודרים מהשורש והלאה
        var many = steps.Where(s => s.ToMany).Select(s => s.Right).ToList();
        if (many.Count < 2) return [];
        var deepest = many.MaxBy(t => depth[t])!;
        var onPath = new HashSet<string>();
        for (var at = deepest; ; at = parent[at]) { onPath.Add(at); if (!parent.ContainsKey(at)) break; }
        if (many.FirstOrDefault(t => !onPath.Contains(t)) is { } other)
            return [$"הטבלאות {other} ו-{deepest} מתחברות בנפרד, ולכל אחת כמה שורות לכל רשומה. השורות מוכפלות זו בזו, וסכומים וספירות עלולים לצאת גבוהים מדי."];
        return [];
    }

    private static (string, string) Pair(string a, string b) => string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);
}
