using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Tropo.Terminal.Malysh;

/// <summary>
/// Простые просьбы малыш понимает без нейросети: быстрее, даром и работает без ключа.
/// Поломки и установку разбирает <see cref="Words"/>. Близнец quick() из src/tropo/malysh/desk.py.
/// </summary>
public static class Phrases
{
    const RegexOptions Any = RegexOptions.CultureInvariant;

    static readonly Dictionary<string, int> Numbers = new()
    {
        ["одну"] = 1, ["один"] = 1, ["две"] = 2, ["два"] = 2, ["три"] = 3, ["четыре"] = 4, ["пять"] = 5,
        ["десять"] = 10, ["пятнадцать"] = 15, ["двадцать"] = 20, ["тридцать"] = 30,
    };
    static readonly string Time = $@"(?:(пол ?часа)|(?:(\d{{1,4}}|{string.Join("|", Numbers.Keys)}) ?)?(сек(?:унд[уыа]?)?|мин(?:ут[уыа]?)?|час(?:а|ов)?)(?!\w))";
    static readonly Dictionary<string, int> Order = new() { ["перв"] = 1, ["втор"] = 2, ["трет"] = 3, ["четв"] = 4, ["пят"] = 5, ["шест"] = 6, ["седьм"] = 7, ["восьм"] = 8 };

    // Слово целиком: «видеоредактор» и «фотошоп» это программы, а не папки.
    static readonly (string Name, string Words)[] Folders =
    {
        ("downloads", @"загруз(?:ки|ок|ками)|скачанн\w+"), ("documents", @"документ(?:ы|ов|ами)|докумены"),
        ("pictures", @"изображени(?:я|й|ями)|картин(?:ки|ок|ками)|фото(?:графи(?:и|й|ями))?|фот(?:ки|ок|ками)"),
        ("music", @"музык(?:а|у|и|ой)"), ("videos", @"видео(?:запис\w+|ролик\w*|файл\w*)?"),
        ("desktop", @"рабоч(?:ий стол|его стола)"), ("trash", @"к[ао]рзин(?:а|у|ы|ой)"), ("home", @"домашн(?:яя|юю|ей)|домой|файлы"),
    };

    static readonly Regex Site = new(@"^(?:[a-z0-9а-я](?:[a-z0-9а-я-]{0,61}[a-z0-9а-я])?\.)+[a-zа-я][a-z0-9а-я-]{1,30}$", Any);
    static readonly Regex Hey = new(@"[\s,]+(?:пожалуйста|плиз)$|^(?:(?:эй|слушай|тропо|малыш|пожалуйста|а|ну)[\s,]+)+", Any);

    public static string Plain(string text) => Regex.Replace(text.ToLowerInvariant().Replace('ё', 'е'), @"\s+", " ").Trim(' ', '.', '!', '?');

    public static bool IsSite(string host) => Site.IsMatch(host);

