using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Tropo.Terminal;
using Tropo.Terminal.Malysh;

/// <summary>Шлюз понарошку. Подпись, номер, время и задачу сверяет по-настоящему, как настоящий.</summary>
sealed class FakeGate
{
    public readonly List<string> Did = new();
    public readonly Dictionary<string, long> Known = new();
    public readonly Queue<GateAnswer> Next = new();
    public readonly List<string> Bodies = new();
    public Dictionary<string, object> Reply = new() { ["dejstvie"] = "sound", ["nazvanie"] = "" };
    public string Talk = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"Привет!\"}}]}";
    public DateTimeOffset Now = DateTimeOffset.UtcNow, Mine = DateTimeOffset.UtcNow;
    public string Phrase = "", Name = "";
    public int Bits = 8;
    readonly HashSet<string> _solved = new();

    static string Json(object data) => new JavaScriptSerializer().Serialize(data);
    public static GateAnswer Error(int code, string word, int wait = 0, Dictionary<string, object>? more = null)
    {
        var error = new Dictionary<string, object> { ["message"] = "слова шлюза", ["code"] = word };
        foreach (var pair in more ?? new()) error[pair.Key] = pair.Value;
        return new GateAnswer { Code = code, Body = Json(new Dictionary<string, object> { ["error"] = error }), Wait = wait };
    }

    public Gate Open(string file) => new(file, send: Take, now: () => Now = Now.AddSeconds(1));
    /// <summary>Человек уже разрешил.</summary>
    public Gate Ready(string file)
    {
        Gate gate = Open(file);
        if (gate.Agreed == null) gate.Allow(true);
        return gate;
    }

    GateAnswer Take(string method, string path, IDictionary<string, string> h, byte[] body)
    {
        Did.Add(path + "#" + h["X-Tropo-Schet"]);
        Bodies.Add(Encoding.UTF8.GetString(body));
        if (Next.Count > 0)
        {
            GateAnswer next = Next.Dequeue();
            if (next.Code != 0 && next.Date == null) next.Date = Mine;
            return next;
        }
        if (Gate.Hex(Gate.Sha(body)) != h["X-Tropo-Telo"]) return Error(401, "telo");
        var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body));
        string komp = h["X-Tropo-Komp"];
        if (path == "/v1/gost")
        {
            string pem = (string)data["pem"];
            byte[] der = Convert.FromBase64String(string.Concat(pem.Split('\n').Where(l => !l.StartsWith("-"))));
            if (pem.Split('\n').Any(l => l.Length > 64) || Gate.Hex(Gate.Sha(der)) != komp) return Error(400, "pem");
            Check(der, method, path, h);
            Name = (string)data["imya"];
            if (!data.TryGetValue("rabota", out object work)) return Error(428, "zadacha", more: new() { ["bit"] = Bits });
            byte[] hash = Gate.Sha(Encoding.UTF8.GetBytes($"{komp}:{h["X-Tropo-Vremya"]}:{work}"));
            if (hash[0] != 0 || !_solved.Add(komp + h["X-Tropo-Vremya"])) return Error(428, "zadacha", more: new() { ["bit"] = Bits });
            Known[komp] = 0;
            _keys[komp] = der;
            return new GateAnswer { Code = 200, Body = "{\"sostoyanie\":\"гость\"}" };
        }
        if (!Known.TryGetValue(komp, out long last)) return Error(401, "asleep");
        Check(_keys[komp], method, path, h);
        long count = long.Parse(h["X-Tropo-Schet"]);
        if (count <= last) return Error(409, "schet", more: new() { ["schet"] = last });
        Known[komp] = count;
        if (path == "/v1/chat/completions") return new GateAnswer { Code = 200, Body = Talk };
        Phrase = (string)data["fraza"];
        return new GateAnswer { Code = 200, Body = Json(Reply) };
    }

    readonly Dictionary<string, byte[]> _keys = new();

    static void Check(byte[] der, string method, string path, IDictionary<string, string> h)
    {
        byte[] blob = new byte[] { 0x45, 0x43, 0x53, 0x31, 32, 0, 0, 0 }.Concat(der.Skip(der.Length - 64)).ToArray();   // «ECS1»
        using CngKey key = CngKey.Import(blob, CngKeyBlobFormat.EccPublicBlob);
        using var ec = new ECDsaCng(key) { HashAlgorithm = CngAlgorithm.Sha256 };
        byte[] sign = Convert.FromBase64String(h["X-Tropo-Podpis"]);
        // Обратно из DER: два числа, каждое дополняем нулями до 32 байт.
        byte[] Part(int at) => Enumerable.Repeat((byte)0, 32).Concat(sign.Skip(at + 2).Take(sign[at + 1])).Reverse().Take(32).Reverse().ToArray();
        byte[] raw = Part(2).Concat(Part(4 + sign[3])).ToArray();
        string text = Gate.Lines(method, path, h["X-Tropo-Komp"], long.Parse(h["X-Tropo-Vremya"]), long.Parse(h["X-Tropo-Schet"]), h["X-Tropo-Telo"]);
        if (!ec.VerifyData(Encoding.UTF8.GetBytes(text), raw)) throw new Exception("подпись не сошлась");
    }
}

static class GateTests
{
    static void Same<T>(T want, T got) { if (!Equals(want, got)) throw new Exception($"ждали «{want}», вышло «{got}»"); }
    static void Has(string part, string text) { if (!text.Contains(part)) throw new Exception($"нет «{part}» в «{text}»"); }
    static byte[] Bytes(string hex) => Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();

    /// <summary>Настоящий шлюз, руками: TerminalTests.exe --shlyuz адрес папка "фраза". Ключ остаётся в папке, чтобы не плодить новые.</summary>
    public static int Live(string[] args)
    {
        var gate = new Gate(Path.Combine(args[2], "gate.json"), new Uri(args[1]));
        gate.Allow(true);
        foreach (string phrase in args.Skip(3))
        {
            try
            {
                Wish wish = gate.Choose(phrase);
                Console.WriteLine($"{phrase} => {wish.Intent} {wish.Name}");
            }
            catch (TropoException e) { Console.WriteLine($"{phrase} => {e.Message}"); }
        }
        return 0;
    }

    /// <summary>Разговор малыша через настоящий шлюз, руками: TerminalTests.exe --razgovor адрес папка фразы.json. Дел не делает, только пишет, что хотел сделать.</summary>
    public static int LiveTalk(string[] args)
    {
        string file = Path.Combine(args[2], "gate.json");
        var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        var gate = new Gate(file, new Uri(args[1]));
        gate.AllowTalk(true);
        long Asked() => Convert.ToInt64(((Dictionary<string, object>)json.DeserializeObject(File.ReadAllText(file)))["Count"]);
        foreach (Dictionary<string, object> row in ((object[])json.DeserializeObject(File.ReadAllText(args[3]))).Cast<Dictionary<string, object>>())
        {
            var screen = new FakeScreen();
            var reach = new LiveReach();
            var memory = new Memory(Path.Combine(args[2], "memory-" + Guid.NewGuid().ToString("N") + ".json"));
            var chat = new Chat(screen, Brain.Through(gate), memory, reach, wish => reach.Did.Add("repair:" + wish.Intent + " " + wish.Name), _ => new("Мышь."),
                () => Chat.Facts(DateTime.Now, new[] { "процессор 12%", "память 48%", "диск 61%" }));
            long before = Asked();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool ok = chat.Hear((string)row["fraza"]);
            Console.WriteLine(json.Serialize(new Dictionary<string, object>
            {
                ["id"] = row["id"], ["fraza"] = row["fraza"], ["ok"] = ok, ["ms"] = clock.ElapsedMilliseconds, ["zaprosov"] = Asked() - before,
                ["skazal"] = screen.All, ["dela"] = reach.Did,
            }));
        }
        return 0;
    }

