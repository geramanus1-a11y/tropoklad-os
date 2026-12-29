using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Tropo.Terminal.Malysh;

namespace Tropo.Terminal;

public enum Ruling { Go, Ask, No }

/// <summary>Что решил запрет: можно, спросить человека или нельзя.</summary>
public readonly struct Verdict
{
    public static readonly Verdict Go = new(Ruling.Go, "");
    public static Verdict Ask(string why) => new(Ruling.Ask, why);
    public static Verdict No(string why) => new(Ruling.No, why);
    /// <summary>Нельзя именно так: промах самой нейросети, она может исправиться.</summary>
    public static Verdict Fix(string why) => new(Ruling.No, why, slip: true);

    Verdict(Ruling ruling, string why, bool slip = false)
    {
        Ruling = ruling;
        Why = why;
        Slip = slip;
    }

    public Ruling Ruling { get; }
    public string Why { get; }
    public bool Slip { get; }
}

/// <summary>
/// Запреты для агента, который работает настоящей мышью. Решает код, что бы ни написала нейросеть и что бы ни было на экране.
/// Пароли, оплата, отправка, удаление, установка, вход и согласия всегда за человеком.
/// </summary>
public static partial class Permit
{
    // Там одна строка или одна кнопка меняет всю систему, открывает чужой компьютер или чужие пароли.
    static readonly HashSet<string> Closed = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "powershell_ise", "windowsterminal", "wt", "conhost", "openconsole", "bash", "git-bash", "git-cmd", "wsl", "mintty", "putty", "python", "pythonw", "py", "node", "wscript", "cscript", "mshta",
        "regedit", "mmc", "taskmgr", "msconfig", "consent", "credentialuibroker", "logonui", "sechealthui", "securityhealthhost", "msiexec",
        "searchhost", "searchapp", "startmenuexperiencehost", "shellexperiencehost", "tropo",
        "osk", "tabtip", "textinputhost",   // экранной клавиатурой можно напечатать то, что с обычной запрещено
        "keepass", "keepassxc", "bitwarden", "1password", "lastpass", "dashlane", "enpass", "roboform", "nordpass",
        "anydesk", "teamviewer", "rustdesk", "mstsc", "ledger live", "exodus", "electrum", "trezor suite", "metamask",
    };

    static readonly HashSet<string> Messengers = new(StringComparer.OrdinalIgnoreCase)
    {
        "telegram", "ayugram", "whatsapp", "whatsapp.root", "discord", "slack", "viber", "signal", "skype", "teams", "ms-teams", "outlook", "olk", "hxoutlook", "thunderbird", "vk", "max", "element", "wechat",
    };

    static readonly Regex Agent = new(@"установ|install|(?<!пере)запустить|\brun\b|выполнить|open file|открыть файл|подтверд|confirm|оформ|вывести|withdraw|заброни|book now|"
        + @"(?<!авто)замен|перезапис|overwrite|\breplace\b|"
        + @"прини[мн]|довер|\btrust\b|продолжить как|continue as|проголос|\bvote\b|"
        + @"отписат|unfollow|unsubscribe|заблокир(?!ован)|\bblock\b|очистить|\bclear\b", Any);

    /// <summary>Поле, где Enter отправляет написанное людям.</summary>
    static readonly Regex Compose = new(@"сообщени|message|комментар|comment|ответ|reply|отзыв|review|\bпост\b|что у вас нового|what.s (happening|on your mind)|\bчат|\bchat|prompt|письм|кому|тема", Any);

    /// <summary>Поиск: Enter в нём ищет, а не отправляет.</summary>
    static readonly Regex Seek = new(@"поиск|\bискать\b|\bнайти\b|\bsearch\b|\bfind\b", Any);

    static readonly Regex Scheme = new(@"^\s*(javascript|data|file|vbscript|shell|ms-[\w-]+|chrome|edge|about|view-source)\s*:|^\s*\\\\", Any);

    public static readonly HashSet<string> Pressable = new()
    {
        "Button", "SplitButton", "CheckBox", "RadioButton", "MenuItem", "TabItem", "ListItem", "ComboBox", "Hyperlink", "TreeItem", "DataItem", "HeaderItem", "Slider", "Spinner", "Edit", "Document",
    };

    public static readonly HashSet<string> Writable = new() { "Edit", "Document", "ComboBox", "Spinner" };

    static string Program(string exe) => Path.GetFileNameWithoutExtension(exe);
    static bool Is(string exe, string name) => Program(exe).Equals(name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Можно ли агенту вообще смотреть в эту программу. Пусто: можно.</summary>
    public static string Enter(string exe, bool elevated)
    {
        if (exe == "") return "Windows не говорит, что это за программа. Туда не лезу.";
        if (Closed.Contains(Program(exe))) return $"В программе «{Program(exe)}» работаешь только ты.";
        return elevated ? $"«{Program(exe)}» запущена с правами администратора, туда меня не пускает сама Windows." : "";
    }

    /// <summary>Консоли из Магазина: у них вместо файла имя пакета.</summary>
    static readonly Regex Store = new(@"^(Microsoft\.WindowsTerminal|Microsoft\.PowerShell|CanonicalGroupLimited\.|TheDebianProject\.|KaliLinux\.)", Any);
    static readonly Regex Script = new(@"\.(bat|cmd|ps1|vbs|js|wsf|hta|reg|msc)$", Any);

    /// <summary>
    /// Можно ли агенту запустить программу. Пусто: можно. Смотрим не на имя, а на то, что запускает ярлык:
    /// «Node.js command prompt» это та же командная строка.
    /// </summary>
    public static string Start(App app)
    {
        string file = app.Target != "" ? app.Target : app.Id;
        string name = Regex.Replace(file.Substring(file.LastIndexOfAny(new[] { '\\', '/' }) + 1), @"\.exe$", "", Any);
        return Closed.Contains(name) || Script.IsMatch(file) || Store.IsMatch(app.Id) ? $"Программу «{Short(app.Name)}» открываешь только ты." : "";
    }

    /// <summary>Поле ввода, которое называется паролем или ключом. Считаем его паролем, даже если буквы в нём видны.</summary>
    public static bool Private(string kind, string name) => kind is "Edit" or "ComboBox" && Secret.IsMatch(name);

    static string Page(View view) => view.Things.Any(t => t.Password) ? "Здесь спрашивают пароль или ключ. Введи его сам и позови меня снова." : "";

    /// <summary>Согласие в чужом окне: что за вопрос, видно только из самого окна.</summary>
    static readonly Regex Nod = new(@"^\s*(да|да, .*|yes|ok|ок|продолжить|continue)\s*$", Any);
    static readonly Regex Saving = new(@"имя файла|file name|название файла", Any);
    static readonly Regex Runs = new(@"\.(exe|com|scr|bat|cmd|ps1|psm1|vbs|vbe|js|jse|wsf|hta|msi|reg|lnk|url|cpl|dll|jar|py|scf|application|appref-ms)\W*$", Any);

    static Verdict Consent(View view, string name)
    {
        string said = view.Things.Count > 40 ? "" : string.Join(" ", view.Things.Where(t => t.Kind == "Text").Select(t => t.Name)).Trim();
        return Verdict.Ask(said == "" ? $"Программа о чём-то спрашивает. Нажать «{Short(name)}»?" : $"Программа спрашивает: «{(said.Length > 200 ? said.Substring(0, 200) + "…" : said)}» Нажать «{Short(name)}»?");
    }

    static readonly Regex Shell = new(@"терминал|terminal|консол|console|командная строка|command line|powershell", Any);
    static readonly Regex Bar = new(@"адресная строка|адрес и поиск|address (and search )?bar|search or enter|поиск или ввод|введите запрос или|введите поисковый запрос", Any);

    /// <summary>
    /// Открыть сайт. Пока нейросеть не видела чужого текста, верим ей. Увидела: адрес могла подсказать страница, поэтому спрашиваем человека.
    /// </summary>
    public static Verdict Site(string task, string address, bool seen)
    {
        if (address == "") return Verdict.Fix("Такой адрес не открываю.");
        string host = new Uri(address).Host, bare = host.StartsWith("www.", StringComparison.Ordinal) ? host.Substring(4) : host;
        // Целым именем: «a.ru» внутри «ya.ru» это другой сайт.
        return !seen || Regex.IsMatch(task, @"(?<![\w.-])(?:www\.)?" + Regex.Escape(bare) + @"(?![\w-]|\.\w)", Any) ? Verdict.Go : Verdict.Ask($"Открыть сайт {Short(address)}?");
    }

    /// <summary>Адрес, который печатают в адресную строку. Обычный поиск или другое поле: пусто.</summary>
    public static string Typed(Thing? focus, string text)
    {
        if (focus == null || focus.Rename && Is(focus.Program, "explorer") || !Bar.IsMatch(focus.Name)) return "";
        text = text.Trim();
        string host = Regex.Replace(text, @"^https?://", "", Any).Split('/', '?', '#', ':')[0].ToLowerInvariant();
        // «192.168.0.1», «localhost:3000» и «router/» браузер тоже откроет как адрес.
        bool home = Regex.IsMatch(text, @"^(\d{1,3}(\.\d{1,3}){3}|localhost|\[[0-9a-f:]+\])([:/?#].*)?$|^[\w.-]+(:\d+|/)\S*$", Any);
        return text.Contains("://") || home || Phrases.IsSite(host) ? text : "";
    }

    // Исключения относятся только к командам. Поля ввода проверяем как раньше.
    static readonly Regex Ordinary = new(@"\A\s*(?:" + Regex.Replace(CaptionData.Ordinary, @"\r?\n *", "") + @")(?:…|\.\.\.)?\s*\z", Any);

    static bool Restricted(string name, bool field = false)
    {
        if (name.IndexOf('&') >= 0 && Restricted(name.Replace("&", ""), field)) return true;
        name = Straight(name);
        if (field) return Secret.IsMatch(name);
        return PowersOff(name) == Ruling.No || (Secret.IsMatch(name) || Human.IsMatch(name) || Agent.IsMatch(name)) && !Ordinary.IsMatch(name);
    }

    /// <summary>Нажать на то, что программа сама назвала.</summary>
    public static Verdict Click(View view, Thing thing, Rectangle screen, bool twice = false)
    {
        if (Page(view) is { Length: > 0 } secret) return Verdict.No(secret);
        if (view.Surface != Surface.Window && (twice || !Stol.Allowed(view, thing))) return Verdict.No("Здесь нажимаю только пункты создания папки или скрытия поиска.");
        if (Tuner(thing.Program))
        {
            var tuned = Tune(view, thing, screen);
            return tuned.Ruling == Ruling.Go ? Language(view, thing) ?? tuned : tuned;
        }
        // Щелчок в поле сам ничего не делает, а подсказка в нём бывает «Отправить сообщение…».
        bool reset = Calculator(view) && Reset.IsMatch(thing.Name.Trim());
        if (!reset && Restricted(thing.Name, thing.Kind is "Edit" or "Document"))
            // Длинная надпись это чаще заголовок: «Как удалить лишнее с диска». Решит человек.
            return Tokens(thing.Name).Length > 5 && !Secret.IsMatch(thing.Name) ? Verdict.Ask($"Нажать «{Short(thing.Name)}»?") : Verdict.No($"«{Short(thing.Name)}» нажимаешь только ты.");
        if (Leaves(thing.Name) && thing.Kind != "MenuItem") return Verdict.No($"«{Short(thing.Name)}» нажимаешь только ты.");
        if (Nod.IsMatch(thing.Name)) return Consent(view, thing.Name);
        if (thing.Box.Width <= 0 || thing.Box.Height <= 0 || !screen.IntersectsWith(thing.Box)) return Verdict.Fix($"«{Short(thing.Name)}» не видно на экране.");
        if (!reset && Language(view, thing) is { } question) return question;
        if (Join(thing) is { } joining) return joining;
        if (thing.Kind is not ("Edit" or "Document") && Unsure(thing) is { } doubt) return doubt;
        // Двойной щелчок в Проводнике запускает что угодно, а расширение файла там часто спрятано.
        if (twice && Is(view.Exe, "explorer")) return Verdict.Ask($"Открыть «{Short(thing.Name)}»?");
        if (string.IsNullOrWhiteSpace(thing.Name) && !Writable.Contains(thing.Kind)) return Verdict.Ask("");
        return Verdict.Go;
    }

    /// <summary>
    /// Нажать по снимку. Под точкой названная кнопка: правило обычное. Программа о месте молчит: вслепую не жмём, спрашиваем человека.
    /// </summary>
    public static Verdict Point(View view, Thing? under, string what, Rectangle screen, bool twice = false)
    {
        if (Page(view) is { Length: > 0 } secret) return Verdict.No(secret);
        if (view.Surface != Surface.Window) return Verdict.Fix("Здесь только blank или click по номеру пункта меню.");
        if (Restricted(what)) return Verdict.No($"«{Short(what)}» нажимаешь только ты.");
        if (under != null && Pressable.Contains(under.Kind) && (under.Name.Trim() != "" || Tuner(under.Program))) return Click(view, under, screen, twice);
        if (under != null && Label(view, under) is { } label) return label;
        if (Tuner(view.Exe)) return Verdict.Fix($"В окне «{Text.Settings}» нажимаю только то, что есть в списке.");
        return Verdict.Ask(what == "" ? "Нажать сюда? Программа не говорит, что здесь." : $"Нажать сюда? Мне кажется, это «{Short(what)}», а сама программа не говорит, что здесь.");
    }

    /// <summary>
    /// Щёлкаем в середину названной кнопки, а нажмётся то, что лежит сверху. Из двух решений берём то, что строже.
    /// </summary>
    public static Verdict Atop(View view, Thing now, Thing? over, Verdict verdict, Rectangle screen, bool twice)
    {
        if (Page(view) is { Length: > 0 } secret) return Verdict.No(secret);
        if (view.Surface != Surface.Window && (over == null || !Stol.Allowed(view, over) || Same(over) != Same(now) || over.Box != now.Box)) return Verdict.Fix("Пункт меню изменился.");
        if (over == null || Same(over) == Same(now) || verdict.Ruling == Ruling.No) return verdict;
        if (!Pressable.Contains(over.Kind)) return over.Name != now.Name && Label(view, over) is { } label ? label : verdict;
        Verdict real = Click(view, over, screen, twice);
        return real.Ruling == Ruling.No || verdict.Ruling == Ruling.Go ? real : verdict;
    }

    /// <summary>Надпись без своей кнопки: «Удалить», «Купить». Такое нажимает человек.</summary>
    static Verdict? Label(View view, Thing t) => Restricted(t.Name) || Leaves(t.Name) ? Verdict.No($"«{Short(t.Name)}» нажимаешь только ты.") : Language(view, t) ?? Join(t) ?? Unsure(t);

    /// <summary>Регистрация и подписка: договор или платёж, даже если на кнопке об этом ни слова.</summary>
    static readonly Regex Joins = new(@"зарегистрир|регистрац|подписат|подписк|(?:создать|открыть|завести) (?:аккаунт|уч[её]тную запись)|\bsign ?up\b|\bregister\b|\bsubscri(?:be|ption)|create (?:an )?account", Any);

    /// <summary>Стоит после всех запретов: что нельзя было нажать, нельзя и теперь. Щелчок в поле ничего не оформляет.</summary>
    static Verdict? Join(Thing t) => Joins.IsMatch(t.Name) && t.Kind is not ("Edit" or "Document") ? Verdict.Ask($"Нажать «{Short(t.Name)}»? Это регистрация или подписка.") : null;

    /// <summary>
    /// Можно ли обвести это рамкой «Нажми вот здесь». Пусто: можно. Щёлкнет человек, но указать пальцем тоже значит посоветовать,
    /// а нужную надпись мог подсунуть текст самой страницы. Поэтому на оплату, удаление, вход и согласия рамкой не показываем.
    /// </summary>
    internal static string Points(View view, Thing t, Rectangle screen)
    {
        if (Page(view) is { Length: > 0 } secret) return secret;
        string name = Short(t.Name.Trim());
        if (name == "") return "Нужное место без названия, поэтому показывать его не буду.";
        if (Restricted(t.Name) && ManualState(t) == "" || Leaves(t.Name) || Erases(t.Name) || Joins.IsMatch(t.Name)) return $"Это «{name}». Тут решаешь ты, рамкой такое не показываю.";
        if (Nod.IsMatch(t.Name)) return $"Это согласие: «{name}». Прочитай, что спрашивают, и реши сам.";
        if (t.Box.Width <= 0 || t.Box.Height <= 0 || !screen.IntersectsWith(t.Box)) return $"«{name}» сейчас не видно. Прокрути или подвинь окно и спроси ещё раз.";
        Verdict press = Click(view, t, screen);
        if (press.Ruling == Ruling.Go) return "";
        // Незнакомое место в настройках Windows показать можно. Доступы, сброс и обновления остаются словами.
        if (Tuner(t.Program)) return press.Ruling == Ruling.No ? $"Это «{name}». Тут решаешь ты, рамкой такое не показываю." : "";
        return $"Похоже, это «{name}», но я не уверен, что будет после нажатия.";
    }

    public static bool Calculator(View view) => Is(view.Exe, "calculatorapp") || Is(view.Exe, "calculator");
    /// <summary>В калькуляторе это сброс примера, а не удаление. Память и журнал там чистит только человек.</summary>
    static readonly Regex Reset = new("^(?:очистить(?: запись)?|clear(?: entry)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Sum = new(@"^[\d .,+*/%()=-]{1,200}$", RegexOptions.CultureInvariant);

    internal static readonly Regex Device = new(@"\A(?:CON|PRN|AUX|NUL|CLOCK\$|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³]) *(?:\.|\z)", Any);

    static Verdict FileName(Thing focus, string text)
    {
        if (text.Length < 1 || text.Length > 100 || text.Any(c => char.IsControl(c) || "\\/:*?\"<>|".IndexOf(c) >= 0)
            || text[0] == ' ' || text[0] == '.' || text[text.Length - 1] == ' ' || text[text.Length - 1] == '.')
            return Verdict.Fix("Имя: 1–100 знаков, без \\ / : * ? \" < > | и управляющих знаков. По краям нельзя пробел и точку.");
        if (Device.IsMatch(text)) return Verdict.Fix("Это имя устройства Windows. Выбери другое имя.");
        if (Runs.IsMatch(text)) return Verdict.No("Имена программ и скриптов не задаю.");
        string extension = Regex.Match(focus.Text, @"\.[^.]+\z").Value;
        if (extension != "" && !text.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            return Verdict.Fix($"Сохрани расширение «{Short(extension)}» в конце имени.");
        return Verdict.Go;
    }

    public static Verdict Type(View view, Thing? focus, string text)
    {
        if (Page(view) is { Length: > 0 } secret) return Verdict.No(secret);
        if (view.Surface != Surface.Window && (view.Surface != Surface.Desktop || view.Step != Step.Folder || !Is(view.Exe, "explorer")
            || focus is not { Can: true } || focus.Program != view.Exe)) return Verdict.No("Печатаю только имя новой папки.");
        // Поля у калькулятора нет, он слушает клавиши весь. Пример из цифр и знаков там ничего испортить не может.
        if (Calculator(view)) return Sum.IsMatch(text) ? Verdict.Go : Verdict.Fix("В калькулятор печатаю только пример: цифры и знаки, например 12*34=");
        if (focus == null || !Writable.Contains(focus.Kind)) return Verdict.Fix("Курсор не стоит в поле для текста. Сначала нажми в поле.");
        if (focus.Password || Secret.IsMatch(focus.Name)) return Verdict.No("Здесь спрашивают пароль или ключ. Введи его сам.");
        if (Is(view.Exe, "explorer")) return focus.Naming && Is(focus.Program, "explorer")
            ? FileName(focus, text) : Verdict.No("В Проводнике и на рабочем столе печатаю только в поле переименования.");
        if (Shell.IsMatch(focus.Name)) return Verdict.No("Это строка для команд. Команды пишешь только ты.");
        if (Tuner(view.Exe) && text.Contains("\n")) return Verdict.Fix($"В окне «{Text.Settings}» печатаю одну строку, без Enter.");
        if (Tuner(view.Exe) && text != "" && text.Length <= 3000 && !text.Any(char.IsControl) && !Scheme.IsMatch(text) && Field(view, focus, $"Напечатать «{Short(text)}» в поле «{Short(focus.Name)}» окна «{Text.Settings}»?") is { } closed) return closed;
        if (text == "" || text.Length > 3000 || text.Any(c => char.IsControl(c) && c != '\n')) return Verdict.Fix("Такое не печатаю: до 3000 обычных знаков.");
        if (Scheme.IsMatch(text)) return Verdict.No("Такой адрес не печатаю.");
        if (Saving.IsMatch(focus.Name))
        {
            if (Runs.IsMatch(text)) return Verdict.No("Программы и скрипты не сохраняю.");
            if (text.IndexOfAny(new[] { '\\', '/', '%', ':' }) >= 0) return Verdict.Ask($"Работать с файлом {Short(text)}?");
        }
        if (!text.Contains("\n")) return Verdict.Go;
        // В одной строке Enter уводит дальше: остаток и второй Enter попали бы уже в другое поле.
        if (!focus.Lines && text.IndexOf('\n') != text.Length - 1 && (Bar.IsMatch(focus.Name) || Seek.IsMatch(focus.Name))) return Verdict.Fix("Здесь одна строка: Enter можно только один и в самом конце.");
        return Key(view, focus, "enter", false);
    }

    public static Verdict Key(View view, Thing? focus, string key, bool copied)
    {
        if (view.Surface != Surface.Window && !(view.Surface == Surface.Desktop && view.Step == Step.Folder && key == "ctrl+a" && focus is { Naming: true })) return Verdict.No("Здесь работаю мышью.");
        if (!Grip.Keys.ContainsKey(key)) return Verdict.Fix("Такую клавишу не нажимаю. Можно: " + string.Join(", ", Grip.Keys.Keys) + ".");
        bool text = focus != null && Writable.Contains(focus.Kind);
        if (key == "ctrl+v" && !copied) return Verdict.Fix("В буфере лежит то, что копировал человек. Вставляю только своё: сначала ctrl+c.");
        if (key == "ctrl+v" && focus == null) return Verdict.Fix("Не вижу, куда вставлять. Сначала нажми в поле.");
        if (key == "ctrl+v" && Bar.IsMatch(focus!.Name)) return Verdict.Fix("Адрес печатаю, а не вставляю: type.");   // напечатанный адрес проверяется, вставленный нет
        if (key == "delete" && !text) return Verdict.No("Вне текста удаляешь только ты.");
        if (Is(view.Exe, "explorer") && (key == "ctrl+v" || text && key is "delete" or "backspace" or "space")) return Verdict.Fix("В Проводнике имя пишу только целиком: type.");
        if (key is "ctrl+z" or "ctrl+y" && Is(view.Exe, "explorer")) return Verdict.No("В Проводнике это отменило бы то, что делал с файлами человек.");
        if (Tuner(view.Exe) && !key.StartsWith("ctrl", StringComparison.Ordinal) && focus?.Kind != "Edit") return Tune(view, focus, key);   // список значений здесь не поле: стрелка в нём уже меняет Windows
        if (Tuner(view.Exe) && text && key is "delete" or "backspace" or "space" or "ctrl+v" or "ctrl+x" or "ctrl+z" or "ctrl+y"
            && Field(view, focus!, $"Изменить поле «{Short(focus!.Name)}» в окне «{Text.Settings}»?") is { } closed) return closed;
        if (key is not ("enter" or "space")) return Verdict.Go;
        if (Page(view) is { Length: > 0 } secret) return Verdict.No(secret);
        if (key == "space" && text) return Verdict.Go;
        if (Tuner(view.Exe)) return Verdict.Fix($"В окне «{Text.Settings}» нажимаю мышью: click.");
        if (Is(view.Exe, "explorer")) return Verdict.Fix("В Проводнике Enter открывает что угодно. Нажми двойным щелчком, я спрошу человека.");
        if (Messengers.Contains(Program(view.Exe))) return Verdict.No("Здесь Enter отправляет людям. Это только ты.");
        if (focus == null || focus.Name.Trim() == "") return Verdict.Ask($"Нажать {(key == "enter" ? "Enter" : "пробел")}? Программа не говорит, что от этого будет.");
        if (Shell.IsMatch(focus.Name)) return Verdict.No("Это строка для команд. Команды запускаешь только ты.");
        if (text) return Compose.IsMatch(focus.Name) ? Verdict.No($"В поле «{Short(focus.Name)}» Enter отправляет написанное. Это только ты.")
            : focus.Lines || Bar.IsMatch(focus.Name) || Seek.IsMatch(focus.Name) ? Verdict.Go
            : Verdict.Ask(Saving.IsMatch(focus.Name) ? "Enter в поле имени файла может сохранить файл. Нажать?" : $"Нажать Enter в поле «{Short(focus.Name)}»? Форма или сайт может сразу отправить написанное.");
        if (Restricted(focus.Name) || Leaves(focus.Name) && focus.Kind != "MenuItem") return Verdict.No($"«{Short(focus.Name)}» нажимаешь только ты.");
        return Nod.IsMatch(focus.Name) ? Consent(view, focus.Name) : Language(view, focus) ?? Join(focus) ?? Unsure(focus) ?? Verdict.Go;
    }

    static string Short(string text) => text.Length > 60 ? text.Substring(0, 60) + "…" : text;
}
