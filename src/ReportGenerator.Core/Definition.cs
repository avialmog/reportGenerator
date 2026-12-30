namespace ReportGenerator.Core;

public enum Aggregate { None, Count, Sum, Average, Min, Max }
public enum JoinType { Left, Inner }
public enum FilterOperator { Equal, NotEqual, Contains, StartsWith, Greater, GreaterOrEqual, Less, LessOrEqual, IsEmpty, IsNotEmpty }

public enum Alignment { Auto, Right, Center, Left }

/// <summary>מאפייני תצוגה של שדה. ערך null פירושו ברירת המחדל לסוג הנתונים.</summary>
public sealed record FieldFormat(int? Decimals = null, bool? Thousands = null, string? DateFormat = null,
    Alignment Align = Alignment.Auto, int? Width = null, bool Hidden = false)
{
    public static readonly IReadOnlyList<string> DateFormats = ["dd/MM/yyyy", "dd/MM/yyyy HH:mm", "dd/MM/yy", "MM/yyyy", "yyyy-MM-dd", "yyyy"];
}

/// <summary>פונקציית SQL על שדה, לפי השם ב-<see cref="SqlFunctions"/>.</summary>
public sealed record FieldFunction(string Name, string? Argument = null);

/// <summary>שדה בדוח. בדוח של פרוצדורה Table ריק ו-Column הוא שם העמודה בתוצאה.</summary>
public sealed record ReportField(string Table, string Column, string? Header = null, Aggregate Aggregate = Aggregate.None, FieldFormat? Format = null,
    IReadOnlyList<FieldFunction>? Functions = null);

/// <summary>
/// קישור שהמשתמש קבע בין שתי טבלאות: מפתח זר לפי שמו, או זוגות של שדות קישור.
/// אם שניהם ריקים, נקבע רק סוג הצירוף והמפתח נבחר אוטומטית.
/// </summary>
public sealed record LinkChoice(string Left, string Right, string? ForeignKey = null,
    IReadOnlyList<ColumnPair>? Columns = null, JoinType Type = JoinType.Left);

public sealed record ReportFilter(string Table, string Column, FilterOperator Operator, string? Value = null, string? Parameter = null);

/// <summary>פרמטר של הדוח: ערך שמתבקש בכל הרצה, ומשמש בסינון או כארגומנט של פרוצדורה.</summary>
public sealed record ReportParameter(string Name, string? Label = null, FieldKind Kind = FieldKind.Text, string? Default = null, bool Required = false);

public enum ArgumentMode { Value, Null, Omit }

/// <summary>ארגומנט לפרוצדורה. Omit: לא נשלח, והפרוצדורה משתמשת בברירת המחדל שלה.</summary>
public sealed record ProcedureArgument(string Name, ArgumentMode Mode = ArgumentMode.Value, string? Value = null, string? Parameter = null);
public sealed record ProcedureCall(string Id, IReadOnlyList<ProcedureArgument>? Arguments = null);

/// <summary>Field הוא המיקום של השדה ברשימת השדות של הדוח.</summary>
public sealed record ReportSort(int Field, bool Descending = false);

/// <summary>Value מציג את ערך השדה עצמו, מהשורה הראשונה בקבוצה (בראש) או מהאחרונה (בסוף).</summary>
public enum Summary { Value, Sum, Average, Count, Min, Max }

/// <summary>שדה בראש קבוצה, בסוף קבוצה או בסיכום הכללי. Field הוא מיקום השדה ברשימת השדות.</summary>
public sealed record BandItem(int Field, Summary Function = Summary.Value, string? Label = null);

/// <summary>רמת קיבוץ. הרמה הראשונה היא החיצונית. שדה הקיבוץ מופיע תמיד בראש הקבוצה.</summary>
public sealed record GroupLevel(int Field, bool Descending = false, IReadOnlyList<BandItem>? Header = null,
    IReadOnlyList<BandItem>? Footer = null, bool PageBreak = false);

/// <summary>
/// Sql הוא שאילתה שנערכה ביד, ואז הקישורים והסינונים לא בשימוש, ועמודות התוצאה מותאמות לשדות לפי שם.
/// Database הוא שם של חיבור מההגדרות, ולא מחרוזת חיבור. null פירושו מסד ברירת המחדל.
/// </summary>
public sealed record ReportDefinition(
    string? Name,
    IReadOnlyList<ReportField> Fields,
    IReadOnlyList<LinkChoice>? Links = null,
    IReadOnlyList<ReportFilter>? Filters = null,
    IReadOnlyList<ReportSort>? Sorts = null,
    IReadOnlyList<ReportParameter>? Parameters = null,
    ProcedureCall? Procedure = null,
    IReadOnlyList<GroupLevel>? Groups = null,
    IReadOnlyList<BandItem>? Totals = null,
    string? Database = null,
    string? Sql = null);
