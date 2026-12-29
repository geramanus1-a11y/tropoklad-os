using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Tropo.Terminal.Malysh;

/// <summary>
/// Память малыша: разговор и короткие заметки о человеке, всё в %LOCALAPPDATA%\Tropo\memory.json.
/// Похожее на ключи и пароли сюда не попадает и к нейросети не уходит: <see cref="Hide"/> стоит на обоих входах.
/// Близнец src/tropo/malysh/memory.py.
/// </summary>
public sealed class Memory
{
    const int Keep = 60, Budget = 12000, Long = 700, Asked = 4000, Notes = 30, Note = 200;
    public const string Hidden = "[скрыто]";

    const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    static readonly Regex[] Secrets = new[]
    {
        @"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*",
        @"\bsk-[\w-]{12,}|\b(?:gh[pousr]|github_pat|hf|gsk|xox[abprs]|glpat|pplx|nvapi)[-_][\w-]{12,}|\bAIza[\w-]{30,}|\bAKIA[0-9A-Z]{16}",
        @"\btropo-[a-z2-7]{32}\b|\bTK-(?:[A-Z2-7]{4}-){3}[A-Z2-7]{4}\b",
        @"\beyJ[\w-]+\.[\w-]+\.[\w-]*",
        @"(?<=://)[^\s/:@]+:[^\s/@]+(?=@)",
        @"\b(?=[A-Za-z+/=]*\d)(?=[\d+/=]*[A-Za-z])[A-Za-z0-9+/=]{24,}",
        @"(?<!\d)(?:\d[ -]?){12,18}\d(?!\d)",
        @"\b(?:[a-z]{3,8}\s+){11,}[a-z]{3,8}\b",
    }.Select(p => new Regex(p, Any)).ToArray();

    // «пароль: …», «ключ это …», «пароль от вайфая qwerty123», «код из смс 4821»
    static readonly Regex[] Named =
    {
        new(@"((?:парол\w*|passw\w*|пин\W?код\w*|пин|токен\w*|token|секрет\w*|api.?key|ключ\w*|cvv|cvc)\s*(?:это|is|[:=—–-])\s*)(\S+)", Any),
        new(@"((?:парол\w*|passw\w*|пин\W?код\w*|пин|токен\w*|token|cvv|cvc|код\w* (?:из|подтвержд)\w*)(?:\s+[^\s\d]+){0,3}?\s+)(\S*\d\S*)", Any),
    };

    static readonly Regex Sensitive = new(@"парол|passw|\bпин\b|пин.?код|токен|token|\bключ(?!ев)|секретн|\bcvv|\bcvc|сид.?фраз", Any);

    readonly string _file;
    List<string[]> _turns = new();
    List<string> _notes = new();
    string _last = "";

    public Memory(string file)
    {
        _file = file;
        try
        {
            if (!File.Exists(file)) return;
            var data = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(File.ReadAllText(file, Encoding.UTF8));
            if (data.TryGetValue("turns", out object? rawTurns) && rawTurns is System.Collections.ArrayList turns)
                _turns = turns.Cast<System.Collections.ArrayList>().Select(t => t.Cast<string>().ToArray()).Where(t => t.Length > 1).ToList();
            if (data.TryGetValue("notes", out object? rawNotes) && rawNotes is System.Collections.ArrayList notes)
                _notes = notes.Cast<string>().ToList();
            if (data.TryGetValue("lastFile", out object? last)) _last = last as string ?? "";
        }
        // Файл испорчен: живём с чистой памятью, это не повод молчать.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or KeyNotFoundException or InvalidCastException or NullReferenceException or FormatException) { (_turns, _notes, _last) = (new(), new(), ""); }
    }

    /// <summary>Путь последнего написанного файла. Пусто: ещё не писали.</summary>
    public string LastFile
    {
        get => _last;
        set
        {
            string path = value ?? "";
            if (path == _last) return;
            _last = path;
            Save();
        }
    }

    public IReadOnlyList<string> About => _notes;

    public static string Hide(string text)
    {
        foreach (Regex secret in Secrets) text = secret.Replace(text, Hidden);
        foreach (Regex named in Named) text = named.Replace(text, m => m.Groups[1].Value + Hidden);
        return text;
    }

    /// <summary>Свежие реплики для нейросети, сколько влезет.</summary>
    public List<object> Recall()
    {
        var rows = new List<object>();
        int size = 0;
        foreach (string[] turn in Enumerable.Reverse(_turns).Where(t => t.Length == 2))
        {
            size += turn[0].Length + turn[1].Length;
            if (size > Budget) break;
            rows.Insert(0, Chat.Message("assistant", turn[1]));
            rows.Insert(0, Chat.Message("user", turn[0]));
        }
        return rows;
    }

    /// <summary>Последние дела. Не репликами: иначе модель отвечает теми же словами и ничего не делает.</summary>
    public IEnumerable<string> Deeds() => _turns.Where(t => t.Length > 2).Reverse().Take(6).Reverse().Select(t => $"«{Short(t[0], 100)}»: {Short(t[1].Replace('\n', ' '), 150)}");

    /// <param name="deed">Это было дело, а не разговор.</param>
    public void Add(string question, string answer, bool deed = false)
    {
        var turn = new List<string> { Short(Hide(question), Asked), Short(Hide(answer), Long) };
        if (deed) turn.Add("дело");
        _turns.Add(turn.ToArray());
        if (_turns.Count > Keep) _turns.RemoveRange(0, _turns.Count - Keep);
        Save();
    }

