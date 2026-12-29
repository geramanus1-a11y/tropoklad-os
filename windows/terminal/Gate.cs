using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Tropo.Terminal;

/// <summary>Что ответил шлюз. Код ноль: связи нет.</summary>
public sealed class GateAnswer
{
    public int Code;
    public string Body = "";
    public DateTimeOffset? Date;
    public int Wait;
}

/// <summary>
/// Нейросеть без ключа и настроек, через наш сервер. Спрашиваем её, только когда Тропо сам не понял фразу, и только с разрешения человека.
/// Она выбирает одно действие из списка. Верим ей не больше, чем любой другой: незнакомое слово значит «не понял».
/// Компьютер узнают по подписи: пара ключей создаётся здесь, секрет лежит под DPAPI и наружу не уходит.
/// </summary>
public sealed class Gate
{
    public static readonly Uri Home = new("https://tropo.abuzai.codes");
    const string PermissionDetails = "Наш сервер получит код, по которому узнаёт этот компьютер. Выключить можно командой «забудь ключ».";
    public const string Question = "Сам не понял. Отправлять эту и следующие непонятные фразы через наш сервер к сторонней нейросети? " + PermissionDetails;
    internal const string ConnectQuestion = "Подключить нейросеть без ключа? Непонятные фразы пойдут через наш сервер к сторонней нейросети. " + PermissionDetails;
    public const string TalkQuestion = "Отвечать мне поможет сторонняя нейросеть, вопросы пойдут к ней через наш сервер. Можно? "
        + "Уйдут твои фразы, конец этого разговора, последние дела, мои заметки о тебе, время и нагрузка компьютера, а ещё файл, который пишу по твоей просьбе. "
        + "Похожее на пароли и ключи вырежу. " + PermissionDetails;
    internal const int MaxTalk = 24000;
    const string Away = "Нейросеть сейчас не отвечает, работаю без неё.";
    const int MaxAnswer = 64 * 1024, MaxBits = 26;
    const long MaxCount = 1L << 53;   // больше честный счёт не бывает, а long переполнился бы

    static readonly Dictionary<string, Intent> Actions = new()
    {
        ["check"] = Intent.Check, ["sound"] = Intent.Sound, ["internet"] = Intent.Net, ["space"] = Intent.Space, ["clean_temp"] = Intent.Clean, ["install"] = Intent.Install,
        ["undo"] = Intent.Undo, ["history"] = Intent.History, ["show_sound"] = Intent.Show, ["about"] = Intent.About, ["none"] = Intent.Unknown,
    };

    /// <summary>То, что переживает перезапуск.</summary>
    sealed class State
    {
        public bool? Agreed { get; set; }
        public bool? Talks { get; set; }
        public string Key { get; set; } = "";
        public bool Guest { get; set; }
        /// <summary>Номер последнего запроса. Пишем до отправки: повтор номера шлюз примет за украденный ключ.</summary>
        public long Count { get; set; }
        /// <summary>На сколько секунд часы шлюза впереди наших.</summary>
        public long Shift { get; set; }
        public long Until { get; set; }
        public string Why { get; set; } = "";
    }

    sealed class DeadKeyException : TropoException { public DeadKeyException() : base(Away) { } }

    sealed class PuzzleException : TropoException
    {
        public PuzzleException(int bits) : base(Away) => Bits = bits;
        public int Bits { get; }
    }

    readonly string _file;
    readonly Func<string, string, IDictionary<string, string>, byte[], GateAnswer> _send;
    readonly Func<DateTimeOffset> _now;
    readonly Func<byte[], byte[]> _protect, _unprotect;
    State _s = new();
    bool _shut, _deaf, _reborn;
    long _pause, _solved, _stopAt = long.MinValue;
    bool _stopSeen, _stopHas;

