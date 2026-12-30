using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using ReportGenerator.Core;
using ReportGenerator.Core.Letters;

namespace ReportGenerator.Web;

public enum TemplateKind { Docx, Pdf }
public sealed record TemplateField(string Name, FormFieldKind Kind, IReadOnlyList<string> Options);
public sealed record LetterTemplate(Guid Id, string Name, TemplateKind Kind, IReadOnlyList<TemplateField> Fields, string? Owner, DateTime SavedAt);

/// <summary>תבניות של מכתבים וטפסים, בתיקייה בדיסק: הקובץ עצמו, ולידו קובץ JSON עם השדות שלו.</summary>
public sealed class TemplateStore(IConfiguration config, IWebHostEnvironment env)
{
    private string Folder => Directory.CreateDirectory(Path.Combine(env.ContentRootPath, config["Letters:Folder"] ?? "App_Data/templates")).FullName;
    private string PathOf(Guid id, string extension) => Path.Combine(Folder, $"{id:N}.{extension}");

    public IReadOnlyList<LetterTemplate> List() => Directory.EnumerateFiles(Folder, "*.json").Select(f => JsonSerializer.Deserialize<LetterTemplate>(File.ReadAllText(f), Json.Options)).OfType<LetterTemplate>().OrderBy(t => t.Name, StringComparer.CurrentCulture).ToList();
    public LetterTemplate Get(Guid id) => File.Exists(PathOf(id, "json")) ? JsonSerializer.Deserialize<LetterTemplate>(File.ReadAllText(PathOf(id, "json")), Json.Options)! : throw new KeyNotFoundException("התבנית לא נמצאה. ייתכן שהיא נמחקה.");
    public byte[] Read(LetterTemplate t) => File.ReadAllBytes(PathOf(t.Id, t.Kind.ToString().ToLowerInvariant()));

    /// <param name="replace">תבנית קיימת שהקובץ מחליף, למשל אחרי עיצוב ב-Word. הדוחות שמשתמשים בה ממשיכים לעבוד.</param>
    public LetterTemplate Save(string? name, byte[] file, UserAccess user, Guid? replace = null)
    {
        var old = replace is { } id ? Get(id) : null; if (old is not null) DemandOwner(old, user);
        var kind = file.AsSpan(0, Math.Min(1024, file.Length)).IndexOf("%PDF-"u8) >= 0 ? TemplateKind.Pdf : TemplateKind.Docx;
        if (old is not null && old.Kind != kind) throw new ReportException("אפשר להחליף תבנית רק בקובץ מאותו סוג.");
        var fields = kind == TemplateKind.Pdf ? new PdfForm(file).Fields().Select(f => new TemplateField(f.Name, f.Kind, f.Options)).ToList() : new WordTemplate(file).Fields().Select(f => new TemplateField(f, FormFieldKind.Text, [])).ToList();
        if (fields.Count == 0) throw new ReportException("לא נמצאו שדות במסמך. כותבים שדה בטקסט כך: {{שם השדה}}, או מוסיפים שדה מיזוג של Word.");
        var t = new LetterTemplate(old?.Id ?? Guid.NewGuid(), string.IsNullOrWhiteSpace(name) ? old?.Name ?? "תבנית" : ReportStore.CleanName(name), kind, fields, old is null ? user.Name : old.Owner, DateTime.UtcNow);
        File.WriteAllBytes(PathOf(t.Id, kind.ToString().ToLowerInvariant()), file); File.WriteAllText(PathOf(t.Id, "json"), JsonSerializer.Serialize(t, Json.Options));
        return t;
    }

    public void Delete(Guid id, UserAccess user) { var t = Get(id); DemandOwner(t, user); File.Delete(PathOf(id, "json")); File.Delete(PathOf(id, t.Kind.ToString().ToLowerInvariant())); }

    private static void DemandOwner(LetterTemplate t, UserAccess user) { if (!user.IsAdmin && !string.Equals(t.Owner, user.Name, StringComparison.OrdinalIgnoreCase)) throw new ReportException("את התבנית הזו יכול לשנות או למחוק רק מי שהעלה אותה, או מנהל."); }
}

public sealed record LetterFile(byte[] Content, string Name, string ContentType);

/// <summary>מפיק מכתבים וטפסים מתוצאה של דוח: מיזוג דואר.</summary>
public sealed partial class LetterMaker(TemplateStore templates, PdfConverter converter, IConfiguration config)
{
    [GeneratedRegex(@"\{\{([^{}]+)\}\}")] private static partial Regex Marker();
    public int MaxLetters => config.GetValue("Letters:Max", 1000);

