import io
import sys
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src"))
NET = "11111111-2222-3333-4444-555555555555"


class Known(unittest.TestCase):
    def setUp(self):
        from tropo import actions, agent, daily, engine, health, known
        from tropo.base import Done
        self.actions, self.agent, self.daily, self.known = actions, agent, daily, known
        self.states = {"cups.service": "disabled"}
        self.now, self.route = "active", "default via router"
        self.nets = f"{NET}:802-3-ethernet:yes:eth0"
        self.log = self.missing = self.cache = ""
        self.packages = set()
        self.disk = SimpleNamespace(free=50e9, used=50e9, total=100e9)

        def command(*args, **kwargs):
            if args[0] == "pacman":
                if args[1] == "-Qkq":
                    return Done(int(bool(self.missing)), self.missing)
                return Done(int(args[2] not in self.packages), "")
            if "is-enabled" in args:
                state = self.states.get(args[-1], "enabled")
                return Done(int(state != "enabled"), state)
            if "is-active" in args:
                return Done(int(self.now != "active"), self.now)
            if "show" in args and args[0] == "systemctl":
                return Done(0, "ActiveState=" + self.now)
            out = {"ip": self.route, "nmcli": self.nets, "journalctl": self.log, "paccache": self.cache}
            return Done(0, out.get(args[0], ""))

        self.sleep = self.enterContext(patch.object(actions.time, "sleep"))
        for module in (known, actions):
            self.enterContext(patch.object(module, "sh", command))
        self.enterContext(patch.object(known.shutil, "disk_usage", return_value=self.disk))
        self.failed = self.enterContext(patch.object(health, "failed_units", return_value=[]))
        self.apply = self.enterContext(patch.object(engine, "apply", return_value=engine.Outcome(1, True, "")))
        self.offer = self.enterContext(patch.object(engine, "offer", return_value=7))
        self.strong = self.enterContext(patch.object(agent, "strong", return_value=None))
        self.model = self.enterContext(patch.object(agent, "run"))
        self.screen = agent.Screen(say=Mock(), ask=Mock(return_value=True))

    def test_healthy(self):
        self.packages = {pkg for pkg, _ in self.known.SERVICES.values()}
        self.assertEqual(self.known.scan(), [])  # печать ждёт через cups.socket
        self.apply.assert_not_called()
        self.offer.assert_not_called()

    def test_network_boot(self):
        self.states[self.known.NM] = "disabled"
        self.nets = self.nets.replace(":yes:", ":no:")
        report = self.agent.request("Нет интернета после перезагрузки", self.screen)
        self.assertEqual(self.apply.call_args.args[0], [("enable_unit", {"unit": self.known.NM}),
                                                       ("network_by_itself", {"net": NET})])
        self.assertFalse(report.solved)
        self.assertNotIn("Сделано", report.summary)
        self.screen.ask.assert_called_once()
        self.model.assert_not_called()

    def test_no_guess_between_profiles(self):
        self.nets = f"{NET}:802-3-ethernet:no:\n{NET[::-1]}:802-11-wireless:no:"
        self.assertEqual(self.known.scan(), [])

    def test_offline_do_without_key(self):
        from tropo import cli, engine
        self.now, self.route, self.nets = "inactive", "", ""

        def restart(steps, *_):
            self.assertEqual(steps, [("restart_unit", {"unit": self.known.NM})])
            self.now, self.route = "active", "default via router"
            return engine.Outcome(2, True, "")

        self.apply.side_effect = restart
        # Без подмены прав тест на живой Tropoklad OS позовёт через sudo настоящего Тропо.
        with patch.object(cli, "root"), patch.object(cli, "yes", return_value=True), \
                patch.object(cli.os, "geteuid", return_value=0), redirect_stdout(io.StringIO()) as out:
            self.assertEqual(cli.main(["do", "Пропал интернет"]), 0)
        self.assertIn("Сделано, проверил", out.getvalue())
        self.assertEqual(self.known.scan(), [])
        self.model.assert_not_called()
        self.strong.assert_not_called()

    def test_unplugged_says_so(self):
        """Кабель вынут: система здорова, но «не нашёл поломок, скачай нейросеть» человеку без сети не ответ."""
        self.nets = "none"
        for goal in ("нет интернета", "не работает вай-фай", "Пропал интернет!"):
            self.assertIn("не подключён к сети", self.agent.request(goal, self.screen).summary, goal)
        self.model.assert_not_called()
        self.nets = "full"
        self.assertEqual(self.known.plain("нет интернета", []), "")

    def test_install_without_network(self):
        from tropo import programs
        hit = programs.Program("vlc", "VLC", "Плеер", 0)
        with patch.object(programs, "search", return_value=[hit]):
            self.packages = set()
            self.assertEqual(self.known.installation("поставь vlc").text, "vlc — Плеер")
            self.nets = "none"
            problem = self.known.installation("поставь vlc")
        self.assertEqual(problem.steps, ())
        self.assertIn("интернета нет", problem.text)

    def test_no_sound_card(self):
        with TemporaryDirectory() as folder, patch.object(self.known, "CARDS", Path(folder) / "cards") as cards:
            cards.write_text("--- no soundcards ---\n")
            self.assertIn("Звуковой карты", self.agent.request("пропал звук", self.screen).summary)
            self.model.assert_not_called()
            cards.write_text(" 0 [PCH]: HDA-Intel\n")
            self.assertEqual(self.known.plain("пропал звук", []), "")

    def test_muted_is_offered_not_done(self):
        """Чаще всего звук просто выключен. Предлагаем включить и ждём согласия."""
        for said, words in (("Volume: 0.40 [MUTED]", "Звук выключен"), ("Volume: 0,00", "Громкость на нуле")):
            with self.subTest(said), patch.object(self.actions, "_speaker", return_value=Mock(ok=True, out=said)):
                self.screen.ask.reset_mock()
                self.apply.reset_mock()
                self.agent.request("пропал звук", self.screen)
                asked = self.screen.ask.call_args.args[0]
                self.assertEqual(asked, f"{words}. Предлагаю включить звук. Откат системы это не вернёт")
                self.assertEqual(self.apply.call_args.args[0], [("sound_on", {})])
                self.screen.ask.return_value = False
                self.apply.reset_mock()
                self.agent.request("звук не работает", self.screen)
                self.apply.assert_not_called()
                self.screen.ask.return_value = True
                self.assertEqual(self.known.scan(), [])                  # обход о выключенном звуке молчит
        for got in (Mock(ok=True, out="Volume: 0.40"), Mock(ok=False, out="")):
            with patch.object(self.actions, "_speaker", return_value=got):
                self.assertIsNone(self.known.match("пропал звук", []))

    def test_sound_comes_back_audible(self):
        level = {"get-volume": "Volume: 0.00 [MUTED]"}
        calls = []

        def speaker(*args):
            calls.append(args)
            if args[0] == "set-mute":
                level["get-volume"] = "Volume: 0.00"
            if args[0] == "set-volume":
                level["get-volume"] = "Volume: 0.40"
            return Mock(ok=True, out=level.get(args[0], ""), code=0)

        with patch.object(self.actions, "_speaker", speaker):
            self.assertFalse(self.actions.proven([("sound_on", {})]))
            self.assertTrue(self.actions.ALL["sound_on"].run({}).ok)
            self.assertTrue(self.actions.proven([("sound_on", {})]))
        self.assertIn(("set-volume", self.actions.SPEAKER, "40%"), calls)

    def test_decline(self):
        self.states[self.known.NM] = "masked"
        self.screen.ask.return_value = False
        self.agent.request("почини сеть", self.screen)
        self.apply.assert_not_called()
        self.offer.assert_not_called()
        self.model.assert_not_called()

    def test_services_only_on_request(self):
        for unit, goal in (("cups.socket", "почини принтер"), ("pipewire.socket", "звук пропал"),
                           ("bluetooth.service", "включи блютуз"), ("systemd-timesyncd.service", "почини часы")):
            for state in ("masked", "disabled"):
                with self.subTest(unit=unit, state=state):
                    self.packages.clear()
                    self.states = {unit: state, "cups.service": "disabled"}
                    self.assertFalse(self.known.scan())
                    self.packages.add(self.known.SERVICES.get(unit, ("cups",))[0])
                    problem, = self.known.scan()
                    self.assertEqual(self.known.match(goal, [problem]), problem)
                    self.daily._fix(problem, True, self.agent.Screen())
                    self.offer.assert_not_called()
                    self.agent.repair(problem, goal, self.agent.Screen(), "тест", auto=True)
                    self.assertEqual(self.offer.call_args.args[0], [("enable_unit", {"unit": unit})])
                    self.offer.reset_mock()
        self.apply.assert_not_called()

    def test_config(self):
        self.failed.return_value = ["shop.service"]
        self.log = "error in config /etc/shop.conf: port must be a number"
        with patch.object(self.actions.snap, "find_file", return_value=None) as find:
            self.assertFalse(self.known.scan()[0].steps)
            find.return_value = (1, "old")
            problem, = self.known.scan()
            self.assertEqual(problem.steps, (("restore_file", {"path": "/etc/shop.conf", "unit": "shop.service"}),))
            self.assertEqual(self.known.match("почини shop.service", [problem]), problem)
            self.daily._fix(problem, False, self.agent.Screen())
            self.offer.assert_called_once()
            self.model.assert_not_called()
            for line in ("read /etc/shop.conf", "invalid config /etc/shadow", "syntax error /etc/a.conf /etc/b.conf"):
                self.log = line
                self.assertFalse(self.known.scan()[0].steps)

    def test_config_of_known_services(self):
        """Настройки знакомых служб и сами службы по-прежнему возвращаются из снимка, а вход и загрузка нет."""
        with patch.object(self.actions.snap, "find_file", return_value=(1, "old")):
            for unit, path in (("cups.service", "/etc/cups/cupsd.conf"), ("bluetooth.service", "/etc/bluetooth/main.conf"),
                               ("systemd-timesyncd.service", "/etc/systemd/timesyncd.conf"),
                               ("alsa-restore.service", "/etc/asound.conf"),
                               (self.known.NM, "/etc/NetworkManager/NetworkManager.conf"),
                               ("shop.service", "/etc/systemd/system/shop.service")):
                with self.subTest(path):
                    self.log = f"syntax error in {path}"
                    self.assertEqual(self.known._failed(unit).steps, (("restore_file", {"path": path, "unit": unit}),))
            for path in ("/etc/plasmalogin.conf", "/etc/login.defs", "/etc/grub.d/40_custom"):
                with self.subTest(path):
                    self.log = f"syntax error in {path}"
                    self.assertEqual(self.known._failed("shop.service").steps, ())

    def test_missing_files_of_login(self):
        self.missing = "systemd /usr/lib/systemd/system/getty@.service\nshadow /etc/login.defs"
        problem, = self.known.scan()
        self.assertEqual(problem.steps, (("reinstall_package", {"package": "systemd"}),))

    def test_cache(self):
        self.disk.free = 1e9
        self.cache = "no candidate packages found for pruning"
        self.assertFalse(self.known.scan()[0].steps)
        self.cache = "finished dry run: 3 candidates (disk space saved: 1 GiB)"
        problem, = self.known.scan()
        self.assertEqual(problem.steps, (("clean_package_cache", {}),))
        self.assertFalse(self.actions.proven(problem.steps))
        self.cache = "no candidate packages found for pruning"
        self.assertTrue(self.actions.proven(problem.steps))

    def test_missing_package(self):
        self.missing = "nano /usr/bin/nano\nnano /usr/share/nano/\nwarning: something\nx /etc/shadow"
        problem, = self.known.scan()
        self.assertEqual(problem.steps, (("reinstall_package", {"package": "nano"}),))
        self.assertEqual(self.known.match("почини пакет nano", [problem]), problem)

    def test_other_goal_or_unclear(self):
        from tropo.base import TropoError
        self.states[self.known.NM] = "disabled"
        self.model.side_effect = TropoError("ключ отдыхает")
        for goal in ("почини звук", "не включай сеть", "что такое интернет?", "почини сеть и звук", "настрой сетевой диск"):
            report = self.agent.request(goal, self.screen)
            self.assertIn("NetworkManager", self.known.hint(self.model.call_args.kwargs["findings"]))
            self.assertIn("NetworkManager", report.summary)
            self.assertIn("ключ", report.summary)
        self.screen.ask.assert_not_called()
        self.offer.assert_not_called()
        self.apply.assert_not_called()

    def test_active_without_route_is_not_proof(self):
        self.now, self.route = "inactive", ""
        problem, = self.known.scan()
        self.now = "active"
        self.assertFalse(self.actions.proven(problem.steps))
        self.sleep.side_effect = lambda _: setattr(self, "route", "default via router")   # Wi-Fi ответил через секунду
        self.assertTrue(self.actions.proven(problem.steps))
        self.route = ""                        # включили без кабеля: служба работает и встанет после перезагрузки
        self.assertTrue(self.actions.proven([("enable_unit", {"unit": self.known.NM})]))

    def test_plain_words(self):
        printer = self.known.Problem("", "печать", (("enable_unit", {"unit": "cups.service"}),), "cups.service", True)
        clock = self.known.Problem("", "часы", (("enable_unit", {"unit": "systemd-timesyncd.service"}),), requested_only=True)
        for goal in ("не печатает принтер, почини", "Принтер не печатает!", "почини печать, пожалуйста"):
            self.assertEqual(self.known.match(goal, [printer, clock]), printer, goal)
        self.assertEqual(self.known.match("часы врут", [printer, clock]), clock)
        self.assertEqual(self.known.note([printer, clock]), "")
        # Просили явно о другом: отсекаем. Не поняли, о чём просят: не мешаем нейросети чинить.
        step = printer.steps[0]
        self.assertTrue(self.known.unrelated("почини звук", [printer], *step))
        for goal in ("не могу распечатать документ", "бумага не выходит"):
            self.assertFalse(self.known.unrelated(goal, [printer], *step), goal)

    def test_quiet_about_disabled_services(self):
        self.packages, self.states = {"cups", "bluez"}, {"bluetooth.service": "disabled"}
        self.assertTrue(self.known.scan())
        self.assertEqual(self.daily.diagnose(), [])

    def test_sound_uses_session(self):
        from tropo.base import Done
        action = self.actions.ALL["enable_unit"]
        self.states["pipewire.socket"] = "masked"
        args = action.check({"unit": "pipewire.socket"})
        with patch.object(self.actions, "sh", return_value=Done(0, "")) as sh:
            self.assertTrue(action.run(args).ok)
            self.assertEqual(sh.call_args.args[1:], ("systemctl", "--user", "enable", "--now", "pipewire.socket"))

    def test_no_daily_offer_for_disabled_network(self):
        self.states[self.known.NM] = "disabled"
        problem, = self.daily.diagnose()
        self.daily._fix(problem, True, self.agent.Screen())
        self.apply.assert_not_called()
        self.offer.assert_not_called()
        self.model.assert_not_called()

    def test_damaged_package(self):
        from tropo.base import Done
        original = self.actions.sh

        def inspect(*args, **kwargs):
            if args == ("pacman", "-Qkk", "nano"):
                return Done(1, "warning: nano: /usr/bin/nano (SHA256 checksum mismatch)")
            return original(*args, **kwargs)

        with patch.object(self.actions, "sh", inspect):
            report = self.agent.request("почини пакет nano", self.screen)
            self.assertFalse(report.solved)
            self.assertEqual(self.apply.call_args.args[0], [("reinstall_package", {"package": "nano"})])
            self.model.assert_not_called()
