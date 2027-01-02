using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ReportGenerator.Web;

namespace ReportGenerator.Server;

/// <summary>שואל על מסד הנתונים וכותב את קובץ ההגדרות, עם מפתח API אקראי. הגדרות אחרות שכבר בקובץ נשמרות.</summary>
internal static class Setup
{
    public const string DefaultAddress = "http://localhost:5080";
    public static string FileIn(string folder) => Path.Combine(folder, ReportServer.SettingsName);

    public static void Run(string folder)
    {
        string? connection = null;
        if (Console.IsInputRedirected) Console.WriteLine("No window to ask in, so the database is not set.");
        else
        {
            Console.WriteLine("Database connection. Leave the server empty to skip.");
            while (connection is null && Ask("SQL Server", "") is { Length: > 0 } server)
            {
                var database = Ask("Database", ""); var user = Ask("SQL user (empty = Windows account)", ""); var password = user.Length > 0 ? Secret("Password") : "";
                connection = Test(new SavedConnection("Default", server, database, user.Length == 0, user, password));
            }
        }
        var file = FileIn(folder);
        Write(file, connection);
        Console.WriteLine($"Settings: {file}\nThe API key is in this file, under Api.");
    }

    public static void Write(string file, string? connection)
    {
        JsonObject all;
        try { all = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? [] : []; }
        catch (JsonException e) { throw new InvalidOperationException($"{file} is not valid JSON: {e.Message}"); }
        if (connection is not null) Section(all, "ConnectionStrings")["Default"] = connection;
        var keys = Section(Section(all, "Api"), "Keys");
        if (keys.Count == 0) keys["my-app"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        all["Urls"] ??= DefaultAddress;
        var temp = file + ".tmp";
        File.WriteAllText(temp, all.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        if (File.Exists(file)) { File.Copy(temp, file, true); File.Delete(temp); } // העתקה לתוך הקובץ הקיים שומרת על ההרשאות שלו
        else File.Move(temp, file);
    }

    private static JsonObject Section(JsonObject parent, string name) { if (parent[name] is JsonObject found) return found; var made = new JsonObject(); parent[name] = made; return made; }

    /// <returns>null כשצריך לשאול שוב.</returns>
    private static string? Test(SavedConnection c)
    {
        var store = new ConnectionStore("", t => t, t => t);
        while (true)
        {
            var text = store.ConnectionString(c);
            try { SqlServerDatabase.TestAsync(text, default).GetAwaiter().GetResult(); Console.WriteLine("Connected."); return text; }
            catch (DbException e)
            {
                Console.WriteLine("Could not connect: " + e.Message);
                if (!c.TrustServerCertificate && e.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase) && Yes("The server certificate is not trusted by this computer. Trust it anyway? Only for a server in your own network")) { c = c with { TrustServerCertificate = true }; continue; }
                return Yes("Save it anyway") ? text : null;
            }
        }
    }

    private static string Ask(string label, string value) { Console.Write(label + ": "); return Console.ReadLine()?.Trim() ?? value; }
    private static bool Yes(string question) => Ask(question + " (y/n)", "n").StartsWith("y", StringComparison.OrdinalIgnoreCase);

    private static string Secret(string label)
    {
        Console.Write(label + ": "); var text = new StringBuilder();
        while (Console.ReadKey(true) is var key && key.Key != ConsoleKey.Enter)
            if (key.Key == ConsoleKey.Backspace) { if (text.Length > 0) text.Length--; } else if (!char.IsControl(key.KeyChar)) text.Append(key.KeyChar);
        Console.WriteLine(); return text.ToString();
    }
}
