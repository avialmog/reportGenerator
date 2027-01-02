namespace ReportGenerator.Core;

public enum Aggregate { None, Count, Sum, Average, Min, Max }
/// <summary>Cross: בלי שדות קישור, כל שורה מול כל השורות.</summary>
public enum JoinType { Left, Inner, Cross }
public enum FilterOperator { Equal, NotEqual, Contains, StartsWith, Greater, GreaterOrEqual, Less, LessOrEqual, IsEmpty, IsNotEmpty }

public enum Alignment { Auto, Right, Center, Left }

/// <summary>מאפייני תצוגה של שדה. ערך null פירושו ברירת המחדל לסוג הנתונים.</summary>
public sealed record FieldFormat(int? Decimals = null, bool? Thousands = null, string? DateFormat = null,
    Alignment Align = Alignment.Auto, int? Width = null, bool Hidden = false, NumberDate? NumberDate = null)
{
    public static readonly IReadOnlyList<string> DateFormats = ["dd/MM/yyyy", "dd/MM/yyyy HH:mm", "dd/MM/yy", "MM/yyyy", "yyyy-MM-dd", "yyyy"];
}

/// <summary>פונקציית SQL על שדה, לפי השם ב-<see cref="SqlFunctions"/>.</summary>
public sealed record FieldFunction(string Name, string? Argument = null);

/// <summary>שדה בדוח. בדוח של פרוצדורה Table ריק ו-Column הוא שם העמודה בתוצאה. בשדה מחושב Table ריק, ו-Column הוא השם שלו. Script: הערך מחושב ב-JavaScript אחרי ההרצה. Calc: סיכום של טבלה אחרת.</summary>
/// <param name="Via">הטבלה שהקוד נמצא בה, כשהשדה הוא התיאור של הקוד. היא משתתפת בדוח גם בלי שדה משלה, כדי שהשורות יהיו שלה ולא של טבלת השמות.</param>
public sealed record ReportField(string Table, string Column, string? Header = null, Aggregate Aggregate = Aggregate.None, FieldFormat? Format = null,
    IReadOnlyList<FieldFunction>? Functions = null, string? Formula = null, string? Script = null, CalcTable? Calc = null, bool Disabled = false, string? Via = null);

/// <summary>
/// קישור שהמשתמש קבע בין שתי טבלאות: מפתח זר לפי שמו, או זוגות של שדות קישור.
/// אם שניהם ריקים, נקבע רק סוג הצירוף והמפתח נבחר אוטומטית.
/// </summary>
public sealed record LinkChoice(string Left, string Right, string? ForeignKey = null,
    IReadOnlyList<ColumnPair>? Columns = null, JoinType Type = JoinType.Left);

/// <summary>ValueKind קובע שהערך הוא תאריך או חודש, גם כשהשדה עצמו מספרי. כשהערך מגיע מפרמטר, הסוג נלקח ממנו.
/// YearColumn: החודש שמור בשני שדות, למשל year1 ו-month1. Column הוא שדה החודש, והתנאי חל על שניהם יחד.</summary>
public sealed record ReportFilter(string Table, string Column, FilterOperator Operator, string? Value = null, string? Parameter = null, FieldKind? ValueKind = null, IReadOnlyList<string>? Values = null, int Group = 0, bool Disabled = false, string? YearColumn = null);

/// <summary>
/// פרמטר של הדוח: ערך שמתבקש בכל הרצה, ומשמש בסינון או כארגומנט של פרוצדורה.
/// Multiple: אפשר לבחור כמה ערכים, והם נשלחים כמערך JSON, למשל ["1","2"].
/// Shared: פרמטר קבוע, שההגדרה שלו משותפת לכל הדוחות.
/// RangeStart נמצא בפרמטר ה"עד" של טווח, והוא שם הפרמטר ה"מ" שלו.
/// </summary>
public sealed record ReportParameter(string Name, string? Label = null, FieldKind Kind = FieldKind.Text, string? Default = null, bool Required = false,
    string? Category = null, string? Hint = null, string? Min = null, string? Max = null, int? MaxLength = null, ParameterChoice? Choice = null, string? RangeStart = null, bool Multiple = false, bool Shared = false);

public sealed record ChoiceOption(string Value, string? Label = null);

/// <summary>
/// בחירה מרשימה במקום הקלדה. Options: רשימה קבועה, ורק ערך ממנה מתקבל. Table: ערכים מטבלה. Sql: שאילתה שהעמודה הראשונה בה היא הערך והשנייה, אם יש, התיאור.
/// </summary>
public sealed record ParameterChoice(IReadOnlyList<ChoiceOption>? Options = null, string? Table = null, string? ValueColumn = null, string? LabelColumn = null, string? Sql = null);

public enum LetterOutput { Docx, Pdf }

/// <summary>
/// הגדרת המכתבים של הדוח. By הוא מיקום השדה שלפיו מחלקים למכתבים, 1- הוא מכתב לכל שורה, ו-null הוא מכתב אחד לכל הדוח.
/// Mapping מחבר שדה בתבנית לשדה בדוח; ערך ריק משאיר אותו ריק. Combine: כל המכתבים בקובץ אחד.
/// </summary>
public sealed record LetterSettings(Guid TemplateId, int? By = null, IReadOnlyDictionary<string, string>? Mapping = null, LetterOutput Output = LetterOutput.Pdf, bool Combine = true, string? FileName = null);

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
/// מה מופיע מסביב לטבלה: כותרות, מתי ועל ידי מי הדוח הופק, ומספרי דפים בהדפסה וב-Excel. כותרת ריקה היא שם הדוח.
/// </summary>
public sealed record PageSettings(string? Title = null, string? Subtitle = null, string? Footer = null, bool Date = true, bool User = true, bool PageNumbers = true);

/// <summary>הכותרות כמו שהן מופיעות בפועל.</summary>
public sealed record ReportHeading(string? Title, string? Subtitle, string? Produced, string? Footer, bool PageNumbers)
{
    public static ReportHeading Of(ReportDefinition report, DateTime at, string? by)
    {
        var p = report.Page ?? new PageSettings();
        var about = new[] { p.Date ? "בתאריך " + at.ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture) : null, p.User && !string.IsNullOrWhiteSpace(by) ? "על ידי " + by : null }.OfType<string>().ToList();
        return new ReportHeading(Text(p.Title) ?? Text(report.Name), Text(p.Subtitle), about.Count == 0 ? null : "הופק " + string.Join(" ", about), Text(p.Footer), p.PageNumbers);
        static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }
}

/// <summary>
/// Combine הוא דוח שמריץ כמה דוחות יחד, ואז השדות מותאמים לתוצאה המאוחדת לפי שם.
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
    string? Sql = null,
    LetterSettings? Letter = null,
    CombineSettings? Combine = null,
    PageSettings? Page = null,
    ReportScripts? Scripts = null,
    IReadOnlyList<FilterGroup>? FilterGroups = null,
    IReadOnlyList<GaugeSettings>? Gauges = null,
    IReadOnlyList<Cte>? Ctes = null,
    SqlBatch? Batch = null,
    ViewSettings? View = null)
{
    /// <summary>השמות של השדות הלא פעילים, אחרי Active. כך עמודה של שאילתה או פרוצדורה לא חוזרת לדוח כעמודה חדשה.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<string>? Inactive { get; init; }
}
