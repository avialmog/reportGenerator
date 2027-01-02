using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

/// <summary>Enabled: הטבלה קיימת במסד. At: מתי הדוח רץ לאחרונה עם ערכים שהמשתמש בחר.</summary>
public sealed record LastValues(bool Enabled, IReadOnlyDictionary<string, string?> Values, DateTime? At = null);

/// <summary>
/// הערכים האחרונים שכל משתמש הריץ איתם כל דוח, בטבלה dbo.Report_params של המסד שהדוח קורא ממנו.
/// זו הטבלה היחידה שהתוכנה כותבת אליה, והיא נוצרת רק כשמנהל מבקש.
/// </summary>
public sealed partial class SqlServerDatabase
{
    public const string ValuesTable = "Report_params";
    private const int MaxValues = 300;

    public async Task<LastValues> LastValuesAsync(string? database, Guid report, string user, CancellationToken ct)
    {
        await using var db = await OpenAsync(database, ct);
        if (!await HasValuesAsync(db, ct)) return new(false, new Dictionary<string, string?>());
        await using var cmd = Command(db, $"SELECT paramname, paramvalue, updatedat FROM dbo.{ValuesTable} WHERE reportid = @report AND username = @user");
        AddParameter(cmd, "@report", report); AddParameter(cmd, "@user", User(user), "nvarchar");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase); DateTime? at = null;
        while (await reader.ReadAsync(ct)) { values[reader.GetString(0)] = reader.IsDBNull(1) ? null : reader.GetString(1); at = reader.GetDateTime(2); }
        return new(true, values, at);
    }

    /// <summary>מחליף את הערכים של המשתמש בדוח הזה. ערך ששווה לברירת המחדל לא נשלח לכאן, כדי ש"החודש" ימשיך להיות החודש הנוכחי.</summary>
    /// <returns>false אם הטבלה לא קיימת.</returns>
    public async Task<bool> SaveValuesAsync(string? database, Guid report, string? reportName, string user, IReadOnlyDictionary<string, string?> values, CancellationToken ct)
    {
        if (values.Count > MaxValues || values.Any(v => v.Key.Length is 0 or > 128 || v.Value?.Length > 1_000_000)) throw new ReportException("יש יותר מדי ערכים לשמירה.");
        await using var db = await OpenAsync(database, ct);
        if (!await HasValuesAsync(db, ct)) return false;
        await using var transaction = await db.BeginTransactionAsync(ct);
        await using var cmd = Command(db, $"""
            DELETE FROM dbo.{ValuesTable} WITH (UPDLOCK, HOLDLOCK) WHERE reportid = @report AND username = @user;
            INSERT INTO dbo.{ValuesTable} (reportid, username, paramname, paramvalue, reportname, updatedat)
            SELECT @report, @user, n, v, @name, SYSDATETIME() FROM OPENJSON(@values) WITH (n nvarchar(128) '$.n', v nvarchar(max) '$.v');
            """);
        cmd.Transaction = transaction;
        AddParameter(cmd, "@report", report); AddParameter(cmd, "@user", User(user), "nvarchar"); AddParameter(cmd, "@name", reportName is { Length: > 200 } ? reportName[..200] : reportName, "nvarchar");
        AddParameter(cmd, "@values", JsonSerializer.Serialize(values.Select(v => new { n = v.Key, v = v.Value })), "nvarchar");
        try { await cmd.ExecuteNonQueryAsync(ct); await transaction.CommitAsync(ct); }
        catch (SqlException e) { throw new ReportException($"הערכים האחרונים לא נשמרו במסד: {e.Message}"); }
        return true;
    }

    public async Task CreateValuesTableAsync(string? database, CancellationToken ct)
    {
        await using var db = await OpenAsync(database, ct);
        await using var cmd = Command(db, $"""
            IF OBJECT_ID(N'dbo.{ValuesTable}') IS NULL
            CREATE TABLE dbo.{ValuesTable} (
                reportid uniqueidentifier NOT NULL, username nvarchar(100) NOT NULL, paramname nvarchar(128) NOT NULL,
                paramvalue nvarchar(max) NULL, reportname nvarchar(200) NULL, updatedat datetime2(0) NOT NULL,
                CONSTRAINT PK_{ValuesTable} PRIMARY KEY (reportid, username, paramname));
            """);
        try { await cmd.ExecuteNonQueryAsync(ct); }
        catch (SqlException e) { throw new ReportException($"הטבלה dbo.{ValuesTable} לא נוצרה. ייתכן שלחשבון שמתחברים איתו אין הרשאה ליצור טבלאות: {e.Message}"); }
    }

    private async Task<bool> HasValuesAsync(DbConnection db, CancellationToken ct)
    {
        await using var cmd = Command(db, $"SELECT CASE WHEN OBJECT_ID(N'dbo.{ValuesTable}', N'U') IS NULL THEN 0 ELSE 1 END");
        return await cmd.ExecuteScalarAsync(ct) is 1;
    }
    private static string User(string name) => name.Length > 100 ? name[..100] : name;
}
