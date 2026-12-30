using System.Data.Common;
using System.Text.Json;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

/// <summary>חיבור שהוגדר בתוכנת Windows. הסיסמה נשמרת רק בצורה מוצפנת.</summary>
public sealed record SavedConnection(string Name, string Server, string Database, bool WindowsAuthentication = true,
    string? User = null, string? ProtectedPassword = null, bool TrustServerCertificate = false, bool IsDefault = false);

/// <summary>שומר את החיבורים ב-connections.json. ההצפנה מתקבלת מבחוץ, כי היא שייכת למערכת ההפעלה.</summary>
public sealed class ConnectionStore(string folder, Func<string, string> protect, Func<string, string> unprotect)
{
    private readonly string _file = Path.Combine(folder, "connections.json");

    public List<SavedConnection> Load() =>
        File.Exists(_file) ? JsonSerializer.Deserialize<List<SavedConnection>>(File.ReadAllText(_file), Json.Options) ?? [] : [];

    public void Save(IReadOnlyList<SavedConnection> connections)
    {
        foreach (var c in connections) Validate(c);
        if (connections.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new ReportException($"יש שני חיבורים בשם {twice.Key}.");
        Directory.CreateDirectory(folder);
        var temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(connections, Json.Options));
        File.Move(temp, _file, true);
    }

    public string Protect(string password) => protect(password);

    public string ConnectionString(SavedConnection c)
    {
        Validate(c);
        var b = new DbConnectionStringBuilder { ["Data Source"] = c.Server.Trim(), ["Encrypt"] = "True", ["TrustServerCertificate"] = c.TrustServerCertificate ? "True" : "False", ["Connect Timeout"] = "15", ["Application Name"] = "ReportGenerator" };
        if (!string.IsNullOrWhiteSpace(c.Database)) b["Initial Catalog"] = c.Database.Trim();
        if (c.WindowsAuthentication) b["Integrated Security"] = "True";
        else
        {
            b["User ID"] = c.User!.Trim();
            try { b["Password"] = c.ProtectedPassword is null ? "" : unprotect(c.ProtectedPassword); }
            catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException)
            {
                // ההצפנה קשורה למשתמש ולמחשב, ולכן קובץ שהועתק ממחשב אחר לא נפתח
                throw new ReportException($"אי אפשר לפענח את הסיסמה של {c.Name}. יש להזין אותה מחדש.");
            }
        }
        return b.ConnectionString;
    }

    /// <summary>מעדכן את ההגדרות של שרת שכבר רץ. חיבור שנמחק מקבל ערך ריק, וכך נעלם מהרשימה.</summary>
    public IReadOnlyList<string> Apply(IConfiguration config, IEnumerable<string> removed)
    {
        var problems = new List<string>();
        foreach (var name in removed) config[$"ConnectionStrings:{name}"] = "";
        var all = Load();
        foreach (var c in all)
            try { config[$"ConnectionStrings:{c.Name}"] = ConnectionString(c); }
            catch (ReportException e) { config[$"ConnectionStrings:{c.Name}"] = ""; problems.Add(e.Message); }
        config["Reports:DefaultDatabase"] = all.FirstOrDefault(c => c.IsDefault)?.Name ?? "";
        return problems;
    }

    private static void Validate(SavedConnection c)
    {
        if (string.IsNullOrWhiteSpace(c.Name)) throw new ReportException("חסר שם לחיבור.");
        if (c.Name.Contains(':')) throw new ReportException("שם החיבור לא יכול להכיל נקודתיים.");
        if (string.IsNullOrWhiteSpace(c.Server)) throw new ReportException($"חסר שם השרת בחיבור {c.Name}.");
        if (!c.WindowsAuthentication && string.IsNullOrWhiteSpace(c.User)) throw new ReportException($"חסר שם משתמש בחיבור {c.Name}.");
    }
}
