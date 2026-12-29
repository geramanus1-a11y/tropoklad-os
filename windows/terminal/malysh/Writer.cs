using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Tropo.Terminal.Malysh;

/// <summary>Куда сохраняет файл и чем потом открыть. Всё это за интерфейсом, чтобы проверки не трогали настоящие «Документы».</summary>
public enum WriterOpen
{
    Browser,
    Associated,
    Notepad,
}

/// <summary>Всё, что писателю нужно от компьютера: файлы, папка, программы и запуск.</summary>
public interface IWriterSystem
{
    string Documents { get; }
    bool Exists(string path);
    void CreateFolder(string path);
    void Write(string path, byte[] data);
    void Move(string from, string to);
    void Delete(string path);
    byte[] Read(string path, int maxBytes);
    long Size(string path);
    /// <summary>Есть ли в Windows программа для расширения без точки.</summary>
    bool HasProgram(string extension);
    /// <summary>Открыть файл. Ложь: открыть не вышло, но файл остался на месте.</summary>
    bool Open(string path, WriterOpen how);
    /// <summary>Папка или файл ведёт в другое место: символическая ссылка или точка монтирования.</summary>
    bool IsLink(string path);
}

/// <summary>Настоящие файлы, папка «Документы» и запуск программ Windows.</summary>
public sealed class WriterSystem : IWriterSystem
{
    public string Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    public bool Exists(string path) => File.Exists(path);
    public void CreateFolder(string path) => Directory.CreateDirectory(path);
    public void Write(string path, byte[] data) => File.WriteAllBytes(path, data);
    public void Move(string from, string to) => File.Move(from, to);
    public void Delete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { }
    }

    public byte[] Read(string path, int maxBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        int size = (int)Math.Min(Math.Max(0, maxBytes), Math.Min(stream.Length, int.MaxValue));
        var data = new byte[size];
        int got = 0;
        while (got < size)
        {
            int read = stream.Read(data, got, size - got);
            if (read <= 0) break;
            got += read;
        }
        return got == size ? data : data.Take(got).ToArray();
    }

    public long Size(string path) => new FileInfo(path).Length;

    public bool HasProgram(string extension)
    {
        string ext = extension.Trim().TrimStart('.').ToLowerInvariant();
        if (ext == "") return false;
        try { return Reach.Associated("." + ext) != null; }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException
            or InvalidOperationException or ObjectDisposedException or PlatformNotSupportedException or NotSupportedException) { return false; }
    }

    public bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException
            or ArgumentException or NotSupportedException) { return false; }
    }

    // Сам .NET принимает «50%20» в имени файла за пробел, поэтому знаки прячем по частям пути.
    internal static Uri FileUri(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) ? new(path)
        : new("file:///" + string.Join("/", path.Split('\\', '/').Select((part, i) => i == 0 ? part : Uri.EscapeDataString(part))));

    public bool Open(string path, WriterOpen how)
    {
        try
        {
            string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
            if (how == WriterOpen.Browser)
            {
                Reach.Browse(FileUri(path));
                return true;
            }
            // Браузер или Word уже открыт: файл покажет он, нового процесса не будет. Это не ошибка, ошибка приходит исключением.
            using Process? process = Process.Start(how == WriterOpen.Notepad
                ? new ProcessStartInfo(notepad, "\"" + path + "\"") { UseShellExecute = false }
                : new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (Engine.Known(e) || e is ArgumentException || e is NotSupportedException || e is PlatformNotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>Пишет один файл для человека: документ, таблицу, страницу или программу. Старое никогда не меняет.</summary>
public sealed class Writer
{
    public const string Role = @"Ты пишешь один файл по просьбе человека. Ответь только содержимым файла, без пояснений и без обрамления.
Пиши хорошим русским языком, если не просили другой. Сделай результат полным и рабочим, без заглушек вроде «здесь будет текст» или «тут код».
Факты о человеке и его деле, достижения, услуги, цены и даты бери только из просьбы, свои не придумывай. Чего не знаешь, оставляй понятным пустым местом: [телефон], [адрес], [дата].
Если дан текст файла: верни его целиком и поменяй только то, о чём просят. Остальное оставь слово в слово.
Весь файл не длиннее 7000 знаков, на большее не хватит места. Страницу делай простой: немного стилей, без повторов.
Для программ: один файл, только стандартная библиотека, комментарии по-русски.
Для .csv: столбцы разделяй точкой с запятой, в первой строке названия столбцов. Формул не пиши, считай сам.
Для .docx используй простое оформление: строки «# » и «## » это заголовки, строки «- » это пункты списка, "
        + @"**жирный** пишется двойными звёздочками, остальные строки обычные абзацы.";

    public const string TooLongAnswer = "Вышло слишком длинно. Попроси покороче или по частям.";
    public const string TooLongChange = "Файл слишком длинный, менять его не буду. Попроси написать новый.";
    public const int Limit = 3500;
    const int MaxBytes = 200 * 1024, MaxAgainChars = 10000, GateLimit = 46000;
    const string FolderName = "Тропо";
    const string LinkMessage = "Папка «Документы → Тропо» ведёт в другое место, писать туда не буду.";

    static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "md", "docx", "csv", "html", "htm", "css", "json", "xml", "svg", "py", "ts", "c", "h",
        "cpp", "cs", "java", "go", "rs", "php", "sql", "ini", "yaml", "yml",
    };

    static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        "py", "js", "ts", "c", "h", "cpp", "cs", "java", "go", "rs", "php", "sql",
    };

    readonly IWriterSystem _system;
    readonly Memory _memory;

    public Writer(IWriterSystem system, Memory memory)
    {
        _system = system;
        _memory = memory;
    }

    public Writer(Memory memory) : this(new WriterSystem(), memory) { }

    public string Folder => Path.Combine(_system.Documents, FolderName);

    public static string Extension(string name)
    {
        name ??= "";
        int dot = name.LastIndexOf('.');
        return dot >= 0 && dot < name.Length - 1 ? name.Substring(dot).ToLowerInvariant() : "";
    }

    static string Bare(string name) => name.Contains('.') ? Extension(name).TrimStart('.') : name.Trim().ToLowerInvariant();

    public static bool AllowedExtension(string name)
    {
        return Allowed.Contains(Bare(name));
    }

    public static bool IsProgram(string name)
    {
        return Programs.Contains(Bare(name));
    }

    /// <summary>Имя файла без путей, запрещённых знаков, зарезервированных имён и хвостовых точек. Не длиннее 80 знаков.</summary>
    public static string CleanName(string name)
    {
        name ??= "";
        name = Regex.Replace(name, @"(?<=\d)/(?=\d)", "-");   // «отчёт за 12/2026» это дата, а не путь
        int slash = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
        if (slash >= 0) name = name.Substring(slash + 1);
        var cleaned = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format) continue;
            if (c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*') cleaned.Append('_');
            else cleaned.Append(c);
        }
        name = cleaned.ToString().TrimEnd(' ', '.');
        if (name == "") return "файл";

        string ext = "";
        string stem = name;
        int dot = name.LastIndexOf('.');
        if (dot >= 0)
        {
            stem = dot == 0 ? "файл" : name.Substring(0, dot);
            ext = dot == 0 ? name : name.Substring(dot);
        }
        if (stem == "" || stem.Trim(' ', '.').Length == 0) stem = "файл";
        if (Permit.Device.IsMatch(stem)) stem += "_";
        if (ext == ".") ext = "";
        stem = CutUnicode(stem, Math.Max(1, 80 - ext.Length)).TrimEnd(' ', '.');
        if (stem == "") stem = "файл";
        if (Permit.Device.IsMatch(stem)) stem = CutUnicode("_" + stem, Math.Max(1, 80 - ext.Length));
        string result = stem + ext;
        if (result.Length > 80) result = CutUnicode(result, 80).TrimEnd(' ', '.');
        return result == "" ? "файл" : result;
    }

    internal static string CutUnicode(string text, int max)
    {
        if (text.Length <= max) return text;
        if (max <= 0) return "";
        if (char.IsHighSurrogate(text[max - 1]) && char.IsLowSurrogate(text[max])) max--;
        return text.Substring(0, max);
    }

    /// <summary>Снимает одну обрамляющую ```-ограду, если модель её всё-таки добавила.</summary>
    public static string Unfence(string text)
    {
        if (text == null) return "";
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        string trimmed = normalized.Trim();
        if (trimmed.Length < 6 || !trimmed.StartsWith("```", StringComparison.Ordinal) || !trimmed.EndsWith("```", StringComparison.Ordinal))
            return text;
        int firstLine = trimmed.IndexOf('\n');
        if (firstLine >= 0)
        {
            int close = trimmed.LastIndexOf("\n```", StringComparison.Ordinal);
            if (close > firstLine && trimmed.Substring(close + 1).Trim() == "```")
                return trimmed.Substring(firstLine + 1, close - firstLine - 1);
        }
        return trimmed.Substring(3, trimmed.Length - 6);
    }

    /// <summary>Строит совместимый .docx из простого текста: заголовки, пункты, **жирный** и абзацы.</summary>
    public static byte[] MakeDocx(string text)
    {
        text ??= "";
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var body = new StringBuilder();
        foreach (string line in lines)
        {
            if (line.Length == 0) continue;
            if (line.StartsWith("## ", StringComparison.Ordinal))
                body.Append(Paragraph(line.Substring(3), "Heading2", false));
            else if (line.StartsWith("# ", StringComparison.Ordinal))
                body.Append(Paragraph(line.Substring(2), "Heading1", false));
            else if (line.StartsWith("- ", StringComparison.Ordinal))
                body.Append(Paragraph(line.Substring(2), null, true));
            else
                body.Append(Paragraph(line, null, false));
        }
        const string head = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
            + "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>";
        const string tail = "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1134\" w:right=\"850\" w:bottom=\"1134\" w:left=\"1701\"/></w:sectPr>"
            + "</w:body></w:document>";
        const string contentTypes = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
            + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
            + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
            + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
            + "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>"
            + "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>"
            + "</Types>";
        const string rels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
            + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
            + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>"
            + "</Relationships>";
        const string styles = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
            + "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">"
            + "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>"
            + "<w:style w:type=\"paragraph\" w:styleId=\"Heading1\"><w:name w:val=\"heading 1\"/><w:basedOn w:val=\"Normal\"/>"
            + "<w:pPr><w:outlineLvl w:val=\"0\"/></w:pPr><w:rPr><w:b/><w:sz w:val=\"32\"/></w:rPr></w:style>"
            + "<w:style w:type=\"paragraph\" w:styleId=\"Heading2\"><w:name w:val=\"heading 2\"/><w:basedOn w:val=\"Normal\"/>"
            + "<w:pPr><w:outlineLvl w:val=\"1\"/></w:pPr><w:rPr><w:b/><w:sz w:val=\"26\"/></w:rPr></w:style>"
            + "</w:styles>";

        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            AddEntry(zip, "[Content_Types].xml", contentTypes);
            AddEntry(zip, "_rels/.rels", rels);
            AddEntry(zip, "word/document.xml", head + body + tail);
            AddEntry(zip, "word/styles.xml", styles);
        }
        return stream.ToArray();
    }

    static void AddEntry(ZipArchive zip, string name, string xml)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using Stream output = entry.Open();
        byte[] bytes = new UTF8Encoding(false).GetBytes(xml);
        output.Write(bytes, 0, bytes.Length);
    }

    static string Paragraph(string line, string? style, bool bullet)
    {
        var sb = new StringBuilder("<w:p>");
        if (style != null) sb.Append("<w:pPr><w:pStyle w:val=\"").Append(style).Append("\"/></w:pPr>");
        else if (bullet) sb.Append("<w:pPr><w:ind w:left=\"720\"/></w:pPr>");
        if (bullet) AddRun(sb, "• ", false);
        int at = 0;
        while (at < line.Length)
        {
            int open = line.IndexOf("**", at, StringComparison.Ordinal);
            if (open < 0)
            {
                AddRun(sb, line.Substring(at), false);
                break;
            }
            int close = line.IndexOf("**", open + 2, StringComparison.Ordinal);
            if (close < 0)
            {
                AddRun(sb, line.Substring(at), false);
                break;
            }
            if (open > at) AddRun(sb, line.Substring(at, open - at), false);
            if (close > open + 2) AddRun(sb, line.Substring(open + 2, close - open - 2), true);
            at = close + 2;
        }
        return sb.Append("</w:p>").ToString();
    }

    static void AddRun(StringBuilder sb, string text, bool bold)
    {
        if (text == "") return;
        sb.Append("<w:r>");
        if (bold) sb.Append("<w:rPr><w:b/></w:rPr>");
        sb.Append("<w:t xml:space=\"preserve\">").Append(XmlText(text)).Append("</w:t></w:r>");
    }

    static string XmlText(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    sb.Append(c).Append(text[++i]);
                }
                continue;
            }
            if (char.IsLowSurrogate(c)) continue;
            if (c is not ('\t' or '\n' or '\r') && (c < 0x20 || c > 0xFFFD || c is '\uFFFE' or '\uFFFF')) continue;
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Просит нейросеть написать файл, сохраняет ответ и открывает его. Прошлый файл не меняет.</summary>
    public Result Write(string name, string task, bool again, Func<IReadOnlyList<object>, string> ask, bool gate = false)
    {
        name ??= "";
        task ??= "";
        string? previous = null;
        if (again)
        {
            if (ReadLast(out string error) is not { } old) return new(error, false);
            if (name.Trim() == "") name = Path.GetFileName(old.Path);
            name = Regex.Replace(name, @" \(\d+\)(?=\.[^.]*$)", "");   // иначе выйдет «резюме (2) (2)»
            previous = old.Text;
        }
        var messages = new List<object>
        {
            Chat.Message("system", Role),
            Chat.Message("user", UserMessage(Memory.Hide(name), Memory.Hide(task), previous == null ? null : Memory.Hide(previous))),
        };
        if (gate && Brain.GateBytes(messages, null, Limit) > GateLimit) return new(TooLongChange, false);
        string answer;
        try { answer = ask(messages); }
        catch (UnfinishedException) { return new(TooLongAnswer, false); }
        if (string.IsNullOrWhiteSpace(answer)) return new("Нейросеть ничего не написала. Попроси ещё раз.", false);
        Result saved = Save(name, Unfence(answer));
        return saved.Ok && answer.Contains(Memory.Hidden) ? new(saved.Said + " Длинные номера и пароли нейросети не показываю: где стоит «" + Memory.Hidden + "», впиши сам.", true) : saved;
    }

    static string UserMessage(string name, string task, string? previous)
    {
        var sb = new StringBuilder();
        sb.Append("Имя файла: ").Append(name).Append('\n');
        sb.Append("Просьба: ").Append(task);
        if (previous != null) sb.Append("\n\nВот текст файла сейчас:\n").Append(previous);
        return sb.ToString();
    }

    (string Path, string Text)? ReadLast(out string error)
    {
        error = "";
        string path = _memory.LastFile ?? "";
        if (path == "" || !InsideFolder(path))
        {
            if (path != "") _memory.LastFile = "";
            error = "Прошлый файл не нашёл, менять нечего. Попроси написать новый.";
            return null;
        }
        if (_system.IsLink(Folder) || _system.IsLink(path))
        {
            _memory.LastFile = "";
            error = LinkMessage;
            return null;
        }
        if (!_system.Exists(path))
        {
            _memory.LastFile = "";
            error = "Прошлый файл не нашёл, менять нечего. Попроси написать новый.";
            return null;
        }
        try
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            long size = _system.Size(path);
            string text;
            if (ext == ".docx")
            {
                if (size > MaxBytes)
                {
                    error = "Прошлый файл слишком длинный, менять его не буду. Попроси написать новый.";
                    return null;
                }
                byte[] bytes = _system.Read(path, (int)Math.Min(size, MaxBytes));
                string? parsed = DocxText(bytes, out bool tooBig);
                if (tooBig)
                {
                    error = "Прошлый файл слишком длинный, менять его не буду. Попроси написать новый.";
                    return null;
                }
                text = parsed ?? DecodeText(bytes);
            }
            else
            {
                if (size > MaxAgainChars * 4L)
                {
                    error = "Прошлый файл слишком длинный, менять его не буду. Попроси написать новый.";
                    return null;
                }
                byte[] bytes = _system.Read(path, (int)Math.Min(size, MaxAgainChars * 4L));
                text = DecodeText(bytes);
            }
            if (text.Length > MaxAgainChars)
            {
                error = "Прошлый файл слишком длинный, менять его не буду. Попроси написать новый.";
                return null;
            }
            return (path, text);
        }
        catch (Exception e) when (Engine.Known(e) || e is FormatException || e is ArgumentException || e is NotSupportedException)
        {
            error = "Прошлый файл не смог прочитать. Попроси написать новый.";
            return null;
        }
    }

    bool InsideFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(_system.Documents)) return false;
        try
        {
            char[] ends = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
            string folder = Path.GetFullPath(Folder).TrimEnd(ends);
            string full = Path.GetFullPath(path);
            string? parent = Path.GetDirectoryName(full)?.TrimEnd(ends);
            StringComparison compare = Environment.OSVersion.Platform == PlatformID.Win32NT
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return parent != null && string.Equals(parent, folder, compare);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            return false;
        }
    }

    static string DecodeText(byte[] bytes)
    {
        int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return new UTF8Encoding(false).GetString(bytes, offset, bytes.Length - offset);
    }

    static string? DocxText(byte[] bytes, out bool tooBig)
    {
        tooBig = false;
        if (bytes.Length < 4 || bytes[0] != 'P' || bytes[1] != 'K') return null;
        try
        {
            using var stream = new MemoryStream(bytes);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            ZipArchiveEntry? entry = zip.GetEntry("word/document.xml");
            if (entry == null) return null;
            using Stream input = entry.Open();
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + read > 2 * 1024 * 1024)
                {
                    tooBig = true;
                    return null;
                }
                buffer.Write(chunk, 0, read);
            }
            buffer.Position = 0;
            XDocument doc = XDocument.Load(buffer);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            // Заголовки и пункты возвращаем знаками, иначе после правки документ потеряет вид.
            return string.Join("\n", doc.Descendants(w + "p").Select(p =>
            {
                string line = string.Concat(p.Descendants(w + "t").Select(t => t.Value));
                string style = p.Element(w + "pPr")?.Element(w + "pStyle")?.Attribute(w + "val")?.Value ?? "";
                return style == "Heading1" ? "# " + line : style == "Heading2" ? "## " + line
                    : line.StartsWith("• ", StringComparison.Ordinal) ? "- " + line.Substring(2) : line;
            }));
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or IOException or ArgumentException
            or InvalidOperationException or NullReferenceException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Сохраняет готовый текст под свободным именем и открывает файл.</summary>
    public Result Save(string name, string text)
    {
        text ??= "";
        if (string.IsNullOrWhiteSpace(_system.Documents)) return new("Не нашёл папку «Документы», файл не сохранил.", false);
        string clean = CleanName(name ?? "");
        string ext = Extension(clean);
        bool asText = false;
        if (!Allowed.Contains(ext.TrimStart('.')) || string.Equals(clean, "desktop.ini", StringComparison.OrdinalIgnoreCase))
        {
            clean = AppendText(clean);
            ext = ".txt";
            asText = true;
        }
        else if (ext == ".docx" && !_system.HasProgram("docx"))
        {
            clean = ReplaceExt(clean, ".txt");
            ext = ".txt";
            text = Plain(text);
        }
        else if (ext == ".csv" && !_system.HasProgram("csv"))
        {
            clean = ReplaceExt(clean, ".html");
            ext = ".html";
            text = Table(text, clean.Substring(0, clean.Length - ext.Length));
        }

        if (ext == ".csv") text = SafeCsv(text);
        byte[] bytes;
        try
        {
            if (ext == ".docx") bytes = MakeDocx(text);
            else bytes = EncodeText(text, ext is ".csv" or ".txt");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            return new("Не вышло собрать файл. Windows ответила: " + e.Message.Trim(), false);
        }
        if (bytes.Length > MaxBytes) return new(TooLongAnswer, false);

        string folder = Folder;
        string finalName = "", finalPath = "";
        if (_system.IsLink(folder)) return new(LinkMessage, false);
        try
        {
            _system.CreateFolder(folder);
            bool saved = false;
            for (int attempt = 0; attempt < 4 && !saved; attempt++)
            {
                finalName = FreeName(folder, clean);
                finalPath = Path.Combine(folder, finalName);
                if (_system.IsLink(finalPath)) return new(LinkMessage, false);
                string temp = Path.Combine(folder, ".tropo-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    _system.Write(temp, bytes);
                    try
                    {
                        _system.Move(temp, finalPath);
                        saved = true;
                    }
                    catch (IOException) when (_system.Exists(finalPath))
                    {
                        _system.Delete(temp);
                    }
                }
                catch
                {
                    _system.Delete(temp);
                    throw;
                }
            }
            if (!saved) return new("Не вышло подобрать свободное имя файла. Попробуй ещё раз.", false);
        }
        catch (Exception e) when (Engine.Known(e) || e is ArgumentException || e is NotSupportedException)
        {
            return new("Не вышло сохранить файл. Windows ответила: " + e.Message.Trim(), false);
        }

        _memory.LastFile = finalPath;
        bool opened = OpenFile(finalPath, ext);
        string said = "Готово: " + finalName + ", папка «Документы → Тропо».";
        if (!opened) said += " Открыть не вышло, файл лежит в папке «Документы → Тропо».";
        if (asText) said += " Сохранил как текст: такие файлы сам не запускаю.";
        else if (IsProgram(finalName)) said += " Сам программы не запускаю, посмотри и запусти, если всё нравится.";
        else said += " Проверь перед отправкой.";
        return new(said, true);
    }

    /// <summary>Разметка нужна только для .docx. В Блокноте её знаки были бы мусором.</summary>
    static string Plain(string text) => Regex.Replace(Regex.Replace(text, @"^#{1,2} ", "", RegexOptions.Multiline), @"\*\*(.+?)\*\*", "$1");

    /// <summary>Нет программы для таблиц: показываем её страницей, в Блокноте вышла бы каша из точек с запятой.</summary>
    static string Table(string csv, string title)
    {
        var html = new StringBuilder("<!DOCTYPE html>\n<html lang=\"ru\">\n<head>\n<meta charset=\"utf-8\">\n<title>").Append(WebUtility.HtmlEncode(title))
            .Append("</title>\n<style>body{font:16px sans-serif;margin:24px}table{border-collapse:collapse}th,td{border:1px solid #999;padding:6px 12px;text-align:left}"
                + "th{background:#e8f3ee}</style>\n</head>\n<body>\n<table>\n");
        string cell = "th";
        foreach (string[] row in Rows(csv))
        {
            html.Append("<tr>");
            foreach (string value in row) html.Append('<').Append(cell).Append('>').Append(WebUtility.HtmlEncode(value)).Append("</").Append(cell).Append('>');
            html.Append("</tr>\n");
            cell = "td";
        }
        return html.Append("</table>\n</body>\n</html>\n").ToString();
    }

    /// <summary>Ячейки по порядку: где текст, в кавычках ли он и чем кончилась. Кавычка посреди ячейки просто знак: «телевизор 43"».</summary>
    static IEnumerable<(int Start, int End, bool Quoted, char Then)> Cells(string csv, string ends)
    {
        int at = 0;
        while (at <= csv.Length)
        {
            int open = at;
            while (open < csv.Length && csv[open] == ' ') open++;
            int close = open < csv.Length && csv[open] == '"' ? Close(csv, open, ends) : -1;
            int end = close < 0 ? at : close + 1;
            while (end < csv.Length && csv[end] is not (';' or '\n' or '\r')) end++;
            char then = end < csv.Length ? csv[end] : '\0';
            yield return close < 0 ? (at, end, false, then) : (open + 1, close, true, then);
            at = end + 1;
        }
    }

    // Закрывает только та кавычка, за которой ячейка кончилась. Нет такой: открывающая тоже просто знак.
    static int Close(string csv, int open, string ends)
    {
        for (int i = open + 1; i < csv.Length; i++)
        {
            if (csv[i] != '"') continue;
            if (i + 1 < csv.Length && csv[i + 1] == '"') { i++; continue; }
            int next = i + 1;
            while (next < csv.Length && csv[next] == ' ') next++;
            return next == csv.Length || ends.IndexOf(csv[next]) >= 0 ? i : -1;
        }
        return -1;
    }

    /// <summary>Таблица для Excel: формула станет текстом, а незакрытая кавычка не съест соседние ячейки.</summary>
    static string SafeCsv(string csv)
    {
        var safe = new StringBuilder(csv.Length + 16);
        int at = 0;
        foreach ((int start, int end, bool quoted, _) in Cells(csv, ";,\r\n"))
        {
            safe.Append(csv, at, start - at);
            string cell = csv.Substring(start, end - start);
            if (Formula.IsMatch(csv, start)) cell = "'" + cell;
            else if (!quoted && cell.TrimStart(' ').StartsWith("\"", StringComparison.Ordinal)) cell = "\"" + cell.Replace("\"", "\"\"") + "\"";
            safe.Append(cell);
            at = end;
        }
        return safe.Append(csv, at, csv.Length - at).ToString();
    }

    // Отрицательное число, телефон с плюсом и прочерк не формула, их не портим.
    static readonly Regex Formula = new(@"\G(?:[=@\t]|[+-](?![\d ().,-]*(?:[;""\r\n]|\z)))", RegexOptions.CultureInvariant);

    static IEnumerable<string[]> Rows(string csv)
    {
        csv = csv.Replace("\r\n", "\n").Replace('\r', '\n');
        var row = new List<string>();
        foreach ((int start, int end, bool quoted, char then) in Cells(csv, ";\n"))
        {
            string value = csv.Substring(start, end - start);
            row.Add((quoted ? value.Replace("\"\"", "\"") : value).Trim());
            if (then == ';') continue;
            if (row.Any(v => v != "")) yield return row.ToArray();
            row.Clear();
        }
    }

    static byte[] EncodeText(string text, bool bom)
    {
        var encoding = new UTF8Encoding(bom);
        byte[] body = encoding.GetBytes(text);
        if (!bom) return body;
        byte[] mark = encoding.GetPreamble();
        var result = new byte[mark.Length + body.Length];
        Buffer.BlockCopy(mark, 0, result, 0, mark.Length);
        Buffer.BlockCopy(body, 0, result, mark.Length, body.Length);
        return result;
    }

    static string AppendText(string name)
    {
        const string ext = ".txt";
        if (name.Length + ext.Length <= 80) return name + ext;
        string stem = CutUnicode(name, 80 - ext.Length).TrimEnd(' ', '.');
        return (stem == "" ? "файл" : stem) + ext;
    }

    static string ReplaceExt(string name, string ext)
    {
        int dot = name.LastIndexOf('.');
        string stem = dot > 0 ? name.Substring(0, dot) : name;
        if (stem == "") stem = "файл";
        if (stem.Length + ext.Length > 80) stem = CutUnicode(stem, 80 - ext.Length).TrimEnd(' ', '.');
        if (stem == "") stem = "файл";
        return stem + ext;
    }

    string FreeName(string folder, string wanted)
    {
        if (!_system.Exists(Path.Combine(folder, wanted))) return wanted;
        string ext = Extension(wanted);
        string stem = ext == "" ? wanted : wanted.Substring(0, wanted.Length - ext.Length);
        for (int number = 2; ; number++)
        {
            string suffix = " (" + number + ")";
            int room = Math.Max(1, 80 - ext.Length - suffix.Length);
            string part = CutUnicode(stem, room).TrimEnd(' ', '.');
            if (part == "") part = "файл";
            string candidate = part + suffix + ext;
            if (!_system.Exists(Path.Combine(folder, candidate))) return candidate;
        }
    }

    bool OpenFile(string path, string ext)
    {
        WriterOpen how;
        if (ext is ".html" or ".htm") how = WriterOpen.Browser;
        else if (ext == ".docx") how = WriterOpen.Associated;
        else if (ext == ".csv") how = _system.HasProgram("csv") ? WriterOpen.Associated : WriterOpen.Notepad;
        else how = WriterOpen.Notepad;
        try { return _system.Open(path, how); }
        catch (Exception e) when (Engine.Known(e) || e is ArgumentException || e is NotSupportedException || e is PlatformNotSupportedException)
        {
            return false;
        }
    }
}
