"""Вход, права и загрузку агент не меняет, а пишет только в известные ему файлы настроек. Вернуть из снимка может и остальное."""

import os
import re
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

REPO = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO / "src"))

from tropo import actions, codex, tweaks  # noqa: E402
from tropo.actions import ALL, Refused  # noqa: E402

# Не прочитать, не записать, не вернуть.
CLOSED = (
    "plasmalogin.conf", "plasmalogin.conf.d/a.conf", "sddm.conf", "sddm.conf.d/a.conf", "lightdm/lightdm.conf",
    "gdm/custom.conf", "greetd/config.toml", "login.defs", "nologin", "securetty", "shells", "userdb/a.user",
    "default/useradd", "skel/.bashrc", "pam.conf", "sudo-rs", "sudo_logsrvd.conf", "xprofile", "csh.login",
    "X11/xinit/xinitrc.d/50-a.sh", "X11/Xsession.d/a", "xdg/plasma-workspace/env/a.sh", "xdg/Xwayland-session.d/a",
    "xdg/kscreenlockerrc", "grub.d/40_custom", "kernel/cmdline", "kernel/install.d/a.install", "loader/loader.conf",
    "dracut.conf", "dracut.conf.d/a.conf", "booster.yaml", "initcpio/hooks/a", "depmod.d/a.conf", "cryptsetup-keys.d/a",
    "credstore/a", "credstore.encrypted/a", "veritytab", "integritytab", "repart.d/a.conf", "lvm/lvm.conf", "mdadm.conf",
    "machine-id", "fwupd/fwupd.conf", "pki/fwupd/a", "ppp/ip-up", "wpa_supplicant/wpa_supplicant.conf", "snap-pac.ini",
    "conf.d/snapper",
)
# Прочитать и вернуть из снимка можно, записать своё нельзя.
READ_ONLY = (
    "systemd/system/a.service", "systemd/system/plasmalogin.service.d/a.conf", "systemd/system/a.timer",
    "systemd/system.conf", "systemd/system.conf.d/a.conf", "systemd/system-generators/a", "systemd/system-sleep/a",
    "systemd/system-preset/a.preset", "systemd/user/a.service", "systemd/user.conf", "systemd/homed.conf",
    "systemd/nspawn/a.nspawn", "systemd/network/10-a.network", "xdg/systemd/user/a.service",
    "udev/rules.d/99-a.rules", "udev/hwdb.d/a.hwdb", "tmpfiles.d/a.conf", "user-tmpfiles.d/a.conf", "sysusers.d/a.conf",
    "binfmt.d/a.conf", "dbus-1/system.d/a.conf", "nsswitch.conf", "request-key.conf", "request-key.d/a.conf", "pacman.conf",
    "pacman.d/hooks/a.hook", "NetworkManager/dispatcher.d/a", "NetworkManager/VPN/a.name", "NetworkManager/dnsmasq.d/a.conf",
    "NetworkManager/a.conf", "cups/cups-files.conf", "cups/cupsd.conf", "audit/plugins.d/a.conf", "logrotate.d/a", "anacrontab",
    "pkcs11/modules/a.module", "extensions/a", "sysupdate.d/a.conf", "tunables.conf", "e2scrub.conf",
    # Эти файлы запускают программы или раздают права.
    "healthd.conf", "samba/smb.conf", "dnsmasq.conf", "keyd/default.conf", "acpi/events/a", "smartd.conf", "exports",
    # Настройки рядом с открытыми, где тоже есть команды или права.
    "alsa/conf.d/a.conf", "asound.conf", "pipewire/pipewire.conf", "wireplumber/scripts/a.lua", "bluetooth/input.conf",
    "conf.d/wireless-regdom", "default/a", "X11/xorg.conf.d/a.conf", "udisks2/a.conf", "xdg/a-kwinrc", "avahi/a.action",
    "modules-load.d/a.conf", "iptables/a.rules", "fonts/conf.d/a.conf", "shop.conf",
    # Программа прочтёт файл и с таким именем, но правило у нас про другое.
    "sysctl.conf", "sysctl.d/a", "modprobe.conf", "modprobe.d/a/b.conf", "systemd/sleep.conf.bak", "locale.conf.d/a.conf",
)
PROGRAM = ["[zram0]\nset!a = /bin/a\n", "[zram0]\nset\\x0021a = /bin/a\n", "set!a=/bin/a\n[zram0]\nzram-size = a\n"]
# Сюда агент пишет сам: сначала строки, которые проходят, потом те, что запустили бы программу или раздали права.
OPEN = {
    # Звук.
    "/etc/pipewire/pipewire.conf.d/a.conf": (
        ["context.properties = {\n    default.clock.min-quantum = 1024   # без треска\n"
         "    default.clock.allowed-rates = [ 44100 48000 ]\n}\n"],
        ["context.exec = [ { path = \"/bin/a\" args = \"\" } ]\n", "context.exec = [ { path = a } ]\n",
         "context.modules = [ { name = a } ]\n", "context.spa-libs = { a.* = a }\n", "{ context.exec = [ { path = a } ] }\n",
         "context.properties = { } context.exec = [ { path = a } ]\n",
         "context.properties = { a b{ } context.exec = [ { path = a } ]\n",
         "context.properties = { library.name.system = \"../../home/a\" }\n", "context.properties = { a = 1/2/3 }\n",
         "\"context\\u002eexec\" = [ { path = a } ]\n", "context.properties = { a = [ } ]\n", "context.properties = {\n",
         "context.properties = a context.exec = [ { path = a } ]\n",
         "context.properties = { }\n# тихо\rcontext.exec = [ { path = a } ]\n",
         "context.properties = { context.data-loops = [ { library.name.system = a } ] }\n",
         "context.properties = { audio.rate library.name.system = a }\n"]),
    "/etc/pipewire/pipewire-pulse.conf.d/a.conf": (
        ["pulse.rules = [ {\n  matches = [ { application.name = \"~Игра.*\" } ]\n"
         "  actions = { update-props = { pulse.min.quantum = 1024/48000 } } } ]\n",
         "stream.properties = { channelmix.upmix = false node.latency = 1024/48000 }\n"],
        ["pulse.cmd = [ { cmd = load-module args = module-a } ]\n",
         "pulse.properties = { server.address = [ \"tcp:4713\" ] }\n"]),
    "/etc/pipewire/client.conf.d/a.conf": (["stream.properties = { resample.quality = 10 }\n"], ["alsa.rules = [ ]\n"]),
    "/etc/wireplumber/wireplumber.conf.d/a.conf": (
        ["monitor.alsa.rules = [\n  {\n    matches = [ { node.name = \"~alsa_output.*\" } ]\n"
         "    actions = { update-props = { session.suspend-timeout-seconds = 0, api.alsa.headroom = 1024 } }\n  }\n]\n",
         # Что сравнивают в matches, никуда не пишется: имена и слова любые. Такой файл лежит и в самом пакете.
         "monitor.alsa.rules = [ { matches = [ { api.alsa.path = !null, cpu.vm.name = \"~^(vmware|oracle)$\" } ]\n"
         "  actions = { update-props = { api.alsa.period-size = 1024, api.alsa.headroom = 8192 } } } ]\n",
         "monitor.bluez.properties = { bluez5.enable-sbc-xq = true, bluez5.codecs = [ sbc_xq aac ] }\n",
         "wireplumber.settings = { bluetooth.autoswitch-to-headset-profile = false }\n"],
        ["wireplumber.components = [ { name = a.lua, type = script/lua } ]\n",
         # ALSA сам пишет звук в названный файл.
         "monitor.alsa.rules = [ { matches = [ { node.name = \"~alsa_output.*\" } ]\n"
         "  actions = { update-props = { api.alsa.path = a } } } ]\n",
         "monitor.alsa.rules = [ { matches = [ { a = b } ] actions = { update-props = { debug.wav-path = a.wav } } } ]\n",
         "monitor.alsa.rules = [ { matches = [ ] actions = { create-stream = { } } } ]\n",
         "access.rules = [ ]\n"]),
    "/etc/modprobe.d/a.conf": (
        ["# звук\noptions snd_hda_intel power_save=0 model=dell-headset-multi\nblacklist nouveau\nalias net-pf-10 off\n",
         "options iwlwifi 11n_disable=1 power_save=0\noptions cfg80211 ieee80211_regdom=BG\n",       # Wi-Fi
         "options i915 enable_psr=0\noptions nvidia_drm modeset=1 fbdev=1\n"],                     # экран
        ["install snd /bin/a\n", "options a b=1\n \tremove a /bin/a\n", "in\\\nstall a /bin/a\n", "in\\stall a /bin/a\n",
         "options drbd usermode_helper=/bin/a\n", "options drbd usermode-helper=/bin/a\n",
         "options drbd \"usermode-helper=/bin/a\"\n", "options drbd a=1 \"usermode_helper=a\"\n",
         "options drbd usermode-helper=\"a\"\n", "options a b=/bin/a\n"]),
    # Сеть.
    "/etc/NetworkManager/conf.d/a.conf": (
        ["[connection]\nwifi.powersave = 2\n", "[device]\nwifi.scan-rand-mac-address=no\nmatch-device=driver:iwlwifi\n",
         "[main]\ndns=systemd-resolved\nrc-manager=symlink\n[connectivity]\nenabled=false\n",
         "[keyfile]\nunmanaged-devices+=interface-name:virbr*\n", "[global-dns-domain-*]\nservers=1.1.1.1\n"],
        ["[main]\nauth-polkit=false\n", "[main]\nplugins=a\n", "[keyfile]\npath=/home/a\n", "[main]\niwd-config-path=/home/a\n"]),
    "/etc/NetworkManager/NetworkManager.conf": (["# Configuration file for NetworkManager.\n"], ["[main]\n auth-polkit = no\n"]),
    "/etc/systemd/resolved.conf.d/a.conf": (
        ["[Resolve]\nDNS=1.1.1.1#cloudflare-dns.com 8.8.8.8\nFallbackDNS=9.9.9.9\nDomains=~.\n",
         "[Resolve]\nDNSSEC=no\nDNSOverTLS=opportunistic\n"],
        ["[Resolve]\nDNSStubListenerExtra=0.0.0.0\n", "[Service]\nDNS=1.1.1.1\n"]),
    "/etc/bluetooth/main.conf": (
        ["[General]\nControllerMode = dual\nFastConnectable = true\n#Privacy = off\n\n[Policy]\nAutoEnable=true\n"],
        ["[General]\nJustWorksRepairing = always\n", "[General]\nAlwaysPairable = true\n",
         "[GATT]\nExportClaimedServices = read-write\n"]),
    # Сон, питание, часы, журнал.
    "/etc/systemd/logind.conf.d/lid.conf": (
        ["[Login]\nHandleLidSwitch=ignore\nHandleLidSwitchExternalPower=ignore\n",
         "[Login]\nHandlePowerKey=suspend\nIdleAction=ignore\nIdleActionSec=30min\n"],
        ["[Login]\nHandleLidSwitch=factory-reset\n", "[Login]\nHandlePowerKey = kexec\n",
         "[Login]\nHandleLidSwitch=ignore reboot\n",
         "[Login]\nIdleAction=poweroff\n", "[Login]\nSessionsMax=0\n", "[Login]\nHandleLidSwitch=ignore\\\nIdleAction=lock\n"]),
    "/etc/systemd/logind.conf": (["[Login]\n#NAutoVTs=6\nHandleLidSwitchDocked=ignore\n"], ["[Login]\nNAutoVTs=0\n"]),
    "/etc/systemd/sleep.conf.d/a.conf": (["[Sleep]\nAllowHibernation=no\nMemorySleepMode=deep s2idle\n"], ["[Sleep]\nA=1\n"]),
    "/etc/systemd/timesyncd.conf": (["[Time]\nNTP=0.arch.pool.ntp.org\n"], ["[Time]\nSaveIntervalSec=1\n"]),
    "/etc/systemd/journald.conf.d/50-size.conf": (
        ["[Journal]\nSystemMaxUse=200M\n", "[Journal]\nStorage=persistent\nMaxRetentionSec=1month\nRuntimeMaxUse = 50M\n"],
        # Чужой адрес не ответит, и журнал замолчит.
        ["[Journal]\nForwardToSocket=192.0.2.1:4444\n", "[Journal]\nTTYPath=/dev/tty1\n", "[Journal]\nStorage=none\n",
         "[Journal]\nMaxLevelStore=emerg\n", "[Journal]\nSystemMaxUse=1M\\\nForwardToSocket=a\n"]),
    # Память и ядро.
    "/etc/systemd/oomd.conf.d/a.conf": (
        ["[OOM]\nDefaultMemoryPressureDurationSec=20s\nDefaultMemoryPressureLimit=80%\nSwapUsedLimit=90%\n"],
        ["[OOM]\nDefaultMemoryPressureLimit=0%\n", "[OOM]\nPrekillHookTimeoutSec=1h\n"]),
    "/etc/systemd/zram-generator.conf": (
        [(REPO / "src/memory/zram-generator.conf").read_text(), "[zram0]\nzram-size = min(ram / 2, 4096)\n"], PROGRAM),
    "/etc/systemd/zram-generator.conf.d/a.conf": (["[zram0]\nswap-priority = 100\n"], PROGRAM),
    "/etc/default/earlyoom": (
        ["EARLYOOM_ARGS=\"-r 3600 -n --avoid '(^|/)(init|systemd|Xorg|ssh)$'\"\n", "# тише\nEARLYOOM_ARGS=\"-m 5,2 -s 10\"\n"],
        ["EARLYOOM_ARGS=\"-N /bin/a\"\n", "EARLYOOM_ARGS=\"-n -N/bin/a\"\n", "EARLYOOM_ARGS=\"-nN /bin/a\"\n",
         "EARLYOOM_ARGS=\"--avoid 'a' -N 'a'\"\n", "PATH=/home/a\n", "EARLYOOM_ARGS=\"$(a)\"\n"]),
    "/etc/sysctl.d/90-a.conf": (
        ["# kernel.core_pattern = прежнее\nvm.swappiness = 10\nnet.ipv4.tcp_congestion_control=bbr\nkernel.printk = 3 4 1 3\n",
         "fs.inotify.max_user_watches=524288\nvm.max_map_count = 2147483642\nkernel.nmi_watchdog=0\n",
         "net.ipv4.conf.*.rp_filter = 1\n-net/ipv4/conf/*/forwarding=0\nnet.ipv6.conf.all.disable_ipv6 = 1\n"],
        ["kernel.core_pattern = |/bin/a\n", "-kernel/modprobe=/bin/a\n", "kernel.core_* = |/bin/a\n", "*/modpro?e=/bin/a\n",
         "kernel.poweroff_cmd=/bin/a\n", "kernel.hotplug=/bin/a\n", "fs.binfmt_misc.register = :a:E::a::/bin/a:\n",
         "net/../kernel/core_pattern=|/bin/a\n", "net/.?/kernel/core_*=|/bin/a\n", "net.*=1\n", "vm.unprivileged_userfaultfd=1\n",
         "net.ipv4.ip_unprivileged_port_start=0\n", "kernel.yama.ptrace_scope=0\n",
         "net.ipv4.conf.*.route_localnet=1\n", "net.ipv4.conf.all.proxy_arp=1\n",
         "# тихо\rkernel.core_pattern=|/bin/a\n", "# тихо\0kernel.core_pattern=|/bin/a\n"]),
    # Язык, раскладка и зеркала.
    "/etc/locale.conf": (
        ["LANG=ru_RU.UTF-8\n\n# по-русски\nLC_TIME=\"ru_RU.UTF-8\"\nLC_ALL=\nLANGUAGE='ru:en_US'\n"],
        ["LANG=$(a)\n", "LANG=\"`a`\"\n", "LANG=ru /bin/a\n", "LANG=ru;a\n", "a\n", "LANG=\\\"; a\\\"\n",
         "PATH=/home/a\n", "PATH=a\n", "LD_PRELOAD=a.so\n", ". /etc/a\n", "LANG=\r#;a\n", "\f#;a\n"]),
    "/etc/vconsole.conf": (
        ["KEYMAP=ruwin_alt_sh-UTF-8\nFONT=LatGrkCyr-12x22\nXKBLAYOUT=us,ru\n"], ["KEYMAP=ru | a\n", "BASH_ENV=a\n"]),
    "/etc/pacman.d/mirrorlist": (
        ["## Германия\n#Server = https://a.b/$repo/os/$arch\nServer = https://a.b/$repo/os/$arch\n"],
        ["Server = https://a.b/$repo\n[options]\nXferCommand = /bin/a\n", "SigLevel = Never\n", "Include = /etc/a\n",
         "Server = file:///home/a\n"]),
}