    bool Write(string text)
    {
        text = Regex.Replace(text, @"\s+", " ").Trim(' ', '.', ',', ';');
        if (text.Length > Note) text = text.Substring(0, Note);
        if (text == "" || Sensitive.IsMatch(text) || Hide(text) != text) return false;
        text = char.ToUpperInvariant(text[0]) + text.Substring(1);
        bool name = text.StartsWith("Меня зовут", StringComparison.Ordinal);
        _notes = _notes.Where(n => n != text && !(name && n.StartsWith("Меня зовут", StringComparison.Ordinal))).Append(text).ToList();
        if (_notes.Count > Notes) _notes.RemoveRange(0, _notes.Count - Notes);
        Save();
        return true;
    }

    const string Hey = @"(?:(?:эй|слушай|тропо|малыш|пожалуйста)[\s,]+)*";
    static readonly Regex
        New = new("^" + Hey + @"(?:начни|начнем|давай|открой)?\s*(?:новый (?:разговор|диалог|чат)|(?:начнем|начни|давай) (?:сначала|заново))$", Any),
        Known = new("^" + Hey + @"(?:а )?(?:что|чего) (?:ты )?(?:(?:обо мне|про меня) (?:помнишь|знаешь|запомнил)|(?:помнишь|знаешь|запомнил) (?:обо мне|про меня))$", Any),
        Put = new("^" + Hey + @"(?:запомни(?:те)?\b|запиши (?:себе|в память)\b)(?:\s*[,:]?\s*(?:что|себе)\b)?[\s,:]*(.*)$", Any | RegexOptions.Singleline),
        Drop = new("^" + Hey + @"(?:забудь(?:те)?\b|(?:сотри|удали|убери) из памяти)[\s,:]*(.*)$", Any | RegexOptions.Singleline),
        Name = new("^" + Hey + @"(?:привет[\s,!.]+)?(меня зовут (?!как\b)[^\s.,!?;]+)", Any),
        All = new(@"^(?:меня|(?:вообще )?все(?:[\s,]+(?:обо мне|про меня|это|что .*))?)?$", Any),
        Talk = new(@"^(?:этот |наш |весь )?(?:разговор|диалог)$|^(?:о чем|про что) (?:мы )?говорили$", Any);

    /// <summary>Ответ на просьбу о самой памяти. Её понимает код, а не нейросеть. Обычный вопрос: null.</summary>
    public string? Order(string text)
    {
        string plain = Phrases.Plain(text);
        if (New.IsMatch(plain))
        {
            _turns.Clear();
            Save();
            return "Начали с чистого листа. Что помню о тебе, оставил.";
        }
        if (Known.IsMatch(plain)) return _notes.Count == 0 ? "Пока ничего. Скажи «запомни, что…», и запишу." : "Вот что помню:\n" + string.Join("\n", _notes.Select(n => "• " + n));
        // «Забудь ключ» это про ключ нейросети, его убирает терминальная часть.
        if (Drop.Match(plain) is { Success: true } drop && !Regex.IsMatch(drop.Groups[1].Value, @"^(ключ|нейросет)")) return Forget(drop.Groups[1].Value.Trim());
        if (Put.Match(text.Trim()) is { Success: true } put)
        {
            string what = put.Groups[1].Value.Trim(' ', '.', '!');
            if (what.ToLowerInvariant() is "" or "это" && _turns.Count > 0) what = _turns.Last()[0];
            if (what == "") return "Что запомнить? Напиши одной фразой.";
            return Write(what) ? "Запомнил." : "Пароли и ключи не запоминаю. И никуда это не отправил.";
        }
        if (Name.Match(text.Trim()) is { Success: true } name) Write(name.Groups[1].Value);   // а ответит нейросеть, живым словом
        return null;
    }

    string Forget(string what)
    {
        string said;
        if (All.IsMatch(what))
        {
            said = _notes.Count > 0 ? "Забыл всё: и разговор, и заметки о тебе." : "Забыл весь разговор. Заметок о тебе и не было.";
            _turns.Clear();
            _notes.Clear();
            _last = "";
        }
        else if (Talk.IsMatch(what))
        {
            said = "Разговор забыл, заметки о тебе оставил.";
            _turns.Clear();
        }
        else
        {
            HashSet<string> stems = new(Regex.Matches(what, @"\w{4,}").Cast<Match>().Select(m => Stem(m.Value)));
            bool Has(string text) => stems.Count > 0 && Regex.Matches(Phrases.Plain(text), @"\w{4,}").Cast<Match>().Any(m => stems.Contains(Stem(m.Value)));
            List<string> gone = _notes.Where(Has).ToList();
            _notes = _notes.Except(gone).ToList();
            int turns = _turns.RemoveAll(t => Has(t[0]) || Has(t[1]));
            said = gone.Count > 0 ? "Забыл: " + string.Join("; ", gone) + "." : turns > 0 ? "Забыл, в разговоре этого больше нет." : "А я про это ничего и не помню.";
        }
        Save();
        return said;
    }

    static string Stem(string word) => word.Length > 5 ? word.Substring(0, 5) : word.Substring(0, 4);
    static string Short(string text, int limit) => text.Length <= limit ? text : text.Substring(0, limit) + "…";

    void Save()
    {
        try
        {
            string fresh = _file + ".new";
            File.WriteAllText(fresh, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new Dictionary<string, object>
            {
                ["turns"] = _turns, ["notes"] = _notes, ["lastFile"] = _last,
            }), new UTF8Encoding(false));
            if (File.Exists(_file)) File.Replace(fresh, _file, null);
            else File.Move(fresh, _file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // диск полон: ответ важнее записи о нём
    }
}
