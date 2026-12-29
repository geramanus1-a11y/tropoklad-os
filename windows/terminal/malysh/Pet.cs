using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Tropo.Terminal.Malysh;

/// <summary>Запуск малыша: одна копия на человека, своё окно без терминала, автозапуск.</summary>
static class Pet
{
    public const string Key = "--malysh";
    const string Shot = "--snimok", Name = "TropoMalysh", Startup = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Зовёт малыша из терминала. Уже сидит: покажется.</summary>
    public static void Call() => Process.Start(new ProcessStartInfo(Application.ExecutablePath, Key) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();

    /// <summary>Терминал рядом с малышом, для тех, кому нужен большой экран.</summary>
    public static void Terminal() => Process.Start(new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = true })?.Dispose();

    public static int Run(string[] args)
    {
        int code = 0;
        var thread = new Thread(() => code = Open(args));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return code;
    }

    static int Open(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length == 4 && args[1] == Shot) return Snap(args[2], args[3]);
        using var call = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + Name, out bool first);
        if (!first)
        {
            call.Set();
            return 0;
        }
        FreeConsole();
        Directory.CreateDirectory(Kit.Home);
        using var nook = new Nook();
        RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(call, (_, _) => nook.Later(nook.Appear), null, -1, false);
        Application.Run(nook);
        wait.Unregister(null);
        return 0;
    }

    /// <summary>Картинка окна для проверок. Экран не снимает, рисует только само окно.</summary>
    static int Snap(string file, string state)
    {
        using var nook = new Nook(state);
        nook.Show();
        Application.DoEvents();
        using var picture = new Bitmap(nook.Width, nook.Height);
        nook.DrawToBitmap(picture, new Rectangle(Point.Empty, nook.Size));
        picture.Save(file);
        return 0;
    }

    public static bool Autostart
    {
        get
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(Startup);
            return key?.GetValue(Name) is string line && line.StartsWith($"\"{Application.ExecutablePath}\"", StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(Startup);
            if (value) key.SetValue(Name, $"\"{Application.ExecutablePath}\" {Key}");
            else key.DeleteValue(Name, false);
        }
    }

    [DllImport("kernel32.dll")] static extern bool FreeConsole();
}

/// <summary>Уголок малыша: монитор, он сам, табличка с железом и поле для просьбы. Рисунки общие с Linux, src/desktop/pet.</summary>
sealed class Nook : Form, IScreen, IHere
{
    enum Wait { None, Agree, Line, Secret }

    // Ряд рисунка, кадров, пауза, повторов (0 без конца), ряд и кадр покоя. То же, что moves в Desk.qml.
    static readonly Dictionary<string, int[]> Moves = new()
    {
        ["work"] = new[] { 0, 8, 110, 0, 0, 0 }, ["hands"] = new[] { 1, 6, 160, 0, 1, 0 }, ["ask"] = new[] { 2, 6, 130, 2, 1, 0 }, ["listen"] = new[] { 2, 6, 130, 1, 1, 0 },
        ["happy"] = new[] { 3, 8, 130, 3, 2, 2 }, ["trouble"] = new[] { 1, 1, 100, 1, 1, 0 }, ["sleep"] = new[] { 5, 6, 500, 1, 6, 0 },
    };

    static readonly Color Back = Color.FromArgb(0x04, 0x18, 0x0f), ButtonFill = Color.FromArgb(0x1b, 0x5a, 0x48), Hover = Color.FromArgb(0x20, 0x68, 0x50), Glass = Color.FromArgb(0x03, 0x0e, 0x0b), Mint = Color.FromArgb(0x7d, 0xf5, 0xbb),
        Dim = Color.FromArgb(0x5f, 0x9a, 0x82), Amber = Color.FromArgb(0xff, 0xd4, 0x79), Pale = Color.FromArgb(0xc8, 0xf7, 0xdf), Clear = Color.FromArgb(0xff, 0x00, 0xfe);

    static readonly Color Hot = Color.FromArgb(0xff, 0x7b, 0x6b);
    static readonly Color LoadInk = Color.FromArgb(0xa9, 0xdc, 0xc5);
    static readonly Color Unlit = Color.FromArgb(0x12, 0x3a, 0x2f);
    internal static readonly Color ScrollInk = Color.FromArgb(0x2f, 0xae, 0x7d);
    readonly Bitmap? _hero = Picture("hero.png"), _desk = Picture("desk.png");
    readonly Paper _paper = new() { BackColor = Glass, Name = "Ответ" };
    readonly TextBox _field = new() { BorderStyle = BorderStyle.None, BackColor = Glass, ForeColor = Pale, AccessibleName = "Просьба для Тропо", AccessibleRole = AccessibleRole.Text };
    readonly Button _yes, _no, _stop, _wipe, _fold, _away;
    readonly Button _mic = new()
    {
        Text = "", Visible = false, TabStop = true, FlatStyle = FlatStyle.Flat,
        AccessibleName = "Микрофон", AccessibleRole = AccessibleRole.PushButton,
        Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
    };
    readonly Voice _voice;
    readonly ToolTip _micTip = new();
    readonly System.Windows.Forms.Timer _voiceTick = new() { Interval = 30 };
    const int VoiceHotKey = 0x5470;
    const uint VoiceModifiers = 0x4000 | 0x0002 | 0x0001;   // MOD_NOREPEAT, Ctrl, Alt
    readonly bool _demo;
    bool _voiceHere, _voiceKey, _voiceApps;
    (string Text, int Start, int Length)? _beforeSecret;
    readonly System.Windows.Forms.Timer _step = new(), _second = new() { Interval = 1000 };
    readonly NotifyIcon? _tray;
    readonly ContextMenuStrip _menu = new();
    readonly Gauges _gauges = new();
    readonly Reminders _reminders;
    readonly Brain _brain = Kit.Brain();
    readonly Gate _gate = Kit.Gate();
    readonly Brain _ours;
    readonly int _hereProcess = System.Diagnostics.Process.GetCurrentProcess().Id;
    readonly Here _here;
    readonly Halo _halo;
    Brain? _chosenMind;
    Kit? _kit;
    Updates? _updates;
    readonly string _file = Path.Combine(Kit.Home, "malysh.json");

    List<Gauge> _rows = new();
    string _mood = "sleep";
    int _frame = Moves["sleep"][1], _px = 3;
    bool _small, _shaded, _placed;
    bool _compact, _animate;
    int _textScale = 100;
    Rectangle _input;
    volatile bool _reading;
    long _nextRead;
    DateTime _calm = DateTime.MaxValue;
    Point? _spot, _grab;
    Font? _font;

    // Разговор идёт в своём потоке, а окно тем временем живёт. Между ними только эти поля.
    TaskCompletionSource<string?>? _question;
    volatile Wait _wait;
    volatile bool _working, _closing;