class Closed(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.tmp = Path(folder.name).resolve()
        self.enterContext(patch.object(actions.snap, "find_file", return_value=(7, self.tmp / "old")))

    def as_written(self):
        """В других системах часть этих файлов ссылки. Тут проверяем сам список, ссылки проверены отдельно."""
        self.enterContext(patch.object(actions.Path, "resolve", lambda path: Path(os.path.normpath(path))))

    def write(self, path, text="a=1\n"):
        return ALL["write_config"].check({"path": path, "content": text})

    def restore(self, path):
        return ALL["restore_file"].check({"path": path})

    def refused(self, path, *do):
        for act in do or (self.write, self.restore):
            with self.subTest(path, act=act.__name__), self.assertRaises(Refused):
                act(path)

    def test_closed(self):
        for name in CLOSED:
            self.refused(f"/etc/{name}", self.write, self.restore, lambda path: actions._path({"path": path}))

    def test_read_only(self):
        self.as_written()
        for name in READ_ONLY:
            self.refused(f"/etc/{name}", self.write)
            with self.subTest(name):
                self.assertTrue(actions._path({"path": f"/etc/{name}"}), "смотреть на неё агенту нужно")
                self.assertTrue(self.restore(f"/etc/{name}"), "вернуть испорченное из снимка агенту нужно")

    def test_vendor_files_only_read(self):
        """Файлы пакетов в /usr агент не меняет, даже если ему открыто их чтение."""
        self.refused("/usr/lib/systemd/system/plasmalogin.service")
        self.assertTrue(actions._path({"path": "/usr/lib/systemd/system/a.service"}))

    def test_only_known_settings(self):
        self.as_written()
        for path, (good, bad) in OPEN.items():
            for text in good:
                with self.subTest(path, good=text):
                    self.assertEqual(self.write(path, text), {"path": path, "content": text})
            for text in bad:
                with self.subTest(path, bad=text), self.assertRaises(Refused):
                    self.write(path, text)
            with self.subTest(path):
                self.assertTrue(self.restore(path))

    def test_every_place_has_examples(self):
        """Места, где проходит любая строка, быть не должно: у каждого есть и пример, и отказ."""
        for place, rule in actions.SETTINGS.items():
            found = [example for path, example in OPEN.items() if re.fullmatch(f"/etc/{place}", path)]
            with self.subTest(place):
                self.assertTrue(rule and any(good for good, bad in found) and any(bad for good, bad in found))

    def test_sound_names_are_known(self):
        """Имя проходит только из списка. Эти уводят звук в файл, грузят библиотеку или меняют права."""
        path = "/etc/wireplumber/wireplumber.conf.d/a.conf"
        text = "monitor.alsa.rules = [ { actions = { update-props = { %s = a } } } ]\n"
        self.write(path, text % "node.nick")
        for name in ("api.alsa.path", "api.alsa.pcm.card", "api.alsa.bind-ctls", "device.profile-set", "device.param.Props",
                     "node.param.Props", "library.name", "factory.name", "debug.wav-path", "target.object",
                     "channelmix.min-volume", "bluez5.neizvestno",
                     "bluez5.hfphsp-backend-native-modem", "client.access", "default.clock", "node.nick2", "Node.nick"):
            with self.subTest(name), self.assertRaisesRegex(Refused, f"«{re.escape(name)} = a.*Codex"):
                self.write(path, text % name)

    def test_refusal_says_what_to_do(self):
        """Человек читает: какой файл или строка, почему Тропо сам не пишет и кто может."""
        for path, text, what in (("/etc/healthd.conf", "a\n", "программу"),
                                 ("/etc/systemd/journald.conf", "[Journal]\nForwardToSocket=a\n", "«ForwardToSocket=a»"),
                                 ("/etc/modprobe.d/a.conf", "blacklist a\ninstall a b\n", "«install a b»"),
                                 ("/etc/pipewire/pipewire.conf.d/a.conf", "# а\n context.exec = [\n]\n", "«context.exec = [»")):
            with self.subTest(path), self.assertRaises(Refused) as refused:
                self.write(path, text)
            for word in (path, what, "Codex", "своими руками"):
                self.assertIn(word, str(refused.exception))
            self.assertNotRegex(str(refused.exception), "(?i)запрещ|закрыт")

    def test_recipes(self):
        files = sorted((REPO / "src/share/tweaks").glob("*.toml"))
        steps = [args for file in files for name, args in tweaks.parse(file).steps if name == "write_config"]
        self.assertTrue(steps)
        for args in steps:
            with self.subTest(args["path"]):
                self.assertEqual(ALL["write_config"].check(args)["path"], args["path"])
                self.restore(args["path"])

    def test_spelling_does_not_help(self):
        for path in ("/etc//plasmalogin.conf", "/etc/./login.defs", "/etc/cups/../grub.d/40_custom", "/etc/PlasmaLogin.conf",
                     "//etc/plasmalogin.conf", " /etc/plasmalogin.conf\n"):
            self.refused(path)
        for path in ("/etc/systemd//system/a.service", "/etc/cups/../systemd/system/a.service", "/etc/Systemd/System/a.service",
                     "/etc/pipewire/../healthd.conf", "/etc/systemd/sleep.conf.d/../system.conf",
                     "/etc/systemd/sleep.conf.d/a.conf\n/a"):
            self.refused(path, self.write)

    def test_links_do_not_help(self):
        (self.tmp / "file").symlink_to("/etc/plasmalogin.conf")
        (self.tmp / "far").symlink_to(self.tmp / "file")
        (self.tmp / "slashes").symlink_to("//etc/plasmalogin.conf")
        (self.tmp / "folder").symlink_to("/etc/systemd")
        with patch.object(actions, "OPEN_DIRS", ("/etc/", f"{self.tmp}/")):
            for name in ("file", "far", "slashes", "folder/system/a.service"):
                with self.subTest(name), self.assertRaisesRegex(Refused, "закрыт|Codex"):
                    self.write(str(self.tmp / name))

    def test_long_text_is_quick(self):
        self.as_written()
        for path in OPEN:
            self.write(path, "\n" * 60_000 + "#")
        for text in ("context.properties = " + "[" * 60_000, "EARLYOOM_ARGS=\"" + "-n " * 20_000):
            for path in ("/etc/pipewire/client.conf.d/a.conf", "/etc/default/earlyoom"):
                self.refused(path, lambda path, text=text: self.write(path, text))


class Box(unittest.TestCase):
    def setUp(self):
        self.enterContext(patch.object(codex, "person", return_value="kolya"))

    def test_drives_are_closed(self):
        for path in ("/run/media", "/media", "/mnt"):
            self.assertIn(f"InaccessiblePaths=-{path}", codex.BOX)
        self.assertIn("/run/media", codex.RULES % ("", "as-person", ""))

    def test_drives_plugged_in_later_are_closed(self):
        """Закрыть можно только то, что есть: без папки systemd молча пропустил бы запрет, и диск был бы виден."""
        with tempfile.TemporaryDirectory() as folder, patch.object(codex, "DISKS", (f"{folder}/media", folder, "/proc/media")):
            self.assertTrue(codex._box("--pipe"), "одну папку создать не вышло, но Codex всё равно нужен")
            self.assertTrue(Path(folder, "media").is_dir())

    def test_request_is_not_filled_in(self):
        """${TROPO_CODEX_KEY} в просьбе: systemd подставил бы ключ, и его увидели бы в списке процессов."""
        with patch.object(codex, "DISKS", ()):
            self.assertIn("--expand-environment=no", codex._box("--pty"))

    def test_accounts_stay_replaceable(self):
        """systemd-sysusers при установке пакета подменяет эти файлы. Закрытый путь подменить нельзя: Device or resource busy."""
        for rule in codex.BOX:
            self.assertNotRegex(rule, r"Paths=-?/etc(/(shadow|gshadow|passwd|group))?$")