    public Gate(string file, Uri? address = null, Func<string, string, IDictionary<string, string>, byte[], GateAnswer>? send = null, Func<DateTimeOffset>? now = null)
    {
        _file = file;
        address ??= Home;
        if (address.Scheme != Uri.UriSchemeHttps && !address.IsLoopback) throw new ArgumentException("Шлюз только по https.");
        _send = send ?? ((method, path, headers, body) => Web(new Uri(address, path), method, headers, body));
        _now = now ?? (() => DateTimeOffset.UtcNow);
        byte[] salt = Encoding.UTF8.GetBytes("tropo-gate");
        _protect = data => ProtectedData.Protect(data, salt, DataProtectionScope.CurrentUser);
        _unprotect = data => ProtectedData.Unprotect(data, salt, DataProtectionScope.CurrentUser);
        Load();
    }

    internal string FilePath => _file;
    /// <summary>Ещё не спрашивали: null.</summary>
    public bool? Agreed => _s.Agreed;
    /// <summary>Согласие на разговор через наш сервер. Ещё не спрашивали: null.</summary>
    public bool? Talks => _s.Talks;
    /// <summary>Можно ли сейчас спрашивать. Шлюз не пустил: молчим до следующего запуска.</summary>
    public bool Open => !_shut && !Unavailable && _s.Agreed != false;

    public void Allow(bool yes) => Allow(yes, null);

    internal void Allow(bool yes, Action? saveBrain)
    {
        if (!yes) MarkStop();
        else ReadStop();
        try
        {
            using FileStream alone = Alone(yes ? 3 : 10);
            Load();
            if (_deaf) throw new TropoException("Не могу прочитать настройки нейросети. Проверь, есть ли доступ к файлу gate.json.");
            bool? previous = _s.Agreed, talks = _s.Talks;
            bool missing = !Unavailable && previous == null && talks == null;
            _s.Agreed = yes;
            if (!yes) _s.Talks = false;
            try { Save(); Unavailable = false; }
            catch { Load(); throw; }
            if (saveBrain == null) return;
            try { saveBrain(); }
            catch
            {
                // Пока держим gate.json.lock, никто не мог передумать в другом окне.
                try
                {
                    if (missing) File.Delete(_file);
                    else { _s.Agreed = previous; _s.Talks = talks; Save(); }
                }
                finally { Load(); }
                throw;
            }
        }
        finally
        {
            if (!yes) ClearStop();
        }
    }

    public void AllowTalk(bool yes)
    {
        if (!yes) MarkStop();
        else ReadStop();
        try
        {
            using FileStream alone = Alone(yes ? 3 : 10);
            Load();
            if (_deaf) throw new TropoException(
                "Не могу прочитать настройки нейросети. Проверь, есть ли доступ к файлу gate.json.");
            _s.Talks = yes;
            if (yes) _s.Agreed = true;
            try { Save(); Unavailable = false; }
            catch { Load(); throw; }
        }
        finally
        {
            if (!yes) ClearStop();
        }
    }

    public Wish Choose(string phrase)
    {
        // Похожее на пароль вырезаем: серверу оно ни к чему.
        string clean = Text.Limit(Malysh.Memory.Hide(phrase), 500);
        string text = Exchange("/v1/vybor", () => Json(new() { ["fraza"] = clean, ["umeyu"] = Actions.Keys.ToArray() }), false);
        return text == "" ? new(Intent.Unknown) : Parse(Read(text) ?? new());
    }

    /// <summary>Разговор с инструментами через наш сервер. Возвращает сырой ответ или пустоту, если спрашивать нельзя.</summary>
    /// <remarks>Тело запроса не длиннее MaxTalk байт собирает Chat, а для мыши 46000 байт собирает Work.</remarks>
    public string Converse(Dictionary<string, object> request, bool patient = false)
    {
        request["model"] = "tropo";
        string body = Json(request);
        return Exchange("/v1/chat/completions", () => body, true, patient);
    }