    public Nook(string demo = "")
    {
        _demo = demo != "";
        _ours = Brain.Through(_gate);
        _voice = new Voice(() => new VoiceProcess(), Later, () => VoiceRestricted);
        _voice.Changed += VoiceChanged;
        _voice.Notice += VoiceNotice;
        _voice.Heard += VoiceHeard;
        _reminders = new Reminders(Path.Combine(Kit.Home, "reminders.json"));
        Text = "Тропо";
        FormBorderStyle = FormBorderStyle.None;
        _halo = new Halo(_hereProcess);
        _here = new Here(this, Agree, null, "");
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = true;
        TopMost = true;
        DoubleBuffered = true;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = TransparencyKey = Clear;
        _yes = Make("Да", "Да", () => Give("да"));
        _no = Make("Нет", "Нет", () => Give("нет"));
        _stop = Make("Стоп", "Остановить", Halt);
        _wipe = Make("Убрать", "Убрать ответ", () => { _paper.Wipe(); Mood("sleep"); Buttons(); });
        _fold = Make("–", "Свернуть", () => Fold(true));
        _away = Make("×", "Убрать к часам", Away);
        _mic.FlatAppearance.BorderSize = 0;
        _mic.Paint += PaintMic;
        _mic.SizeChanged += (_, _) =>
        {
            if (_mic.Width < 2 || _mic.Height < 2) return;
            using var shape = new GraphicsPath();
            shape.AddEllipse(_mic.ClientRectangle);
            _mic.Region = new Region(shape);
        };
        _mic.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) VoiceDown(Voice.Hold.Mouse);
        };
        _mic.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _voice.Release(Voice.Hold.Mouse);
        };
        _mic.MouseCaptureChanged += (_, _) =>
        {
            if (!_mic.Capture && _voice.Source == Voice.Hold.Mouse)
            {
                if ((Control.MouseButtons & MouseButtons.Left) != 0) _voice.Cancel();
                else _voice.Release(Voice.Hold.Mouse);
            }
        };
        _mic.KeyUp += (_, e) =>
        {
            if (e.KeyCode != Keys.Space) return;
            _voice.Release(Voice.Hold.Space);
            e.Handled = true;
        };
        _mic.LostFocus += (_, _) =>
        {
            if (_voice.Source == Voice.Hold.Space) _voice.Cancel();
        };
        _voiceTick.Tick += (_, _) => CheckVoiceHold();
        _field.TextChanged += (_, _) =>
        {
            if (_field.TextLength == 0 || VoiceRestricted) _voice.DiscardReview();
            if (_voice.Active && !VoiceRestricted && _field.TextLength != 0) _voice.Cancel();
        };
        Controls.AddRange(new Control[] { _field, _mic, _yes, _no, _stop, _wipe, _fold, _away, _paper });
        for (int i = 0; i < Controls.Count; i++)
        {
            Control control = Controls[i];
            control.TabIndex = i;
            control.GotFocus += (_, _) => Invalidate();
            control.LostFocus += (_, _) => Invalidate();
        }
        _field.HandleCreated += (_, _) => Hint(_field.AccessibleDescription ?? "Напиши Тропо…");
        _step.Tick += (_, _) => Step();
        _second.Tick += (_, _) => Second();
        Activated += (_, _) => Invalidate();
        Deactivate += (_, _) =>
        {
            if (_voice.Source is Voice.Hold.Mouse or Voice.Hold.Space) _voice.Cancel();
            Invalidate();
        };
        VisibleChanged += (_, _) => { if (Visible && !_demo) _second.Start(); };
        Remember();
        Choices();
        if (demo == "")
        {
            _tray = new NotifyIcon { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath), Text = "Тропо", Visible = true, ContextMenuStrip = _menu };
            _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Appear(); };
            SystemEvents.DisplaySettingsChanged += Moved;
            SystemEvents.SessionSwitch += _voice.SessionChanged;
            Load += (_, _) => Greet();
            Shown += (_, _) => _updates = UpdateWindow.Start(text =>
            {
                if (text == Updates.Notice) Later(() => { if (_small) Fold(false); });
                Say(text);
            });
        }
        else Demo(demo);
    }

    protected override bool ShowWithoutActivation => true;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.KeyCode) == Keys.Escape && _voice.Active)
        {
            _voice.Cancel();
            return true;
        }
        if (keyData == Keys.Space && _mic.Focused && _voiceHere)
        {
            // При удержании пробела Windows повторяет нажатие. Берём только первое.
            if ((msg.LParam.ToInt64() & 0x40000000L) == 0) VoiceDown(Voice.Hold.Space);
            return true;
        }
        if (keyData == Keys.Enter && _field.Focused)
        {
            if (_voice.Active) _voice.Cancel();
            else if ((msg.LParam.ToInt64() & 0x40000000L) == 0) Send(fromEnter: true);
            return true;
        }
        if (keyData == Keys.Apps || keyData == (Keys.Shift | Keys.F10))
        {
            _menu.Show(this, Point.Empty);
            return true;
        }
        if (_small && (keyData is Keys.Enter or Keys.Space))
        {
            Appear();
            return true;
        }
        if (keyData == Keys.Escape)
        {
            if (_wait != Wait.None || _working) Halt();
            else if (!_small) Fold(true);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    static Bitmap? Picture(string name)
    {
        using Stream? stream = typeof(Nook).Assembly.GetManifestResourceStream("pet." + name);
        if (stream == null) return null;
        using var picture = new Bitmap(stream);
        return new Bitmap(picture);   // копия: исходный держал бы поток открытым
    }

    Button Make(string text, string about, Action act)
    {
        var button = new Button { Text = text, AccessibleName = about, AccessibleRole = AccessibleRole.PushButton, FlatStyle = FlatStyle.Flat, BackColor = ButtonFill, ForeColor = Pale, Visible = false, TabStop = true, Cursor = Cursors.Hand, UseVisualStyleBackColor = false, Padding = Padding.Empty };
        button.Paint += (_, e) =>
        {
            if (button.Focused) Outline(e.Graphics, button.ClientRectangle, SystemInformation.HighContrast ? button.ForeColor : Mint);
        };
        button.Click += (_, _) => act();
        return button;
    }

    // ---------- голос

    bool VoiceRestricted => _working || _brainBusy || _wait != Wait.None || _field.UseSystemPasswordChar;

    static bool Down(Keys key) => (GetAsyncKeyState((int)key) & 0x8000) != 0;
    static bool VoiceChord => Down(Keys.ControlKey) && Down(Keys.Menu) && Down(Keys.F9);

    void CheckVoiceFile()
    {
        if (_closing || _demo || !IsHandleCreated) return;
        bool here = VoiceProcess.Available;
        if (_voiceHere == here) return;
        _voiceHere = here;
        if (here)
        {
            _voiceKey = RegisterHotKey(Handle, VoiceHotKey, VoiceModifiers, (uint)Keys.F9);
        }
        else
        {
            UnregisterVoiceKey();
            _voice.Disconnect();
            if (_mic.Focused && !_small) _field.Focus();
            _voiceApps = false;
        }
        VoiceChanged();
        Arrange();
    }

    void UnregisterVoiceKey()
    {
        if (_voiceKey && IsHandleCreated) UnregisterHotKey(Handle, VoiceHotKey);
        _voiceKey = false;
    }

    void VoiceDown(Voice.Hold source)
    {
        if (_closing || _demo || _voice.Active || !_voiceHere) return;
        if (!VoiceProcess.Available)
        {
            CheckVoiceFile();
            return;
        }

        if (!VoiceRestricted)
        {
            if (source == Voice.Hold.Global) Appear();
            if (_field.TextLength != 0)
            {
                VoiceNotice("В поле уже есть текст. Сначала отправь его или сотри.");
                return;
            }
        }

        // Пуск иногда отвечает долго. Микрофон этого не ждёт.
        if (!_voiceApps)
        {
            _voiceApps = true;
            Task.Run(() =>
            {
                try
                {
                    var apps = new Apps().VoiceNames();
                    Later(() =>
                    {
                        if (!_closing && _voiceHere) _voice.SetApps(apps.Names, apps.Aliases);
                    });
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException
                    or InvalidOperationException or COMException or System.Security.SecurityException)
                {
                    Later(() => _voiceApps = false);
                }
            });
        }
        _voice.Press(source);
    }

    void CheckVoiceHold()
    {
        if (_closing) return;
        if (!_voice.Active)
        {
            // У «забудь поправки» тоже есть срок ожидания ответа.
            _voice.Tick();
            return;
        }
        // Проверяем только нужные кнопки и только во время голосовой просьбы.
        if (Down(Keys.Escape))
        {
            _voice.Cancel();
            return;
        }
        if (_voice.Source == Voice.Hold.Global && !VoiceChord)
            _voice.Release(Voice.Hold.Global);
        else if (_voice.Source == Voice.Hold.Space && !Down(Keys.Space))
            _voice.Release(Voice.Hold.Space);
        else if (_voice.Source == Voice.Hold.Mouse && !_mic.Capture)
            _voice.Cancel();
        _voice.Tick();
    }

    void VoiceChanged()
    {
        if (_closing) return;
        _voiceTick.Enabled = _voice.NeedsTick;
        string name = _voice.State switch
        {
            Voice.Stage.Loading => "Микрофон готовится",
            Voice.Stage.Starting => "Включаю микрофон",
            Voice.Stage.Listening => VoiceRestricted ? "Микрофон слушает. Скажи «стоп»" : "Микрофон слушает",
            Voice.Stage.Recognising => "Разбираю слова",
            Voice.Stage.Forgetting => "Забываю голосовые поправки",
            _ => "Микрофон",
        };
        string about = "Зажми кнопку мышью или удерживай пробел. Отпусти, когда закончишь. Esc отменяет запись."
            + (_voiceKey ? " Из любого окна можно зажать Ctrl+Alt+F9."
                         : " Сочетание Ctrl+Alt+F9 сейчас недоступно.");
        if (_mic.AccessibleName != name) _mic.AccessibleName = name;
        if (_mic.AccessibleDescription != about)
        {
            _mic.AccessibleDescription = about;
            _micTip.SetToolTip(_mic, about);
        }
        _mic.Invalidate();
    }

    void VoiceNotice(string text)
    {
        if (_closing) return;
        // Во время работы не закрываем сообщением вопрос или подсказку к секретному вводу.
        if (VoiceRestricted) return;
        _paper.Add(text, Amber);
        _paper.Follow();
        Buttons();
    }

    void VoiceHeard(string text, Voice.ActionKind action)
    {
        if (_closing) return;
        if (action == Voice.ActionKind.Stop)
        {
            _halo.Hide();
            if (VoiceRestricted) Halt();
            else VoiceNotice("Я остановился.");
            return;
        }

        // Проверяем ещё раз у самого поля. За время распознавания мог появиться вопрос.
        if (VoiceRestricted || _field.TextLength != 0 || action == Voice.ActionKind.Ignore)
        {
            _voice.DiscardReview();
            return;
        }
        Appear();
        if (VoiceRestricted || _field.TextLength != 0)
        {
            _voice.DiscardReview();
            return;
        }
        _field.Text = text;
        _field.SelectionStart = _field.TextLength;
        _field.SelectionLength = 0;
        _field.Focus();

        if (action == Voice.ActionKind.Send) Send();
        else VoiceNotice("Проверь, правильно ли я услышал. Если всё верно, нажми Enter.");
    }

    void PaintMic(object? sender, PaintEventArgs e)
    {
        int size = Math.Min(_mic.Width, _mic.Height);
        if (size < 8) return;
        Graphics g = e.Graphics;
        GraphicsState saved = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(size / 28f, size / 28f);
            bool high = SystemInformation.HighContrast;
            bool listening = _voice.State == Voice.Stage.Listening;
            Color ink = high ? SystemColors.ControlText : listening ? Mint : Pale;
            Color edge = high ? SystemColors.ControlText : _voice.Active ? Amber : Dim;
            Color fill = high ? SystemColors.Control : listening ? Glass : ButtonFill;
            using var back = new SolidBrush(fill);
            using var ring = new Pen(_mic.Focused ? ink : edge, _mic.Focused ? 2.5f : 1.5f);
            g.FillEllipse(back, 0, 0, 28, 28);
            g.DrawEllipse(ring, 1.5f, 1.5f, 25, 25);

            if (listening && _voice.Level > 0)
            {
                using var level = new Pen(high ? SystemColors.Highlight : Mint, 3);
                g.DrawArc(level, 2, 2, 24, 24, -90, 360f * _voice.Level / 100);
            }

            using var pen = new Pen(ink, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var solid = new SolidBrush(ink);
            if (_voice.State is Voice.Stage.Loading or Voice.Stage.Starting or Voice.Stage.Recognising)
            {
                for (int i = 0; i < 3; i++) g.FillEllipse(solid, 7 + 5.5f * i, 12.5f, 3, 3);
                return;
            }

            using var capsule = new Pen(ink, 5) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(capsule, 14, 8.5f, 14, 13);
            g.DrawArc(pen, 8.5f, 8, 11, 11, 0, 180);
            g.DrawLine(pen, 14, 19, 14, 22);
            g.DrawLine(pen, 11, 22, 17, 22);
        }
        finally { g.Restore(saved); }
    }

    // ---------- место и размер

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Preferences();
        if (!_demo)
        {
            _second.Start();
            Second();
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        UnregisterVoiceKey();
        _voiceHere = false;
        if (!_closing) _voice.Disconnect();
        _halo.Hide();
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && m.WParam == new IntPtr(VoiceHotKey))   // WM_HOTKEY
        {
            if (_voiceKey && VoiceChord && !Down(Keys.Escape)) VoiceDown(Voice.Hold.Global);
            return;
        }
        base.WndProc(ref m);
        if (m.Msg == 0x2E0)   // WM_DPICHANGED
        {
            if (_placed)
            {
                var rect = Marshal.PtrToStructure<NativeRect>(m.LParam);
                RememberCorner(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));
            }
            Later(Arrange);
        }
        if (m.Msg is 0x1A or 0x15 or 0x31A) Later(Preferences);   // настройки Windows или системные цвета
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }

    void Preferences()
    {
        _animate = Win.Animations;
        _textScale = Win.TextScale;
        bool high = SystemInformation.HighContrast;
        _menu.RenderMode = high ? ToolStripRenderMode.System : ToolStripRenderMode.ManagerRenderMode;
        if (_paper.ContextMenuStrip != null) _paper.ContextMenuStrip.RenderMode = _menu.RenderMode;
        _field.BackColor = _paper.BackColor = high ? SystemColors.Window : Glass;
        _field.ForeColor = _paper.ForeColor = high ? SystemColors.WindowText : Pale;
        foreach (Button button in Controls.OfType<Button>())
        {
            button.BackColor = high ? SystemColors.Control : ButtonFill;
            button.ForeColor = high ? SystemColors.ControlText : Pale;
            button.FlatAppearance.BorderColor = high ? SystemColors.ControlText : Pale;
            button.FlatAppearance.MouseOverBackColor = high ? SystemColors.Control : Hover;
            button.FlatAppearance.MouseDownBackColor = button.BackColor;
        }
        Buttons();
    }

    void Moved(object sender, EventArgs e) => Later(Arrange);

    /// <summary>Свёрнутый: только он сам, без стола, прозрачное вокруг.</summary>
    static readonly Rectangle Bust = new(0, 20, 38, 43);

    void Arrange()
    {
        if (!IsHandleCreated) return;
        float dpi = GetDpiForWindow(Handle) / 96f;
        _px = Math.Max(2, (int)Math.Round(3 * dpi));
        int P(int units) => units * _px;
        // Правый и нижний края не входят в прямоугольник монитора.
        Rectangle area = System.Windows.Forms.Screen.FromPoint(_spot is { } pt ? new Point(pt.X - 1, pt.Y - 1) : Point.Empty).WorkingArea;
        _compact = SystemInformation.HighContrast || _textScale > 100 || _hero == null || _desk == null
            || P(128) > area.Width || P(72) > area.Height;
        float letter = _compact ? Math.Min(13f * dpi * _textScale / 100, Math.Min(area.Width / 11f, area.Height / 6f)) : 4.2f * _px;
        Size size = _small ? new(P(Bust.Width), P(Bust.Height)) : new(P(128), P(72));
        if (_small && _compact)
            size = new(Math.Max(size.Width, (int)(letter * 4)), size.Height);
        if (_compact && !_small)
            size = new(Math.Min(area.Width, (int)(30 * letter)), Math.Min(area.Height, (int)(17 * letter)));
        Point corner = _spot ?? new(area.Right - P(3), area.Bottom - P(3));
        corner = new(Math.Max(area.Left + size.Width, Math.Min(area.Right, corner.X)), Math.Max(area.Top + size.Height, Math.Min(area.Bottom, corner.Y)));
        _placed = false;
        Bounds = new Rectangle(corner.X - size.Width, corner.Y - size.Height, size.Width, size.Height);
        _placed = true;
        if (_font?.Size != letter)
        {
            Font? old = _font;
            _font = new Font("Segoe UI", letter, GraphicsUnit.Pixel);
            foreach (Control control in Controls) control.Font = _font;
            _menu.Font = _font;
            if (_paper.ContextMenuStrip != null) _paper.ContextMenuStrip.Font = _font;
            old?.Dispose();
        }
        _paper.Visible = _field.Visible = !_small;
        _mic.Visible = _voiceHere && !_small;
        if (!_small)
        {
            int pad = _px;
            int left = _compact ? 2 * pad : P(8), right = _compact ? Width - left : P(84);
            int h = Math.Max(P(8), _field.PreferredHeight + 2 * pad);
            int y = _compact ? Height - h * 2 - 3 * pad : P(47);
            _paper.Edge = pad;
            _paper.Bounds = new(left, left, right - left, y - left - pad);
            _yes.Bounds = new(left, y, h * 2, h);
            _no.Bounds = new(left + 2 * h + pad, y, h * 2, h);
            _wipe.Bounds = _stop.Bounds = new(left, y, 3 * h, h);
            _fold.Bounds = new(right - 2 * h - pad, y, h, h);
            _away.Bounds = new(right - h, y, h, h);
            _input = _compact ? new(left - pad, Height - h - pad, right - left + 2 * pad, h)
                              : new(P(4), P(64), P(86), P(7));
            if (_voiceHere)
            {
                int diameter = _input.Height;
                _mic.Bounds = new Rectangle(_input.Right - diameter, _input.Top, diameter, diameter);
                _input.Width = Math.Max(3 * pad, _input.Width - diameter - pad);
            }
            _field.Bounds = new(_input.Left + pad, _input.Top + (_input.Height - _field.PreferredHeight) / 2,
                Math.Max(1, _input.Width - 2 * pad), _field.PreferredHeight);
        }
        Animation();
        Invalidate(true);
    }

    bool Asks => _wait == Wait.Agree;
    bool Busy => _working && !Asks;
    bool Told => !_working && _paper.Full;

    void Buttons()
    {
        bool restore = ((_yes.Focused || _no.Focused) && !Asks) || (_stop.Focused && !Busy) || (_wipe.Focused && !Told);
        if (restore && !_small) _field.Focus();
        _yes.Visible = _no.Visible = Asks && !_small;
        _stop.Visible = Busy && !_small;
        _wipe.Visible = Told && !_small;
        _fold.Visible = _away.Visible = !_small;
        AccessibleName = _small ? "Тропо, свёрнут. Enter — раскрыть" : Text;
        bool secret = _wait == Wait.Secret;
        if (_wait != Wait.None) _voice.DiscardReview();
        if (secret && !_field.UseSystemPasswordChar)
        {
            _beforeSecret = (_field.Text, _field.SelectionStart, _field.SelectionLength);
            _field.Clear();
        }
        _field.UseSystemPasswordChar = secret;
        if (!secret && _beforeSecret is { } draft)
        {
            _beforeSecret = null;
            _field.Text = draft.Text;
            _field.Select(draft.Start, draft.Length);
        }
        _field.AccessibleName = secret ? "Секретный ввод для Тропо" : "Просьба для Тропо";
        Arrange();
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (_placed && WindowState == FormWindowState.Normal) RememberCorner(Bounds);
    }

    void RememberCorner(Rectangle bounds)
    {
        // При переносе угол уже может быть на соседнем экране, а большая часть окна ещё здесь.
        Rectangle area = System.Windows.Forms.Screen.FromRectangle(bounds).WorkingArea;
        _spot = new(Math.Max(area.Left + 1, Math.Min(area.Right, bounds.Right)),
            Math.Max(area.Top + 1, Math.Min(area.Bottom, bounds.Bottom)));
    }

    void Fold(bool small)
    {
        if (small) _voice.Cancel();
        _small = small;
        if (small) ActiveControl = null;
        Buttons();
        if (!small && ContainsFocus) _field.Focus();
        Keep();
    }

    public void Appear()
    {
        _shaded = false;
        Show();
        WindowState = FormWindowState.Normal;
        if (_small) Fold(false);
        Activate();
        _field.Focus();
    }

    void Away()
    {
        _voice.Cancel();
        Hide();
        _tray?.ShowBalloonTip(4000, "Тропо", "Я тут, у часов. Нажми на значок, и вернусь.", ToolTipIcon.None);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) _grab = e.Location;
        if (e.Button == MouseButtons.Right) _menu.Show(Cursor.Position);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_grab is not { } from || Math.Abs(e.X - from.X) + Math.Abs(e.Y - from.Y) < 5) return;
        ReleaseCapture();
        SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero);   // дальше окно таскает сама Windows
        _grab = null;
        RememberCorner(Bounds);
        Arrange();
        Keep();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_grab != null && e.Button == MouseButtons.Left)
        {
            if (_small) Fold(false);
            else _field.Focus();
        }
        _grab = null;
    }

    void Remember()
    {
        try
        {
            if (!File.Exists(_file)) return;
            var saved = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(_file, Encoding.UTF8));
            _small = saved.TryGetValue("small", out object small) && small is true;
            TopMost = !(saved.TryGetValue("top", out object top) && top is false);
            if (saved.TryGetValue("x", out object x) && saved.TryGetValue("y", out object y)) _spot = new(Convert.ToInt32(x), Convert.ToInt32(y));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or FormatException or InvalidCastException or OverflowException or NullReferenceException) { }
    }

    void Keep()
    {
        var saved = new Dictionary<string, object> { ["small"] = _small, ["top"] = TopMost };
        if (_spot is { } spot) (saved["x"], saved["y"]) = (spot.X, spot.Y);
        try { File.WriteAllText(_file, new JavaScriptSerializer().Serialize(saved), new UTF8Encoding(false)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // место забудется, и только
    }

    void Choices()
    {
        ToolStripMenuItem Item(string text, Action act)
        {
            var item = new ToolStripMenuItem(text);
            item.Click += (_, _) => act();
            _menu.Items.Add(item);
            return item;
        }
        Item("Показать", Appear);
        Item("Свернуть", () => Fold(true));
        ToolStripMenuItem top = Item("Поверх окон", () => { TopMost = !TopMost; Keep(); });
        ToolStripMenuItem start = Item("Автозапуск", () => Pet.Autostart = !Pet.Autostart);
        _menu.Items.Add(new ToolStripSeparator());
        Item("Нейросеть…", () => { Appear(); Begin("ключ"); });
        Item("Показатели ПК", () => MessageBox.Show(this,
            _rows.Count == 0 ? "Показаний пока нет." : string.Join(Environment.NewLine, Gauges.Words(_rows)), Text));
        Item("Терминал", Pet.Terminal);
        _menu.Items.Add(new ToolStripSeparator());
        Item("Выйти", Close);
        _menu.Opening += (_, _) => (top.Checked, start.Checked) = (TopMost, Pet.Autostart);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Поломку чинят на полпути: дожидаемся, иначе не узнаем, чем кончилось. Выключение Windows не держим.
        if (_working && _wait == Wait.None && e.CloseReason == CloseReason.UserClosing && !_brainBusy)
        {
            e.Cancel = true;
            _paper.Add("Доделаю и тогда закрывай.", Amber);
            return;
        }
        _updates?.Dispose();
        _closing = true;
        _voiceTick.Stop();
        UnregisterVoiceKey();
        _voice.Dispose();
        Halt();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closing = true;
            _halo.Dispose();
            Interlocked.Exchange(ref _question, null)?.TrySetResult(null);
            UnregisterVoiceKey();
            _voice.Dispose();
            _voiceTick.Dispose();
            _micTip.Dispose();
            SystemEvents.SessionSwitch -= _voice.SessionChanged;
            SystemEvents.DisplaySettingsChanged -= Moved;
            Icon? icon = _tray?.Icon;
            _tray?.Dispose();
            icon?.Dispose();
            _step.Dispose();
            _second.Dispose();
            _menu.Dispose();
            _paper.ContextMenuStrip?.Dispose();
            _hero?.Dispose();
            _desk?.Dispose();
        }
        base.Dispose(disposing);
        if (disposing) _font?.Dispose();
    }

    // ---------- живёт

    void Mood(string mood)
    {
        // О беде и радости помнит минуту, потом снова дремлет.
        _calm = mood is "happy" or "trouble" ? DateTime.UtcNow.AddMinutes(1) : DateTime.MaxValue;
        if (_calm != DateTime.MaxValue) _second.Start();
        if (mood == _mood) return;
        (_mood, _frame) = (mood, 0);
        _step.Interval = Moves[mood][2];
        Animation();
        Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        Animation();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (IsHandleCreated) Animation();
    }

    void Animation()
    {
        int[] move = Moves[_mood];
        _step.Enabled = !_closing && Visible && WindowState != FormWindowState.Minimized
            && _tray != null && _animate && !_compact && (move[3] == 0 || _frame < move[1] * move[3]);
    }

    void Step()
    {
        int[] move = Moves[_mood];
        _frame++;
        if (move[3] == 0) _frame %= move[1];
        else if (_frame >= move[1] * move[3]) _step.Stop();   // показал и замер: в покое ничего не рисуем
        Invalidate(Hero);
    }

    void Second()
    {
        CheckVoiceFile();
        if (DateTime.UtcNow > _calm) Mood("sleep");
        if (_reminders.Due() is { Length: > 0 } due)
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (_small) Fold(false);
            _paper.Add("Напоминание: " + due, Amber);
            Mood("happy");
            System.Media.SystemSounds.Asterisk.Play();
            Buttons();
        }
        // Игра или фильм на весь экран: уходим и сами возвращаемся.
        if (!Visible && !_shaded)
        {
            // У часов. Добавить напоминание можно только во время разговора.
            if (!_working && _calm == DateTime.MaxValue && !_reminders.Pending) _second.Stop();
            return;
        }
        bool full = !_working && !_voice.Active && Win.FullScreen;
        if (full && Visible) { Hide(); _shaded = true; }
        else if (!full && _shaded) { Show(); _shaded = false; }
        if (!Visible || WindowState == FormWindowState.Minimized || _small || _reading || Stopwatch.GetTimestamp() < _nextRead) return;
        _nextRead = Stopwatch.GetTimestamp() + (_working ? 2 : 5) * Stopwatch.Frequency;
        _reading = true;
        Task.Run(() =>
        {
            List<Gauge> rows = _gauges.Read();
            Later(() =>
            {
                if (Gauge.Same(_rows, rows)) return;
                Rectangle old = Board;
                _rows = rows;
                if (Visible && !_small && !_compact) Invalidate(Rectangle.Union(old, Board));
            });
            _reading = false;   // не внутри Later: пока окна нет, он молча ничего не делает
        });
    }

    Rectangle Hero => _small ? ClientRectangle : new(88 * _px, 0, 40 * _px, 72 * _px);
    Rectangle Board => new(90 * _px, 3 * _px, 37 * _px, 27 * _px);

    void Outline(Graphics g, Rectangle box, Color color)
    {
        int width = Math.Max(3, _px / 2);
        using var pen = new Pen(color, width) { Alignment = PenAlignment.Inset };
        g.DrawRectangle(pen, box.X, box.Y, box.Width - 1, box.Height - 1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        int px = _px;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        int[] move = Moves[_mood];
        bool moving = _step.Enabled || (_tray == null && _animate);
        var hero = moving ? new Rectangle(40 * (_frame % move[1]), 72 * move[0], 40, 72) : new Rectangle(40 * move[5], 72 * move[4], 40, 72);
        if (_compact || _hero == null)
        {
            g.Clear(_field.BackColor);
            if (_small) TextRenderer.DrawText(g, "Тропо", _field.Font, ClientRectangle, _field.ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            else DrawInput(g);
            if (_small && ContainsFocus) Outline(g, ClientRectangle, _field.ForeColor);
            return;
        }
        if (_small)
        {
            hero = new(hero.X + Bust.X, hero.Y + Bust.Y, Bust.Width, Bust.Height);
            g.DrawImage(_hero, ClientRectangle, hero, GraphicsUnit.Pixel);
            if (ContainsFocus) Outline(g, ClientRectangle, Mint);
            return;
        }
        using (var back = new SolidBrush(Back))
        using (var edge = new SolidBrush(Dim))
        {
            // Углы ступеньками: рисунок из крупных точек, и край у него такой же.
            for (int grow = 0; grow < 2; grow++)
                for (int i = 0; i < 4; i++)
                {
                    int inset = (i switch { 0 => 4, 1 => 2, 2 => 1, _ => 0 }) * px + grow, y = i * px + grow;
                    g.FillRectangle(grow == 0 ? edge : back, inset, y, Width - 2 * inset, Height - 2 * y);
                }
        }
        using (var glass = new SolidBrush(Glass)) g.FillRectangle(glass, 6 * px, 6 * px, 80 * px, 50 * px);
        g.DrawImage(_desk!, new Rectangle(0, 0, 128 * px, 72 * px), new Rectangle(0, 0, 128, 72), GraphicsUnit.Pixel);
        Plate(g);
        g.DrawImage(_hero, Hero, hero, GraphicsUnit.Pixel);
        DrawInput(g);
    }

    void DrawInput(Graphics g)
    {
        using var glass = new SolidBrush(_field.BackColor);
        g.FillRectangle(glass, _input);
        if (_paper.Focused)
            Outline(g, Rectangle.Inflate(_paper.Bounds, _px, _px), SystemInformation.HighContrast ? SystemColors.WindowText : Mint);
        Color line = SystemInformation.HighContrast ? SystemColors.WindowText : _wait is Wait.Line or Wait.Secret ? Amber : Dim;
        if (_field.Focused) Outline(g, Rectangle.Inflate(_input, 1, 1), SystemInformation.HighContrast ? SystemColors.WindowText : Mint);
        else { using var pen = new Pen(line); g.DrawRectangle(pen, _input); }
    }

    void Plate(Graphics g)
    {
        if (_rows.Count == 0) return;
        int px = _px;
        var box = new Rectangle(90 * px, 3 * px, 36 * px, (6 * _rows.Count + 2) * px);
        using var glass = new SolidBrush(Glass);
        using var edge = new Pen(Dim);
        using var font = new Font("Consolas", Math.Max(9, 3.4f * px), GraphicsUnit.Pixel);
        using var bold = new Font(font, FontStyle.Bold);
        g.FillRectangle(glass, box);
        g.DrawRectangle(edge, box);
        for (int i = 0; i < _rows.Count; i++)
        {
            Gauge row = _rows[i];
            int y = box.Top + px + 6 * px * i, left = box.Left + 2 * px, width = box.Width - 4 * px;
            const TextFormatFlags right = TextFormatFlags.Right | TextFormatFlags.NoPadding, plain = TextFormatFlags.NoPadding;
            TextRenderer.DrawText(g, row.Title, font, new Point(left, y), Dim, plain);
            if (row.Heat is { } heat) TextRenderer.DrawText(g, heat + "°", bold, new Rectangle(left, y, width - 9 * px, 5 * px), heat >= row.Hot ? Hot : heat >= row.Warm ? Amber : Mint, right);
            if (row.Load is not { } load) continue;
            TextRenderer.DrawText(g, load + "%", font, new Rectangle(left, y, width, 5 * px), row.Lit > 9 ? Amber : LoadInk, right);
            float cell = (width - 18) / 10f;
            int lit = row.Lit;
            using var on = new SolidBrush(lit > 9 ? Amber : ScrollInk);
            using var off = new SolidBrush(Unlit);
            for (int k = 0; k < 10; k++)
            {
                g.FillRectangle(k < lit ? on : off, left + k * (cell + 2), y + 4.4f * px, cell, Math.Max(2, px * 0.7f));
            }
        }
    }

    // ---------- разговор

    void Greet()
    {
        _paper.Add("Привет! Я Тропо. Пиши мне в поле снизу: «открой калькулятор», «нет звука», «таймер 10 минут».", Mint);
        if (!_brain.Ready && _gate.Talks != true)
            _paper.Add("Ключ не нужен. Могу поговорить, написать документ или страничку, сделать дело в программе мышью.", Dim);
        Hint("Напиши Тропо…");
        // Прошлый раз выключили посреди шага: Engine расскажет, что вышло на самом деле.
        if (!_demo && File.Exists(Path.Combine(Kit.Home, "journal.jsonl"))) Start(() =>
        {
            Fixer().Recover();
            return true;
        }, quiet: true);
    }

    void Send(bool fromEnter = false)
    {
        string text = _field.Text.Trim();
        if (_wait != Wait.None)
        {
            // Ответ на вопрос, в том числе пароль или ключ, остаётся в разговоре.
            _voice.DiscardReview();
            _field.Clear();
            Give(text);
            return;
        }
        if (text == "" || _working) return;   // ещё занят: написанное остаётся в поле

        // Одна местная команда для клавиатуры и голоса. В чат она не уходит.
        if (!VoiceRestricted && Voice.IsForget(text))
        {
            _voice.DiscardReview();
            _field.Clear();
            _paper.Wipe();
            _paper.Add("› " + text, Dim);
            Buttons();
            _voice.Forget();
            return;
        }

        // Проверяем длину до Trim. В момент Clear связь с записью исчезнет.
        if (fromEnter && !VoiceRestricted) _voice.Learn(_field.Text);
        _field.Clear();
        Begin(text);
    }

    volatile bool _brainBusy, _halted;

    internal static Brain Mind(Brain brain, Brain ours) => brain.Ready || brain.Unavailable ? brain : ours;

    void Begin(string text)
    {
        _halo.Hide();
        if (_working) return;
        _here.Begin(text);
        _brain.Load();   // ключ могли сменить в терминале
        bool own = _brain.Ready, unavailable = _brain.Unavailable;
        if (!own && !unavailable) _gate.Load();
        _chosenMind = Mind(_brain, _ours);
        if (own)
        {
            string who = _brain.Local
                ? "Список останется на этом компьютере."
                : $"Список увидит сервис {_brain.Host}.";
            _here.Network(AskHere, who);
        }
        else if (!unavailable && _gate.Open && _gate.Talks == null)
        {
            _here.Network(AskHere, "Надписи окна уйдут через наш сервер к сторонней нейросети: список кнопок и текстов.", () =>
            {
                if (Agree(Gate.TalkQuestion)) { _gate.AllowTalk(true); return true; }
                _gate.AllowTalk(false);
                Say("Хорошо, больше не спрошу. Передумаешь: напиши «ключ».", Tone.Warn);
                return false;
            });
        }
        else if (!unavailable && _gate.Talks == true)
            _here.Network(AskHere, "Надписи окна уйдут через наш сервер к сторонней нейросети: список кнопок и текстов.");
        else _here.Network(null, "");
        _paper.Wipe();
        _paper.Add("› " + Memory.Hide(text), Dim);
        if (_updates?.Hear(text) == true) return;
        Start(() =>
        {
            _gate.Load();   // разговор могли включить или выключить в другом окне
            Brain chosen = Mind(_brain, _ours);
            _chosenMind = chosen;
            var chat = new Chat(this, chosen, new Memory(Path.Combine(Kit.Home, "memory.json")), new Reach(_reminders), Repair, Drive,
                () => Chat.Facts(DateTime.Now, Gauges.Words(_rows)), Puzzle, _here, stopped: () => _halted || _closing);
            return chat.Hear(text);
        });
    }

    void Start(Func<bool> work, bool quiet = false)
    {
        _voice.Restrict();
        _halted = false;
        _working = true;
        if (!quiet) Mood("work");
        new Thread(() =>
        {
            bool well = false;
            try { well = work(); }
            catch (Exception e) when (Engine.Known(e)) { Say(e.Message.Trim(), Tone.Warn); }
            if (!TryLater(() =>
            {
                _working = _brainBusy = false;
                _paper.Busy = "";
                if (!quiet) Mood(well ? "happy" : "trouble");
                Hint("Напиши Тропо…");
                Buttons();
            }))
            {
                _working = _brainBusy = false;
            }
        }) { IsBackground = false, Name = "разговор" }.Start();
        Buttons();
    }

    /// <summary>Починка и установка идут тем же путём, что в терминале: вопрос, запись, шаг, проверка, «отмени».</summary>
    void Repair(Wish wish)
    {
        if (wish.Intent == Intent.Malysh) Say("Я уже тут.");
        else if (wish.Intent == Intent.Help) Say("Пиши обычными словами:\n• открой калькулятор, папку загрузки, сайт\n• громкость 30, пауза, следующий трек\n• таймер 10 минут, напомни через час позвонить\n• нет звука, нет интернета, мало места, проверь компьютер\n• поставь vlc, отмени, история"
            + "\n• сделай: любое дело в программах, я возьму мышь"
            + (_brain.Ready ? "" : "\n• ключ: подключит нейросеть. Разговаривать и работать мышью можно и через наш сервер"));
        else Fixer().Act(wish);
    }

    Talk Fixer()
    {
        if (_kit == null)
        {
            _kit = new Kit(this, _brain, _gate);
            _kit.Talk.Lost = "Такое пока не умею. Могу открыть программу, папку или сайт, поставить громкость и таймер, "
                + "починить звук и интернет, поставить программу. Разговаривать и работать мышью смогу через наш сервер или со своей нейросетью: «ключ».";
        }
        return _kit.Talk;
    }

    /// <summary>Сам не понял, а своего ключа у человека нет: спрашивает через наш сервер.</summary>
    bool Puzzle(string text) => Fixer().Hear(text);

    Reply AskHere(List<object> talk, object[] tools)
    {
        if (_closing || _halted) throw new StopException("Я остановился.");
        Brain mind = _chosenMind ?? Mind(_brain, _ours);
        if (mind.Server == null)
        {
            if (!mind.Ready || mind.Forgotten) throw new StopException("Ключ забыли в другом окне, поэтому остановился.");
        }
        else
        {
            _gate.Load();
            if (_gate.Talks != true) throw new StopException("Ключ забыли в другом окне, поэтому остановился.");
        }
        _brainBusy = true;
        try { return mind.Ask(talk, tools); }
        finally { _brainBusy = false; }
    }

    T HereOnWindow<T>(Func<T> read, T stopped)
    {
        if (_closing || IsDisposed || !IsHandleCreated) return stopped;
        if (!InvokeRequired) return read();
        try { return (T)Invoke(read); }
        catch (InvalidOperationException) { return stopped; }
    }

    Glance IHere.Look() => _closing || _halted
        ? new Glance { Why = "Я остановился." }
        : Room.Glance(_hereProcess);

    Glance IHere.Open(Section page) => _closing || _halted
        ? new Glance { Why = "Я остановился." }
        : Room.OpenPage(page, _hereProcess);

    Rectangle? IHere.Again(View view, Thing thing) =>
        _closing || _halted ? null : Room.Where(thing);

    string IHere.Show(View view, Thing thing, string text) => HereOnWindow(
        () => _closing || _halted ? "Я остановился." : _halo.Show(view, thing, thing.Box, text),
        "Я остановился.");

    bool IHere.Shown => HereOnWindow(() => _halo.Shown, false);

    void IHere.Hide() => HereOnWindow(() =>
    {
        _halo.Hide();
        return true;
    }, false);

    Rectangle IHere.Screen => SystemInformation.VirtualScreen;

    Result Drive(string task)
    {
        Brain mind = _chosenMind ?? Mind(_brain, _ours);
        ((IHere)this).Hide();
        Later(() =>
        {
            Mood("hands");
            _paper.Wipe();   // разрешение получено: на мониторе теперь само дело
            _paper.Add("› " + task, Dim);
        });
        _brainBusy = true;
        try
        {
            bool ours = mind.Server != null;
            Gate watch = ours && _gate.FilePath != "" ? new Gate(_gate.FilePath) : _gate;
            long checkedAt = 0;
            bool GateGone(bool force)
            {
                long now = Environment.TickCount;
                if (force || unchecked(now - checkedAt) < 0 || unchecked(now - checkedAt) >= 500)
                {
                    watch.Load();
                    checkedAt = now;
                }
                return watch.Talks != true || watch.StopRequested();
            }
            IntPtr me = (IntPtr)Invoke(new Func<IntPtr>(() => Handle));
            using var room = new Room(this, me, mind.Cancel)
            {
                Cancelled = () => _halted || _closing || ours && GateGone(false),
            };
            return new Work(room, (talk, tools) =>
            {
                if (ours ? GateGone(true) : mind.Forgotten) throw new StopException("Ключ забыли в другом окне, поэтому остановился.");
                return room.Run(() => mind.Ask(talk, tools));
            }, room.Rest, gate: ours).Run(task);
        }
        finally { _brainBusy = false; }
    }

    void Halt()
    {
        _halted = true;
        _halo.Hide();
        _voice.Cancel();
        _brain.Cancel();
        _ours.Cancel();
        Give(null);
    }

    void Give(string? answer)
    {
        if (_wait == Wait.None)
        {
            // Вопрос уже отправлен окну, но человек его ещё не видел.
            // В этот момент можно только отменить ожидание.
            if (answer == null)
                Interlocked.Exchange(ref _question, null)?.TrySetResult(null);
            return;
        }
        if (_wait == Wait.Secret) _field.Clear();
        _wait = Wait.None;
        Interlocked.Exchange(ref _question, null)?.TrySetResult(answer);
        Buttons();
    }

    /// <summary>Ждёт ответа человека. Окно закрыли или нажали «Стоп»: null.</summary>
    string? Await(Wait what, string hint)
    {
        if (_closing) return null;
        var question = new TaskCompletionSource<string?>();
        Interlocked.Exchange(ref _question, question);

        if (_closing || !TryLater(() =>
        {
            if (_closing || question.Task.IsCompleted) return;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (_small) _small = false;
            Mood(what == Wait.Agree ? "ask" : "listen");
            _paper.Busy = "";
            Hint(hint);
            if (_closing || question.Task.IsCompleted) return;
            _wait = what;
            Buttons();
            _paper.Follow();
            if (ContainsFocus) _field.Focus();
        }))
        {
            Interlocked.CompareExchange(ref _question, null, question);
            return null;
        }

        string? answer = question.Task.GetAwaiter().GetResult();
        Later(() =>
        {
            Mood(_brainBusy ? "hands" : "work");
            Hint("Напиши Тропо…");
        });
        return answer;
    }

    void Hint(string text)
    {
        _field.AccessibleDescription = text;
        if (_field.IsHandleCreated) SendMessage(_field.Handle, 0x1501, new IntPtr(1), text);
    }

    public void Later(Action act) => TryLater(act);

    bool TryLater(Action act)
    {
        if (_closing || !IsHandleCreated || IsDisposed) return false;
        try
        {
            BeginInvoke(act);
            return true;
        }
        catch (InvalidOperationException) { return false; }   // окно как раз закрылось
    }

    public void Say(string text, Tone tone = Tone.Plain) => Later(() =>
    {
        _paper.Busy = "";
        if (text != "") _paper.Add(text, tone switch { Tone.Warn => Amber, Tone.Good => Mint, Tone.Dim => Dim, _ => Pale });
        Buttons();
    });

    void IScreen.Busy(string text) => Later(() => _paper.Busy = text + "…");

    public bool Agree(string question)
    {
        Say(question);
        string? answer = Await(Wait.Agree, "Да или нет?");
        if (Words.Yes(answer)) return true;
        if (answer is { Length: > 0 } && answer.Trim().ToLowerInvariant() is not ("нет" or "ytn" or "no")) Say("Согласие это только слово «да», поэтому считаю ответ за «нет».", Tone.Dim);
        return false;
    }

    public string? Line(string prompt)
    {
        Say(prompt.TrimEnd(' ', ':'));
        return Await(Wait.Line, "Ответь тут…");
    }

    public string Secret(string prompt)
    {
        Say(prompt.TrimEnd(' ', ':'));
        return Await(Wait.Secret, "Вставь сюда…") ?? "";
    }

    // ---------- для снимка

    void Demo(string state)
    {
        _rows = new() { new("Проц", 23), new("Видео", 41, 62, 75, 84), new("Память", 58), new("Диск", 71, 44, 65, 74) };
        _reading = true;
        _spot = null;
        _small = state == "small";
        _voiceHere = state == "voice";
        _mood = state is "ask" or "hands" ? state : state == "small" ? "sleep" : "happy";
        _frame = 1;
        if (state == "ask")
        {
            (_wait, _working) = (Wait.Agree, true);
            _paper.Add("› нет звука", Dim);
            _paper.Add("Звук выключен: значок динамика перечёркнут.\nВключить звук?", Pale);
        }
        else if (state == "hands")
        {
            _working = true;
            _paper.Add("› сделай: посчитай 12 на 34 в калькуляторе", Dim);
            _paper.Busy = "Жму «Равно»…";
        }
        else Greet();
        Hint("Напиши Тропо…");
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern int GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, string l);
}

/// <summary>Монитор малыша: строки разговора, колесо листает, правая кнопка копирует.</summary>
sealed class Paper : Control
{
    readonly List<(string Text, Color Ink)> _rows = new();
    string _busy = "";
    int _top;
    bool _follow;

    public int Edge = 3;

    public Paper()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = true;
        AccessibleName = "Ответ Тропо";
        AccessibleRole = AccessibleRole.Text;
        AccessibleDescription = "Стрелки и Page Up, Page Down листают ответ. Ctrl+C копирует его.";
        ContextMenuStrip = new ContextMenuStrip();
        ContextMenuStrip.Items.Add("Копировать", null, (_, _) => Copy());
    }

    void Copy()
    {
        try { if (Full) Clipboard.SetText(string.Join(Environment.NewLine, _rows.Select(r => r.Text))); }
        catch (ExternalException) { }   // буфер занят другой программой
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new AnswerObject(this);

    sealed class AnswerObject : ControlAccessibleObject
    {
        readonly Paper _owner;
        public AnswerObject(Paper owner) : base(owner) => _owner = owner;
        public override AccessibleStates State => base.State | AccessibleStates.ReadOnly;
        public override string Value => string.Join(Environment.NewLine, _owner._rows.Select(r => r.Text));
    }

    // Диктору передаём только новую реплику. Вся история доступна по Tab.
    void Announce(string text)
    {
        if (!IsHandleCreated) return;
        AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
        if (!Visible || text.StartsWith("› ", StringComparison.Ordinal) || !UiaClientsAreListening()) return;
        try
        {
            if (UiaHostProviderFromHwnd(Handle, out IntPtr provider) != 0 || provider == IntPtr.Zero) return;
            try
            {
                // NotificationKind.Other, NotificationProcessing.All
                UiaRaiseNotificationEvent(provider, 4, 2, text, "Tropo.Answer");
            }
            finally { Marshal.Release(provider); }
        }
        catch (EntryPointNotFoundException) { }   // до Windows 10 1709 остаётся ValueChange
    }

    [DllImport("UIAutomationCore.dll")] static extern bool UiaClientsAreListening();
    [DllImport("UIAutomationCore.dll")] static extern int UiaHostProviderFromHwnd(IntPtr window, out IntPtr provider);
    [DllImport("UIAutomationCore.dll")]
    static extern int UiaRaiseNotificationEvent(IntPtr provider, int kind, int processing,
        [MarshalAs(UnmanagedType.BStr)] string text, [MarshalAs(UnmanagedType.BStr)] string id);

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        int page = Math.Max(Font.Height, Room - Font.Height);
        switch (keyData)
        {
            case Keys.Up: _top -= Font.Height; break;
            case Keys.Down: _top += Font.Height; break;
            case Keys.PageUp: _top -= page; break;
            case Keys.PageDown: _top += page; break;
            case Keys.Home: _top = 0; break;
            case Keys.End: _top = Whole; break;
            case Keys.Control | Keys.C: Copy(); return true;
            default: return base.ProcessCmdKey(ref msg, keyData);
        }
        _top = Math.Max(0, Math.Min(_top, Whole - Room));
        Invalidate();
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ContextMenuStrip?.Dispose();
        base.Dispose(disposing);
    }
    public bool Full => _rows.Count > 0;

    /// <summary>Пошли вопросы и ответы: дальше показываем последнюю строку. Обычный ответ читают с начала, его не листаем.</summary>
    public void Follow()
    {
        _follow = true;
        ToLast();
    }

    public string Busy
    {
        get => _busy;
        set
        {
            if (_busy == value) return;
            _busy = value;
            Invalidate();
        }
    }

    public void Add(string text, Color ink)
    {
        text = string.Join("\n", text.Split('\n').Select(l => l.TrimStart()));   // отступы для широкого терминала здесь только мешают
        _rows.Add((text, ink));
        if (_rows.Count > 200) _rows.RemoveAt(0);
        Announce(text);
        if (_follow) ToLast();
        Invalidate();
    }

    public void Wipe()
    {
        _rows.Clear();
        _top = 0;
        _follow = false;
        Busy = "";
        if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
        Invalidate();
    }

    const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

    int High(string text) => TextRenderer.MeasureText(text, Font, new Size(Width - 3 * Edge, int.MaxValue), Wrap).Height + Edge;
    int Whole => _rows.Sum(r => High(r.Text));
    int Room => _busy == "" || Height < 2 * Font.Height + Edge ? Height
        : Height - Math.Min(Height / 2, High(_busy));

    /// <summary>Показывает последнюю строку с её начала: в ней вопрос.</summary>
    void ToLast()
    {
        if (_rows.Count == 0) return;
        _top = Math.Max(0, Whole - Math.Max(High(_rows[_rows.Count - 1].Text), Room));
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _top = Math.Max(0, Math.Min(Whole - Room, _top - e.Delta / 3));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int whole = Whole, room = Room;
        _top = Math.Max(0, Math.Min(_top, whole - room));
        int y = -_top;
        foreach ((string text, Color ink) in _rows)
        {
            int high = High(text);
            if (y + high > 0 && y < room) TextRenderer.DrawText(e.Graphics, text, Font, new Rectangle(0, y, Width - 3 * Edge, high), SystemInformation.HighContrast ? ForeColor : ink, Wrap);
            y += high;
        }
        if (whole > room)
        {
            using var thumb = new SolidBrush(SystemInformation.HighContrast ? ForeColor : Nook.ScrollInk);
            int size = Math.Max(4 * Edge, room * room / whole);
            e.Graphics.FillRectangle(thumb, Width - Edge, (room - size) * _top / Math.Max(1, whole - room), Edge, size);
        }
        if (room == Height) return;
        using var back = new SolidBrush(BackColor);
        e.Graphics.FillRectangle(back, 0, room, Width, Height - room);
        TextRenderer.DrawText(e.Graphics, _busy, Font, new Rectangle(0, room, Width - 3 * Edge, Height - room), SystemInformation.HighContrast ? ForeColor : Color.FromArgb(0xff, 0xd4, 0x79), Wrap);
    }
}