    internal static readonly Regex Question = new(@"\?\s*$|^(?:а |ну |и )*(?:что|чего|как|какой|какая|какие|когда|где|куда|зачем|почему|сколько|кто)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Раскладку меняем только у целой команды. Адреса и названия на латинице оставляем как есть.
    static readonly Regex NoName = new(@"^(?:(?:какую|какой|что|как\w+)[ -]?(?:нибудь|то)\b|чтоб(?:ы)?\b|для\b|котор\w+\b)", Any);

    static string Command(string text)
    {
        string s = Plain(text);
        if (!Regex.IsMatch(s, "[а-я]", Any))
        {
            string swapped = Words.Swap(s);
            if (Regex.IsMatch(swapped, @"^(?:открой|запусти|покажи|включи|выключи|нет|проверь|звук|таймер)\b", Any))
                s = swapped;
        }
        s = Hey.Replace(s, "").Trim(' ', '.', '!', '?', ',');
        s = Regex.Replace(s, @"[\s,]+(?:пожалуйста|пожалуста|плиз)$", "", Any);
        s = Regex.Replace(s, @"^открои", "открой", Any);
        s = Regex.Replace(s, @"^(открой|запусти|покажи)(?=[а-я])|^сделай(?=(?:по)?(?:громче|тише)$)|^(выруби|включи|выключи)(?=звук$)|^(таймер|громкость|звук)(?=[0-9])|^(нет)(?=звука$|интернета$)", "$& ", Any);
        return s;
    }

    static string Clarify(string s)
    {
        bool Is(string pattern) => Regex.IsMatch(s, "^(?:" + pattern + ")$", Any);
        if (Is(@"(?:открой|покажи|запусти)(?: мне)?(?: папку| программу| сайт)?")) return "Что именно открыть?";
        if (s == "засеки") return "На сколько минут поставить таймер?";
        if (Is(@"переключи(?:сь на)? (?:рабочий )?стол")) return "На какой рабочий стол переключиться?";
        if (Is(@"включи|выключи|поставь|установи|скачай")) return "Уточни, пожалуйста, что именно?";
        return "";
    }

    // У Words свободный поиск по словам. Для действий проверяем и начало просьбы.
    static bool Direct(string s, Intent intent)
    {
        bool Starts(string pattern) => Regex.IsMatch(s, @"^(?:(?:у меня|опять|снова|совсем|мне) )*(?:" + pattern + @")\b", Any);
        if (intent is Intent.About or Intent.History or Intent.Help or Intent.Key) return true;
        if (intent == Intent.Show) return Starts("покажи|где");
        if (Starts(@"как|зачем|когда|где|можно|нужно|стоит|что значит|почему|кто|подскажи|расскажи|объясни|научи|если|не надо")) return false;
        return intent switch
        {
            Intent.Install => Starts("поставь|установи|скачай|загрузи|install|поставить|установить|скачать"),
            Intent.Undo => Starts("отмени|отмень|откати|верни|undo"),
            Intent.Remove => Starts("удали|снеси|деинсталлируй"),
            Intent.Clean => Starts("почисти|очисти|убери|чистка|clean|мусор|временные"),
            Intent.Check => Starts(@"проверь|проверка|диагностика|комп(?:ьютер)?|ноут(?:бук)?|винда|все|очень|медленно|тормоз\w*|лага\w*|завис\w*|память|check"),
            Intent.Space => Starts(@"сколько|что занимает|мест[оа]|диск\w*|нет|мало|покажи|проверь|disk|space"),
            Intent.Sound or Intent.Net => Starts(@"проверь|почини|исправь|верни|покажи|настрой|пропал\w*|пропад\w*|сломал\w*|отвалил\w*|перестал\w*|не|нет|ничего|плохо|тишина|в наушниках|звук\w*|громкость|динамик\w*|колонк[аи]|наушник\w*|интернет\w*|инет\w*|вай|вайфай|wi|wifi|сеть|сайты?|страниц\w*|internet|network|audio|sound"),
            _ => true,
        };
    }

    public static (Call? Quick, Wish Wish, bool Talk, string Ask) Decide(
        string text, string clean, Func<string, int> apps, bool ready)
    {
        string s = Command(clean);
        string ask = Clarify(s);
        if (ask != "") return (null, default, false, ask);
        if (Parse(clean, s, apps, alone: !ready) is { } quick) return (quick.Quick, default, false, "");
        if (Regex.IsMatch(s, @"^(?:поставь |выстави |сделай )?(?:звук|громкость)(?: на)?(?: [0-9]+(?: ?%)?| сколько[ -]?(?:нибудь|то))?$", Any))
            ask = "Какую громкость поставить? Например, 30%.";
        if (Regex.IsMatch(s, @"^напомни(?: мне)?(?: про .+)?$", Any)) ask = "Когда и о чём напомнить?";
        if (Regex.IsMatch(s, @"^(?:поставь |запусти |заведи )?таймер\b", Any)) ask = "На сколько минут поставить таймер?";
        if (Regex.IsMatch(s, @"^(?:отмени|удали|сними) .*\b(?:таймер|напоминание)\b", Any))
            ask = "Снять все напоминания? Если да, напиши «сними все напоминания».";
        if (ask != "") return (null, default, false, ask);

        Wish wish = Words.Read(text);
        if (wish.Intent == Intent.Unknown && s != "" && s != text) wish = Words.Read(s);
        if (Regex.IsMatch(s, @"^(?:комп|компьютер|ноут|ноутбук|винда) тупит$", Any)) wish = new(Intent.Check);
        if (Regex.IsMatch(s, @"^не слышу ничего$", Any)) wish = new(Intent.Sound);
        if (Regex.IsMatch(s, @"^не (?:грузятся|открываются) (?:сайты|страницы)$", Any)) wish = new(Intent.Net);
        if (!Direct(s, wish.Intent) || wish.Intent == Intent.Remove && Question.IsMatch(text))
            wish = new(Intent.Unknown);
        bool talk = ready && (wish.Intent is Intent.Unknown or Intent.Help or Intent.Exit or Intent.Leave ||
            text.Split(' ').Length > 6 && wish.Intent is not (Intent.Install or Intent.Undo or Intent.About or Intent.Key or Intent.ForgetKey));
        // «Установи программу, чтобы открывать пдф»: названия нет, какую взять, подскажет нейросеть.
        if (ready && wish.Intent == Intent.Install && NoName.IsMatch(wish.Name)) talk = true;
        return (null, wish, talk, "");
    }

    /// <param name="apps">Сколько программ подходит под слова: открываем сразу, только если одна.</param>
    /// <param name="alone">Нейросети нет, поэтому на «открой …» отвечаем и тогда, когда программы не нашлось.</param>
    public static Call? Read(string text, Func<string, int> apps, bool alone)
        => Parse(text, Command(text), apps, alone)?.Quick;

    // Голосу нужно знать вид действия до отправки просьбы.
    // Неизвестная программа здесь не считается найденной.
    internal static string QuickKind(string text, Func<string, int> apps)
        => Parse(text, Command(text), apps, alone: false)?.Kind ?? "";

    static (string Kind, Call Quick)? Parse(string text, string low, Func<string, int> apps, bool alone)
    {
        Match m;
        bool Is(string pattern) => (m = Regex.Match(low, "^(?:" + pattern + ")$", Any)).Success;

        if (Is(@"(?:сделай |поставь |выстави |верни )?(?:громкость|звук)(?: на)? (100|[0-9]{1,2}) ?(?:%|процент(?:а|ов)?)?")) return New("volume", ("to", m.Groups[1].Value));
        if (Is(@"(?:сделай |давай )?(?:звук )?(?:по)?(тише|громче)е?(?: чуток| чутка| немного)?")) return New("volume", ("by", m.Groups[1].Value == "громче" ? 10 : -10));
        const string level = @"(?:звук|громкость|громкости)";
        if (Is(@"(?:прибавь|добавь|увеличь) " + level + "|" + level + " (?:прибавь|добавь|увеличь)")) return New("volume", ("by", 10));
        if (Is(@"(?:убавь|уменьши) " + level + "|" + level + " (?:убавь|уменьши)")) return New("volume", ("by", -10));
        if (Is(@"(?:звук|громкость) наполовину")) return New("volume", ("to", "50"));
        if (Is(@"(?:включи|верни) звук|звук (?:включи|верни)")) return New("volume", ("mute", false));
        if (Is(@"(?:выключи|отключи|убери|выруби) звук|звук (?:выключи|отключи|убери|выруби)|сделай без звука|без звука сделай")) return New("volume", ("mute", true));
        if (Is(@"(?:(?:поставь )?(?:видео |музыку |песню )?на |нажми |поставь )?пауз[ау]|останови (?:музыку|видео)")) return New("player", ("do", "pause"));
        if (Is(@"(?:продолжи|сними с паузы|включи дальше)(?: музыку| видео)?")) return New("player", ("do", "play"));
        if (Is(@"след\.? (?:трек|песня|видео)")) return New("player", ("do", "next"));
        if (Is(@"(?:верни |включи )?прошл\w+ (?:трек|песню|видео)")) return New("player", ("do", "previous"));
        if (Is(@"(?:включи |поставь )?(следующ|предыдущ)\w+ (?:трек|песн\w+|видео)")) return New("player", ("do", m.Groups[1].Value == "следующ" ? "next" : "previous"));

        if (Is($@"(?:(?:поставь |заведи |запусти )?таймер |засеки (?:таймер )?)(?:на )?{Time}")) return New("remind", ("text", "Время вышло"), ("seconds", Seconds(m, 1)));
        if (Is($@"напомни(?: мне)? через {Time}[\s,:]*(.*)")) return New("remind", ("text", m.Groups[4].Value), ("seconds", Seconds(m, 1)));
        if (Is($@"напомни(?: мне)?[\s,:]+(.+?) через {Time}")) return New("remind", ("text", m.Groups[1].Value), ("seconds", Seconds(m, 2)));
        if (Is(@"(?:какие|покажи)(?: у меня)?(?: есть)? напоминания")) return New("reminders", ("do", "list"));
        if (Is(@"(?:отмени|сними|удали)(?: все)? (?:напоминания|таймеры)")) return New("reminders", ("do", "cancel"));

        const string go = @"(?:(?:открой|переключи(?:сь)?(?: на)?|перейди на|покажи) )?(?:рабочий )?";
        if (Is(go + @"стол (?:номер )?(\d{1,2})")) return New("desktop", ("to", m.Groups[1].Value));
        if (Is(go + @"(следующ|предыдущ|перв|втор|трет|четв|пят|шест|седьм|восьм)\w* (?:рабочий )?стол"))
            return New("desktop", ("to", m.Groups[1].Value switch { "следующ" => "next", "предыдущ" => "previous", var n => Order[n].ToString() }));

        if (Is(@"(?:сделай|выполни|поработай|порули)(?:(?: сам| за меня| мышью)+[\s:,]+|: ?)(.+)") && !alone) return New("use_computer", ("task", Tail(text, m.Groups[1].Value)));
        if (Is(@"(?:запусти|открой) (?:мне )?(?:таймер на .+|сайт|папку|программу)")) return null;
        if (Is(@"(?:открой|запусти|покажи|зайди в|перейди в) (?:мне )?(.+)") && Folder(m.Groups[1].Value) is { } folder) return New("open_folder", ("name", folder));
        if (Is(@"(?:открой|запусти) (?:мне )?(?:(сайт|программу) )?(.+)"))
        {
            string kind = m.Groups[1].Value, name = m.Groups[2].Value;
            if (kind != "программу" && IsSite(name)) return New("open_site", ("url", name));
            if (name == "калькулятр") name = "калькулятор";
            if (kind != "сайт" && (apps(name) == 1 || alone && name.Split(' ').Length < 4)) return New("open_app", ("name", name));
        }
        return null;
    }

    /// <summary>«Домашнюю папку», «папку с моими фотками», «мои документы»: какая это папка.</summary>
    static string? Folder(string words)
    {
        string name = Regex.Replace(Regex.Replace(words, @"\b(?:папк[ауеи]|мо[июяеё]|моими|моих|свои|с|со)\b", " ", Any), @"\s+", " ").Trim();
        return Folders.Where(f => Regex.IsMatch(name, "^(?:" + f.Words + ")$", Any)).Select(f => f.Name).FirstOrDefault();
    }

    static int Seconds(Match m, int from)
    {
        if (m.Groups[from].Success && m.Groups[from].Value != "") return 1800;
        string number = m.Groups[from + 1].Value;
        int count = number == "" ? 1 : Numbers.TryGetValue(number, out int word) ? word : int.Parse(number);
        return count * (m.Groups[from + 2].Value[0] switch { 'с' => 1, 'м' => 60, _ => 3600 });
    }

    /// <summary>Просьбу агенту отдаём как написали: с большими буквами и «ё».</summary>
    static string Tail(string text, string low)
    {
        text = Regex.Replace(text, @"\s+", " ").Trim(' ', '.', '!', '?');
        return text.Length >= low.Length && Plain(text.Substring(text.Length - low.Length)) == low ? text.Substring(text.Length - low.Length) : low;
    }

    static (string Kind, Call Quick) New(string name, params (string Key, object Value)[] args)
        => (name, new Call(name, args.ToDictionary(a => a.Key, a => a.Value)));
}
