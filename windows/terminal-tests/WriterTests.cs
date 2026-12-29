using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Xml.Linq;
using Tropo.Terminal;
using Tropo.Terminal.Malysh;

/// <summary>Файлы писателя только в памяти: настоящие «Документы» и запуск программ не трогаем.</summary>
sealed class FakeWriterSystem : IWriterSystem
{
    readonly StringComparer _compare = Environment.OSVersion.Platform == PlatformID.Win32NT ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    public readonly Dictionary<string, byte[]> Files;
    public readonly HashSet<string> Folders;
    public readonly HashSet<string> Links;
    public readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<(string Path, WriterOpen How)> Opened = new();
    public string Documents { get; }
    public bool OpenResult = true;

    public FakeWriterSystem(string documents)
    {
        Documents = documents;
        Files = new(_compare);
        Folders = new(_compare);
        Links = new(_compare);
    }

    string Full(string path) => Path.GetFullPath(path);
    public bool Exists(string path) => Files.ContainsKey(Full(path));
    public void CreateFolder(string path) => Folders.Add(Full(path));
    public void Write(string path, byte[] data) => Files[Full(path)] = data.ToArray();
    public void Move(string from, string to)
    {
        string a = Full(from), b = Full(to);
        if (!Files.TryGetValue(a, out byte[]? data)) throw new FileNotFoundException(a);
        if (Files.ContainsKey(b)) throw new IOException("already exists");
        Files[b] = data;
        Files.Remove(a);
    }
    public void Delete(string path) => Files.Remove(Full(path));
    public byte[] Read(string path, int maxBytes)
    {
        byte[] data = Files[Full(path)];
        return data.Take(Math.Min(maxBytes, data.Length)).ToArray();
    }
    public long Size(string path) => Files[Full(path)].Length;
    public bool HasProgram(string extension) => Programs.Contains(extension.TrimStart('.').ToLowerInvariant());
    public bool IsLink(string path) => Links.Contains(Full(path));
    public bool Open(string path, WriterOpen how)
    {
        Opened.Add((Full(path), how));
        return OpenResult;
    }

    public string Folder => Path.Combine(Documents, "Тропо");
    public byte[]? Bytes(string name) => Files.TryGetValue(Full(Path.Combine(Folder, name)), out byte[]? data) ? data : null;
    public string? Text(string name)
    {
        byte[]? data = Bytes(name);
        return data == null ? null : Encoding.UTF8.GetString(data).TrimStart('\uFEFF');
    }
}

sealed class WriterScreen : IScreen
{
    public readonly List<string> Said = new(), BusyCalls = new();
    public string All => string.Join("\n", Said);
    public void Say(string text, Tone tone = Tone.Plain) => Said.Add(text);
    public void Busy(string text) => BusyCalls.Add(text);
    public bool Agree(string question) => true;
    public string? Line(string prompt) => null;
    public string Secret(string prompt) => "";
}

static class WriterTests
{
    static readonly JavaScriptSerializer Json = new() { MaxJsonLength = int.MaxValue };

    static void Same<T>(T want, T got)
    {
        if (!Equals(want, got)) throw new Exception($"ждали «{want}», вышло «{got}»");
    }

    static void Has(string part, string text)
    {
        if (!text.Contains(part)) throw new Exception($"нет «{part}» в «{text}»");
    }

    static bool HasTool(object[] tools, string name) =>
        tools.Any(tool => tool is Dictionary<string, object> map && map["function"] is Dictionary<string, object> function
            && Equals(function["name"], name));