    sealed class LiveReach : IReach
    {
        public readonly List<string> Did = new();
        public int Count(string app) => app.Trim().ToLowerInvariant() is "калькулятор" or "блокнот" ? 1 : 0;
        public Result? Do(Call call, string said)
        {
            Did.Add(call.Name + " " + new JavaScriptSerializer().Serialize(call.Args));
            return new("Готово: " + call.Name);
        }
    }

    public static void Run(Action<string, Action> check, string folder, Func<Gate, string[], (Talk Talk, FakeScreen Screen, Brain Brain)> meet)
    {
        const string komp = "9f63884e965cc7ba360991199265bb45273ef3dc7df935d11feb06e2c588a7c7";

        check("шлюз: контрольный пример сходится", () =>
        {
            byte[] der = Gate.Der(Bytes("3111e6a926f02aef4575414c7c67cc2e6e34120bfbf027bb2d1321d360d617dd9886b523ffa3e726a59aa55ccc21f3814dafc7ae25cb526001ec478440f5a8cc"));
            Same(komp, Gate.Hex(Gate.Sha(der)));
            Same("e147f311e72fd7d990d4fceb3a0a5bc1dcc14f3968b31143dbc3f364b10e4558", Gate.Hex(Gate.Sha(Encoding.UTF8.GetBytes("{\"fraza\": \"колонки молчат\"}"))));
            Same("18c3e95f14e306171966bdc48de1593eaf6e39aa7743f79d29bc154883c7f7cf", Gate.Hardware("11111111-2222-3333-4444-555555555555", "S-1-5-21-1111111111-2222222222-3333333333-1001"));
            Same(202084L, Gate.Solve(komp, 1798400000, 20));
            Same("MEUCIQDnbcyHrOe8uV/sv4NZaigKiog23LVWK97xVQ+o0Z2U/gIgXDEPgKT2J7o4Xkp9VYBo9PquZosNuSShL2gqerSKONI=", Convert.ToBase64String(Gate.Signature(Bytes(
                "e76dcc87ace7bcb95fecbf83596a280a8a8836dcb5562bdef1550fa8d19d94fe5c310f80a4f627ba385e4a7d558068f4faae668b0db924a12f682a7ab48a38d2"))));
            Same("300602010002017f", Gate.Hex(Gate.Signature(new byte[] { 0, 0, 0, 0x7f })));
            Same("tropo1\nPOST\n/v1/vybor\nk\n5\n3\nt", Gate.Lines("POST", "/v1/vybor", "k", 5, 3, "t"));
        });
        check("шлюз: действия только из списка", () =>
        {
            Wish To(string action, string name = "") => Gate.Parse(new() { ["dejstvie"] = action, ["nazvanie"] = name });
            Same(Intent.Show, To("show_sound").Intent);
            Same("vlc", To("install", "VLC").Name);
            Same(Intent.Unknown, To("install").Intent);
            foreach (string bad in new[] { "format_disk", "", "Sound" }) Same(Intent.Unknown, To(bad).Intent);
            Same(Intent.Unknown, Gate.Parse(new()).Intent);
        });
        check("шлюз: о себе отвечает сам", () =>
        {
            foreach (string text in new[] { "ты кто?", "какая ты модель", "куда уходят мои слова?" }) Same(Intent.About, Words.Read(text).Intent);
        });

        // Ключи и подпись здесь от самой Windows. На Linux эти проверки пропускаем.
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
        string file = Path.Combine(folder, "gate.json");

        check("шлюз: записался, решил задачу, спросил, помнит ключ", () =>
        {
            var g = new FakeGate();
            Same(Intent.Sound, g.Ready(file).Choose("колонки молчат, пароль: qwerty").Intent);
            Same("/v1/gost#1 /v1/gost#2 /v1/vybor#3", string.Join(" ", g.Did));
            Has("[скрыто]", g.Phrase);
            Same("Windows", g.Name);   // настоящее имя компьютера не отправляем
            g.Ready(file).Choose("тишина");   // после перезапуска тот же ключ и следующий номер
            Same("/v1/vybor#4", g.Did.Last());
            Same(1, g.Known.Count);
            string saved = File.ReadAllText(file);
            if (saved.Contains("BEGIN") || saved.Contains("ECS2") || saved.Contains(Convert.ToBase64String(Encoding.ASCII.GetBytes("ECS2")).TrimEnd('='))) throw new Exception("секрет лежит открыто");
        });
        check("шлюз: часы ушли, номер отстал, ключ умер", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Ready(file);
            gate.Choose("раз");
            g.Did.Clear();
            g.Next.Enqueue(new GateAnswer { Code = 401, Body = FakeGate.Error(401, "clock").Body, Date = g.Now.AddHours(3) });
            Same(Intent.Sound, gate.Choose("два").Intent);
            g.Next.Enqueue(FakeGate.Error(409, "schet", more: new() { ["schet"] = 50 }));
            Same(Intent.Sound, gate.Choose("три").Intent);
            Same("/v1/vybor#51", g.Did.Last());
            g.Known.Clear();
            g.Did.Clear();
            Same(Intent.Sound, gate.Choose("четыре").Intent);
            Same("/v1/vybor#52 /v1/gost#1 /v1/gost#2 /v1/vybor#3", string.Join(" ", g.Did));
            // Второй раз за запуск ключ не меняем: каждый новый стоит места в очереди.
            g.Known.Clear();
            g.Did.Clear();
            Same("Нейросеть сейчас не отвечает, работаю без неё.", Fail(() => gate.Choose("пять")));
            Same(1, g.Did.Count);
        });
        check("шлюз: лишних повторов нет", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Ready(file);
            gate.Choose("раз");
            foreach (GateAnswer bad in new[] { new GateAnswer(), new GateAnswer { Code = 503, Body = "<html>" }, new GateAnswer { Code = 200, Body = "не json" }, FakeGate.Error(500, "x") })
            {
                g.Did.Clear();
                g.Next.Enqueue(bad);
                Has("не отвечает", Fail(() => gate.Choose("два")));
                Same(1, g.Did.Count);
            }
            g.Did.Clear();
            for (int i = 0; i < 3; i++) g.Next.Enqueue(FakeGate.Error(409, "replay", more: new() { ["schet"] = 90 }));
            Has("не отвечает", Fail(() => gate.Choose("два")));
            Same(2, g.Did.Count);
            // Номер, который не влезает или нечестный: не падаем и свой счёт не портим.
            g.Next.Clear();
            foreach (object wild in new object[] { 99999999999999999999m, long.MaxValue, -5, 1e40, "9" })
            {
                g.Next.Enqueue(FakeGate.Error(409, "schet", more: new() { ["schet"] = wild }));
                Same(Intent.Sound, gate.Choose("три").Intent);
            }
        });
        check("шлюз: миска кончилась, ждём и после перезапуска", () =>
        {
            var g = new FakeGate();
            g.Ready(file).Choose("раз");
            g.Did.Clear();
            g.Next.Enqueue(FakeGate.Error(429, "daily_quota", 5000));
            Has("вопросы к нейросети кончились. Снова смогу в ", Fail(() => g.Ready(file).Choose("два")));
            Has("вопросы к нейросети кончились. Снова смогу в ", Fail(() => g.Ready(file).Choose("три")));
            Same(1, g.Did.Count);
            g.Now = g.Now.AddSeconds(5100);
            Same(Intent.Sound, g.Ready(file).Choose("четыре").Intent);
            Gate gate = g.Ready(file);
            g.Next.Enqueue(FakeGate.Error(429, "rate_limit", 30));
            Has("Подожди 30 с", Fail(() => gate.Choose("пять")));
            int asked = g.Did.Count;
            Has("Подожди", Fail(() => gate.Choose("шесть")));
            Same(asked, g.Did.Count);
        });
        check("шлюз: файл с ключом занял антивирус", () =>
        {
            var g = new FakeGate();
            g.Ready(file).Choose("раз");
            int guests = g.Did.Count(d => d.StartsWith("/v1/gost"));
            // Занял на миг: дождались, ключ тот же.
            var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            var free = System.Threading.Tasks.Task.Run(() => { System.Threading.Thread.Sleep(400); held.Dispose(); });
            Same(Intent.Sound, g.Ready(file).Choose("два").Intent);
            free.Wait();
            Same(guests, g.Did.Count(d => d.StartsWith("/v1/gost")));
            // Занял надолго: молчим, а отказ человека остаётся отказом.
            g.Open(file).Allow(false);
            string before = File.ReadAllText(file);
            Gate deaf;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                deaf = g.Open(file);
                Same(false, deaf.Open);
                int asked = g.Did.Count;
                Same(Intent.Unknown, deaf.Choose("три").Intent);
                Same(asked, g.Did.Count);
            }
            Same(before, File.ReadAllText(file));
            deaf.Allow(true);
            Same(Intent.Sound, deaf.Choose("четыре").Intent);   // файл отпустили: работаем дальше
            deaf.Allow(false);
            Same(false, g.Open(file).Agreed);
        });
        check("шлюз: не пустил, молчим до перезапуска", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Ready(file);
            g.Next.Enqueue(FakeGate.Error(403, "любой"));
            Same(Intent.Unknown, gate.Choose("раз").Intent);
            Same(Intent.Unknown, gate.Choose("два").Intent);
            Same(false, gate.Open);
            Same(1, g.Did.Count);
            Same(true, g.Open(file).Open);
        });
        check("шлюз: спрашивает разрешение один раз", () =>
        {
            var g = new FakeGate();
            var m = meet(g.Open(file), new[] { "да" });
            m.Talk.Hear("нет звука");   // понял сам: ни вопроса, ни шлюза
            Same(0, g.Did.Count);
            Same(0, m.Screen.Asked);
            m.Talk.Hear("штука рядом с монитором умолкла");
            m.Talk.Hear("штука рядом с монитором опять умолкла");
            Same(1, m.Screen.Asked);
            Same(2, g.Did.Count(d => d.StartsWith("/v1/vybor")));
            m.Talk.Hear("ты кто?");
            Has("через наш сервер", m.Screen.All);
            m.Talk.Hear("забудь ключ");
            m.Talk.Hear("штука умолкла");
            Same(2, g.Did.Count(d => d.StartsWith("/v1/vybor")));
        });
        check("шлюз: «забудь ключ» выключает и свою нейросеть, и ту, что без ключа", () =>
        {
            var g = new FakeGate();
            var m = meet(g.Open(file), new[] { "да" });
            m.Talk.Hear("штука умолкла");
            int asked = g.Did.Count;
            m.Brain.Use("http://127.0.0.1:9/v1", "m", "");   // потом подключил свою
            m.Talk.Hear("ты кто?");
            Has("заметки о тебе", m.Screen.All);
            m.Talk.Hear("забудь ключ");
            Has("Выключил обе", m.Screen.All);
            Same(false, m.Brain.Ready);
            m.Talk.Hear("штука опять умолкла");
            Same(asked, g.Did.Count);
            Same(1, m.Screen.Asked);
            Same(false, g.Open(file).Agreed);
        });
        check("шлюз: подключил свою нейросеть, разрешение на наш сервер снято", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            using var service = new FakeService(new[] { "{\"choices\":[{\"message\":{\"content\":\"{\\\"action\\\":\\\"sound\\\",\\\"name\\\":\\\"\\\"}\"}}]}" });
            var m = meet(gate, new[] { service.Address, "m", "", "да" });
            m.Talk.Hear("ключ");
            Has("Готово, нейросеть подключена", m.Screen.All);
            Same(false, g.Open(file).Agreed);
            Same(false, g.Open(file).Talks);
            // Файл с ключом на миг занят или пропал: на наш сервер молча не идём.
            m.Brain.Forget();
            m.Talk.Hear("штука умолкла");
            Same(0, g.Did.Count);
        });
        check("шлюз: передумал в другом окне, вопрос не уходит", () =>
        {
            var g = new FakeGate();
            Gate terminal = g.Ready(file);
            g.Open(file).Allow(false);
            Same(Intent.Unknown, terminal.Choose("раз").Intent);
            Same(0, g.Did.Count);
        });
        check("шлюз: отказ помнит, «ключ» возвращает", () =>
        {
            var g = new FakeGate();
            var m = meet(g.Open(file), new[] { "нет" });
            m.Talk.Hear("штука умолкла");
            m.Talk.Hear("штука умолкла");
            Same(1, m.Screen.Asked);
            m = meet(g.Open(file), new[] { "да" });
            m.Talk.Hear("штука умолкла");
            Same(0, m.Screen.Asked);
            Same(0, g.Did.Count);
            m.Talk.Hear("ключ");
            m.Talk.Hear("штука умолкла");
            Same(1, m.Screen.Asked);
            Same(3, g.Did.Count);
        });
        check("шлюз: испорченный файл и чужой ключ не ломают", () =>
        {
            var g = new FakeGate();
            File.WriteAllText(file, "чушь");
            Same(null, g.Open(file).Agreed);
            Same(null, g.Open(file).Talks);
            File.WriteAllText(file, "{\"Agreed\":true,\"Key\":\"AAAA\",\"Guest\":true,\"Count\":7}");
            Same(null, g.Open(file).Talks);
            Same(Intent.Sound, g.Ready(file).Choose("раз").Intent);
            Same("/v1/gost#1", g.Did[0]);
        });
        check("шлюз: разговор спрашивает один раз и отвечает", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            var screen = new FakeScreen("да");
            var memory = new Memory(Path.Combine(folder, "talk.json"));
            var did = new List<string>();
            var chat = new Chat(screen, Brain.Through(gate), memory, new FakeReach(), _ => { },
                t => { did.Add(t); return new("Сделал."); }, () => "Сейчас: полночь.");
            screen.OnAgree = _ => Same(0, g.Did.Count);
            Same(true, chat.Hear("привет"));
            Same(1, screen.Asked);
            Has(Gate.TalkQuestion, screen.All);
            Has("Привет!", screen.All);
            Same(true, gate.Talks);
            Same(true, gate.Agreed);
            Has("последние дела", Gate.TalkQuestion);
            Same(1, g.Did.Count(d => d.StartsWith("/v1/chat/completions")));
            Same(0, did.Count);
            var first = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(g.Bodies.Last());
            Same("tropo", (string)first["model"]);
            Same(700, (int)first["max_tokens"]);
            Same("none", (string)first["reasoning_effort"]);
            if (first.ContainsKey("input") || first.ContainsKey("store")) throw new Exception("лишние поля запроса");
            chat.Hear("расскажи шутку");
            Same(1, screen.Asked);
            Same(2, g.Did.Count(d => d.StartsWith("/v1/chat/completions")));
        });
        check("шлюз: отказ в разговоре ничего не шлёт и не меняет Agreed", () =>
        {
            var g = new FakeGate();
            g.Open(file).Allow(true);
            Gate gate = g.Open(file);
            Same(null, gate.Talks);
            var screen = new FakeScreen("нет");
            var chat = new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, "no.json")), new FakeReach(), _ => { }, _ => new("Сделал."), () => "");
            Same(false, chat.Hear("расскажи шутку"));
            Same(1, screen.Asked);
            Has("больше не спрошу", screen.All);
            Same(0, g.Did.Count);
            Same(true, gate.Agreed);
            Same(false, gate.Talks);
            chat.Hear("расскажи шутку");
            Same(1, screen.Asked);
            Same(0, g.Did.Count);
            Same(true, gate.Agreed);
            Same(true, g.Open(file).Agreed);
            Same(false, g.Open(file).Talks);
            File.Delete(file);
            Gate fresh = g.Open(file);
            fresh.AllowTalk(false);
            Same(null, fresh.Agreed);
            Same(false, fresh.Talks);
            Same(null, g.Open(file).Agreed);
            Same(false, g.Open(file).Talks);
        });
        check("шлюз: старый gate.json без Talks спрашивает про разговор", () =>
        {
            File.WriteAllText(file, "{\"Agreed\":true}");
            var g = new FakeGate();
            Gate gate = g.Open(file);
            Same(true, gate.Agreed);
            Same(null, gate.Talks);
            var screen = new FakeScreen("да");
            screen.OnAgree = _ => Same(0, g.Did.Count);
            var chat = new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, "old.json")), new FakeReach(), _ => { }, _ => new("Сделал."), () => "");
            Same(true, chat.Hear("привет"));
            Same(1, screen.Asked);
            Has(Gate.TalkQuestion, screen.All);
            Same(true, gate.Talks);
            Same(1, g.Did.Count(d => d.StartsWith("/v1/chat/completions")));
        });
        check("шлюз: со своим ключом шлюз не трогаем", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            using var service = new FakeService(new[] { "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"Своя.\"}}]}" });
            var screen = new FakeScreen();
            var mind = new Brain("");
            mind.Use(service.Address, "проба", "");
            var chat = new Chat(screen, mind, new Memory(Path.Combine(folder, "own.json")), new FakeReach(), _ => { }, _ => new("Сделал."), () => "",
                text => { gate.Choose(text); return true; });
            Same(false, chat.Ours);
            Same(true, chat.Hear("привет"));
            Has("Своя.", screen.All);
            Same(0, g.Did.Count);
            var request = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(service.Asked.Single());
            var messages = (object[])request["messages"];
            string system = (string)((Dictionary<string, object>)messages[0])["content"];
            if (!system.StartsWith(Chat.Role, StringComparison.Ordinal)) throw new Exception("свой ключ изменён");
            using var pick = new FakeService(new[] { "{\"choices\":[{\"message\":{\"content\":\"{\\\"action\\\":\\\"sound\\\",\\\"name\\\":\\\"\\\"}\"}}]}" });
            var m = meet(gate, new[] { "да" });
            m.Brain.Use(pick.Address, "проба", "");
            m.Talk.Hear("штука умолкла");
            Same(0, g.Did.Count);
        });
        check("шлюз: use_computer через шлюз берёт мышь", () =>
        {
            var g = new FakeGate
            {
                Talk = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"\",\"tool_calls\":[{\"id\":\"c1\",\"type\":\"function\","
                    + "\"function\":{\"name\":\"use_computer\",\"arguments\":\"{\\\"task\\\":\\\"нажми сохранить\\\"}\"}}]}}]}",
            };
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            var screen = new FakeScreen("да");
            var did = new List<string>();
            var chat = new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, "mouse.json")), new FakeReach(), _ => { },
                t => { did.Add(t); return new("Сделал."); }, () => "");
            Same(true, chat.Hear("расскажи шутку"));
            Same(1, screen.Asked);
            Has("кнопки", screen.All);
            Has("через наш сервер", screen.All);
            Has("открытый документ", screen.All);
            Has("имена значков", screen.All);
            Has("заголовки окон", screen.All);
            Has("Картинок не будет", screen.All);
            if (screen.All.Contains("Снимк")) throw new Exception("в вопросе про снимки");
            if (screen.All.Contains("других окон")) throw new Exception("старое обещание про окна");
            Same("нажми сохранить", did.Single());
            var request = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(g.Bodies.Last());
            var tools = (object[])request["tools"];
            if (!tools.Any(t => (string)((Dictionary<string, object>)((Dictionary<string, object>)t)["function"])["name"] == "use_computer"))
                throw new Exception("use_computer не предложен");
        });
        check("шлюз: пароль не уходит в разговор ни своей фразой, ни из памяти", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            string hideFile = Path.Combine(folder, "hide.json");
            File.WriteAllText(hideFile, new JavaScriptSerializer().Serialize(new Dictionary<string, object>
            {
                ["turns"] = new object[]
                {
                    new[] { "старый пароль: topsecret123", "записал" },
                    new[] { "открой сайт", "https://user:pass123@site.ru", "дело" },
                    new[] { "найди письмо", "пароль от вайфая deedsecret99", "дело" },
                },
                ["notes"] = new[] { "пароль: notesecret55" },
            }));
            var memory = new Memory(hideFile);
            var screen = new FakeScreen();
            var chat = new Chat(screen, Brain.Through(gate), memory, new FakeReach(), _ => { }, _ => new("Сделал."), () => "");
            chat.Hear("мой пароль: hushhush45");
            chat.Hear("расскажи шутку");
            Same(2, g.Bodies.Count(b => b.Contains("\"messages\"")));
            foreach (string body in g.Bodies)
                foreach (string secret in new[] { "topsecret123", "hushhush45", "pass123", "deedsecret99", "notesecret55" })
                    if (body.Contains(secret)) throw new Exception("пароль ушёл в шлюз: " + secret);
        });
        check("шлюз: длинная история и вопрос влезают в предел", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            var memory = new Memory(Path.Combine(folder, "long.json"));
            for (int i = 0; i < 20; i++) memory.Add("вопрос " + i + " " + new string('а', 100), new string('б', 100));
            int before = memory.Recall().Count;
            var screen = new FakeScreen();
            var chat = new Chat(screen, Brain.Through(gate), memory, new FakeReach(), _ => { }, _ => new("Сделал."), () => new string('ф', 5800));   // иначе запрос и так влезает, резать нечего
            const string question = "слушай а как мне файлик переименовать то?";
            Same(true, chat.Hear(question));
            string raw = g.Bodies.Last();
            if (Encoding.UTF8.GetByteCount(raw) > Gate.MaxTalk) throw new Exception("запрос больше предела: " + Encoding.UTF8.GetByteCount(raw));
            var request = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(raw);
            var messages = (object[])request["messages"];
            string system = (string)((Dictionary<string, object>)messages[0])["content"];
            if (system.Contains("Из справки о Windows")) throw new Exception("справка не урезана");
            if (!system.StartsWith(Chat.Role, StringComparison.Ordinal)) throw new Exception("роль обрезана");
            Same(Chat.Tools.Length, ((object[])request["tools"]).Length);
            Same(question, (string)((Dictionary<string, object>)messages[messages.Length - 1])["content"]);
            if (messages.Length - 2 >= before) throw new Exception("старые реплики не урезаны");
            string history = string.Join("\n", messages.Skip(1).Take(messages.Length - 2)
                .Select(row => (string)((Dictionary<string, object>)row)["content"]));
            Has("вопрос 19", history);
            if (history.Contains("вопрос 0 ")) throw new Exception("урезаны новые реплики вместо старых");
            if (messages.Length - 2 < 2) throw new Exception("новая реплика не осталась");
        });
        check("шлюз: 429 показывает слова сервера, простые просьбы работают", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            gate.Choose("раз");
            g.Did.Clear();
            g.Bodies.Clear();
            g.Next.Enqueue(FakeGate.Error(429, "daily_quota", 5000));
            var screen = new FakeScreen();
            var reach = new FakeReach();
            var chat = new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, "limit.json")), reach, _ => { }, _ => new("Сделал."), () => "");
            Same(false, chat.Hear("расскажи шутку"));
            Has("Снова смогу в ", screen.All);
            int sent = g.Did.Count;
            Same(true, chat.Hear("громкость 30"));
            Has("Готово: volume", screen.All);
            Same("volume", reach.Did.Single());
            Same(sent, g.Did.Count);
        });
        check("шлюз: «забудь ключ» выключает и разговор", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            Same(true, gate.Talks);
            var m = meet(gate, new string[0]);
            m.Talk.Hear("забудь ключ");
            Same(false, gate.Talks);
            Same(false, gate.Agreed);
            Same(false, g.Open(file).Talks);
            var screen = new FakeScreen();
            var chat = new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, "off.json")), new FakeReach(), _ => { }, _ => new("Сделал."), () => "");
            chat.Hear("расскажи шутку");
            Same(0, screen.Asked);
            Same(0, g.Did.Count);
        });
        check("шлюз: в терминале «ключ» просит только непонятные фразы", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            var m = meet(gate, new[] { "да" });
            m.Talk.Connect(false);
            Same(1, m.Screen.Asked);
            Same(Gate.ConnectQuestion, m.Screen.Said[0]);
            Same(true, gate.Agreed);
            Same(null, gate.Talks);
            Same(null, g.Open(file).Talks);
            Has("Если сам не пойму просьбу", m.Screen.All);
        });
        check("шлюз: в малыше «ключ» спрашивает про разговор отдельно", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.Allow(true);
            var m = meet(gate, new[] { "да" });
            m.Talk.Hear("ключ");
            Same(1, m.Screen.Asked);
            Same(Gate.TalkQuestion, m.Screen.Said[0]);
            Same(true, gate.Agreed);
            Same(true, gate.Talks);
            Has("Готово, теперь можем и поговорить", m.Screen.All);
            File.Delete(file);
            var g2 = new FakeGate();
            Gate gate2 = g2.Open(file);
            gate2.Allow(true);
            gate2.AllowTalk(false);
            Same(true, gate2.Agreed);
            Same(false, gate2.Talks);
            var m2 = meet(gate2, new[] { "нет" });
            m2.Talk.Hear("ключ");
            Same(1, m2.Screen.Asked);
            Same(Gate.TalkQuestion, m2.Screen.Said[0]);
            Same(true, gate2.Agreed);
            Same(false, gate2.Talks);
            Same(true, g2.Open(file).Agreed);
            Same(false, g2.Open(file).Talks);
        });
        check("шлюз: отказ, закрытый и испорченный шлюз не спрашивают снова", () =>
        {
            File.WriteAllText(file, "{\"Agreed\":false}");
            var g = new FakeGate();
            Gate gate = g.Open(file);
            Same(false, gate.Open);
            Same(null, gate.Talks);
            var screen = new FakeScreen("да");
            var chat = new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, "no-reask-1.json")), new FakeReach(),
                _ => { }, _ => new("Сделал."), () => "");
            Same(false, chat.Hear("расскажи шутку"));
            Same(0, screen.Asked);
            Same(0, g.Did.Count);

            File.Delete(file);
            var g2 = new FakeGate();
            Gate shut = g2.Open(file);
            shut.Allow(true);
            shut.Choose("раз");
            g2.Next.Enqueue(FakeGate.Error(403, "запрет"));
            Same(Intent.Unknown, shut.Choose("два").Intent);
            Same(false, shut.Open);
            Same(null, shut.Talks);
            int did = g2.Did.Count;
            var screen2 = new FakeScreen("да");
            var chat2 = new Chat(screen2, Brain.Through(shut), new Memory(Path.Combine(folder, "no-reask-2.json")), new FakeReach(),
                _ => { }, _ => new("Сделал."), () => "");
            Same(false, chat2.Hear("расскажи шутку"));
            Same(0, screen2.Asked);
            Same(did, g2.Did.Count);

            File.WriteAllText(file, "чушь");
            var g3 = new FakeGate();
            Gate bad = g3.Open(file);
            Same(true, bad.Unavailable);
            Same(null, bad.Talks);
            var screen3 = new FakeScreen("да");
            var chat3 = new Chat(screen3, Brain.Through(bad), new Memory(Path.Combine(folder, "no-reask-3.json")), new FakeReach(),
                _ => { }, _ => new("Сделал."), () => "");
            Same(false, chat3.Hear("расскажи шутку"));
            Same(0, screen3.Asked);
            Same(0, g3.Did.Count);
        });
        check("шлюз: без разговора непонятную фразу выбирает шлюз только при согласии", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(false);
            Same(null, gate.Agreed);
            Same(false, gate.Talks);
            var picked = new List<string>();
            var chat = new Chat(new FakeScreen(), Brain.Through(gate), new Memory(Path.Combine(folder, "pick-1.json")), new FakeReach(),
                _ => { }, _ => new("Сделал."), () => "", text => { picked.Add(text); return true; });
            Same(false, chat.Hear("расскажи шутку"));
            Same(0, picked.Count);
            Same(0, g.Did.Count);

            File.Delete(file);
            var g2 = new FakeGate();
            Gate gate2 = g2.Open(file);
            gate2.Allow(true);
            gate2.AllowTalk(false);
            Same(true, gate2.Agreed);
            Same(false, gate2.Talks);
            var picked2 = new List<string>();
            var chat2 = new Chat(new FakeScreen(), Brain.Through(gate2), new Memory(Path.Combine(folder, "pick-2.json")), new FakeReach(),
                _ => { }, _ => new("Сделал."), () => "", text => { picked2.Add(text); return true; });
            Same(true, chat2.Hear("расскажи шутку"));
            Same(1, picked2.Count);
            Same(1, picked2.Count(p => p == "расскажи шутку"));
            Same(0, g2.Did.Count);

            var own = new Brain(Path.Combine(folder, "no-key-brain.json"), (x, _) => x, (x, _) => x);
            var picked3 = new List<string>();
            var chat3 = new Chat(new FakeScreen(), own, new Memory(Path.Combine(folder, "pick-3.json")), new FakeReach(),
                _ => { }, _ => new("Сделал."), () => "", text => { picked3.Add(text); return true; });
            Same(true, chat3.Hear("расскажи шутку"));
            Same(1, picked3.Count);
        });
        check("шлюз: после отказа в разговоре не спрашивает про непонятные фразы", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            var picked = new List<string>();
            var screen = new FakeScreen("нет");
            var chat = new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, "refuse-pick.json")), new FakeReach(),
                _ => { }, _ => new("Сделал."), () => "", text => { picked.Add(text); return true; });
            Same(false, chat.Hear("расскажи шутку"));
            Same(1, screen.Asked);
            Same(0, picked.Count);
            Same(0, g.Did.Count);
            Same(null, gate.Agreed);
            Same(false, gate.Talks);
        });
        check("шлюз: испорченный brain.json не переключает на наш сервер", () =>
        {
            string brainFile = Path.Combine(folder, "bad-brain.json");
            File.WriteAllText(brainFile, "чушь");
            var own = new Brain(brainFile, (x, _) => x, (x, _) => x);
            Same(true, own.Unavailable);
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            var ours = Brain.Through(gate);
            Same(own, Nook.Mind(own, ours));
            var screen = new FakeScreen();
            var chat = new Chat(screen, Nook.Mind(own, ours), new Memory(Path.Combine(folder, "bad-memory.json")), new FakeReach(),
                _ => { }, _ => new("Сделал."), () => "", _ => throw new TropoException(
                    "Не удалось прочитать brain.json. Фразу не отправил. Проверь доступ к файлу или напиши «ключ» для настройки заново."));
            Same(false, chat.Hear("расскажи шутку"));
            Has("Не удалось прочитать brain.json", screen.All);
            Same(0, g.Did.Count);
        });
        check("шлюз: 403 в разговоре говорит, что нейросеть не отвечает, простые просьбы работают", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            gate.Choose("раз");
            int did = g.Did.Count;
            g.Next.Enqueue(FakeGate.Error(403, "запрет"));
            var screen = new FakeScreen();
            var reach = new FakeReach();
            var chat = new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, "forbid.json")), reach,
                _ => { }, _ => new("Сделал."), () => "");
            Same(false, chat.Hear("расскажи шутку"));
            Has("Нейросеть сейчас не отвечает, работаю без неё.", screen.All);
            Same(false, gate.Open);
            Same(did + 1, g.Did.Count);
            Same(true, chat.Hear("громкость 30"));
            Has("Готово: volume", screen.All);
            Same("volume", reach.Did.Single());
            Same(did + 1, g.Did.Count);
            bool stopped = false;
            try { Brain.Through(gate).Ask(new object[] { Chat.Message("user", "ещё") }); }
            catch (TropoException e) { stopped = true; Has("Нейросеть сейчас не отвечает", e.Message); }
            Same(true, stopped);
        });
        check("шлюз: отмена медленного ответа отпускает замок", () =>
        {
            var g = new FakeGate();
            Gate seed = g.Open(file);
            seed.AllowTalk(true);
            seed.Choose("раз");
            var started = new ManualResetEventSlim();
            var slow = new Gate(file, send: (method, path, headers, body) =>
            {
                started.Set();
                for (int i = 0; i < 100; i++)
                {
                    NetworkWait.Check();
                    Thread.Sleep(50);
                }
                return new GateAnswer { Code = 200, Body = g.Talk };
            }, now: () => g.Now = g.Now.AddSeconds(1));
            var brain = Brain.Through(slow);
            Exception? trouble = null;
            var worker = new Thread(() =>
            {
                try { brain.Ask(new object[] { Chat.Message("user", "привет") }); }
                catch (Exception e) { trouble = e; }
            });
            worker.Start();
            if (!started.Wait(5000)) throw new Exception("запрос не начался");
            var clock = Stopwatch.StartNew();
            brain.Cancel();
            if (!worker.Join(2000)) throw new Exception("отмена не вернулась");
            if (clock.ElapsedMilliseconds > 1500) throw new Exception("отмена шла долго");
            if (trouble is not StopException) throw new Exception("ждали остановку, вышло " + (trouble?.Message ?? "ничего"));
            var lockClock = Stopwatch.StartNew();
            slow.AllowTalk(false);
            if (lockClock.ElapsedMilliseconds > 1500) throw new Exception("замок держался после отмены");
        });
        check("шлюз: слишком длинная фраза не отправляется", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            var screen = new FakeScreen();
            var chat = new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, "too-long.json")), new FakeReach(),
                _ => { }, _ => new("Сделал."), () => "");
            Same(false, chat.Hear(new string('я', 9000)));
            Has("Слишком длинно, напиши покороче.", screen.All);
            Same(0, g.Bodies.Count(b => b.Contains("\"messages\"")));
        });
        check("шлюз: дела и старые заметки урезаются после истории", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            var memory = new Memory(Path.Combine(folder, "notes-deeds.json"));
            for (int i = 0; i < 30; i++)
                memory.Order("запомни, что заметка " + i.ToString("00") + " " + new string((char)('а' + i), 180));
            for (int i = 0; i < 8; i++) memory.Add("дело номер " + i + " " + new string('ж', 90), new string('з', 150), deed: true);
            Same(30, memory.About.Count);
            var screen = new FakeScreen();
            var chat = new Chat(screen, Brain.Through(gate), memory, new FakeReach(), _ => { }, _ => new("Сделал."), () => "Сейчас: полночь. " + new string('ф', 4500));
            Same(true, chat.Hear("расскажи шутку"));
            string raw = g.Bodies.Last();
            if (Encoding.UTF8.GetByteCount(raw) > Gate.MaxTalk) throw new Exception("запрос больше предела: " + Encoding.UTF8.GetByteCount(raw));
            var request = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(raw);
            var messages = (object[])request["messages"];
            string system = (string)((Dictionary<string, object>)messages[0])["content"];
            if (!system.StartsWith(Chat.Role, StringComparison.Ordinal)) throw new Exception("роль обрезана");
            if (system.Contains("дело номер")) throw new Exception("дела не урезаны");
            if (system.Contains("Заметка 00")) throw new Exception("старые заметки не урезаны");
            Has("Заметка 29", system);
            Same(Chat.Tools.Length, ((object[])request["tools"]).Length);
            Same("расскажи шутку", (string)((Dictionary<string, object>)messages[messages.Length - 1])["content"]);
        });
        check("шлюз: вопросы кончились, а справка рядом", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            gate.Choose("раз");
            g.Next.Enqueue(FakeGate.Error(429, "daily_quota", 5000));
            var screen = new FakeScreen();
            var chat = new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, "near.json")), new FakeReach(), _ => { }, _ => new("Сделал."), () => "");
            Same(false, chat.Hear("слушай а как мне файлик переименовать то?"));
            Has("Снова смогу в ", screen.All);
            Has("Может, ты об этом?", screen.All);
        });
        check("шлюз: сайт открывает без мыши", () =>
        {
            var g = new FakeGate { Talk = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"\",\"tool_calls\":[{\"id\":\"c1\",\"type\":\"function\",\"function\":{\"name\":\"open_site\",\"arguments\":\"{\\\"url\\\":\\\"https://youtube.com\\\"}\"}}]}}]}" };
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            var screen = new FakeScreen();
            var reach = new FakeReach { Apps = 0 };
            Same(true, new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, "tube.json")), reach,
                _ => { }, _ => throw new Exception("взялся за мышь"), () => "").Hear("открой ютуб"));
            Same("open_site", string.Join(",", reach.Did));
            Same(0, screen.Asked);
        });
        check("разбор: пауза с «пожалуйста» и программа без названия", () =>
        {
            int none(string _) => 0;
            foreach (string pause in new[] { "поставь музыку на паузу пожалуйста", "поставь видео на паузу", "на паузу, пожалуйста", "поставь паузу" })
                Same("player", Phrases.Decide(pause, pause, none, true).Quick?.Name);
            foreach (string vague in new[] { "установи мне программу чтобы открывать пдф файлы", "поставь какую-нибудь программу для музыки" })
            {
                Same(true, Phrases.Decide(vague, vague, none, true).Talk);
                Same(false, Phrases.Decide(vague, vague, none, false).Talk);
            }
            Same(false, Phrases.Decide("установи vlc", "установи vlc", none, true).Talk);
        });
        check("разговор: честный отказ остаётся отказом, хвастовство нет", () =>
        {
            string said(string answer)
            {
                var g = new FakeGate();
                Gate gate = g.Open(Path.Combine(folder, "boast-" + Guid.NewGuid().ToString("N") + ".json"));
                gate.AllowTalk(true);
                g.Talk = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"" + answer + "\"}}]}";
                var screen = new FakeScreen();
                new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, Guid.NewGuid().ToString("N") + ".json")), new FakeReach(), _ => { }, _ => new("Сделал."), () => "").Hear("напиши дочке что я скоро приеду");
                return screen.All;
            }
            Same("Людям я не пишу.", said("Людям я не пишу. Открою почту, а письмо за тобой."));
            Has("руки не послушались", said("Сейчас открою почту и напишу."));
            Has("руки не послушались", said("Уже отправил, открыл почту. Больше ничего не трогаю."));
        });
        check("шлюз: перечитывает gate.json перед фразой", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.Allow(false);
            var brain = Brain.Through(gate);
            Same(false, brain.Ready);
            var other = g.Open(file);
            other.AllowTalk(true);
            Same(false, brain.Ready);
            brain.Load();
            Same(true, brain.Ready);
            Same(true, gate.Talks);
            other.Allow(false);
            brain.Load();
            Same(false, brain.Ready);
            Same(false, gate.Talks);
            Same(false, gate.Agreed);
        });
        check("шлюз: пустые согласия и разговор без Agreed не принимаются", () =>
        {
            var g = new FakeGate();
            foreach (string bad in new[]
            {
                "{\"Agreed\":null}", "{\"Agreed\":null,\"Talks\":null}", "{\"Talks\":true}", "{\"Agreed\":false,\"Talks\":true}",
            })
            {
                File.WriteAllText(file, bad);
                Gate gate = g.Open(file);
                Same(true, gate.Unavailable);
                Same(false, gate.Open);
                Same(null, gate.Agreed);
                Same(null, gate.Talks);
            }
            File.WriteAllText(file, "{\"Agreed\":null,\"Talks\":false}");
            Gate ok = g.Open(file);
            Same(false, ok.Unavailable);
            Same(null, ok.Agreed);
            Same(false, ok.Talks);
        });
        check("шлюз: неудачная запись ключа не стирает отказ от разговора", () =>
        {
            File.Delete(file);
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(false);
            Same(true, File.Exists(file));
            bool threw = false;
            try { gate.Allow(false, () => { throw new IOException("сбой"); }); }
            catch (IOException) { threw = true; }
            Same(true, threw);
            Same(true, File.Exists(file));
            Gate back = g.Open(file);
            Same(null, back.Agreed);
            Same(false, back.Talks);
        });
        check("шлюз: о себе говорит про разговор малыша через наш сервер", () =>
        {
            var g = new FakeGate();
            Gate gate = g.Open(file);
            gate.AllowTalk(true);
            var m = meet(gate, new string[0]);
            m.Talk.Hear("ты кто?");
            Has("Разговор с малышом тоже идёт через наш сервер.", m.Screen.All);
        });
        check("шлюз: работа мышью ждёт rate_limit и повторяет запрос", () =>
        {
            var g = new FakeGate
            {
                Talk = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"\",\"tool_calls\":[{\"id\":\"h1\","
                    + "\"type\":\"function\",\"function\":{\"name\":\"human\",\"arguments\":\"{\\\"why\\\":\\\"стоп\\\"}\"}}]}}]}",
            };
            Gate gate = g.Ready(file);
            gate.AllowTalk(true);
            gate.Choose("раз");
            g.Did.Clear();
            g.Next.Enqueue(FakeGate.Error(429, "rate_limit", 1));
            var room = new FakeRoom { Exe = FakeRoom.Note, Things = new() { FakeRoom.T("Button", "Далее") } };
            var clock = Stopwatch.StartNew();
            Result result = new Work(room, Brain.Through(gate).Ask, _ => { }, gate: true).Run("нажми");
            Same("стоп", result.Said);
            Same(2, g.Did.Count(d => d.StartsWith("/v1/chat/completions")));
            if (clock.ElapsedMilliseconds < 900) throw new Exception("не подождал перед повтором");
        });

        check("шлюз: «сделай:» сначала спрашивает разговор, потом мышь", () =>
        {
            string cand = Path.Combine(folder, "candidate.json");
            var g = new FakeGate();
            Gate gate = g.Open(cand);
            var screen = new FakeScreen("да", "да");
            var tasks = new List<string>();
            var chat = new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, "cand-mem.json")), new FakeReach(), _ => { },
                t => { tasks.Add(t); return new("Сделал."); }, () => "");
            Same(true, chat.Hear("сделай: посчитай 2+2"));
            Same(2, screen.Asked);
            Has(Gate.TalkQuestion, screen.Said[0]);
            Has("Возьму твою мышь", screen.Said[1]);
            Same("посчитай 2+2", tasks.Single());
            Same(true, gate.Talks);
            Same(true, gate.Agreed);

            File.Delete(cand);
            var g2 = new FakeGate();
            Gate gate2 = g2.Open(cand);
            var screen2 = new FakeScreen("нет");
            bool worked = false;
            var chat2 = new Chat(screen2, Brain.Through(gate2), new Memory(Path.Combine(folder, "cand-mem2.json")), new FakeReach(), _ => { },
                _ => { worked = true; return new("Сделал."); }, () => "");
            Same(false, chat2.Hear("сделай: посчитай 2+2"));
            Same(1, screen2.Asked);
            Same(false, worked);
            Has(Gate.TalkQuestion, screen2.Said[0]);
            Has("больше не спрошу", screen2.All);
            if (screen2.All.Contains("Для этого мне нужна нейросеть")) throw new Exception("сказал про сломанный ключ");
            Same(false, gate2.Talks);
        });

        check("разговор: отказ без повтора, отказ с обещанием и длинное поздравление", () =>
        {
            string Content(string text) =>
                "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":" + new JavaScriptSerializer().Serialize(text) + "}}]}";
            string Said(string answer, out int asked)
            {
                var g = new FakeGate { Talk = Content(answer) };
                Gate gate = g.Open(Path.Combine(folder, "say-" + Guid.NewGuid().ToString("N") + ".json"));
                gate.AllowTalk(true);
                var screen = new FakeScreen();
                new Chat(screen, Brain.Through(gate), new Memory(Path.Combine(folder, Guid.NewGuid().ToString("N") + ".json")), new FakeReach(),
                    _ => { }, _ => new("Сделал."), () => "").Hear("напиши письмо");
                asked = g.Bodies.Count(b => b.Contains("\"messages\""));
                return screen.All;
            }
            int asked;
            Same("Людям я не пишу.", Said("Людям я не пишу. Открою почту, а письмо за тобой.", out asked));
            Same(1, asked);
            Same("Людям я не пишу, но открою почту.", Said("Людям я не пишу, но открою почту.", out asked));
            Same(1, asked);
            string longHello = "Напишу короткое поздравление: " + new string('ж', 200);
            string kept = Said(longHello, out asked);
            Has("Напишу короткое поздравление: ", kept);
            if (kept.Contains("руки не послушались")) throw new Exception("потеряли поздравление");
            Same(1, asked);
            string shortPromise = Said("Напишу файл.", out asked);
            Has("руки не послушались", shortPromise);
            Same(2, asked);
        });

        check("шлюз: «забудь ключ» останавливает медленный запрос и отпускает замок", () =>
        {
            string stopFile = Path.Combine(folder, "stop-gate.json");
            var g = new FakeGate();
            Gate seed = g.Open(stopFile);
            seed.AllowTalk(true);
            seed.Choose("раз");
            var started = new ManualResetEventSlim();
            var slow = new Gate(stopFile, send: (method, path, headers, body) =>
            {
                started.Set();
                for (int i = 0; i < 200; i++)
                {
                    NetworkWait.Check();
                    Thread.Sleep(50);
                }
                return new GateAnswer { Code = 200, Body = g.Talk };
            }, now: () => g.Now = g.Now.AddSeconds(1));
            var brain = Brain.Through(slow);
            Exception? trouble = null;
            var worker = new Thread(() =>
            {
                try { brain.Ask(new object[] { Chat.Message("user", "привет") }); }
                catch (Exception e) { trouble = e; }
            });
            worker.Start();
            if (!started.Wait(5000)) throw new Exception("запрос не начался");
            var clock = Stopwatch.StartNew();
            g.Open(stopFile).AllowTalk(false);
            if (!worker.Join(3000)) throw new Exception("запрос не остановился");
            if (clock.ElapsedMilliseconds > 2500) throw new Exception("остановка шла долго");
            if (trouble is not StopException) throw new Exception("ждали остановку, вышло " + (trouble?.Message ?? "ничего"));
            Same(false, g.Open(stopFile).Talks);
            if (File.Exists(stopFile + ".stop")) throw new Exception("метка осталась");
        });

        check("шлюз: старая метка остановки забывается и удаляется", () =>
        {
            string stale = Path.Combine(folder, "stale.json");
            var g = new FakeGate();
            Gate gate = g.Ready(stale);
            File.WriteAllText(stale + ".stop", "");
            File.SetLastWriteTimeUtc(stale + ".stop", DateTime.UtcNow.AddMinutes(-2));
            Same(Intent.Sound, gate.Choose("раз").Intent);
            Same(false, File.Exists(stale + ".stop"));
        });

        check("шлюз: во время паузы rate_limit замок свободен и согласие проверяется снова", () =>
        {
            string pauseFile = Path.Combine(folder, "pause.json");
            var g = new FakeGate();
            Gate gate = g.Ready(pauseFile);
            gate.AllowTalk(true);
            gate.Choose("раз");
            g.Did.Clear();
            g.Next.Enqueue(FakeGate.Error(429, "rate_limit", 1));
            var request = new Dictionary<string, object> { ["messages"] = new object[] { Chat.Message("user", "привет") } };
            Exception? trouble = null;
            var worker = new Thread(() =>
            {
                try { gate.Converse(request, true); }
                catch (Exception e) { trouble = e; }
            });
            worker.Start();
            var clock = Stopwatch.StartNew();
            while (!g.Did.Any(d => d.StartsWith("/v1/chat/completions")) && clock.ElapsedMilliseconds < 2000) Thread.Sleep(20);
            if (!g.Did.Any(d => d.StartsWith("/v1/chat/completions"))) throw new Exception("запрос не ушёл");
            Thread.Sleep(150);
            var allow = Stopwatch.StartNew();
            g.Open(pauseFile).AllowTalk(false);
            if (allow.ElapsedMilliseconds > 500) throw new Exception("замок не отпущен на паузе: " + allow.ElapsedMilliseconds);
            if (!worker.Join(3000)) throw new Exception("запрос не кончился");
            if (trouble is not null and not StopException) throw new Exception("ждали остановку или пустоту: " + trouble.Message);
            Same(1, g.Did.Count(d => d.StartsWith("/v1/chat/completions")));
            Same(false, g.Open(pauseFile).Talks);
        });

        static string Fail(Action work)
        {
            try { work(); }
            catch (TropoException e) { return e.Message; }
            throw new Exception("ошибки не вышло");
        }
    }
}
