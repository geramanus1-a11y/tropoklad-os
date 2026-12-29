using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Tropo.Terminal;

/// <summary>Кусок «Windows» в памяти.</summary>
sealed class FakeChange : Change
{
    readonly string _name;
    readonly bool _admin;
    readonly string _noUndo;

    public FakeChange(string name, string now = "off", bool admin = false, string noUndo = "")
    {
        _name = name;
        Now = now;
        _admin = admin;
        _noUndo = noUndo;
    }

    public string Now;
    public int Sets;
    /// <summary>Что случится вместо обычного шага.</summary>
    public Action<string>? Instead;
    public bool Blind;

    public override string Name => _name;
    public override bool Admin => _admin;
    public override string NoUndo => _noUndo;
    public override string UndoNote(string state) => $"станет {state}";
    public override int Settle => 0;
    public override bool Fits(string target, string state) => target.Length > 0 && !target.Contains(" ") && state is "on" or "off" or "half" or Temp.Clean or Winget.Here;
    public override string Read(string target) => Blind ? throw new TropoException("не вижу") : Now;

    public override void Set(string target, string state, Action<int, string> started)
    {
        Sets++;
        if (Instead != null) Instead(state);
        else Now = state;
    }

    public override string Say(string target, string state) => $"{_name} {state}";
}

/// <summary>Человек по сценарию: ответы заранее, всё сказанное запоминается.</summary>
sealed class FakeScreen : IScreen
{
    readonly Queue<string> _answers;
    public readonly List<string> Said = new();
    public readonly List<Tone> Tones = new();
    public int Asked;
    public Action<string>? OnAgree;

    public FakeScreen(params string[] answers) => _answers = new(answers);

    public string All => string.Join("\n", Said);
    public void Say(string text, Tone tone = Tone.Plain) { Said.Add(text); Tones.Add(tone); }
    public void Busy(string text) { }

    public bool Agree(string question)
    {
        Asked++;
        Said.Add(question);
        OnAgree?.Invoke(question);
        return _answers.Count > 0 && Words.Yes(_answers.Dequeue());
    }

    public string? Line(string prompt) => _answers.Count > 0 ? _answers.Dequeue() : null;
    public string Secret(string prompt) => Line(prompt) ?? "";
}

sealed class FakePc : IPc
{
    public Queue<Finding> Sounds = new();
    public Finding Nothing = new("всё хорошо", well: true);
    public (int, long) Old = (3, 5L << 20);
    public List<string> Opened = new();

    public IEnumerable<Line> Computer() => new[] { new Line("Диск C: свободно 50 ГБ", true) };
    public Finding Sound() => Sounds.Count > 0 ? Sounds.Dequeue() : Nothing;
    public Finding Net() => Nothing;
    public void WaitForNet() { }
    public (IEnumerable<string> Lines, bool Whole) Space() => (new[] { "На диске C: свободно 1 ГБ" }, true);
    public (int Files, long Bytes) Temp() => Old;
    public void Open(Window window) => Opened.Add(window.Name);
    public void Malysh() => Opened.Add("малыш");

    /// <summary>Что лежит на столе сейчас и что появится к следующему взгляду.</summary>
    public Queue<string[]> Icons = new();
    public ISet<string> Shortcuts() => new HashSet<string>(Icons.Count > 0 ? Icons.Dequeue() : new string[0]);
}

sealed class FakePrograms : IPrograms
{
    public string Lack = "";
    public List<Found> List = new();
    public string Asked = "";
    public string Missing() => Lack;

    public List<Found> Search(string words)
    {
        Asked = words;
        return List;
    }
}

/// <summary>Стол без окон: что на нём есть, задано заранее, каждый шаг рук записан.</summary>
sealed class FakeDesk : IDesk
{
    public readonly Dictionary<string, Spot> Spots = new();
    public readonly List<string> Did = new();
    public List<Spot> Inputs = new();
    public bool Covered, Closed;
    public Rectangle? Place, StartMenu = new(0, 760, 48, 40), Opened = new(100, 100, 600, 400);
    /// <summary>На каком шаге человек тронул мышь.</summary>
    public string Touch = "-";
    public Action? Tapped;

    public static Spot Page(string id, string name) => new(Permit.Settings, "ListItem", id, name, new Rectangle(100, 100, 250, 50));

    public Rectangle Screen => new(0, 0, 1280, 800);
    public void Settings(string page) => Do("открыл:" + page);
    public Spot? Find(int seconds, params string[] ids) => ids.Where(Spots.ContainsKey).Select(id => Spots[id]).FirstOrDefault();
    public Spot? Button(params string[] names) => Find(0, names);
    public IReadOnlyList<Spot> Fields() => Inputs;
    public bool OnTop(Spot spot) => !Covered;
    public void Move(Rectangle to, string caption) => Do("еду:" + caption);
    public Action<string>? Pressed;

    public void Press(Spot spot)
    {
        Do("нажал:" + spot.Name);
        Pressed?.Invoke(spot.Id);
    }

    public string Caption = "";

    public void Show(Rectangle box, string caption, int seconds)
    {
        Caption = caption;
        Do($"рамка:{box.X},{box.Y},{box.Width},{box.Height}");
    }

    public Rectangle? Icon(string name) => Place;
    public Rectangle? Start() => StartMenu;
    public void Dispose() => Closed = true;

    public void Tap()
    {
        Do("кольцо");
        Tapped?.Invoke();
    }

    public Rectangle? Launch(string shortcut, int seconds)
    {
        Do("запустил:" + shortcut);
        return Opened;
    }

    void Do(string what)
    {
        if (what.StartsWith(Touch)) throw new StopException("Остановился");
        Did.Add(what);
    }
}