    static string Content(string text) =>
        "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":" + Json.Serialize(text) + "}}]}";

    static string ToolCall(string name, string arguments) =>
        "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"\",\"tool_calls\":[{\"id\":\"c1\",\"type\":\"function\",\"function\":{\"name\":"
        + Json.Serialize(name) + ",\"arguments\":" + Json.Serialize(arguments) + "}}]}}]}";

    public static void Run(Action<string, Action> check, string folder)
    {
        int count = 0;
        (FakeWriterSystem System, Writer Writer, Memory Memory) Make()
        {
            int n = ++count;
            var system = new FakeWriterSystem(Path.Combine(folder, "Писатель-Документы-" + n));
            var memory = new Memory(Path.Combine(folder, "writer-memory-" + n + ".json"));
            return (system, new Writer(system, memory), memory);
        }

        check("писатель: имя чистится от путей, запретов и длинных хвостов", () =>
        {
            Same("x", Writer.CleanName(@"..\..\x"));
            Same("x.bat", Writer.CleanName(@"C:\Windows\x.bat"));
            string reserved = Writer.CleanName("CON");
            if (reserved.Split('.')[0].Equals("CON", StringComparison.OrdinalIgnoreCase)) throw new Exception("зарезервированное имя осталось");
            string colon = Writer.CleanName("a:b");
            if (colon.Contains(':')) throw new Exception("двоеточие осталось");
            Same("имя", Writer.CleanName("имя. "));
            Same("файл", Writer.CleanName("..."));
            string longName = Writer.CleanName(new string('а', 120) + ".txt");
            if (longName.Length > 80 || !longName.EndsWith(".txt", StringComparison.Ordinal)) throw new Exception("длинное имя: " + longName);
            string emoji = Writer.CleanName(string.Concat(Enumerable.Repeat("😀", 60)));
            if (emoji.Length > 80) throw new Exception("эмодзи длиннее 80");
            for (int i = 0; i < emoji.Length; i++)
            {
                if (char.IsHighSurrogate(emoji[i]))
                {
                    if (i + 1 >= emoji.Length || !char.IsLowSurrogate(emoji[++i])) throw new Exception("эмодзи разрезан");
                }
                else if (char.IsLowSurrogate(emoji[i])) throw new Exception("одинокий суррогат");
            }
            Same("отчётxcod.js", Writer.CleanName("отчёт\u202Excod.js"));
            Same("имя", Writer.CleanName("им\u200Bя\u0085"));
            foreach (string bad in new[] { "CON .a.txt", "CONIN$", "COM¹", "COM².txt", "LPT³" })
                if (Permit.Device.IsMatch(Writer.CleanName(bad))) throw new Exception("зарезервированное имя осталось: " + bad);
        });

        check("писатель: старое не затирает, вторая версия получает номер", () =>
        {
            var (system, writer, memory) = Make();
            Result first = writer.Save("резюме.txt", "первый");
            Result second = writer.Save("резюме.txt", "второй");
            Same(true, first.Ok);
            Same(true, second.Ok);
            Same("первый", system.Text("резюме.txt"));
            Same("второй", system.Text("резюме (2).txt"));
            Has("резюме (2).txt", second.Said);
            Same(true, system.Folders.Contains(Path.GetFullPath(system.Folder)));
            Same(Path.Combine(system.Folder, "резюме (2).txt"), memory.LastFile);
        });

        check("писатель: again читает прошлый файл, прячет пароли и пишет новую версию", () =>
        {
            var (system, writer, memory) = Make();
            Result first = writer.Write("заметка.txt", "напиши заметку", false, _ => "пароль: qwerty123\nпервая строка");
            Same(true, first.Ok);
            string sent = "";
            Result second = writer.Write("заметка.txt", "продолжи", true, messages =>
            {
                sent = (string)((Dictionary<string, object>)messages[1])["content"];
                return "вторая версия";
            });
            Same(true, second.Ok);
            Has("заметка.txt", sent);
            Has("продолжи", sent);
            Has("первая строка", sent);
            if (sent.Contains("qwerty123")) throw new Exception("пароль ушёл нейросети");
            Has(Memory.Hidden, sent);
            Has("первая строка", system.Text("заметка.txt") ?? "");
            Same("вторая версия", system.Text("заметка (2).txt"));
            Same(Path.Combine(system.Folder, "заметка (2).txt"), memory.LastFile);
        });

        check("писатель: правка документа видит заголовки и пункты, номер в имени не множится", () =>
        {
            var (system, writer, memory) = Make();
            system.Programs.Add("docx");
            writer.Write("Резюме.docx", "напиши резюме", false, _ => "# Анна\n## Опыт\n- касса\nпросто строка");
            foreach (string want in new[] { "Резюме (2).docx", "Резюме (3).docx" })
            {
                string sent = "";
                writer.Write(Path.GetFileName(memory.LastFile), "добавь английский", true, m =>
                {
                    sent = (string)((Dictionary<string, object>)m[1])["content"];
                    return "# Анна\n## Опыт\n- касса\nпросто строка";
                });
                Has("# Анна\n## Опыт\n- касса\nпросто строка", sent);
                Same(Path.Combine(system.Folder, want), memory.LastFile);
            }
        });

        check("писатель: «добавь…» правит прошлый файл, даже если нейросеть забыла это сказать", () =>
        {
            var (system, writer, memory) = Make();
            using var server = new FakeService(new[]
            {
                ToolCall("write_file", "{\"name\":\"план.txt\",\"task\":\"план на день\"}"), Content("первая строка"),
                ToolCall("write_file", "{\"name\":\"план.txt\",\"task\":\"добавить обед\"}"), Content("первая строка\nобед"),
                ToolCall("write_file", "{\"name\":\"письмо.txt\",\"task\":\"письмо маме\"}"), Content("мама, привет"),
            });
            var mind = new Brain("");
            mind.Use(server.Address, "проба", "");
            var chat = new Chat(new WriterScreen(), mind, memory, new FakeReach(), _ => { }, _ => new("Сделал."), () => "", null, null, writer);
            string User(int n) => (string)((Dictionary<string, object>)((object[])((Dictionary<string, object>)Json.DeserializeObject(server.Asked[n]))["messages"])[1])["content"];
            chat.Hear("напиши план на день");
            chat.Hear("а ещё добавь туда обед");
            chat.Hear("напиши письмо маме");
            if (User(1).Contains("Вот текст файла")) throw new Exception("новому файлу дали старый текст");
            Has("Вот текст файла сейчас:\nпервая строка", User(3));
            Same("первая строка", system.Text("план.txt"));
            Same("первая строка\nобед", system.Text("план (2).txt"));
            if (User(5).Contains("Вот текст файла")) throw new Exception("новое письмо приняли за правку");
        });

        check("писатель: опасное расширение сохраняется как текст", () =>
        {
            var (system, writer, _) = Make();
            Result result = writer.Save("virus.bat", "echo hi");
            Same(true, result.Ok);
            if (!system.Exists(Path.Combine(system.Folder, "virus.bat.txt"))) throw new Exception("нет virus.bat.txt");
            Same("echo hi", system.Text("virus.bat.txt"));
            Has("Сохранил как текст: такие файлы сам не запускаю.", result.Said);
            byte[] bytes = system.Bytes("virus.bat.txt") ?? new byte[0];
            if (bytes.Length < 3 || bytes[0] != 0xEF || bytes[1] != 0xBB || bytes[2] != 0xBF) throw new Exception("нет BOM у txt");
            if (system.Exists(Path.Combine(system.Folder, "calc.py"))) throw new Exception("calc.py уже был");
            writer.Save("calc.py", "print(1)");
            Same(true, system.Exists(Path.Combine(system.Folder, "calc.py")));
            Result js = writer.Save("помощник.js", "alert(1)");
            Same(true, system.Exists(Path.Combine(system.Folder, "помощник.js.txt")));
            if (system.Exists(Path.Combine(system.Folder, "помощник.js"))) throw new Exception("js сохранён как есть");
            Has("Сохранил как текст", js.Said);
            writer.Save("logo.svg", "<svg/>");
            Same(true, system.Exists(Path.Combine(system.Folder, "logo.svg")));
            Result ini = writer.Save("desktop.ini", "[.ShellClassInfo]");
            Same(true, system.Exists(Path.Combine(system.Folder, "desktop.ini.txt")));
            if (system.Exists(Path.Combine(system.Folder, "desktop.ini"))) throw new Exception("desktop.ini сохранён как есть");
            Has("Сохранил как текст", ini.Said);
        });

        check("писатель: кодировка csv и txt с BOM, остальные без BOM", () =>
        {
            var (system, writer, _) = Make();
            system.Programs.Add("csv");
            writer.Save("a.txt", "привет");
            writer.Save("b.csv", "a;b");
            writer.Save("c.md", "# привет");
            byte[] txt = system.Bytes("a.txt") ?? new byte[0], csv = system.Bytes("b.csv") ?? new byte[0], md = system.Bytes("c.md") ?? new byte[0];
            if (txt.Length < 3 || txt[0] != 0xEF || txt[1] != 0xBB || txt[2] != 0xBF) throw new Exception("нет BOM у txt");
            if (csv.Length < 3 || csv[0] != 0xEF || csv[1] != 0xBB || csv[2] != 0xBF) throw new Exception("нет BOM у csv");
            if (md.Length >= 3 && md[0] == 0xEF && md[1] == 0xBB && md[2] == 0xBF) throw new Exception("лишний BOM у md");
        });

        check("писатель: код снимает одну ограду ```", () =>
        {
            Same("print(1)", Writer.Unfence("```python\nprint(1)\n```"));
            Same("строка", Writer.Unfence("```\nстрока\n```"));
            var (system, writer, _) = Make();
            Result result = writer.Write("a.txt", "напиши", false, _ => "```\nвнутри\n```");
            Same(true, result.Ok);
            Same("внутри", system.Text("a.txt"));
        });

        check("писатель: оборванный ответ ничего не сохраняет", () =>
        {
            var (system, writer, memory) = Make();
            Result result = writer.Write("резюме.txt", "напиши резюме", false, _ => throw new UnfinishedException());
            Same(false, result.Ok);
            Same(Writer.TooLongAnswer, result.Said);
            Same(0, system.Files.Count);
            Same("", memory.LastFile);
        });

        check("писатель: docx это zip, XML разбирается и русский текст экранирован", () =>
        {
            var (system, writer, _) = Make();
            system.Programs.Add("docx");
            string source = "# Резюме\n## Опыт\n- работал в **ООО «Ромашка»**\nСтрока <тег> & ещё\u0001";
            Result result = writer.Write("резюме.docx", "составь резюме", false, _ => source);
            Same(true, result.Ok);
            byte[]? bytes = system.Bytes("резюме.docx");
            if (bytes == null) throw new Exception("docx не сохранён");
            using var stream = new MemoryStream(bytes);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            string[] names = zip.Entries.Select(e => e.FullName).ToArray();
            foreach (string required in new[] { "[Content_Types].xml", "_rels/.rels", "word/document.xml", "word/styles.xml" })
                if (!names.Contains(required)) throw new Exception("в docx нет " + required);
            string Read(string name)
            {
                using Stream entry = zip.GetEntry(name)!.Open();
                using var reader = new StreamReader(entry, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            foreach (string name in names) XDocument.Parse(Read(name));
            string document = Read("word/document.xml");
            Has("Резюме", document);
            Has("ООО «Ромашка»", document);
            Has("&lt;тег&gt;", document);
            Has("&amp;", document);
            if (document.Contains('\u0001')) throw new Exception("незаконный символ XML остался");
            Has("Heading1", document);
            Has("<w:b/>", document);
            Has("• ", document);
            Same(WriterOpen.Associated, system.Opened.Single().How);
        });

        check("писатель: без программы для docx сохраняет текст в txt, без знаков разметки", () =>
        {
            var (system, writer, _) = Make();
            string source = "# Заголовок\nОбычный **важный** текст";
            Result result = writer.Write("письмо.docx", "напиши письмо", false, _ => source);
            Same(true, result.Ok);
            Same("Заголовок\nОбычный важный текст", system.Text("письмо.txt"));
            if (system.Exists(Path.Combine(system.Folder, "письмо.docx"))) throw new Exception("docx остался без программы");
            Has("Готово: письмо.txt", result.Said);
            byte[] bytes = system.Bytes("письмо.txt") ?? new byte[0];
            if (bytes.Length < 3 || bytes[0] != 0xEF || bytes[1] != 0xBB || bytes[2] != 0xBF) throw new Exception("нет BOM у txt");
            Same(WriterOpen.Notepad, system.Opened.Single().How);
        });

        check("писатель: код идёт в Блокнот, страница в браузер, csv как связан", () =>
        {
            var (system, writer, _) = Make();
            system.Programs.Add("py");
            system.Programs.Add("csv");
            writer.Save("page.html", "<html></html>");
            Same(WriterOpen.Browser, system.Opened.Last().How);
            writer.Save("data.csv", "a,b\n1,2");
            Same(WriterOpen.Associated, system.Opened.Last().How);
            Result code = writer.Save("calc.py", "print(1)");
            Same(WriterOpen.Notepad, system.Opened.Last().How);
            Has("Сам программы не запускаю, посмотри и запусти, если всё нравится.", code.Said);

            var (plainSystem, plainWriter, _) = Make();
            plainWriter.Save("траты.csv", "Статья;Сумма\r\n\"Чай; <кофе>\";\"5 \"\"штук\"\"\"\n\nХлеб;2");
            Same(WriterOpen.Browser, plainSystem.Opened.Last().How);
            Same(false, plainSystem.Exists(Path.Combine(plainSystem.Folder, "траты.csv")));
            string page = plainSystem.Text("траты.html") ?? "";
            Has("<title>траты</title>", page);
            Has("<tr><th>Статья</th><th>Сумма</th></tr>", page);
            Has("<tr><td>Чай; &lt;кофе&gt;</td><td>5 &quot;штук&quot;</td></tr>\n<tr><td>Хлеб</td><td>2</td></tr>", page);

            var (failSystem, failWriter, _) = Make();
            failSystem.OpenResult = false;
            Result failed = failWriter.Save("заметка.txt", "текст");
            Same(true, failed.Ok);
            Same(true, failSystem.Exists(Path.Combine(failSystem.Folder, "заметка.txt")));
            Has("Документы → Тропо", failed.Said);
            Has("Открыть не вышло", failed.Said);
        });

        check("писатель: последний файл в памяти, старые файлы читаются, чужой путь не читается", () =>
        {
            string memoryFile = Path.Combine(folder, "writer-old-memory.json");
            File.WriteAllText(memoryFile, "{\"turns\":[[\"привет\",\"здравствуй\"]],\"notes\":[\"Меня зовут Аня\"]}");
            var old = new Memory(memoryFile);
            Same(1, old.About.Count);
            Same(2, old.Recall().Count);
            Same("", old.LastFile);

            string outside = Path.Combine(folder, "outside-writer.txt");
            File.WriteAllText(outside, "СЕКРЕТНЫЙ ТЕКСТ СНАРУЖИ");
            File.WriteAllText(memoryFile, Json.Serialize(new Dictionary<string, object>
            {
                ["turns"] = new object[0], ["notes"] = new string[0], ["lastFile"] = outside,
            }));
            var memory = new Memory(memoryFile);
            Same(outside, memory.LastFile);
            var system = new FakeWriterSystem(Path.Combine(folder, "Писатель-Чужой-путь"));
            var writer = new Writer(system, memory);
            bool asked = false;
            Result result = writer.Write("новый.txt", "продолжи", true, _ => { asked = true; return "не должно"; });
            Same(false, result.Ok);
            Same(false, asked);
            Same(0, system.Files.Count);
            Same("", memory.LastFile);
            Same(0, new Memory(memoryFile).LastFile.Length);
        });

        check("писатель: дюймы и незакрытая кавычка не склеивают ячейки", () =>
        {
            var (plain, writer, _) = Make();
            writer.Save("цены.csv", "Товар;Цена\nТелевизор Samsung 43\";30000\nТелевизор LG 55\";52000\n1;Монитор 24\";12000\n\"Кабель;500\n\"ООО \"\"Луч\"\"; склад\" ;7");
            string page = plain.Text("цены.html") ?? "";
            Has("<tr><td>Телевизор Samsung 43&quot;</td><td>30000</td></tr>\n<tr><td>Телевизор LG 55&quot;</td><td>52000</td></tr>\n"
                + "<tr><td>1</td><td>Монитор 24&quot;</td><td>12000</td></tr>\n<tr><td>&quot;Кабель</td><td>500</td></tr>\n"
                + "<tr><td>ООО &quot;Луч&quot;; склад</td><td>7</td></tr>", page);

            var (last, lastWriter, _) = Make();
            lastWriter.Save("цены.csv", "Товар;Цена\n1;Телевизор 43\";30000");
            Has("<tr><td>1</td><td>Телевизор 43&quot;</td><td>30000</td></tr>", last.Text("цены.html") ?? "");

            var (system, csvWriter, _) = Make();
            system.Programs.Add("csv");
            csvWriter.Save("цены.csv", "Телевизор 43\";30000\r\n\"Кабель;500\r\n\"Чай; чёрный\";=1+1\r\n\r\n\"a, b\",2");
            Has("Телевизор 43\";30000\r\n\"\"\"Кабель\";500\r\n\"Чай; чёрный\";'=1+1\r\n\r\n\"a, b\",2", system.Text("цены.csv") ?? "");
        });

        check("писатель: о спрятанных номерах говорит сразу, дата в имени остаётся", () =>
        {
            var (system, writer, _) = Make();
            string sent = "";
            Result hidden = writer.Write("Реквизиты.txt", "напиши реквизиты, ОГРН 1027700132195", false, m =>
            {
                sent = (string)((Dictionary<string, object>)m[1])["content"];
                return "ОГРН " + Memory.Hidden;
            });
            if (sent.Contains("1027700132195")) throw new Exception("номер ушёл");
            Has("впиши сам", hidden.Said);
            if (writer.Write("а.txt", "напиши", false, _ => "текст").Said.Contains("впиши сам")) throw new Exception("лишнее предупреждение");
            Same("Отчёт за 12-2026.docx", Writer.CleanName("Отчёт за 12/2026.docx"));
            Same("b.txt", Writer.CleanName("../a/b.txt"));
        });

        check("писатель: формулы csv обезврежены только в настоящем csv", () =>
        {
            var (system, writer, _) = Make();
            system.Programs.Add("csv");
            writer.Save("a.csv", "=1+1;+2;@cmd;\tfoo;-1;-12;\"=SUM(A1)\";-5\n+7 (900) 123-45-67;-;\"-3,5\";-1+2+cmd;+A1;\"-\"");
            Has("'=1+1;+2;'@cmd;'\tfoo;-1;-12;\"'=SUM(A1)\";-5\n+7 (900) 123-45-67;-;\"-3,5\";'-1+2+cmd;'+A1;\"-\"", system.Text("a.csv") ?? "");
            var (plain, plainWriter, _) = Make();
            plainWriter.Save("b.csv", "=1+1;@cmd");
            string page = plain.Text("b.html") ?? "";
            Has("<th>=1+1</th>", page);
            if (page.Contains("'=1+1")) throw new Exception("апостроф попал в html");
        });

        check("писатель: пустые Документы, вложенная папка и ссылки не пишутся и не читаются", () =>
        {
            var empty = new FakeWriterSystem("");
            var emptyMemory = new Memory(Path.Combine(folder, "writer-empty.json"));
            var emptyWriter = new Writer(empty, emptyMemory);
            Result none = emptyWriter.Save("a.txt", "x");
            Same(false, none.Ok);
            Has("Документы", none.Said);
            Same(0, empty.Files.Count);
            Same(0, empty.Opened.Count);

            var (system, writer, memory) = Make();
            string nested = Path.Combine(system.Folder, "sub", "old.txt");
            system.Write(nested, Encoding.UTF8.GetBytes("секрет"));
            memory.LastFile = nested;
            bool asked = false;
            Result deep = writer.Write("new.txt", "продолжи", true, _ => { asked = true; return "x"; });
            Same(false, deep.Ok);
            Same(false, asked);
            Same("", memory.LastFile);

            var (linked, linkWriter, _) = Make();
            linked.Links.Add(Path.GetFullPath(linked.Folder));
            Result deniedSave = linkWriter.Save("a.txt", "x");
            Same(false, deniedSave.Ok);
            Has("ведёт в другое место", deniedSave.Said);
            Same(0, linked.Files.Count);

            var (fileLinked, fileWriter, fileMemory) = Make();
            Same(true, fileWriter.Save("old.txt", "секрет").Ok);
            string oldPath = fileMemory.LastFile;
            fileLinked.Links.Add(Path.GetFullPath(oldPath));
            asked = false;
            Result deniedRead = fileWriter.Write("old.txt", "продолжи", true, _ => { asked = true; return "x"; });
            Same(false, deniedRead.Ok);
            Same(false, asked);
            Has("ведёт в другое место", deniedRead.Said);
            Same("", fileMemory.LastFile);
        });

        check("писатель: большой docx не распаковывается без предела", () =>
        {
            using var archive = new MemoryStream();
            using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, true))
            {
                ZipArchiveEntry entry = zip.CreateEntry("word/document.xml", CompressionLevel.Optimal);
                using Stream output = entry.Open();
                string head = "<?xml version=\"1.0\"?>"
                    + "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>";
                byte[] xml = Encoding.UTF8.GetBytes(head + new string('а', 2 * 1024 * 1024 + 100) + "</w:t></w:r></w:p></w:body></w:document>");
                output.Write(xml, 0, xml.Length);
            }
            byte[] bytes = archive.ToArray();
            if (bytes.Length > 200 * 1024) throw new Exception("архив не сжался");
            var (system, writer, memory) = Make();
            string path = Path.Combine(system.Folder, "big.docx");
            system.Write(path, bytes);
            memory.LastFile = path;
            bool asked = false;
            Result result = writer.Write("big.docx", "продолжи", true, _ => { asked = true; return "x"; });
            Same(false, result.Ok);
            Same(false, asked);
            Has("слишком длинный", result.Said);
        });

        check("писатель: имя прячется, через шлюз слишком длинный запрос не уходит", () =>
        {
            var (system, writer, _) = Make();
            string sent = "";
            writer.Write("пароль: qwerty123.txt", "напиши", false, messages =>
            {
                sent = (string)((Dictionary<string, object>)messages[1])["content"];
                return "ответ";
            });
            if (sent.Contains("qwerty123")) throw new Exception("секрет в имени ушёл");
            Has(Memory.Hidden, sent);

            var (gateSystem, gateWriter, _) = Make();
            bool asked = false;
            Result result = gateWriter.Write("a.txt", new string('я', 30000), false, _ => { asked = true; return "ответ"; }, gate: true);
            Same(false, result.Ok);
            Same(false, asked);
            Has("слишком длинный", result.Said);
            Same(0, gateSystem.Files.Count);
        });

        check("писатель: процент в пути экранируется для file", () =>
        {
            Uri uri = WriterSystem.FileUri(Path.Combine(folder, "скидка 50%20.html"));
            Has("50%2520.html", uri.AbsoluteUri);
        });

        check("писатель: again false не читает прошлый файл", () =>
        {
            var (system, writer, memory) = Make();
            using var server = new FakeService(new[]
            {
                ToolCall("write_file", "{\"name\":\"план.txt\",\"task\":\"план на день\"}"), Content("первая строка"),
                ToolCall("write_file", "{\"name\":\"план.txt\",\"task\":\"добавь обед\",\"again\":false}"), Content("вторая строка"),
            });
            var mind = new Brain("");
            mind.Use(server.Address, "проба", "");
            var chat = new Chat(new WriterScreen(), mind, memory, new FakeReach(), _ => { }, _ => new("Сделал."), () => "", null, null, writer);
            string User(int n) => (string)((Dictionary<string, object>)((object[])((Dictionary<string, object>)Json.DeserializeObject(server.Asked[n]))["messages"])[1])["content"];
            chat.Hear("напиши план");
            chat.Hear("добавь обед");
            if (User(3).Contains("Вот текст файла")) throw new Exception("again false всё равно прочитал старый файл");
            Same("первая строка", system.Text("план.txt"));
            Same("вторая строка", system.Text("план (2).txt"));
        });

        check("писатель: роль, инструмент и согласие говорят о файлах", () =>
        {
            Has("write_file", Chat.Role);
            Has("write_file", Chat.Pick);
            if (!HasTool(Chat.Tools, "write_file") || !HasTool(Chat.Tools, "use_computer")) throw new Exception("нет файла или мыши");
            Has("файл, который пишу по твоей просьбе", Gate.TalkQuestion);
            Has("Ты пишешь один файл", Writer.Role);
            Has("Ответь только содержимым файла, без пояснений и без обрамления", Writer.Role);
            Has("здесь будет текст", Writer.Role);
            Has("[телефон]", Writer.Role);
            Has(".docx", Writer.Role);
            Has("Формул не пиши, считай сам.", Writer.Role);
        });

        check("писатель: второй запрос без инструментов, свой ключ без предела", () =>
        {
            Same(700, (int)Brain.GateRequest(new object[] { Chat.Message("user", "x") }, null)["max_tokens"]!);
            Same(3500, (int)Brain.GateRequest(new object[] { Chat.Message("user", "x") }, null, Writer.Limit)["max_tokens"]!);
            var (system, writer, memory) = Make();
            using var server = new FakeService(new[]
            {
                ToolCall("write_file", "{\"name\":\"тест.txt\",\"task\":\"напиши тест\"}"),
                Content("```\nготово\n```"),
            });
            var screen = new WriterScreen();
            var mind = new Brain("");
            mind.Use(server.Address, "проба", "");
            var chat = new Chat(screen, mind, memory, new FakeReach(), _ => { }, _ => new("Сделал."), () => "", null, null, writer);
            Same(true, chat.Hear("напиши тест"));
            Same(2, server.Asked.Count);
            var second = (Dictionary<string, object>)Json.DeserializeObject(server.Asked[1]);
            if (second.ContainsKey("max_tokens")) throw new Exception("свой ключ получил предел");
            if (second.ContainsKey("tools")) throw new Exception("во втором запросе есть инструменты");
            var messages = (object[])second["messages"];
            Same(Writer.Role, (string)((Dictionary<string, object>)messages[0])["content"]);
            string user = (string)((Dictionary<string, object>)messages[1])["content"];
            Has("тест.txt", user);
            Has("напиши тест", user);
            if (!screen.BusyCalls.Contains("Пишу файл")) throw new Exception("не сказал «Пишу файл»");
            Same("готово", system.Text("тест.txt"));
        });

        check("писатель: обрезанный ответ через разговор файл не сохраняет", () =>
        {
            var (system, writer, memory) = Make();
            using var server = new FakeService(new[]
            {
                ToolCall("write_file", "{\"name\":\"длинный.txt\",\"task\":\"напиши\"}"),
                "{\"choices\":[{\"finish_reason\":\"length\",\"message\":{\"role\":\"assistant\",\"content\":\"начало\"}}]}",
            });
            var screen = new WriterScreen();
            var mind = new Brain("");
            mind.Use(server.Address, "проба", "");
            var chat = new Chat(screen, mind, memory, new FakeReach(), _ => { }, _ => new("Сделал."), () => "", null, null, writer);
            Same(false, chat.Hear("напиши файл"));
            Has(Writer.TooLongAnswer, screen.All);
            Same(0, system.Files.Count);
        });

        check("писатель: «написал», «сохранил», «создал» без инструмента это ложь", () =>
        {
            foreach (string word in new[] { "написал", "сохранил", "создал" })
            {
                using var server = new FakeService(new[]
                {
                    Content("Я " + word + " файл."),
                    Content("нет"),
                });
                var screen = new WriterScreen();
                var mind = new Brain("");
                mind.Use(server.Address, "проба", "");
                var memory = new Memory(Path.Combine(folder, "writer-claim-" + word + ".json"));
                var chat = new Chat(screen, mind, memory, new FakeReach(), _ => { }, _ => new("Сделал."), () => "");
                Same(false, chat.Hear("сделай файл"));
                Has("ничего не сделал", screen.All);
            }
        });
    }
}
