using System.Diagnostics;
using Microsoft.ClearScript;
using Microsoft.ClearScript.V8;
using ReportGenerator.Core;
using IScriptEngine = ReportGenerator.Core.IScriptEngine;

namespace ReportGenerator.Web;

/// <summary>
/// מריץ סקריפטים ב-V8. לסקריפט לא מועבר שום אובייקט של ‎.NET, ולכן אין לו גישה לקבצים, לרשת או למסד. לכל הרצה נוצר מנוע חדש.
/// </summary>
public sealed class V8Engine(IConfiguration config) : IScriptEngine
{
    private static readonly SemaphoreSlim Slots = new(Math.Max(2, Environment.ProcessorCount));

    static V8Engine()
    {
        // בתוכנת Windows, שהיא קובץ אחד, ‎.NET מחלץ את הספרייה של V8 לתיקייה זמנית
        if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string folders) HostSettings.AuxiliarySearchPath = string.Join(';', folders.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
    }

    public bool Enabled => config.GetValue("Scripts:Enabled", true);

    public string Run(string library, string input, CancellationToken ct)
    {
        if (!Enabled) throw new ReportException("הרצת סקריפטים כבויה בהגדרות השרת.");
        var limit = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Scripts:TimeoutSeconds", 10), 1, 300));
        var memory = Math.Clamp(config.GetValue("Scripts:MemoryMegabytes", 256), 32, 2048);
        Slots.Wait(ct);
        try
        {
            using var engine = new V8ScriptEngine(new V8RuntimeConstraints { MaxArrayBufferAllocation = (ulong)memory << 20 });
            engine.MaxRuntimeHeapSize = (UIntPtr)((ulong)memory << 20);
            engine.RuntimeHeapSizeSampleInterval = TimeSpan.FromMilliseconds(50);
            var watch = Stopwatch.StartNew();
            // העצירה חוזרת על עצמה, כי עצירה שמגיעה בין שני שלבים לא תופסת
            using var timer = new Timer(_ => { try { if (ct.IsCancellationRequested || watch.Elapsed > limit) engine.Interrupt(); } catch (ObjectDisposedException) { } }, null, 100, 100);
            try
            {
                engine.Execute(library);
                return engine.Invoke("run", input) as string ?? "";
            }
            catch (Exception e) when (e is ScriptEngineException or ScriptInterruptedException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                throw new ReportException(watch.Elapsed > limit ? $"הסקריפט רץ יותר מ-{limit.TotalSeconds:0} שניות, ולכן הוא נעצר."
                    : e is ScriptEngineException { IsFatal: false } ? "הסקריפט נעצר: " + e.Message : $"הסקריפט נעצר. ייתכן שהוא השתמש ביותר מ-{memory} מגה-בייט זיכרון.");
            }
        }
        finally { Slots.Release(); }
    }
}
