. /run/test/lib.sh
py() { PYTHONPATH=/usr/lib/tropo/app python3 -c "$@"; }

say "--- система после установки"
sh_ok "имя системы" 'grep -q "^ID=tropoklad" /etc/os-release && grep -q "^ID_LIKE=arch" /etc/os-release'
for v in "/ @" "/home @home" "/.snapshots @snapshots" "/var/log @log" "/var/cache/pacman/pkg @pkg" "/var/lib/ollama @models" "/var/lib/tropo @tropo"; do
    set -- $v; sh_ok "подтом $2 на месте" "findmnt -no FSROOT $1 | grep -qx /$2"
done
sh_ok "в fstab нет номеров подтомов" '! grep -q subvolid /etc/fstab'
sh_ok "первый снимок" 'tropo snapshots | grep -q "1  .*чистая установка"'
sh_ok "вход: пользователь есть, root закрыт" 'id -nG kolya | grep -qw wheel && passwd -S root | grep -q " L "'
sh_ok "пароль подходит" 'printf "tropa-1\n" | runuser -u kolya -- sudo -kSp "" true'
ok "все пакеты из официальных репозиториев, кроме нашего" bash -c '[[ $(pacman -Qmq) == tropoklad ]]'
wait_for 60 'systemctl is-active ollama'
sh_ok "упавших служб нет" '[[ -z $(systemctl --failed --no-legend) ]]'
ok "tropo показывает состояние" tropo
tropo
sh_ok "tropo работает у обычного пользователя" 'runuser -u kolya -- tropo'

