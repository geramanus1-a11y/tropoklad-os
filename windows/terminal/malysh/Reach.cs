using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Threading;
using Microsoft.Win32;

namespace Tropo.Terminal.Malysh;

/// <summary>Что вышло из просьбы. Слова «открыл» и «сделал» говорит код, и только когда проверил.</summary>
public sealed class Result
{
    public Result(string said, bool ok = true, bool human = false)
    {
        Said = said;
        Ok = ok;
        Human = human;
    }

    public string Said { get; }
    public bool Ok { get; }
    /// <summary>Не поломка, а запрет: это делает только человек.</summary>
    public bool Human { get; }
}

public interface IReach
{
    int Count(string app);
    /// <summary>Делает простое сразу. Такого не умеет: null.</summary>
    Result? Do(Call call, string said);
}

/// <summary>
/// Простое малыш делает сразу, без вопроса: программа, папка, сайт, громкость, музыка, стол, таймер.
/// Поломки, установку и удаление он сюда не берёт: их ведёт <see cref="Engine"/>, с вопросом и «отмени».
/// </summary>
sealed class Reach : IReach
{
    readonly Apps _apps = new();
    readonly Reminders _reminders;

    public Reach(Reminders reminders) => _reminders = reminders;

    public int Count(string app) => _apps.Find(app).Count;

    public Result? Do(Call call, string said) => call.Name switch
    {
        "open_app" => Open(call.Text("name")),
        "open_site" => Site(call.Text("url"), said),
        "open_folder" => Folder(call.Text("name")),
        "volume" => Volume(call.Number("to"), call.Number("by"), call.Flag("mute")),
        "player" => Player.Do(call.Text("do")),
        "desktop" => Desktop(call.Text("to")),
        "remind" => _reminders.Add(call.Text("text"), call.Number("seconds"), call.Text("at")),
        "reminders" => _reminders.List(call.Text("do") == "cancel"),
        _ => null,
    };

    public Result Open(string name)
    {
        List<App> found = _apps.Find(name);
        if (found.Count == 0) return new($"Программы «{Cut(name)}» у тебя не нашёл. Могу поставить: скажи «поставь {Cut(name)}».", false);
        if (found.Count > 1) return new($"Подходит несколько: {string.Join(", ", found.Take(4).Select(a => a.Name))}. Какую открыть?", false);
        return Shown(() => Apps.Start(found[0]))
            ? new($"Открыл: {found[0].Name}.")
            : new($"Попросил {found[0].Name} открыться, но окна пока не вижу. Первый запуск бывает долгим.", false);
    }