    public async Task<LetterFile> CreateAsync(ReportResult result, LetterSettings settings, bool firstOnly, CancellationToken ct)
    {
        var template = templates.Get(settings.TemplateId); var file = templates.Read(template);
        var data = new LetterData(result, settings.Mapping, DateTime.Today);
        if (data.Missing(template.Fields.Select(f => f.Name)) is { Count: > 0 } missing) throw new ReportException($"לשדות האלה שבתבנית לא נבחר מקור: {string.Join(", ", missing.Take(10))}. בוחרים להם שדה מהדוח, או \"להשאיר ריק\".");
        if (result.Truncated && !firstOnly) throw new ReportException("בדוח יש יותר שורות ממה שאפשר למזג. יש להוסיף סינון.");
        var letters = LetterData.Letters(result, settings.By);
        if (letters.Count == 0) throw new ReportException("הדוח לא החזיר שורות, ולכן אין מכתבים להפיק.");
        if (firstOnly) letters = letters.Take(1).ToList();
        if (letters.Count > MaxLetters) throw new ReportException($"יצאו {letters.Count:N0} מכתבים, והמגבלה היא {MaxLetters:N0}. יש להוסיף סינון, או לבחור לפי איזה שדה מחלקים למכתבים.");

        var pdf = template.Kind == TemplateKind.Pdf || settings.Output == LetterOutput.Pdf; var extension = pdf ? "pdf" : "docx"; var single = letters.Count == 1 || settings.Combine;
        List<byte[]> files; RunProgress.Stage("letters", letters.Count);
        byte[] Word(WordTemplate word, Letter l) { ct.ThrowIfCancellationRequested(); var f = word.Create(data, l); RunProgress.Step(); return f; }
        if (template.Kind == TemplateKind.Pdf)
        {
            var form = new PdfForm(file); var font = new TrueTypeFont(File.ReadAllBytes(FontPath()));
            byte[] Fill(IReadOnlyList<Letter> group)
            {
                var writer = new PdfWriter(); var own = new FormFont(font, writer);
                foreach (var l in group) { ct.ThrowIfCancellationRequested(); form.Fill(writer, own, f => data.Raw(f, l, 0, out _), f => data.Text(f, l)); RunProgress.Step(); }
                own.Finish(); var m = new MemoryStream(); writer.Write(m); return m.ToArray();
            }
            files = single ? [Fill(letters)] : letters.Select(l => Fill([l])).ToList();
        }
        else
        {
            var word = new WordTemplate(file);
            if (!pdf) files = single ? [word.Combine(data, letters)] : letters.Select(l => Word(word, l)).ToList();
            else
            {
                var documents = letters.Select(l => Word(word, l)).ToList(); RunProgress.Stage("convert", letters.Count);
                files = await converter.ConvertAsync(documents, ct);
                if (single && files.Count > 1) { var writer = new PdfWriter(); foreach (var f in files) writer.AddPages(new PdfFile(f)); var m = new MemoryStream(); writer.Write(m); files = [m.ToArray()]; }
            }
        }

        var pattern = string.IsNullOrWhiteSpace(settings.FileName) ? template.Name : settings.FileName;
        string NameOf(Letter l) => ReportStore.CleanName(Marker().Replace(pattern, m => data.Knows(m.Groups[1].Value) ? data.Text(m.Groups[1].Value, l) : ""));
        // קובץ שיש בו כמה מכתבים לא נקרא על שם הראשון שבהם
        var common = ReportStore.CleanName(Marker().Replace(pattern, "").Trim(' ', '-'));
        if (files.Count == 1) return new(files[0], $"{(letters.Count == 1 ? NameOf(letters[0]) : common)}.{extension}", pdf ? "application/pdf" : "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var zipped = new MemoryStream();
        using (var zip = new ZipArchive(zipped, ZipArchiveMode.Create, true))
            foreach (var (l, f) in letters.Zip(files))
            {
                var name = NameOf(l); if (!Marker().IsMatch(pattern)) name += $" {l.Number}"; var unique = name; for (var n = 2; !used.Add(unique); n++) unique = $"{name} ({n})";
                using var s = zip.CreateEntry($"{unique}.{extension}").Open(); s.Write(f);
            }
        return new(zipped.ToArray(), common + ".zip", "application/zip");
    }

    private string FontPath()
    {
        if (config["Letters:Font"] is { Length: > 0 } set) return File.Exists(set) ? set : throw new ReportException($"קובץ הגופן שבהגדרות לא נמצא: {set}");
        string[] known = [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf"), "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf", "/usr/share/fonts/truetype/liberation2/LiberationSans-Regular.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/dejavu/DejaVuSans.ttf", "/System/Library/Fonts/Supplemental/Arial.ttf"];
        return known.FirstOrDefault(File.Exists) ?? throw new ReportException("לא נמצא גופן עם אותיות עבריות. מגדירים נתיב לקובץ ttf תחת Letters:Font.");
    }
}
