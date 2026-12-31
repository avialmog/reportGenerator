using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

public sealed record FileTable(Guid Id, string Name, string FileName, string? Part, int? Header, IReadOnlyList<FileColumn> Columns, int Rows, string Version, string? Owner, bool Shared, DateTime LoadedAt);
public sealed record FilePreview(IReadOnlyList<string> Parts, string? Part, int? Header, string Name, IReadOnlyList<FilePreviewColumn> Columns, IReadOnlyList<string?[]> Rows, int Total, IReadOnlyList<string> Missing);
public sealed record FilePreviewColumn(string Name, string Kind);

/// <summary>קבצים שנטענו ומופיעים כטבלאות. נשמרות השורות שנקראו, ולא הקובץ עצמו.</summary>
public sealed class FileStore(IConfiguration config, IWebHostEnvironment env)
{
    private readonly Lock _lock = new();
    private ConcurrentDictionary<Guid, FileTable>? _all;
    private string Folder => Directory.CreateDirectory(Path.Combine(env.ContentRootPath, config["Files:Folder"] ?? "App_Data/files")).FullName;
    private string PathOf(Guid id) => Path.Combine(Folder, $"{id:N}.json");
    private string RowsOf(FileTable t) => Path.Combine(Folder, $"{t.Id:N}.{t.Version}.rows");
    private ConcurrentDictionary<Guid, FileTable> All
    {
        get { lock (_lock) return _all ??= new(Directory.EnumerateFiles(Folder, "*.json").Select(f => JsonSerializer.Deserialize<FileTable>(File.ReadAllText(f), Json.Options)).OfType<FileTable>().ToDictionary(t => t.Id)); }
    }

    private static bool Owns(FileTable t, UserAccess user) => user.IsAdmin || t.Owner is not null && t.Owner.Equals(user.Name, StringComparison.OrdinalIgnoreCase);
    public IReadOnlyList<FileTable> List(UserAccess user) => All.Values.Where(t => t.Shared || Owns(t, user)).OrderBy(t => t.Name, StringComparer.CurrentCulture).ToList();
    public object View(FileTable t, UserAccess user) => new { t.Id, t.Name, t.FileName, t.Part, t.Rows, Columns = t.Columns.Count, t.Owner, t.Shared, t.LoadedAt, CanChange = Owns(t, user) };

    /// <summary>הקבצים שהמשתמש רואה, כטבלאות.</summary>
    public IReadOnlyList<Table> Tables(UserAccess user) => List(user).Select(t => new Table(FileRows.Schema, t.Name, false, t.Columns.Select(c => new Column(c.Name, c.SqlType, c.Kind, false)).ToList())
    {
        File = new FileRows(t.Version, t.Columns, () => { try { return File.ReadAllText(RowsOf(t)); } catch (FileNotFoundException) { throw new ReportException($"הקובץ {t.Name} הוחלף או נמחק בזמן ההרצה. יש להריץ שוב."); } }),
    }).ToList();

    private FileTable? Old(Guid? id, UserAccess user)
    {
        if (id is null) return null;
        var t = All.GetValueOrDefault(id.Value) ?? throw new KeyNotFoundException("הקובץ לא נמצא. ייתכן שהוא נמחק.");
        return Owns(t, user) ? t : throw new ReportException("את הקובץ הזה יכול לשנות או למחוק רק מי שטען אותו, או מנהל.");
    }

    private static readonly Dictionary<char, FieldKind?> Letters = new() { ['t'] = FieldKind.Text, ['i'] = FieldKind.Integer, ['n'] = FieldKind.Decimal, ['d'] = FieldKind.Date, ['b'] = FieldKind.Boolean, ['-'] = null };
    private static char LetterOf(FieldKind kind) => Letters.First(l => l.Value == kind).Key;

    public FilePreview Preview(byte[] file, string fileName, string? part, int? header, Guid? replace, UserAccess user)
    {
        var old = Old(replace, user); var grid = FileReader.Read(file, fileName, part ?? old?.Part, header ?? (part is null ? old?.Header : null));
        var columns = grid.Names.Select((n, i) => new FilePreviewColumn(n, LetterOf(old?.Columns.FirstOrDefault(c => c.Name == n)?.Kind ?? FileTypes.Guess(grid.Rows.Select(r => r[i]))).ToString())).ToList();
        return new(grid.Parts, grid.Part, grid.Header, old?.Name ?? FileReader.CleanName(Path.GetFileNameWithoutExtension(fileName)), columns, grid.Rows.Take(20).ToList(), grid.Rows.Count, old?.Columns.Select(c => c.Name).Except(grid.Names).ToList() ?? []);
    }

    /// <param name="kinds">אות לכל עמודה: t טקסט, i שלם, n עשרוני, d תאריך, b כן/לא, - לא לטעון. ריק: זיהוי אוטומטי, ובהחלפה הסוגים הקודמים.</param>
    public (FileTable Table, int Bad) Save(byte[] file, string fileName, string? name, string? part, int? header, string? kinds, bool? shared, Guid? replace, UserAccess user)
    {
        var old = Old(replace, user); var grid = FileReader.Read(file, fileName, part ?? old?.Part, header ?? (part is null ? old?.Header : null));
        kinds ??= string.Concat(Preview(file, fileName, part, header, replace, user).Columns.Select(c => c.Kind));
        var (columns, json, bad) = FileTypes.Convert(grid, kinds.Select(k => Letters.TryGetValue(k, out var kind) ? kind : throw new ReportException("סוג העמודה לא מוכר.")).ToList());
        var title = FileReader.CleanName(string.IsNullOrWhiteSpace(name) ? old?.Name ?? Path.GetFileNameWithoutExtension(fileName) : name);
        if (title.Length == 0) throw new ReportException("יש לתת לטבלה שם.");
        lock (_lock)
        {
            if (All.Values.Any(t => t.Id != old?.Id && t.Name.Equals(title, StringComparison.OrdinalIgnoreCase))) throw new ReportException($"כבר קיימת טבלה מקובץ בשם {title}. יש לבחור שם אחר, או ללחוץ על החלפה ליד הקובץ הקיים.");
            if (old is null && All.Count >= config.GetValue("Files:Max", 500)) throw new ReportException("נטענו יותר מדי קבצים. יש למחוק קבצים שלא צריך.");
            var t = new FileTable(old?.Id ?? Guid.NewGuid(), title, Path.GetFileName(fileName), grid.Part, grid.Header, columns, grid.Rows.Count,
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(columns) + json)))[..16], old is null ? user.Name : old.Owner, shared ?? old?.Shared ?? false, DateTime.UtcNow);
            File.WriteAllText(RowsOf(t), json); File.WriteAllText(PathOf(t.Id) + ".tmp", JsonSerializer.Serialize(t, Json.Options)); File.Move(PathOf(t.Id) + ".tmp", PathOf(t.Id), true);
            All[t.Id] = t; if (old is not null && old.Version != t.Version) File.Delete(RowsOf(old));
            return (t, bad);
        }
    }

    public void Delete(Guid id, UserAccess user) { lock (_lock) { var t = Old(id, user)!; File.Delete(PathOf(id)); File.Delete(RowsOf(t)); All.TryRemove(id, out _); } }
}