    string Exchange(string path, Func<string> body, bool talk, bool patient = false)
    {
        if (_shut) return "";
        var previous = NetworkWait.Cancelled;
        NetworkWait.Cancelled = () => StopRequested() || previous?.Invoke() == true;
        FileStream? alone = null;
        try
        {
            alone = Alone(3);
            Load();   // вторая копия Тропо могла за это время сходить к шлюзу
            if (Unavailable || _s.Agreed != true || talk && _s.Talks != true) return "";   // пока ждали, человек мог передумать в другом окне
            long now = Local();
            if (_s.Until > now && _s.Until - now <= 172800) throw new TropoException(_s.Why);
            if (_pause > now && _pause - now <= 3600) throw new TropoException($"Слишком часто спрашиваю нейросеть. Подожди {_pause - now} с.");
            string data = body();
            bool Pause(int wait)
            {
                alone?.Dispose();
                alone = null;
                for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < wait * 1000L;)
                {
                    NetworkWait.Check();
                    Thread.Sleep(50);
                }
                NetworkWait.Check();
                alone = Alone(3);
                Load();
                return !(Unavailable || _s.Agreed != true || talk && _s.Talks != true);
            }
            while (true)
            {
                try
                {
                    using CngKey key = Key();
                    if (!_s.Guest) Join(key);
                    return AskText(key, "POST", path, _ => data, patient, Pause);
                }
                catch (DeadKeyException) when (!_reborn)
                {
                    _reborn = true;
                    (_s.Key, _s.Guest, _s.Count) = ("", false, 0);
                    Save();
                }
                catch (TropoException) when (_shut) { return ""; }
            }
        }
        finally
        {
            alone?.Dispose();
            NetworkWait.Cancelled = previous;
            _stopAt = long.MinValue;
            _stopHas = false;
            _stopSeen = false;
        }
    }

    public static Wish Parse(Dictionary<string, object> answer)
    {
        if (!(answer.TryGetValue("dejstvie", out object action) && action is string word && Actions.TryGetValue(word, out Intent intent))) return new(Intent.Unknown);
        if (intent != Intent.Install) return new(intent);
        string name = answer.TryGetValue("nazvanie", out object value) && value is string given ? Programs.Query(given.ToLowerInvariant()) : "";
        return name == "" ? new(Intent.Unknown) : new(Intent.Install, name);
    }

    // ---------- запросы

    void Join(CngKey key)
    {
        byte[] open = Der(key);
        string komp = Hex(Sha(open));
        var card = new Dictionary<string, object> { ["pem"] = Pem(open), ["imya"] = "Windows", ["zhelezo"] = Hardware(MachineGuid(), Sid()) };
        int bits = 0;
        for (int round = 0; ; round++)
        {
            try
            {
                Ask(key, "POST", "/v1/gost", time =>
                {
                    if (bits > 0)
                    {
                        card["rabota"] = Solve(komp, time, bits).ToString(CultureInfo.InvariantCulture);
                        _solved = time;
                    }
                    return Json(card);
                });
                _s.Guest = true;
                Save();
                return;
            }
            catch (PuzzleException puzzle) when (round < 2 && puzzle.Bits is > 0 and <= MaxBits) { bits = puzzle.Bits; }
        }
    }

    /// <summary>Один вопрос шлюзу. Повторяет, только если разошлись часы или номер, и каждую причину по разу.</summary>
    Dictionary<string, object> Ask(CngKey key, string method, string path, Func<long, string> body) => Read(AskText(key, method, path, body)) ?? new();

    string AskText(CngKey key, string method, string path, Func<long, string> body, bool patient = false, Func<int, bool>? pause = null)
    {
        bool clock = false, count = false;
        int rates = 0;
        while (true)
        {
            // Решённая задача годится один раз: для второй нужна другая секунда.
            NetworkWait.Check();
            for (var clockWait = Stopwatch.StartNew(); Local() + _s.Shift == _solved; Thread.Sleep(50))
            {
                NetworkWait.Check();
                if (clockWait.ElapsedMilliseconds > 2000) throw new TropoException("Проверь часы Windows и повтори просьбу.");
            }
            long time = Local() + _s.Shift;
            byte[] data = method == "GET" ? new byte[0] : Encoding.UTF8.GetBytes(body(time));
            if (_s.Count >= MaxCount) throw new TropoException(Away);
            _s.Count++;
            Save();
            GateAnswer answer = _send(method, path, Headers(key, method, path, time, _s.Count, data), data);
            Dictionary<string, object>? said = Read(answer.Body);
            if (answer.Code == 200 && said != null) return answer.Body;
            Dictionary<string, object>? error = said != null && said.TryGetValue("error", out object inner) ? inner as Dictionary<string, object> : null;
            object? Field(string name) => error != null && error.TryGetValue(name, out object value) || said != null && said.TryGetValue(name, out value) ? value : null;
            string code = Field("code") as string ?? "", message = Clean(Field("message") as string);
            switch (answer.Code, code)
            {
                case (401, "clock") when !clock && answer.Date is { } date:
                    clock = true;
                    _s.Shift = date.ToUnixTimeSeconds() - Local();
                    Save();
                    continue;
                case (409, "schet" or "replay") when !count:
                    count = true;
                    if (Field("schet") is int or long or decimal && Convert.ToDecimal(Field("schet"), CultureInfo.InvariantCulture) is var last && last > 0 && last < MaxCount) _s.Count = Math.Max(_s.Count, (long)last);
                    Save();
                    continue;
                case (401, "asleep") or (409, "used"): throw new DeadKeyException();
                case (428, _): throw new PuzzleException(Field("bit") is int bits ? bits : 0);
                case (429, "rate_limit"):
                    int rest = Math.Max(1, Math.Min(3600, answer.Wait));
                    if (patient && rates < 2)
                    {
                        rates++;
                        int wait = Math.Max(1, Math.Min(15, rest));
                        if (pause != null)
                        {
                            if (!pause(wait)) return "";
                        }
                        else
                        {
                            for (var sleep = Stopwatch.StartNew(); sleep.ElapsedMilliseconds < wait * 1000L;)
                            {
                                NetworkWait.Check();
                                Thread.Sleep(50);
                            }
                        }
                        NetworkWait.Check();
                        continue;
                    }
                    _pause = Local() + rest;
                    throw new TropoException($"Слишком часто спрашиваю нейросеть. Подожди {rest} с.");
                case (429, _):
                    _s.Until = Local() + Math.Max(60, Math.Min(172800, answer.Wait));
                    // Время называем местное: шлюз не знает, где человек.
                    // Секунды округляем вверх: иначе в названную минуту ещё рано. Сервер срока не сказал: не выдумываем.
                    DateTime open = DateTimeOffset.FromUnixTimeSeconds((_s.Until + 59) / 60 * 60).LocalDateTime;
                    string when = answer.Wait <= 0 ? "Попробуй позже."
                        : "Снова смогу " + (answer.Wait >= 86400 ? open.ToString("dd.MM", CultureInfo.InvariantCulture) + " " : "") + "в " + open.ToString("HH:mm", CultureInfo.InvariantCulture) + ".";
                    _s.Why = code == "daily_quota" || message == "" ? $"На сегодня вопросы к нейросети кончились. {when} Программы, звук и починка работают и без неё." : message;
                    Save();
                    throw new TropoException(_s.Why);
                case (407, _): throw new TropoException(NetworkWait.ProxyLogin);
                case (403, _):
                    _shut = true;
                    throw new TropoException(Away);
                default: throw new TropoException(Away);
            }
        }
    }

    static Dictionary<string, string> Headers(CngKey key, string method, string path, long time, long count, byte[] body)
    {
        string komp = Hex(Sha(Der(key))), print = Hex(Sha(body));
        using var signer = new ECDsaCng(key) { HashAlgorithm = CngAlgorithm.Sha256 };
        return new()
        {
            ["X-Tropo-Komp"] = komp, ["X-Tropo-Vremya"] = time.ToString(CultureInfo.InvariantCulture), ["X-Tropo-Schet"] = count.ToString(CultureInfo.InvariantCulture), ["X-Tropo-Telo"] = print,
            ["X-Tropo-Podpis"] = Convert.ToBase64String(Signature(signer.SignData(Encoding.UTF8.GetBytes(Lines(method, path, komp, time, count, print))))),
        };
    }

    static GateAnswer Web(Uri address, string method, IDictionary<string, string> headers, byte[] body)
    {
        var request = (HttpWebRequest)WebRequest.Create(address);
        request.Method = method;
        request.UserAgent = "Tropo";
        request.Timeout = request.ReadWriteTimeout = 60000;
        request.AllowAutoRedirect = false;
        request.KeepAlive = false;   // в России соединение с зарубежным сервером замирает после десятка килобайт: на каждую фразу новое
        if (address.IsLoopback) request.Proxy = null;
        foreach (KeyValuePair<string, string> header in headers) request.Headers[header.Key] = header.Value;
        return NetworkWait.Receive(request, () =>
        {
            request.ServicePoint.Expect100Continue = false;
            try
            {
                if (method != "GET")
                {
                    request.ContentType = "application/json";
                    using Stream stream = request.GetRequestStream();
                    stream.Write(body, 0, body.Length);
                }
                using var response = (HttpWebResponse)request.GetResponse();
                return Take(response);
            }
            catch (WebException e)
            {
                using var response = e.Response as HttpWebResponse;
                return response == null ? new GateAnswer() : Take(response);
            }
            catch (IOException) { return new GateAnswer(); }
        });
    }

    static GateAnswer Take(HttpWebResponse response) =>
        Take(response.StatusCode, response.GetResponseStream, response.ContentLength, response.Headers);

    internal static GateAnswer Take(HttpStatusCode status, Func<Stream> open, long length, WebHeaderCollection headers)
    {
        // Страницу входа присылает прокси. Она может быть в любой кодировке.
        if (status == HttpStatusCode.ProxyAuthenticationRequired)
            return new GateAnswer { Code = 407 };

        using Stream stream = open();
        string text = NetworkWait.Read(stream, length, MaxAnswer);
        return new GateAnswer
        {
            Code = (int)status, Body = text,
            Date = DateTimeOffset.TryParse(headers["Date"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date) ? date : null,
            Wait = int.TryParse(headers["Retry-After"], NumberStyles.None, CultureInfo.InvariantCulture, out int wait) ? wait : 0,
        };
    }

    // ---------- подпись. Всё ниже проверено на примере разработчика шлюза

    static readonly byte[] Start = { 0x30, 0x59, 0x30, 0x13, 0x06, 0x07, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x02, 0x01, 0x06, 0x08, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x03, 0x01, 0x07, 0x03, 0x42, 0x00, 0x04 };

    /// <summary>Открытая половина: начало у P-256 всегда одно, за ним X и Y по 32 байта. У Windows они лежат после восьми байт заголовка.</summary>
    static byte[] Der(CngKey key) => Der(key.Export(CngKeyBlobFormat.EccPublicBlob).Skip(8).Take(64).ToArray());
    public static byte[] Der(byte[] xy) => Start.Concat(xy).ToArray();

    public static string Pem(byte[] der)
    {
        string text = Convert.ToBase64String(der);
        return "-----BEGIN PUBLIC KEY-----\n" + string.Concat(Enumerable.Range(0, (text.Length + 63) / 64).Select(i => text.Substring(i * 64, Math.Min(64, text.Length - i * 64)) + "\n")) + "-----END PUBLIC KEY-----\n";
    }

    /// <summary>Windows отдаёт r и s подряд, а шлюз ждёт DER.</summary>
    public static byte[] Signature(byte[] raw)
    {
        IEnumerable<byte> Number(IEnumerable<byte> part)
        {
            byte[] digits = part.SkipWhile(b => b == 0).ToArray();
            if (digits.Length == 0 || digits[0] > 0x7f) digits = new byte[] { 0 }.Concat(digits).ToArray();
            return new byte[] { 2, (byte)digits.Length }.Concat(digits);
        }
        byte[] both = Number(raw.Take(raw.Length / 2)).Concat(Number(raw.Skip(raw.Length / 2))).ToArray();
        return new byte[] { 0x30, (byte)both.Length }.Concat(both).ToArray();
    }

    public static string Lines(string method, string path, string komp, long time, long count, string body) => string.Join("\n", "tropo1", method, path, komp, time.ToString(CultureInfo.InvariantCulture), count.ToString(CultureInfo.InvariantCulture), body);

    public static byte[] Sha(byte[] data)
    {
        using SHA256 sha = SHA256.Create();
        return sha.ComputeHash(data);
    }

    public static string Hex(byte[] data) => string.Concat(data.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));

    /// <summary>Перебирает числа, пока отпечаток не начнётся с нужного числа нулевых бит. Для шлюза это плата за вход, для человека меньше пары секунд.</summary>
    public static long Solve(string komp, long time, int bits)
    {
        using SHA256 sha = SHA256.Create();
        string start = $"{komp}:{time.ToString(CultureInfo.InvariantCulture)}:";
        var buffer = new byte[start.Length + 20];
        Encoding.ASCII.GetBytes(start, 0, start.Length, buffer, 0);
        for (long number = 0; ; number++)
        {
            if ((number & 1023) == 0) NetworkWait.Check();
            int size = start.Length + Encoding.ASCII.GetBytes(number.ToString(CultureInfo.InvariantCulture), 0, number == 0 ? 1 : (int)Math.Floor(Math.Log10(number)) + 1, buffer, start.Length);
            byte[] hash = sha.ComputeHash(buffer, 0, size);
            int zeros = 0;
            for (int i = 0; zeros == i * 8 && i < hash.Length; i++)
                for (int bit = 7; bit >= 0 && (hash[i] >> bit & 1) == 0; bit--) zeros++;
            if (zeros >= bits) return number;
        }
    }

    /// <summary>Отпечаток компьютера и учётной записи: у каждой свой ключ, и вытеснять друг друга они не должны. Сами номера наружу не уходят.</summary>
    public static string Hardware(string guid, string sid)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(guid));
        return Hex(hmac.ComputeHash(Encoding.UTF8.GetBytes("tropo-klyuch:" + sid)));
    }

    static string MachineGuid()
    {
        using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        return key?.GetValue("MachineGuid") as string ?? throw new TropoException(Away);
    }

    static string Sid()
    {
        using WindowsIdentity me = WindowsIdentity.GetCurrent();
        return me.User?.Value ?? throw new TropoException(Away);
    }

    // ---------- память

    CngKey Key()
    {
        if (_s.Key != "")
        {
            try { return CngKey.Import(_unprotect(Convert.FromBase64String(_s.Key)), CngKeyBlobFormat.EccPrivateBlob); }
            catch (Exception e) when (e is CryptographicException or FormatException) { }   // папку принесли с другого компьютера: здесь нужен свой ключ
        }
        CngKey key = CngKey.Create(CngAlgorithm.ECDsaP256, null, new CngKeyCreationParameters { ExportPolicy = CngExportPolicies.AllowPlaintextExport });
        (_s.Key, _s.Guest, _s.Count) = (Convert.ToBase64String(_protect(key.Export(CngKeyBlobFormat.EccPrivateBlob))), false, 0);
        Save();
        return key;
    }

    /// <summary>Запросы строго по одному на человека: терминал и малыш ждут друг друга. Программу убили, Windows отпустит файл сама.</summary>
    FileStream Alone(int seconds)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
        return Kit.Alone(_file + ".lock", seconds);
    }

    void MarkStop()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
            File.WriteAllText(_file + ".stop", "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    void ClearStop()
    {
        try { File.Delete(_file + ".stop"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        _stopAt = long.MinValue;
        _stopHas = false;
        _stopSeen = false;
    }

    /// <summary>В другом окне просят забыть ключ. Смотрим не чаще раза в полсекунды.</summary>
    internal bool StopRequested()
    {
        long now = Environment.TickCount;
        if (!_stopHas || unchecked(now - _stopAt) < 0 || unchecked(now - _stopAt) >= 500)
        {
            _stopAt = now;
            _stopHas = true;
            _stopSeen = ReadStop();
        }
        return _stopSeen;
    }

    bool ReadStop()
    {
        try
        {
            string file = _file + ".stop";
            if (!File.Exists(file)) return false;
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromMinutes(1))
            {
                File.Delete(file);
                return false;
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or NotSupportedException) { return false; }
    }

    public bool Unavailable { get; private set; }

    public void Load()
    {
        var fresh = new State();
        bool unavailable = false, deaf = false;
        try
        {
            string? text = null;
            SettingsFile.Patient(() => text = SettingsFile.Read(_file));
            if (text != null)
            {
                var json = new JavaScriptSerializer();
                if (json.DeserializeObject(text) is not Dictionary<string, object> fields)
                    throw new FormatException();
                // Не даём сериализатору преобразовать строку в согласие или округлить номер.
                var values = new Dictionary<string, object>(fields, StringComparer.OrdinalIgnoreCase);
                long Number(string name) => !values.TryGetValue(name, out var n) ? 0 :
                    n is int or long ? Convert.ToInt64(n) : throw new FormatException();
                string Text(string name) => !values.TryGetValue(name, out var s) ? "" : s as string ?? throw new FormatException();
                long count = Number("Count");
                values.TryGetValue("Guest", out var guest);
                bool? agreed = null;
                if (values.TryGetValue("Agreed", out var savedAgreed) && savedAgreed != null)
                {
                    if (savedAgreed is not bool yes) throw new FormatException();
                    agreed = yes;
                }
                bool? talks = null;
                if (values.TryGetValue("Talks", out var savedTalks) && savedTalks != null)
                {
                    if (savedTalks is not bool value) throw new FormatException();
                    talks = value;
                }
                if (agreed is null && talks is null || talks == true && agreed != true
                    || count < 0 || count > MaxCount || values.ContainsKey("Guest") && guest is not bool)
                    throw new FormatException();
                fresh = new State { Agreed = agreed, Talks = talks, Key = Text("Key"), Guest = guest is true,
                    Count = count, Shift = Number("Shift"), Until = Number("Until"), Why = Text("Why") };
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException or OverflowException or InvalidCastException or NullReferenceException) { unavailable = true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { unavailable = true; deaf = true; }
        if (unavailable) Unavailable = true;
        _deaf = deaf;
        _s = fresh;
        Unavailable = unavailable;
    }

    void Save()
    {
        try { SettingsFile.Save(_file, _s); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new TropoException("Не удалось сохранить gate.json. Проверь права и место на диске."); }
    }

    long Local() => _now().ToUnixTimeSeconds();
    static string Json(Dictionary<string, object> data) => new JavaScriptSerializer().Serialize(data);

    static Dictionary<string, object>? Read(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.TrimEnd().EndsWith("}", StringComparison.Ordinal)) return null;
        try { return new JavaScriptSerializer { MaxJsonLength = MaxAnswer }.DeserializeObject(text) as Dictionary<string, object>; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException or OverflowException or InvalidCastException) { return null; }
    }

    /// <summary>Слова шлюза показываем человеку, но только обычный короткий текст.</summary>
    static string Clean(string? text) => text == null ? "" : new string(text.Where(c => !char.IsControl(c)).Take(300).ToArray()).Trim();
}
