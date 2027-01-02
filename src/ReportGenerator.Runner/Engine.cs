using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ReportGenerator.Runner
{
    /// <summary>שגיאה שההודעה שלה מיועדת למשתמש.</summary>
    internal sealed class RunnerException : Exception { public RunnerException(string message) : base(message) { } }

    /// <summary>מאיפה הדוחות: התוכנה הראשית שבמחשב הזה, או שרת משותף. המפתח של השרת נשמר מוצפן, ורק אותו משתמש במחשב יכול לפענח אותו.</summary>
    internal sealed class Source
    {
        public string Program = "", Server = "", Key = "";
        public bool Remote => Server.Length > 0;

        public static string Folder => Environment.GetEnvironmentVariable("REPORT_RUNNER_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ReportRunner");
        private static string FileName => Path.Combine(Folder, "source.json");

        public static Source Load()
        {
            var s = new Source();
            try
            {
                if (File.Exists(FileName))
                {
                    var d = Json.Object(Json.Parse(File.ReadAllText(FileName)));
                    s.Program = Json.Text(d, "program"); s.Server = Json.Text(d, "server"); var key = Json.Text(d, "key");
                    if (key.Length > 0) s.Key = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(key), null, DataProtectionScope.CurrentUser));
                }
            }
            catch (Exception e) when (e is IOException || e is FormatException || e is CryptographicException || e is ArgumentException || e is InvalidOperationException) { s = new Source(); }
            // ברירת המחדל: התוכנה הראשית נמצאת באותה תיקייה
            var beside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ReportGenerator.exe");
            if (!File.Exists(s.Program) && File.Exists(beside)) s.Program = beside;
            return s;
        }

        public void Save()
        {
            Directory.CreateDirectory(Folder);
            var key = Key.Length == 0 ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(Key), null, DataProtectionScope.CurrentUser));
            File.WriteAllText(FileName, Json.Write(new Dictionary<string, object> { ["program"] = Program, ["server"] = Server, ["key"] = key }));
        }
    }

    internal static class Json
    {
        private static JavaScriptSerializer Serializer => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };
        public static object? Parse(string text) => Serializer.DeserializeObject(text);
        public static string Write(object value) => Serializer.Serialize(value);
        public static Dictionary<string, object?> Object(object? o) => o as Dictionary<string, object?> ?? new Dictionary<string, object?>();
        public static List<object?> List(object? o) => o is IEnumerable e && !(o is string) ? e.Cast<object?>().ToList() : new List<object?>();
        public static object? Get(Dictionary<string, object?> d, string name) => d.TryGetValue(name, out var v) ? v : null;
        public static string Text(Dictionary<string, object?> d, string name) => Get(d, name) is { } v ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "" : "";
        public static bool Flag(Dictionary<string, object?> d, string name) => Get(d, name) is true;
    }

    /// <summary>שולח דוחות לביצוע, תמיד דרך ה-API. מול התוכנה הראשית הוא מפעיל אותה בלי חלון, והיא נסגרת יחד איתו.</summary>
    internal sealed class Engine : IDisposable
    {
        private HttpClient? _http;
        private Process? _process;

        public async Task ConnectAsync(Source source)
        {
            var key = source.Key; var address = source.Server;
            if (!source.Remote)
            {
                if (!File.Exists(source.Program)) throw new RunnerException("לא נמצא הקובץ ReportGenerator.exe. לוחצים על \"מקור הדוחות…\" ובוחרים איפה הוא נמצא.");
                var random = new byte[32]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(random);
                key = BitConverter.ToString(random).Replace("-", ""); address = await StartAsync(source.Program, key);
            }
            var client = new HttpClient(new HttpClientHandler { UseProxy = source.Remote, AllowAutoRedirect = false }) { BaseAddress = new Uri(address.TrimEnd('/') + "/api/v1/"), Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.Add("X-Api-Key", key); _http = client;
        }

        private async Task<string> StartAsync(string program, string key)
        {
            var start = new ProcessStartInfo(program, "--engine") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
            start.EnvironmentVariables["REPORT_ENGINE_KEY"] = key;
            _process = Process.Start(start) ?? throw new RunnerException("התוכנה הראשית לא נפתחה.");
            var reader = _process.StandardOutput; var late = Task.Delay(TimeSpan.FromSeconds(90)); var text = "";
            while (true)
            {
                var line = reader.ReadLineAsync(); if (await Task.WhenAny(line, late) != line) throw new RunnerException("התוכנה הראשית לא ענתה בזמן.");
                if (await line is not { } said) break; text = said;
                if (!said.StartsWith("READY ")) continue;
                _ = reader.ReadToEndAsync(); return said.Substring(6).Trim(); // ממשיכים לקרוא, כדי שהמנוע לא ייתקע על ערוץ מלא
            }
            throw new RunnerException(text.Length > 0 ? text : "הקובץ שנבחר הוא לא ReportGenerator.exe, או שהוא גרסה ישנה. יש להוריד את הגרסה האחרונה.");
        }

        public async Task<object?> SendAsync(HttpMethod method, string path, object? body = null, CancellationToken stop = default)
        {
            using (var answer = await RequestAsync(method, path, body, stop)) { var text = await answer.Content.ReadAsStringAsync(); return text.Length == 0 ? null : Json.Parse(text); }
        }
        public async Task<byte[]> DownloadAsync(string path, object body, CancellationToken stop) { using (var answer = await RequestAsync(HttpMethod.Post, path, body, stop)) return await answer.Content.ReadAsByteArrayAsync(); }

        private async Task<HttpResponseMessage> RequestAsync(HttpMethod method, string path, object? body, CancellationToken stop)
        {
            if (_http is null) throw new RunnerException("אין חיבור למקור הדוחות.");
            var request = new HttpRequestMessage(method, path); if (body != null) request.Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json");
            HttpResponseMessage answer;
            try { answer = await _http.SendAsync(request, stop); }
            catch (HttpRequestException e) { throw new RunnerException($"אין תקשורת עם {(_process is null ? "השרת" : "התוכנה הראשית")}: {(e.InnerException ?? e).Message}"); }
            if (answer.IsSuccessStatusCode) return answer;
            var text = await answer.Content.ReadAsStringAsync(); answer.Dispose(); var message = "";
            try { message = Json.Text(Json.Object(Json.Parse(text)), "error"); } catch (ArgumentException) { }
            throw new RunnerException(message.Length > 0 ? message : $"השרת החזיר שגיאה {(int)answer.StatusCode}.");
        }

        public void Dispose()
        {
            _http?.Dispose(); if (_process is null) return;
            try { _process.StandardInput.Close(); if (!_process.WaitForExit(4000)) _process.Kill(); } catch (Exception e) when (e is InvalidOperationException || e is IOException || e is System.ComponentModel.Win32Exception) { }
            _process.Dispose(); _process = null;
        }
    }
}