    /// <summary>Запускает и ждёт, пока появится новое окно или вперёд выйдет другое.</summary>
    public static bool Shown(Action start, int seconds = 12)
    {
        HashSet<IntPtr> before = new(Win.Panes().Select(p => p.Handle));
        IntPtr front = Win.Foreground;
        int me = Process.GetCurrentProcess().Id;
        start();
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds; Thread.Sleep(150))
        {
            if (Win.Panes().Any(p => p.Process != me && !before.Contains(p.Handle) && p.Box.Width > 150 && p.Box.Height > 80)) return true;
            if (Win.Front() is { } now && now.Handle != front && now.Process != me && now.Kind is not ("Shell_TrayWnd" or "Progman" or "WorkerW")) return true;
        }
        return false;
    }

    /// <summary>Адрес, который не стыдно открыть. Домашние адреса только те, что назвал сам человек. Не годится: пусто.</summary>
    public static string Address(string url, string said)
    {
        url = url.Trim();
        if (!url.Contains("://")) url = "https://" + url;
        if (url.Length > 300 || url.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '"' or '\\') || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return "";
        string host = uri.Host.ToLowerInvariant();
        bool home = host.EndsWith(".local") || host.EndsWith(".lan") || host.EndsWith(".internal") || !Phrases.IsSite(host);
        return uri.Scheme is not ("http" or "https") || uri.UserInfo != "" || host == "" || home && !said.Contains(host) || Memory.Hide(url) != url ? "" : uri.AbsoluteUri;
    }

    static Result Site(string url, string said)
    {
        string address = Address(url, said);
        if (address == "") return new("Такой адрес открывать не стану, проверь его.", false);
        string host = new Uri(address).Host;
        Browse(new Uri(address));
        return new($"Открыл {host} в браузере.");
    }

    /// <summary>
    /// Отдаёт адрес браузеру человека. Сами, а не через Windows: после установки ещё одного браузера она спрашивает, чем открывать, и ждёт ответа.
    /// </summary>
    internal static void Browse(Uri address)
    {
        string about = Query(address);
        // AbsoluteUri кавычек и пробелов не содержит, второй аргумент в строку не подсунуть.
        ProcessStartInfo start = Browser(about) is { } browser
            ? new(browser, "\"" + address.AbsoluteUri + "\"") { UseShellExecute = false }
            : new(address.AbsoluteUri) { UseShellExecute = true };
        Process.Start(start)?.Dispose();
    }

    /// <summary>Что открывать: http, https или местная страница. Остальное не открываем.</summary>
    internal static string Query(Uri address)
    {
        const string only = "Открываю только сайты http и https и местные страницы .html или .htm.";
        if (!address.IsAbsoluteUri || address.AbsoluteUri.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '"' or '\\'))
            throw new TropoException(only);
        if (address.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)) return "http";
        if (address.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return "https";
        string ext = Path.GetExtension(address.LocalPath);
        if (address.IsFile && !address.IsUnc && (ext.Equals(".html", StringComparison.OrdinalIgnoreCase) || ext.Equals(".htm", StringComparison.OrdinalIgnoreCase)))
            return "https";
        throw new TropoException(only);
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int AssocQueryString(uint flags, uint what, string about, string? verb, StringBuilder? answer, ref uint length);

    /// <summary>Программа, которой Windows открывает сайты. Нет такой: пусто.</summary>
    static string? Browser(string about) => Associated(about);

    /// <summary>Программа из Windows для расширения или вида. Проверяем, что это настоящий .exe, а не заглушка.</summary>
    internal static string? Associated(string about)
    {
        const uint verify = 0x40, program = 2;
        uint length = 1024;
        var answer = new StringBuilder((int)length);
        try
        {
            if (AssocQueryString(verify, program, about, "open", answer, ref length) != 0) return null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException) { return null; }
        string path = answer.ToString();
        return ProgramFile(path) ? path : null;
    }

    internal static bool ProgramFile(string path)
    {
        string file = Path.GetFileName(path);
        return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path)
            && !file.Equals("OpenWith.exe", StringComparison.OrdinalIgnoreCase)
            && !file.Equals("LaunchWinApp.exe", StringComparison.OrdinalIgnoreCase);
    }

    static readonly Dictionary<string, (string Place, string Title)> Folders = new()
    {
        ["downloads"] = ("shell:Downloads", "Загрузки"), ["documents"] = ("shell:Personal", "Документы"), ["pictures"] = ("shell:My Pictures", "Изображения"),
        ["music"] = ("shell:My Music", "Музыка"), ["videos"] = ("shell:My Video", "Видео"), ["desktop"] = ("shell:Desktop", "Рабочий стол"),
        ["home"] = ("shell:UsersFilesFolder", "Твоя папка"), ["trash"] = ("shell:RecycleBinFolder", "Корзина"),
    };
    public static IEnumerable<string> FolderNames => Folders.Keys;

    static Result Folder(string name)
    {
        if (!Folders.TryGetValue(name, out var folder)) return new("Открываю только обычные папки: загрузки, документы, картинки, музыку, видео, стол, корзину и твою личную.", false);
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        return Shown(() => Process.Start(new ProcessStartInfo(explorer, folder.Place) { UseShellExecute = false })?.Dispose(), 8)
            ? new($"Открыл: {folder.Title}.") : new($"Попросил открыть «{folder.Title}», но окна не вижу.", false);
    }

    static Result Volume(int? to, int? by, bool? mute)
    {
        string id = Audio.Default().Id;
        if (id == "") return new("Не вижу, куда играет звук. Скажи «нет звука», поищу причину.", false);
        (int Level, bool Muted) Now() => Audio.With(id, v =>
        {
            Audio.Check(v.GetMute(out bool muted));
            Audio.Check(v.GetMasterVolumeLevelScalar(out float level));
            return ((int)Math.Round(level * 100), muted);
        });
        if (to == null && by != null) to = Now().Level + by;
        Audio.With(id, v =>
        {
            Guid none = Guid.Empty;
            if (to is { } level)
            {
                to = level = Math.Max(0, Math.Min(100, level));
                Audio.Check(v.SetMasterVolumeLevelScalar(level / 100f, ref none));
                if (level > 0) mute ??= false;
            }
            if (mute is { } quiet) Audio.Check(v.SetMute(quiet, ref none));
            return true;
        });
        var now = Now();
        if (to is { } want && Math.Abs(now.Level - want) > 1 || mute is { } m && now.Muted != m) return new("Звук не послушался.", false);
        return new(now.Muted ? "Звук выключил." : $"Громкость {now.Level} %.");
    }

    const string Desks = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";

    /// <summary>Сколько столов и который сейчас. Windows держит их список в реестре, по 16 байт на стол.</summary>
    static (int At, int Count) Where()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(Desks);
        if (key?.GetValue("VirtualDesktopIDs") is not byte[] { Length: >= 16 } all || key.GetValue("CurrentVirtualDesktop") is not byte[] { Length: 16 } now) return (0, 1);
        for (int i = 0; i < all.Length / 16; i++)
            if (all.Skip(i * 16).Take(16).SequenceEqual(now)) return (i, all.Length / 16);
        return (0, all.Length / 16);
    }

    static Result Desktop(string to)
    {
        var (at, count) = Where();
        int want = to switch
        {
            "next" => (at + 1) % count,
            "previous" => (at + count - 1) % count,
            _ => int.TryParse(to, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number - 1 : -1,
        };
        if (count < 2) return new("Стол у тебя один. Новый добавляет Win+Ctrl+D.", false);
        if (want < 0 || want >= count) return new($"Такого стола нет, всего их {count}.", false);
        for (int step = at; step != want; step += Math.Sign(want - at))
        {
            Win.Chord(0x11, 0x5B, want > at ? 0x27 : 0x25);
            Thread.Sleep(350);
        }
        return Where().At == want ? new($"Стол {want + 1}.") : new("Стол не переключился.", false);
    }

    static string Cut(string text) => text.Length > 40 ? text.Substring(0, 40) : text;
}

