using System.Diagnostics;
using System.Text;
using Microsoft.ClearScript;
using Microsoft.ClearScript.V8;
using ReportGenerator.Core;
using IScriptEngine = ReportGenerator.Core.IScriptEngine;

namespace ReportGenerator.Web;

/// <summary>
/// מריץ סקריפטים ב-V8, בתהליך עזר נפרד. V8 מפיל את כל התהליך כשנגמר לו הזיכרון, ולכן סקריפט שהשתולל בתוך השרת היה מפיל את השרת.
/// תהליך עזר שסיים נשאר זמין לסקריפט הבא, ונסגר אחרי כמה דקות בלי עבודה או כשהשרת נסגר.
/// </summary>
public sealed class V8Engine : IScriptEngine, IDisposable
{
    private const int KeepIdle = 2;
    private static readonly TimeSpan IdleTime = TimeSpan.FromMinutes(5), StartTime = TimeSpan.FromSeconds(30);
    private readonly IConfiguration _config;
    private readonly SemaphoreSlim _slots = new(Math.Max(2, Environment.ProcessorCount));
    private readonly Lock _lock = new();
    private readonly List<Worker> _idle = [];
    private readonly Timer _cleaner;
    private bool _disposed;

    public V8Engine(IConfiguration config)
    {
        _config = config;
        _cleaner = new Timer(_ => { List<Worker> old; lock (_lock) { old = _idle.Where(w => DateTime.UtcNow - w.Used > IdleTime).ToList(); _idle.RemoveAll(old.Contains); } old.ForEach(w => w.Dispose()); }, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public bool Enabled => _config.GetValue("Scripts:Enabled", true);

    public string Run(string library, string input, CancellationToken ct)
    {
        if (!Enabled) throw new ReportException("הרצת סקריפטים כבויה בהגדרות השרת.");
        var limit = TimeSpan.FromSeconds(Math.Clamp(_config.GetValue("Scripts:TimeoutSeconds", 10), 1, 300));
        var memory = Math.Clamp(_config.GetValue("Scripts:MemoryMegabytes", 512), 32, 4096);
        _slots.Wait(ct);
        try
        {
            var worker = Take(memory) ?? Start(memory, ct); var healthy = false;
            try
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                (bool Ok, string Text)? answer;
                using (stop.Token.Register(worker.Kill))
                {
                    stop.CancelAfter(limit);
                    answer = worker.Ask(library, input);
                }
                ct.ThrowIfCancellationRequested();
                if (stop.IsCancellationRequested) throw new ReportException($"הסקריפט רץ יותר מ-{limit.TotalSeconds:0} שניות, ולכן הוא נעצר.");
                if (answer is not { } a) throw new ReportException($"הסקריפט נעצר. ייתכן שהוא השתמש ביותר מ-{memory} מגה-בייט זיכרון.");
                healthy = a.Ok;
                return a.Ok ? a.Text : throw new ReportException("הסקריפט נעצר: " + a.Text);
            }
            finally { if (healthy) Return(worker); else worker.Dispose(); }
        }
        finally { _slots.Release(); }
    }

    private Worker? Take(int memory)
    {
        var unusable = new List<Worker>(); Worker? found = null;
        lock (_lock)
            while (found is null && _idle.Count > 0)
            {
                var w = _idle[^1]; _idle.RemoveAt(_idle.Count - 1);
                if (w.Memory == memory && w.Alive) found = w; else unusable.Add(w);
            }
        unusable.ForEach(w => w.Dispose());
        return found;
    }

    private void Return(Worker worker)
    {
        worker.Used = DateTime.UtcNow;
        lock (_lock) if (!_disposed && _idle.Count < KeepIdle) { _idle.Add(worker); return; }
        worker.Dispose();
    }

    private static Worker Start(int memory, CancellationToken ct)
    {
        Worker worker;
        try { worker = new Worker(memory); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { throw new ReportException("לא ניתן להפעיל את תהליך הסקריפטים: " + e.Message); }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bool ready; using (stop.Token.Register(worker.Kill)) { stop.CancelAfter(StartTime); ready = worker.WaitUntilReady(); }
        if (ready && !stop.IsCancellationRequested) return worker;
        var details = worker.Errors; worker.Dispose(); ct.ThrowIfCancellationRequested();
        throw new ReportException("תהליך הסקריפטים לא עלה. " + details);
    }

    public void Dispose()
    {
        List<Worker> all; lock (_lock) { _disposed = true; all = [.. _idle]; _idle.Clear(); }
        _cleaner.Dispose(); all.ForEach(w => w.Dispose());
    }

    private sealed class Worker : IDisposable
    {
        private readonly Process _process;
        private readonly BinaryReader _reader;
        private readonly BinaryWriter _writer;
        private readonly StringBuilder _errors = new();
        public int Memory { get; }
        public DateTime Used { get; set; }
        public string Errors { get { lock (_errors) return _errors.ToString().Trim(); } }
        public bool Alive { get { try { return !_process.HasExited; } catch (InvalidOperationException) { return false; } } }

        public Worker(int memory)
        {
            Memory = memory;
            var start = Command(); start.ArgumentList.Add(ScriptWorker.Argument); start.ArgumentList.Add($"{memory}");
            (start.RedirectStandardInput, start.RedirectStandardOutput, start.RedirectStandardError, start.UseShellExecute, start.CreateNoWindow) = (true, true, true, false, true);
            _process = Process.Start(start) ?? throw new InvalidOperationException("Process.Start");
            _process.ErrorDataReceived += (_, e) => { lock (_errors) if (e.Data is not null && _errors.Length < 1000) _errors.AppendLine(e.Data); };
            _process.BeginErrorReadLine();
            _reader = new BinaryReader(new BufferedStream(_process.StandardOutput.BaseStream), Encoding.UTF8);
            _writer = new BinaryWriter(new BufferedStream(_process.StandardInput.BaseStream), Encoding.UTF8);
        }

        /// <summary>האתר, הבדיקות ו-IIS רצים מקבצים רגילים. תוכנת Windows היא קובץ אחד, והיא מפעילה את עצמה.</summary>
        private static ProcessStartInfo Command()
        {
            var library = Path.Combine(AppContext.BaseDirectory, "ReportGenerator.Web.dll"); var current = Environment.ProcessPath ?? "";
            if (!File.Exists(library)) return new ProcessStartInfo(current);
            var dotnet = Path.GetFileNameWithoutExtension(current).Equals("dotnet", StringComparison.OrdinalIgnoreCase); var host = Path.ChangeExtension(library, OperatingSystem.IsWindows() ? ".exe" : null);
            if (!dotnet && File.Exists(host)) return new ProcessStartInfo(host);
            var start = new ProcessStartInfo(dotnet ? current : "dotnet"); start.ArgumentList.Add(library); return start;
        }

        public bool WaitUntilReady() { try { return _reader.ReadByte() == ScriptWorker.Ready; } catch (Exception e) when (Broken(e)) { return false; } }

        /// <returns>null אם התהליך נפל או נעצר באמצע.</returns>
        public (bool Ok, string Text)? Ask(string library, string input)
        {
            try
            {
                _writer.Write(library); _writer.Write(input); _writer.Flush();
                return _reader.ReadByte() switch { ScriptWorker.Done => (true, _reader.ReadString()), ScriptWorker.Failed => (false, _reader.ReadString()), _ => null };
            }
            catch (Exception e) when (Broken(e)) { return null; }
        }

        // כש-V8 נופל הוא כותב הודעה לפלט, והיא לא בתבנית של תשובה
        private static bool Broken(Exception e) => e is IOException or ObjectDisposedException or FormatException or ArgumentException or InvalidOperationException;

        public void Kill() { try { _process.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException or NotSupportedException) { } }
        public void Dispose() { Kill(); _process.Dispose(); }
    }
}

/// <summary>תהליך העזר: קורא סקריפט ונתונים מהקלט, ומחזיר את התוצאה בפלט. הוא נסגר כשהקלט נסגר, גם אם השרת נפל.</summary>
public static class ScriptWorker
{
    public const string Argument = "--script-worker";
    internal const byte Ready = 1, Done = 2, Failed = 3;

    public static bool Wanted(string[] args) => args is [Argument, ..];

    public static int Run(string[] args)
    {
        // בתוכנת Windows, שהיא קובץ אחד, ‎.NET מחלץ את הספרייה של V8 לתיקייה זמנית
        if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string folders) HostSettings.AuxiliarySearchPath = string.Join(';', folders.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        var memory = args.Length > 1 && int.TryParse(args[1], out var m) ? m : 512;
        using var reader = new BinaryReader(new BufferedStream(Console.OpenStandardInput()), Encoding.UTF8);
        using var writer = new BinaryWriter(new BufferedStream(Console.OpenStandardOutput()), Encoding.UTF8);
        Create(memory).Dispose(); // טעינת V8 לא נספרת בזמן של הסקריפט
        writer.Write(Ready); writer.Flush();
        while (true)
        {
            string library, input;
            try { library = reader.ReadString(); input = reader.ReadString(); } catch (EndOfStreamException) { return 0; }
            string answer; var status = Done;
            try { using var engine = Create(memory); engine.Execute(library); answer = engine.Invoke("run", input) as string ?? ""; }
            catch (Exception e) when (e is ScriptEngineException or ScriptInterruptedException) { (status, answer) = (Failed, e.Message); }
            writer.Write(status); writer.Write(answer); writer.Flush();
        }
    }

    /// <summary>לסקריפט לא מועבר שום אובייקט של ‎.NET, ולכן אין לו גישה לקבצים, לרשת או למסד.</summary>
    private static V8ScriptEngine Create(int memory) => new(new V8RuntimeConstraints { MaxOldSpaceSize = memory, MaxArrayBufferAllocation = (ulong)memory << 20 });
}
