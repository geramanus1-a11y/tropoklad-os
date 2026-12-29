"""Сверка с местными списками Plasma и разбор просьб без запуска программ."""
import gzip
import json
import re
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(ROOT / 'src'))
from tropo import known, programs  # noqa: E402
from tropo.malysh import desk, launch, memory, spravka  # noqa: E402

# Списки сняты с Plasma 6.8.4: названия разделов, программы и их клавиши.
KDE = [line.split('\t') for line in (HERE / 'spravka_programmy.tsv').read_text().splitlines()[1:]]
PACKAGES = {line for line in (ROOT / 'install/desktop.packages').read_text().splitlines() if line and not line.startswith('#')}
# Локальная база Arch, plasma-desktop 6.8.4-1 и kate 26.12.0-1 (Provides: kwrite).
PROVIDERS = {'kwrite': 'kate', 'systemsettings': 'plasma-desktop'}
PAGES = {key: row['otvet'] for key, row in spravka.book().answers.items()}


class Facts(unittest.TestCase):
    def test_settings(self):
        titles = set((HERE / 'spravka_razdely.txt').read_text().splitlines())
        paths = {'voice_key': ['Клавиатура', 'Комбинации клавиш'], 'wallpaper': ['Обои'],
                 'keyboard': ['Клавиатура'], 'add_language': ['Клавиатура']}
        for key, answer in PAGES.items():
            with self.subTest(key=key):
                pattern = r'(?:→|[Рр]азделе?|выбери) «([^»]+)»' if key in paths else r'(?:→|[Рр]азделе?) «([^»]+)»'
                links = re.findall(pattern, answer)
                if key in paths:
                    self.assertIn('«Параметры системы»', answer)
                    self.assertEqual(links, paths[key])
                for link in links:
                    self.assertIn(link, titles)

    def test_programs(self):
        self.assertIn('desktop.packages', (ROOT / 'install/tropo-install').read_text())
        packages = {name: app.split('.')[-1] for app, name, *_ in KDE}
        packages.update({'Firefox': 'firefox', 'Телеграм': 'telegram-desktop', 'LibreOffice': 'libreoffice-fresh',
                         'Параметры системы': 'systemsettings'})
        for key, answer in PAGES.items():
            for name, package in packages.items():
                if re.search(r'\b' + re.escape(name) + r'\b', answer):
                    self.assertIn(PROVIDERS.get(package, package), PACKAGES, (key, name))
        for key, name in {'tasks': 'Системный монитор', 'files': 'Dolphin', 'terminal': 'Konsole', 'notes': 'Kate',
                          'calc': 'KCalc', 'browser': 'Firefox', 'firefox': 'Firefox', 'screenshot': 'Spectacle'}.items():
            with self.subTest(key=key):
                self.assertIn(name, PAGES[key], key)
        self.assertNotIn('Если установлен', PAGES['screenshot'])
        self.assertIn('передачу файлов', PAGES.get('phoneusb', ''))

    def test_keys(self):
        keys = {name: shortcuts.replace('Meta+', 'Win+').split(',') for _, name, _, shortcuts in KDE}
        for key, name in [('tasks', 'Системный монитор'), ('files', 'Dolphin'), ('terminal', 'Konsole'),
                          ('screenshot', 'Spectacle'), ('region', 'Spectacle')]:
            with self.subTest(key=key):
                found = re.findall(r'(?:(?:Win|Meta|Alt|Ctrl|Shift)\+)+(?:Print Screen|\w+)|Print Screen', PAGES[key])
                self.assertTrue(found)
                for combo in found:
                    self.assertIn(combo.replace('Print Screen', 'Print'), keys[name])
        layout = (ROOT / 'install/kxkbrc').read_text().splitlines()
        self.assertIn('LayoutList=us,ru', layout)
        self.assertIn('Options=grp:alt_shift_toggle', layout)
        self.assertIn('Alt+Shift', PAGES['keyboard'])

    def test_advice(self):
        # Только ярлыки из установки. Временный каталог нужен для разбора «поставь …».
        apps = {app: desk.App(app, name, name.lower(), {name.lower()}) for app, name, *_ in KDE
                if PROVIDERS.get(app.split('.')[-1], app.split('.')[-1]) in PACKAGES}
        for app, package in [('systemsettings', 'plasma-desktop'), ('org.telegram.desktop', 'telegram-desktop'),
                             ('firefox', 'firefox')]:
            self.assertIn(package, PACKAGES)
            apps[app] = desk.App(app, app, app, {app})
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        folder = Path(tmp.name)
        (folder / 'test.xml.gz').write_bytes(gzip.compress(b'<components/>'))
        repos = SimpleNamespace(ok=True, out='extra vlc 1\nextra gimp 1\nextra chromium 1\nextra firefox 1')
        for mock in (patch.dict('os.environ', HOME=tmp.name, XDG_STATE_HOME=tmp.name),
                     patch.object(desk, 'apps', return_value=apps), patch.object(desk, 'sh', return_value=(0, 'firefox.desktop')),
                     patch.object(programs, 'CATALOG', folder), patch.object(programs, 'sh', return_value=repos)):
            mock.start()
            self.addCleanup(mock.stop)
        count = 0
        for key, answer in PAGES.items():
            phrases = re.findall(r'[Нн]апиши мне(?:, например,)? «([^»]+)»', answer)
            if key in ('install', 'remove', 'launch', 'pause', 'mute', 'volume', 'track', 'offline', 'remember'):
                phrases = [p for p in re.findall(r'«([^»]+)»', answer) if p != 'да']
            for phrase in phrases:
                count += 1
                with self.subTest(key=key, phrase=phrase):
                    if memory.command(phrase) is not None:
                        self.assertIn(key, ('forget', 'new_chat', 'remember'))
                        continue
                    calls = desk.quick(phrase) or desk.quick(phrase, alone=True)
                    self.assertTrue(calls)
                    for action, args in calls:
                        self.assertNotEqual(action, 'vopros')
                        if key in ('install', 'remove'):
                            self.assertEqual(action, key)
                        if action == 'open_app':
                            matches = desk.find_app(args['name'])
                            self.assertEqual(len(matches), 1)
                            self.assertFalse(launch._closed(matches[0].id))
                        if action == 'open_folder':
                            expected = {'desk_files': 'desktop', 'disk': 'home', 'offline': 'downloads'}
                            self.assertEqual(args['name'], expected.get(key, key))
        self.assertGreater(count, 35)
        targets = {'vlc': 'vlc', 'chrome': 'chromium', 'photo': 'gimp', 'firefox': 'firefox'}
        for key in ('choose', 'steam', *targets):
            phrase = re.search(r'«(поставь [^»]+)»', PAGES[key])[1]
            wanted = known._wanted(phrase)
            self.assertTrue(wanted, key)
            if key in targets:
                self.assertEqual([hit.package for hit in programs.search(wanted)], [targets[key]])
        for key, topic in [('printer', 'печать'), ('bluetooth', 'bluetooth')]:
            self.assertEqual(known._asked(re.findall('«([^»]+)»', PAGES[key])[1])[2], topic)

    def test_search(self):
        book = spravka.book()
        phrases = json.loads((spravka.HERE / 'spravka_frazy.json').read_text())
        for key, row in book.answers.items():
            if key != 'phoneusb':
                for q in row['voprosy'] + phrases[key]:
                    self.assertNotIn('phoneusb', [r['id'] for r in book.search(q, 1)], q)
        # Первая колонка вопросов рабочая, вторая отложена до завершения правок.
        rows = (HERE / 'spravka_60.tsv').read_text().splitlines()
        self.assertEqual(len(rows), 30)
        for column in (1, 2):
            top_three = 0
            for line in rows:
                fields = line.split('\t')
                key, q = fields[0], fields[column]
                near = [r['id'] for r in book.search(q, 12)]
                self.assertIn(key, near, q)
                self.assertEqual(near[0] == 'phoneusb', key == 'phoneusb', q)
                self.assertIn(book.answer(q), (None, PAGES[key]), q)
                top_three += key in near[:3]
            self.assertGreaterEqual(top_three, 29)
