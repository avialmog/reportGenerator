using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using ReportGenerator.Core;

namespace ReportGenerator.Web;

public sealed record StoredUser(string Name, string PasswordHash, bool IsAdmin = false, string? Profile = null);
public sealed record UserFile(IReadOnlyList<StoredUser> Users, IReadOnlyList<Profile> Profiles, RowRule? Rows = null);

/// <summary>Password ריק: הסיסמה לא משתנה.</summary>
public sealed record UserEdit(string Name, bool IsAdmin = false, string? Profile = null, string? Password = null, string? OldName = null);
public sealed record UsersEdit(IReadOnlyList<UserEdit> Users, IReadOnlyList<Profile> Profiles, RowRule? Rows = null);

/// <summary>המשתמשים והפרופילים, בקובץ JSON אחד. סיסמאות נשמרות רק כגיבוב. כל עוד אין משתמשים, אין כניסה.</summary>
public sealed class UserStore
{
    private const int Iterations = 600_000, MaxFailures = 5;
    private readonly string _file;
    private readonly Lock _lock = new();
    private readonly ConcurrentDictionary<string, (int Count, DateTime Until)> _failures = new(StringComparer.OrdinalIgnoreCase);
    private UserFile _data;

    public UserStore(IConfiguration config, IWebHostEnvironment env)
    {
        _file = Path.GetFullPath(Path.Combine(env.ContentRootPath, config["Reports:Users"] ?? "App_Data/users.json"));
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        // קובץ פגום עוצר את ההפעלה. המשך בלי משתמשים היה פותח את הכול לכולם.
        _data = File.Exists(_file)
            ? JsonSerializer.Deserialize<UserFile>(File.ReadAllText(_file), Json.Options) is { Users: not null, Profiles: not null } data ? data : throw new InvalidDataException($"קובץ המשתמשים פגום: {_file}")
            : new UserFile([], []);
    }

    public bool Enabled => _data.Users.Count > 0;
    public UserFile Data => _data;

    /// <summary>בודק שם וסיסמה. אחרי חמישה כישלונות השם ננעל לדקה.</summary>
    public StoredUser? Login(string? name, string? password)
    {
        name = name?.Trim() ?? "";
        if (_failures.TryGetValue(name, out var f) && f.Count >= MaxFailures && f.Until > DateTime.UtcNow) throw new ReportException("יותר מדי ניסיונות כניסה. אפשר לנסות שוב בעוד דקה.");
        var user = Find(name);
        // גם למשתמש שלא קיים מחשבים גיבוב, כדי שזמן התשובה לא יגלה אילו שמות קיימים
        var ok = Verify(password ?? "", user?.PasswordHash ?? DummyHash);
        if (user is not null && ok) { _failures.TryRemove(name, out _); return user; }
        if (_failures.Count > 10_000) _failures.Clear();
        _failures.AddOrUpdate(name, _ => (1, DateTime.UtcNow.AddMinutes(1)), (_, old) => (old.Until < DateTime.UtcNow ? 1 : old.Count + 1, DateTime.UtcNow.AddMinutes(1)));
        return null;
    }

    /// <summary>משתמש לפי מה ששמור בעוגייה. אם הסיסמה הוחלפה או שהמשתמש נמחק, הכניסה כבר לא תקפה.</summary>
    public UserAccess? Access(string? name, string? stamp)
    {
        var user = name is null ? null : Find(name);
        return user is null || Stamp(user) != stamp ? null : AccessOf(user);
    }

    /// <summary>ההרשאות של משתמש לפי שמו, לריצה מתוזמנת שאין בה כניסה. null אם הוא לא קיים.</summary>
    public UserAccess? AccessOf(string name) => Find(name) is { } user ? AccessOf(user) : null;

    private UserAccess AccessOf(StoredUser user)
    {
        var profile = _data.Profiles.FirstOrDefault(p => p.Name.Equals(user.Profile, StringComparison.OrdinalIgnoreCase));
        return new UserAccess(user.Name, user.IsAdmin, profile, user.IsAdmin || profile?.AllRows == true ? null : _data.Rows);
    }

    public static string Stamp(StoredUser user) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(user.PasswordHash)))[..32];

    public void Save(UsersEdit edit)
    {
        lock (_lock)
        {
            var users = new List<StoredUser>();
            foreach (var u in edit.Users ?? [])
            {
                var name = u.Name?.Trim() ?? "";
                if (name.Length is 0 or > 60) throw new ReportException("שם משתמש צריך להיות באורך 1 עד 60 תווים.");
                if (users.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new ReportException($"יש שני משתמשים בשם {name}.");
                if (!string.IsNullOrEmpty(u.Password) && u.Password.Length < 8) throw new ReportException($"הסיסמה של {name} צריכה להיות באורך 8 תווים לפחות.");
                var hash = !string.IsNullOrEmpty(u.Password) ? Hash(u.Password) : Find(u.OldName ?? name)?.PasswordHash ?? throw new ReportException($"חסרה סיסמה למשתמש {name}.");
                if (!u.IsAdmin && (edit.Profiles ?? []).All(p => !string.Equals(p.Name, u.Profile, StringComparison.OrdinalIgnoreCase))) throw new ReportException($"יש לבחור פרופיל למשתמש {name}.");
                users.Add(new StoredUser(name, hash, u.IsAdmin, u.IsAdmin ? null : u.Profile));
            }
            if (users.Count > 0 && !users.Any(u => u.IsAdmin)) throw new ReportException("צריך להישאר לפחות מנהל אחד.");
            var profiles = (edit.Profiles ?? []).ToList();
            if (profiles.Any(p => string.IsNullOrWhiteSpace(p.Name))) throw new ReportException("חסר שם לפרופיל.");
            if (profiles.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)) throw new ReportException("יש שני פרופילים באותו שם.");

            var data = new UserFile(users, profiles, edit.Rows);
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(data, Json.Options));
            File.Move(_file + ".tmp", _file, true);
            _data = data;
        }
    }

    private StoredUser? Find(string name) => _data.Users.FirstOrDefault(u => u.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static readonly string DummyHash = Hash("");

    private static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32))}";
    }

    private static bool Verify(string password, string stored)
    {
        var parts = stored.Split('.');
        var expected = Convert.FromBase64String(parts[2]);
        return CryptographicOperations.FixedTimeEquals(expected, Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(parts[1]), int.Parse(parts[0]), HashAlgorithmName.SHA256, expected.Length));
    }
}