say "--- изменения и откат"
apply() { py "
import sys, json
from tropo import engine
r = engine.apply(json.loads(sys.argv[1]), 'проверка', 'проверка', 'проверка')
print(r.id, r.ok, r.text)
sys.exit(not r.ok)" "$1"; }
ok "агент ставит пакет" apply '[["install_package", {"package": "figlet"}]]'
ok "пакет стоит" figlet тест
ok "tropo undo" tropo undo
no "после отмены пакета нет" pacman -Q figlet
ok "база пакетов цела" pacman -Dk
no "повторно отменить нельзя" tropo undo

# Лента может прийти, пока идёт изменение. Отмена её не трогает, а остальное возвращает.
ok "во время изменения пришла находка" apply '[["run_command", {"command": "mkdir -p /var/lib/tropo-finds && touch /var/lib/tropo-finds/proba /etc/tropo-proba"}]]'
ok "отмена, пока приходит лента" tropo undo
sh_ok "находка осталась, остальное вернулось" '[[ -e /var/lib/tropo-finds/proba && ! -e /etc/tropo-proba ]]'

# Агента убили посреди изменения. Просто «отменить» возвращает недоделанное, а не то, что было до него.
a=/etc/systemd/sleep.conf.d/proba-a.conf                    # write_config пишет только в известные ему места
mkdir -p "${a%/*}"; echo "# было" > $a; echo было > /etc/proba-b
ok "изменение до обрыва" apply '[["write_config", {"path": "'$a'", "content": "# раз"}]]'
no "агент убит на полпути" apply '[["run_command", {"command": "echo полдела > /etc/proba-b; sync; kill -9 $PPID"}]]'
sh_ok "недоделанное осталось и записано" 'grep -qx полдела /etc/proba-b && tropo changes -n 1 | grep -q "не закончено"'
ok "отмена недоделанного" tropo undo
sh_ok "вернулось только оно" "grep -qx было /etc/proba-b && grep -qx '# раз' $a"

# Два изменения одного файла: отменить первое в обход второго нельзя, обе работы молча пропали бы.
n=$(tropo changes -n 2 | awk '/proba-a/{print $1; exit}')
ok "второе изменение того же файла" apply '[["write_config", {"path": "'$a'", "content": "# два"}]]'
no "отмена первого в обход второго" tropo undo "$n"
sh_ok "файл не тронут" "grep -qx '# два' $a"
ok "отмена обоих разом" tropo undo --to "$((n - 1))"
sh_ok "всё как было" "grep -qx '# было' $a"
rm -f $a /etc/proba-b

# Ключи кладовой: видны только root и не остаются в снимках, иначе откат вернул бы удалённый ключ.
sh_ok "папка ключей закрыта" '[[ $(stat -c "%a %U" /var/lib/tropo/keys) == "700 root" ]]'
ok "подключение с тестовыми ключами без сети" py '
from unittest.mock import patch
from tropo import club, codex
from tropo.base import Done
with patch.object(codex, "_talk", return_value=(True, "OK")):
    codex.connect("https://example.com", "test", "test-only")
with patch.object(club, "address", return_value="https://example.com"), patch.object(club, "sh", return_value=Done(0, "")):
    club.connect("TK-ABCD-EFGH-JKLM-NP23")'
sh_ok "оба ключа на месте" '[[ -s /var/lib/tropo/keys/codex.env && -s /var/lib/tropo/keys/club.key ]]'
n=$(snapper -c root create --print-number --cleanup-algorithm number --description proba)
sh_ok "в снимок ключи не попадают" "[[ -d /.snapshots/$n/snapshot/var/lib && ! -e /.snapshots/$n/snapshot/var/lib/tropo/keys ]]"
sh_ok "в снимке нет старых файлов ключей" "[[ -d /.snapshots/$n/snapshot/etc/tropo && ! -e /.snapshots/$n/snapshot/etc/tropo/codex.env && ! -e /.snapshots/$n/snapshot/etc/tropo/club.key ]]"
ok "изменение с ключами" apply '[ ["run_command", {"command": "touch /etc/tropo-key-test"}] ]'
ok "изменение применено" test -f /etc/tropo-key-test
ok "отключение Codex" tropo codex off
ok "отключение клуба" tropo club off
keys_gone() {
    local file
    for file in /{etc/tropo,var/lib/tropo/keys}/{codex.env,club.key}; do
        [[ ! -e $file ]] || return 1
    done
}
ok "ключи удалены" keys_gone
ok "отмена изменения после отключения" tropo undo
ok "изменение отменено" test ! -e /etc/tropo-key-test
ok "ключи не вернулись" keys_gone

a=/etc/systemd/sleep.conf.d/victim.conf; echo "# good" > $a
cat > /etc/systemd/system/victim.service <<END
[Service]
ExecStart=/usr/bin/bash -c 'grep -q good $a && exec sleep infinity'
[Install]
WantedBy=multi-user.target
END
systemctl daemon-reload; systemctl enable --now victim.service
no "поломка службы не остаётся" apply '[["write_config", {"path": "'$a'", "content": "# bad", "unit": "victim.service"}]]'
sh_ok "настройка службы вернулась" "grep -qx '# good' $a"
ok "служба снова работает" systemctl is-active victim.service

# Само изменение проходит, а падает от него другая служба.
a=/etc/systemd/sleep.conf.d/demo.conf; echo "# good" > $a
printf '[Path]\nPathChanged=%s\n[Install]\nWantedBy=multi-user.target\n' $a > /etc/systemd/system/demo.path
printf '[Service]\nType=oneshot\nExecStart=/usr/bin/grep -q good %s\n' $a > /etc/systemd/system/demo.service
systemctl daemon-reload; systemctl enable --now demo.path
no "чужая служба упала от изменения" apply '[["write_config", {"path": "'$a'", "content": "# bad"}]]'
sh_ok "и файл вернулся" "grep -qx '# good' $a"
sh_ok "снимки подписаны по-русски" 'tropo snapshots | grep -q "перед изменением 1: установить figlet"'
sh_ok "журнал помнит" 'tropo changes | grep -q "упала служба demo.service"'

no "запрещённое не проходит" apply '[["write_config", {"path": "/etc/sudoers.d/x", "content": "x"}]]'
no "файл службы агент не пишет" apply '[["write_config", {"path": "/etc/systemd/system/x.service", "content": "x"}]]'
no "и через ссылку тоже" bash -c 'ln -sf /etc/shadow /etc/innocent.conf; PYTHONPATH=/usr/lib/tropo/app python3 -c "
from tropo.actions import ALL; ALL[\"read_config\"].check({\"path\": \"/etc/innocent.conf\"})"'

say "--- знакомая поломка без нейросети"
systemctl reset-failed
cat > /usr/local/bin/shop <<'END'
#!/bin/bash
[[ $(cat /etc/shop.conf) == port=8080 ]] || { echo "syntax error in /etc/shop.conf"; exit 1; }
exec sleep infinity
END
chmod +x /usr/local/bin/shop; echo port=8080 > /etc/shop.conf
printf '[Service]\nExecStart=/usr/local/bin/shop\n' > /etc/systemd/system/shop.service
systemctl daemon-reload; systemctl start shop.service
snapper -c root create -d "рабочая настройка"
echo port=eighty > /etc/shop.conf; systemctl restart shop.service; sleep 2
sh_ok "служба сломана" 'systemctl is-failed shop.service'
ok "tropo fix" timeout 120 tropo fix
sh_ok "починил сам: файл прежний, служба работает" 'systemctl is-active shop.service && grep -qx port=8080 /etc/shop.conf'
# Поручение даёт человек, а не root: свой список он читает сам, и бригада обновляет его на каждом шаге.
systemctl stop systemd-timesyncd; systemctl mask systemd-timesyncd 2>/dev/null
id=$(id -u kolya); list=/var/lib/tropo/crew-$id.json
ok "поручение принято" env SUDO_UID="$id" tropo crew "почини часы"
wait_for 60 "grep -q 'ждёт тебя' $list"
sh_ok "бригада нашла причину и ждёт согласия" "runuser -u kolya -- grep -q 'ждёт тебя' $list"
ok "человек согласился" env SUDO_UID="$id" tropo yes "$(tropo changes | awk '/ждёт тебя/{print $1; exit}')"
sh_ok "поручение готово, часы идут" "runuser -u kolya -- grep -q готово $list && systemctl is-active systemd-timesyncd"
sh_ok "служба бригады не упала" "! systemctl is-failed tropo-crew.service"
systemctl stop shop.service; rm /etc/systemd/system/shop.service /usr/local/bin/shop /etc/shop.conf; systemctl daemon-reload

say "--- приколюшки"
for t in $(ls /usr/share/tropo/tweaks | sed 's/.toml//'); do ok "приколюшка $t" tropo tweaks "$t"; done
tropo tweaks
id=$(tropo changes | awk '/fastfetch/{print $1; exit}')
ok "отмена приколюшки fastfetch" tropo undo "$id"
sh_ok "программа ушла" '! pacman -Q fastfetch'

say "--- нехватка памяти"
sh_ok "сжатая память есть с первой загрузки" 'swapon --show | grep -q zram && grep -q N /sys/module/zswap/parameters/enabled'
# Следить есть за чем, только когда человек вошёл и что-то запустил.
uid=$(id -u kolya)
ok "сеанс человека" systemctl start "user@$uid"
ok "программа в нём" runuser -u kolya -- env XDG_RUNTIME_DIR="/run/user/$uid" systemd-run --user --quiet --slice=app.slice sleep 60
sh_ok "защита от зависания следит за программами" "systemctl is-active systemd-oomd && sleep 2 && oomctl | grep 'user-$uid.*app.slice$'"
systemctl stop "user@$uid"
sh_ok "упавших служб нет" '[[ -z $(systemctl --failed --no-legend | grep -v demo) ]]'

say "--- находки"
sh_ok "списков из ранних сборок в системе нет" '[[ ! -e /usr/lib/tropo/finders ]] && ! ls /etc/tropo/seek* /etc/tropo/feeds* 2>/dev/null'
ok "служба ленты отработала" systemctl start tropo-finds.service
sh_ok "пустой список объясняет причину" 'runuser -u kolya -- tropo finds | tee /dev/stderr | grep -q "в разработке"'
mkdir -p /srv/lenta
echo '{"title": "Проба", "url": "https://example.com/?utm_source=x", "kind": "trial", "ends": "2099-01-01", "card": false}' > /srv/lenta/finds.jsonl
systemd-run --quiet --unit=proba-lenta python3 -m http.server 8099 --bind 127.0.0.1 --directory /srv/lenta
echo http://127.0.0.1:8099/finds.jsonl >> /etc/tropo/channels.txt
sleep 2
systemctl start tropo-finds.service
journalctl -u tropo-finds -o cat --no-pager | tail -5
sh_ok "находка из ленты видна обычному пользователю" 'runuser -u kolya -- tropo finds --kind trial | grep -A1 "Проба" | grep -qx "  https://example.com/"'
systemctl stop proba-lenta
systemctl start tropo-finds.service
sh_ok "лента пропала, список цел" 'tropo finds | grep -q "Проба"'

say "--- проекты канала"
pacman -S --noconfirm --needed git >/dev/null
cat > /usr/share/tropo/projects/proba.toml <<'END'
title = "Проба"
why = "Скачать и собрать без зависимостей."
repo = "https://github.com/tropoklad/claude-calls-telegram"
packages = ["git"]
build = ["test -f README.md && touch built"]
next = "готово"
END
no "от root проекты не ставятся" tropo get proba --yes
ok "проект скачался и собрался" runuser -u kolya -- env HOME=/home/kolya tropo get proba --yes
sh_ok "лежит у пользователя" 'test -O /home/kolya/tropoklad/proba/built || [[ $(stat -c %U /home/kolya/tropoklad/proba/built) == kolya ]]'
ok "второй раз обновляется" runuser -u kolya -- env HOME=/home/kolya tropo get proba --yes
rm /usr/share/tropo/projects/proba.toml; tropo get

sh_ok "без согласия не качается" '! systemctl is-active -q tropo-setup && [[ ! -e /var/lib/tropo/model ]] && tropo | grep -q "Сама она не скачается"'
no "человек отказался" bash -c 'echo н | tropo model auto | grep -q Качаю || exit 1'
ok "согласился" tropo model auto --background
ok "нейросеть скачалась" bash -c 'for i in {1..420}; do test -s /var/lib/tropo/model && exit 0; sleep 1; done; journalctl -u tropo-setup --no-pager | tail; exit 1'

say "--- полный откат"
echo мои файлы > /home/kolya/заметка
touch /etc/после-снимка; pacman -S --noconfirm figlet >/dev/null
ok "tropo rollback к чистой установке" tropo rollback 1 --yes
finish
