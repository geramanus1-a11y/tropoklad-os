using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace Tropo.Terminal;

static class TerminalChecks
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }

    static void Refused(Action action, string name)
    {
        try { action(); }
        catch (TropoException) { Check(true, name); return; }
        throw new Exception(name);
    }

    public static void Run(Action<string, Action> check, string folder)
    {
        string dir = Path.Combine(folder, "Тест Тропо");
        foreach (var (name, body) in new (string, Action<string>)[]
        {
            ("файлы переживают обрыв и порчу", Files),
            ("отмена не затирает новое", Undo),
            ("сеть: обрыв и зависание", _ => Network()),
            ("ключ не теряется при сбое записи", Forget),
            ("сеть: зависшее чтение карт не повторяется", _ => CardsBusy()),
            ("фразы: что именно выключается", _ => ShutdownPhrases()),
            ("шлюз: страница входа прокси в другой кодировке", _ => ProxyPage()),
            ("фразы: клавиатура и принтер", _ => PrinterPhrases()),
            ("фразы: компьютер не видит наушники", _ => HeadphonePhrases()),
            ("наушники: понятная проверка и подсказка", _ => HeadphoneWording()),
            ("шлюз: куда уходят фразы после запрета", ClosedGate),
            ("нейросеть: понятный вопрос и ответ", GateWording),
            ("нейросеть: нет доступа к настройкам", GateFileWording),
        })
            check(name, () => { Directory.CreateDirectory(dir); body(dir); });
    }

    static void Files(string dir)
    {
        string file = Path.Combine(dir, "brain.json"), gateFile = Path.Combine(dir, "gate.json");
        Brain Load() => new(file, (x, _) => x, (x, _) => x);
        Check(!Load().Unavailable, "первый запуск");
        foreach (string bad in new[] { "", "{", "null", "{}", "[]" })
        {
            File.WriteAllText(file, bad);
            File.WriteAllText(gateFile, bad);
            Check(Load().Unavailable && !new Gate(gateFile).Open, "повреждение «" + bad + "»");
        }
        File.WriteAllText(gateFile, "{\"Agreed\":\"true\"}");
        Check(!new Gate(gateFile).Open, "неверный тип согласия");
        var brain = Load();
        brain.Use("https://example.org", "тест", "abc");
        brain.Save();
        Check(Load().Host == "example.org", "кириллица и пробелы, замена файла");
        var gate = new Gate(gateFile);
        gate.Allow(true);
        var other = new Gate(gateFile);
        Check(other.Agreed == true, "разрешение в другом окне");
        other.Allow(false);
        Check(gate.Choose("пример").Intent == Intent.Unknown && gate.Agreed == false, "отказ в другом окне");
        string path = Path.Combine(dir, "lock");
        using (Kit.Alone(path, 0)) Refused(() => Kit.Alone(path, 0).Dispose(), "второй замок");
        string folder = Directory.CreateDirectory(Path.Combine(dir, "Temp")).FullName;
        var temp = new Temp(folder, TimeSpan.Zero);
        string first = Path.Combine(folder, "старый"), second = Path.Combine(folder, "новый");
        File.WriteAllText(first, "1");
        Check(temp.Look().Files == 1, "список перед вопросом");
        File.WriteAllText(second, "2");
        temp.Set("user", Temp.Clean, (_, _) => { });
        Check(!File.Exists(first) && File.Exists(second), "новый файл сохранён");
    }

    sealed class Setting : Change
    {
        public string Value = "A";
        public override string Name => "test";
        public override bool Fits(string target, string state) => true;
        public override string Read(string target) => Value;
        public override void Set(string target, string state, Action<int, string> started) => Value = state;
        public override string Say(string target, string state) => state;
    }

    static void Undo(string dir)
    {
        var setting = new Setting();
        var log = new Journal(Path.Combine(dir, "journal.jsonl"));
        var engine = new Engine(log, new[] { setting }, (_, _, _, _) => { });
        engine.Apply(new Plan(setting, "x", "B", "?"), _ => true);
        log.Load();
        Outcome race = engine.Undo(_ => { setting.Value = "C"; return true; }, _ => { });
        Check(race.End == End.Blocked && setting.Value == "C", "изменение во время вопроса");
        Check(engine.Undo(_ => true, _ => { }).End == End.Done && setting.Value == "A", "повторная отмена");
        log.Begin(setting.Name, "x", "A", "B");
        Outcome unfinished = engine.Undo(_ => true, _ => { });
        Check(unfinished.End == End.Blocked, "незавершённый шаг");
        Check(unfinished.Said.StartsWith("Прошлое действие ещё не закончено. Подожди", StringComparison.Ordinal),
            "объяснили, почему отмена пока недоступна");
    }

    static void CardsBusy()
    {
        using var entered = new ManualResetEvent(false);
        using var finish = new ManualResetEvent(false);
        using var returned = new ManualResetEvent(false);
        int calls = 0;
        Exception? failure = null;

        var worker = new Thread(() =>
        {
            try
            {
                try
                {
                    NetworkWait.Run(() => NetLook.ReadCardsOnce(() =>
                    {
                        Interlocked.Increment(ref calls);
                        entered.Set();
                        finish.WaitOne(5000);
                        return 1;
                    }), 10000, stopped: () => entered.WaitOne(0));
                    failure = new Exception("ожидание не остановилось");
                }
                catch (StopException) { }
            }
            catch (Exception e) { failure = e; }
            finally { returned.Set(); }
        }) { IsBackground = true };

        worker.Start();
        try
        {
            Check(entered.WaitOne(3000), "Windows начала читать карты");
            Check(returned.WaitOne(3000), "ожидание закончилось раньше чтения");
            Check(failure == null, failure?.Message ?? "ошибка ожидания");

            for (int i = 0; i < 3; i++)
                Refused(() => NetLook.ReadCardsOnce(() =>
                {
                    Interlocked.Increment(ref calls);
                    return 2;
                }), "повторное чтение остановлено");

            Check(Volatile.Read(ref calls) == 1, "осталось одно чтение карт");
        }
        finally
        {
            finish.Set();
            worker.Join(3000);
        }

        bool available = SpinWait.SpinUntil(() =>
        {
            try { return NetLook.ReadCardsOnce(() => 3) == 3; }
            catch (TropoException) { return false; }
        }, 3000);
        Check(available, "закончившееся чтение освободило место");

        Refused(() => NetLook.ReadCardsOnce<int>(() =>
            throw new TropoException("Ошибка Windows.")), "ошибка чтения");
        Check(NetLook.ReadCardsOnce(() => 4) == 4, "после ошибки карты снова доступны");
    }

    static void ShutdownPhrases()
    {
        foreach (string phrase in new[]
        {
            "постоянно отключается интернет",
            "внезапно отключается интернет",
            "интернет сам отключается",
            "компьютер постоянно теряет интернет",
            "само отключается интернет",
        })
            Check(Words.Read(phrase).Intent == Intent.Net, phrase);

        foreach (string phrase in new[]
        {
            "компьютер не выключается",
            "ноутбук не перезагружается",
            "не выключается компьютер",
            "не отключается ноутбук",
            "компьютер не выключается сам",
            "постоянно выключается монитор",
            "само выключается приложение",
            "приложение выключается само",
            "само не выключается",
            "не выключается само",
        })
            Check(Words.Read(phrase).Intent != Intent.Shutdown, phrase);

        foreach (string phrase in new[]
        {
            "компьютер сам выключается",
            "ноутбук внезапно отключается",
            "комп постоянно сам перезагружается",
            "ПК вырубается",
            "выключается компьютер",
            "перезагружается сам ноутбук",
            "сам выключается",
            "выключается сам",
            "само выключается",
            "выключается само",
            "само отключается",
            "перезагружается само",
            "Само выключается!",
        })
            Check(Words.Read(phrase).Intent == Intent.Shutdown, phrase);
    }

    static void ProxyPage()
    {
        // «Вход» в Windows-1251. Как UTF-8 эти байты не читаются.
        byte[] page = { 0xc2, 0xf5, 0xee, 0xe4 };
        int opened = 0;

        Stream Open()
        {
            opened++;
            return new MemoryStream(page);
        }

        var headers = new WebHeaderCollection();
        GateAnswer answer = Gate.Take(HttpStatusCode.ProxyAuthenticationRequired,
            Open, page.Length, headers);

        Check(answer.Code == 407 && answer.Body == "", "сохранился код входа прокси");
        Check(opened == 0, "страницу входа даже не открывали");

        Refused(() => Gate.Take(HttpStatusCode.OK, Open, page.Length, headers),
            "обычный повреждённый ответ по-прежнему отклоняется");
        Check(opened == 1, "обычный ответ читается");

        byte[] good = Encoding.UTF8.GetBytes("{}");
        headers["Retry-After"] = "15";
        GateAnswer normal = Gate.Take(HttpStatusCode.OK,
            () => new MemoryStream(good), good.Length, headers);
        Check(normal.Code == 200 && normal.Body == "{}" && normal.Wait == 15,
            "текст и заголовки обычного ответа сохранены");
    }

    static void PrinterPhrases()
    {
        foreach (string phrase in new[]
        {
            "клавиатура не печатает",
            "у меня клавиатура не печатает",
            "не печатает клавиатура",
            "в браузере не печатает",
        })
            Check(Words.Read(phrase).Intent != Intent.Printer, phrase);

        foreach (string phrase in new[]
        {
            "принтер не печатает",
            "не печатает принтер",
            "проблема с принтером",
            "печать не идёт",
            "не печатает",
            "Не печатает!",
        })
            Check(Words.Read(phrase).Intent == Intent.Printer, phrase);
    }

    static void HeadphonePhrases()
    {
        foreach (string phrase in new[]
        {
            "компьютер наушники не видит",
            "наушники не видит",
            "ноутбук гарнитуру не видит",
            "компьютер не видит наушники",
            "не видит гарнитуру",
            "наушники не видны",
            "наушники не подключаются",
        })
            Check(Words.Read(phrase).Intent == Intent.Headphones, phrase);

        Check(Words.Read("в наушниках нет звука").Intent == Intent.Sound,
            "обычная проверка звука осталась");
    }

    sealed class HeadphoneChecks : IChecks
    {
        public int? Bluetooth() => 3;
        public int? Outputs() => 2;
        public bool? Printing() => throw new InvalidOperationException();
        public int? Printers() => throw new InvalidOperationException();
        public int? UsbDisks() => throw new InvalidOperationException();
        public int? Removable() => throw new InvalidOperationException();
        public int? Width() => throw new InvalidOperationException();
        public int? Scale() => throw new InvalidOperationException();
        public bool? Unexpected() => throw new InvalidOperationException();
        public bool? OnBattery() => throw new InvalidOperationException();
    }

    static void HeadphoneWording()
    {
        var diagnosis = new Diagnosis(new HeadphoneChecks());
        string lastStep = "";
        Finding finding = diagnosis.Look(Intent.Headphones, step => lastStep = step);

        Check(lastStep == "2. Сколько устройств сейчас могут воспроизводить звук",
            "понятно, что проверяем на втором шаге");
        Check(finding.Said.Contains("Устройств Bluetooth: 3.")
            && finding.Said.Contains("Устройств, на которых можно слушать звук: 2.")
            && finding.Said.Contains("Не смог определить, есть ли среди них твои наушники."),
            "оба числа сохранены, наличие наушников не угадываем");
        Check(finding.Said.Contains("проверь, до конца ли вставлен штекер")
            && finding.Said.Contains("включи на них режим подключения")
            && finding.Said.Contains("выбери их в настройках Bluetooth"),
            "есть подсказки для проводных и беспроводных наушников");
        Check(!finding.Said.Contains("сопряжения")
            && !finding.Said.Contains("активных выходов")
            && !finding.Said.Contains("—"),
            "без непонятных выражений и длинных тире");
        Check(finding.Plan == null && finding.Window?.Name == Window.Bluetooth.Name,
            "только предложение открыть настройки Bluetooth");
    }

    static void Network()
    {
        Check(Words.Yes(" ДА ") && Words.Yes("lf") && Words.Yes("yes") && !Words.Yes("да?") && !Words.Yes("да\nнет"), "явное согласие");
        var bytes = Encoding.UTF8.GetBytes("я😀");
        Check(NetworkWait.Read(new MemoryStream(bytes), bytes.Length, 3) == "я😀", "UTF-8 на границе");
        Check(Text.Limit(new string('а', 499) + "😀", 500).Length == 499, "эмодзи на границе");
        Refused(() => NetworkWait.Read(new MemoryStream(bytes), 10, 3), "обрыв");
        Refused(() => NetworkWait.Read(new MemoryStream(bytes), -1, 2), "слишком большой ответ");
        const string answer = """{"choices":[{"finish_reason":"stop","message":{"content":"{\"action\":\"sound\"}"}}]}""";
        Check(Brain.Parse(answer).Intent == Intent.Sound, "целый ответ");
        Refused(() => Brain.Parse(answer.Replace("stop", "length")), "незавершённый ответ");
        var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1/");
        request.Timeout = 100;
        Refused(() => NetworkWait.Receive(request, () => { Thread.Sleep(1000); return 0; }), "общий тайм-аут");
        var doctor = new NetDoctor(new Services(), new CardSwitch(), new Lease(), new Dns(), new Proxy());
        var facts = new NetFacts { Web = Answer.ProxyLogin, Direct = Answer.Ok, Proxy = true, Through = true };
        facts.Cards.Add(new Card { Linked = true, Address = true });
        Finding login = doctor.Look(facts);
        Check(login.Plan == null, "при запросе входа прокси оставляем");
        Check(login.Said == "Для выхода в интернет нужно войти на прокси-сервер. Если это рабочий компьютер, обратись к администратору.",
            "объяснили, зачем нужен вход и к кому обратиться");
        facts.Web = Answer.None;
        Check(doctor.Look(facts).Plan?.Change is Proxy, "неработающий прокси");
        var clock = Stopwatch.StartNew();
        NetworkWait.Cancelled = () => clock.ElapsedMilliseconds >= 50;
        request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1/");
        try { Refused(() => NetworkWait.Receive(request, () => { Thread.Sleep(1000); return 0; }), "остановка во время ожидания"); }
        finally { NetworkWait.Cancelled = null; }
    }

    sealed class Dialog : IScreen
    {
        public string Last = "", Question = "";
        public bool Accept;

        public void Say(string text, Tone tone = Tone.Plain) => Last = text;
        public void Busy(string text) { }

        public bool Agree(string question)
        {
            Question = question;
            return Accept;
        }

        public string? Line(string prompt) => null;
        public string Secret(string prompt) => "";
    }

    static void ClosedGate(string dir)
    {
        string home = Directory.CreateDirectory(Path.Combine(dir, "Закрытый шлюз")).FullName;
        var screen = new Dialog();
        var brain = new Brain(Path.Combine(home, "brain.json"), (x, _) => x, (x, _) => x);
        var engine = new Engine(new Journal(Path.Combine(home, "journal.jsonl")),
            Array.Empty<Change>(), (_, _, _, _) => { });
        int requests = 0;
        var gate = new Gate(Path.Combine(home, "gate.json"), send: (_, _, _, _) =>
        {
            requests++;
            return new GateAnswer { Code = 403 };
        });

        gate.Allow(true);
        var talk = new Talk(screen, engine, null!, null!, null!, null!, brain, null!, gate: gate);
        talk.Hear("куда уходят мои фразы?");
        Check(screen.Last.Contains("через наш сервер к сторонней нейросети"),
            "до запрета рассказали об отправке");
        Check(screen.Last.Contains("Прости, назвать её не могу.")
            && !screen.Last.Contains("Какой, не говорю."),
            "мягкий ответ без названия поставщика");
        Check(requests == 0, "вопрос о данных разбирается на компьютере");

        Check(gate.Choose("пример").Intent == Intent.Unknown, "сервер отказал");
        Check(requests == 1 && gate.Agreed == true && !gate.Open,
            "согласие осталось, шлюз закрыт");

        talk.Hear("куда уходят мои фразы?");
        Check(screen.Last.Contains("нейросеть сейчас не спрашиваю")
            && !screen.Last.Contains("к сторонней нейросети"),
            "после запрета не обещаем отправку");

        talk.Hear("зюзя бубука");
        Check(requests == 1, "закрытый шлюз больше не спрашиваем");
    }

    static void GateWording(string dir)
    {
        string home = Directory.CreateDirectory(Path.Combine(dir, "Вопрос о нейросети")).FullName;
        var screen = new Dialog { Accept = true };
        var brain = new Brain(Path.Combine(home, "brain.json"), (x, _) => x, (x, _) => x);
        var engine = new Engine(new Journal(Path.Combine(home, "journal.jsonl")),
            Array.Empty<Change>(), (_, _, _, _) => { });
        var gate = new Gate(Path.Combine(home, "gate.json"),
            send: (_, _, _, _) => throw new Exception("при подключении отправлять фразы рано"));

        var talk = new Talk(screen, engine, null!, null!, null!, null!, brain, null!, gate: gate);
        const string details = "Наш сервер получит код, по которому узнаёт этот компьютер.";

        Check(Gate.Question.Contains(details)
            && Gate.Question.Contains("сторонней нейросети")
            && Gate.Question.Contains("забудь ключ")
            && !Gate.Question.Contains("отпечаток"),
            "первый вопрос объясняет, что получит сервер");

        talk.Hear("ключ");
        Check(screen.Question.Contains(details)
            && screen.Question.Contains("сторонняя нейросеть")
            && screen.Question.Contains("забудь ключ")
            && screen.Question.Contains("последние дела")
            && !screen.Question.Contains("отпечаток"),
            "подключение по команде объясняет то же самое");

        Check(gate.Agreed == true && gate.Talks == true
            && screen.Last == "Готово, теперь можем и поговорить. Выключить: «забудь ключ».",
            "после согласия объяснили, что теперь можем поговорить");
    }

    static void GateFileWording(string dir)
    {
        string home = Directory.CreateDirectory(Path.Combine(dir, "Закрытый файл шлюза")).FullName;
        string file = Path.Combine(home, "gate.json");
        var gate = new Gate(file);
        gate.Allow(false);

        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try
            {
                gate.Allow(true);
                throw new Exception("удалось изменить занятый файл");
            }
            catch (TropoException e)
            {
                Check(e.Message == "Не могу прочитать настройки нейросети. Проверь, есть ли доступ к файлу gate.json.",
                    "понятное объяснение ошибки чтения");
            }
        }

        Check(new Gate(file).Agreed == false, "старое решение сохранено");
    }

    static void Forget(string dir)
    {
        var screen = new Dialog();
        string file = Path.Combine(dir, "brain.json");
        var brain = new Brain(file, (x, _) => x, (x, _) => x);
        var engine = new Engine(new Journal(Path.Combine(dir, "empty")), Array.Empty<Change>(), (_, _, _, _) => { });
        brain.Use("http://127.0.0.1:9/v1", "m", "k");
        brain.Save();
        // На месте папки шлюза обычный файл. Записать отказ невозможно.
        var gate = new Gate(Path.Combine(file, "gate.json"));
        var talk = new Talk(screen, engine, null!, null!, null!, null!, brain, null!, gate: gate);
        talk.Hear("забудь ключ");
        Check(screen.Last != "" && brain.Ready && File.Exists(file), "сбой записи отказа сохраняет ключ");
        File.WriteAllText(file, "");
        brain.Load();
        talk.Hear("непонятная фраза");
        Check(screen.Last.Contains("Фразу не отправил"), "повреждённый ключ не переключает сервис");
    }
}