/// <summary>
/// Музыка и видео: тот же пульт, что в Windows показывают кнопки громкости. Он из новых частей Windows,
/// поэтому берём его по имени: в проекте нет и не нужно лишних пакетов.
/// </summary>
static class Player
{
    static Type Part(string name, string home) => Type.GetType($"{name}, {home}, ContentType=WindowsRuntime", throwOnError: true)!;

    public static Result Do(string what)
    {
        if (what is not ("play" or "pause" or "next" or "previous")) return new("С музыкой умею: пауза, дальше, следующий и предыдущий трек.", false);
        try
        {
            Type managerType = Part("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager", "Windows.Media.Control");
            object manager = Wait(managerType.GetMethod("RequestAsync")!, null);
            object? session = managerType.GetMethod("GetCurrentSession")!.Invoke(manager, null);
            if (session == null) return new("Сейчас ничего не играет.", false);
            Type type = Part("Windows.Media.Control.GlobalSystemMediaTransportControlsSession", "Windows.Media.Control");
            bool Playing()
            {
                object info = type.GetMethod("GetPlaybackInfo")!.Invoke(session, null);
                Type infoType = Part("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackInfo", "Windows.Media.Control");
                return Convert.ToInt32(infoType.GetProperty("PlaybackStatus")!.GetValue(info)) == 4;
            }
            bool playing = Playing();
            if (what == "pause" && !playing) return new("Сейчас ничего не играет.", false);
            if (what == "play" && playing) return new("Уже играет.");
            string name = what switch { "play" => "TryPlayAsync", "pause" => "TryPauseAsync", "next" => "TrySkipNextAsync", _ => "TrySkipPreviousAsync" };
            if (!(bool)Wait(type.GetMethod(name)!, session)) return new("Плеер не послушался.", false);
            if (what is "next" or "previous") return new(what == "next" ? "Включил следующий." : "Вернул предыдущий.");
            for (int i = 0; i < 15 && Playing() != (what == "play"); i++) Thread.Sleep(150);
            return Playing() == (what == "play") ? new(what == "play" ? "Играет." : "Пауза.") : new("Плеер промолчал, похоже, ничего не поменялось.", false);
        }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or TargetInvocationException or NullReferenceException or InvalidCastException or TimeoutException or NotSupportedException or PlatformNotSupportedException)
        {
            return new("До плеера не дотянулся.", false);
        }
    }

    static object Wait(MethodInfo method, object? thing)
    {
        object task = method.Invoke(thing, null);
        PropertyInfo status = Part("Windows.Foundation.IAsyncInfo", "Windows.Foundation").GetProperty("Status")!;
        for (int i = 0; i < 300; i++, Thread.Sleep(10))
        {
            int now = Convert.ToInt32(status.GetValue(task));
            if (now == 1) return method.ReturnType.GetMethod("GetResults")!.Invoke(task, null);
            if (now > 1) break;
        }
        throw new TimeoutException();
    }
}
