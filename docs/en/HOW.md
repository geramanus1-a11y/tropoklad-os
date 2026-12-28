# How Tropoklad OS works: snapshots, allowed actions and rollback

[README](../../README.md) · [FAQ](FAQ.md) · [Full version in Russian](../HOW.md)

Tropoklad OS is Arch Linux on btrfs plus the `tropoklad` package. The package contains Tropo, an assistant written in Python using only the standard library. Repairs, installs and updates go through one function, `engine.apply`, which wraps them in snapshots and a health check. `tropo get` is an exception: it installs the packages of a project with plain `pacman`, after showing you the commands.

## What happens during one change?

The code is in [`src/tropo/engine.py`](../../src/tropo/engine.py).

1. Download the packages it needs. If that fails, stop: nothing has been changed.
2. Record the health of the system.
3. Take a snapshot. If that fails, stop. No snapshot, no change.
4. Perform the action.
5. Wait 5 seconds and check health again: failed services, a default network route, DNS, package dependencies (`pacman -Dk`) and at least 1 GB of free disk space. The code is in [`health.py`](../../src/tropo/health.py).
6. Take a second snapshot.
7. If the action failed or health got worse, restore the files and restart the affected services.

A kernel lock lets only one process change the system at a time. The others wait up to a minute, then give up. If the power fails halfway, a service restores the previous state at the next boot. Unfinished Codex jobs are left for you to check.

## What is the AI model allowed to do?

The model answers with one action from a list and its arguments. The list and all checks are in [`src/tropo/actions.py`](../../src/tropo/actions.py). The conversation with the model is in [`src/tropo/agent.py`](../../src/tropo/agent.py).

| | Actions |
|---|---|
| Look | `failed_units`, `unit_log`, `read_config`, `disk_usage`, `network`, `find_package` |
| Change without asking, in `auto` mode | `restart_unit`, `restore_file`, `install_package`, `reinstall_package`, `clean_package_cache` |
| Proposed by the model, done after your approval | `enable_unit`, `disable_unit`, `network_by_itself`, `remove_package`, `write_config`, `update_system`, `run_command` |

`run_command` is a shell command. You see its exact text before you agree, and that is the protection: code does not check it against the closed paths below.

The file actions refuse the paths in the list `CLOSED`: passwords and user accounts, the login screen, sudo, PAM, SSH and other keys, saved network connections, `fstab`, the GRUB boot menu, mkinitcpio, the kernel command line and Tropo's own configuration. `write_config` works only in the places listed in `SETTINGS`, where ordinary settings live: sound, network, Bluetooth, sleep and power, clock, journal, memory, kernel, language, console keyboard and the mirror list. For each place the list names the lines that pass and refuses the rest: a command such as `install` in `modprobe.d`, `ForwardToSocket`, which sends the journal elsewhere, or `api.alsa.path`, which can write sound over any file. Tropo can read everything else in `/etc` and bring it back from a snapshot, but not write there: no systemd units, no udev rules, no files of programs you added yourself. A mistake in the kernel settings can affect booting. The remove action refuses packages the system needs, such as `linux`, `systemd` and `pacman`. The switch-off action refuses services needed for login or rollback.

In `auto` mode the daily check may also add one tweak a day from [`src/share/tweaks`](../../src/share/tweaks) without asking. These files are reviewed by people, not written by the model. A tweak can install a package, turn on a service and write a config file, all as one change with one undo. `improve = false` in `/etc/tropo/agent.toml` stops this. Daily system updates are off unless you set `update = true`.

The installer asks whether to turn `auto` mode on. In `ask` mode the daily check and background jobs only suggest. An interrupted change is put back in any mode. Change it with `sudo tropo mode ask`, `auto` or `off`. When you type a request in the window or after `tropo do`, Tropo asks before each change in any mode, unless Codex does the work.

Two paths work differently. **Codex**, with your key, gets a real command line with administrator rights. The list `BOX` in [`src/tropo/codex.py`](../../src/tropo/codex.py) hides home folders, disks in `/mnt`, `/media` and `/run/media`, Tropo's keys, saved Wi-Fi passwords and snapshots from it. This protects against mistakes and is not a wall: commands it runs in your desktop session can reach your files, and it can see the password hashes in `/etc/shadow`. Its whole job counts as one change with one undo, which covers system files and the look of the desktop, but not other files in your home folder or on other disks. **The desktop character** can install or remove desktop programs without a password; [`src/tropo/malysh/root.py`](../../src/tropo/malysh/root.py) checks each request.

## How do faults get fixed without AI?

[`src/tropo/known.py`](../../src/tropo/known.py) looks for typical problems with ordinary code: services that failed or are switched off, a connection that will not come back after a reboot, muted sound, missing package files, a full disk. The same check runs once a day from [`src/tropo/daily.py`](../../src/tropo/daily.py).

## Undo or rollback?

| | `sudo tropo undo` | `sudo tropo rollback` |
|---|---|---|
| What it returns | files changed between the two snapshots of one change | the whole system |
| Reboot | no | yes |
| If something goes wrong | a snapshot is taken before the undo too | the old system stays on disk as `@old-date` |

If two changes edited the same file in `/etc`, the later one has to be undone first. Snapper removes old snapshots over time, and a change without its snapshots can no longer be undone separately. The code is in [`src/tropo/snap.py`](../../src/tropo/snap.py).

Snapshots cover `/`, including the kernel and the package database. These are separate subvolumes and are not rolled back: `/home`, `/var/log`, the pacman cache, local AI models in `/var/lib/ollama`, and Tropo's journal in `/var/lib/tropo`. Sound volume and the sound services of your session are not restored either.

## How is the local model chosen?

[`src/tropo/model.py`](../../src/tropo/model.py) reads the amount of RAM and video memory and takes the first model that fits from [`src/share/models.toml`](../../src/share/models.toml). The models run in Ollama on the same computer. The smallest one, `qwen3.5:0.8b`, is marked `repair = false`: it can answer but gets no change actions.

## What goes over the network, and when?

This is the traffic of Tropo itself. KDE, Firefox and other Arch programs have their own.

| When | Where | What |
|---|---|---|
| installing, updating, once a day to count updates | Arch mirrors | package lists and packages |
| before an update | archlinux.org | the news feed is downloaded to warn about manual steps |
| before and after every change | DNS | a lookup of `archlinux.org`, to see whether DNS works |
| after you agree to download a local model | the Ollama library | the model |
| if you added a key for an AI service | that service | your request, logs and config files the agent reads |
| if you talk to the desktop character with a key | that service | the conversation, notes about you, what it did before, matching help pages, time, temperature, load, volume, free disk space and the number of failed services. When it uses the mouse on its own small screen: the text and buttons there and pictures of that screen |
| if you connected Codex | the service you chose | your request and whatever Codex reads |
| if you run `tropo get` | GitHub and the sources that project needs | the project you asked for |

With a local model, requests and logs stay on the computer. Voice input ([`src/tropo/voice.py`](../../src/tropo/voice.py)) does not use the network; the recognised text is then handled like a typed request. `tropo report` ([`src/tropo/report.py`](../../src/tropo/report.py)) only writes a file. The feed of free AI services and the update server for the `tropoklad` package have no address set yet, so nothing is requested. One of the tweaks, `firmware`, turns on a daily download of firmware data by fwupd.

## Where is the rest of the code?

The installer is in [`install/`](../../install), the image build in [`iso/`](../../iso), the packages in [`pkg/`](../../pkg), the windows and the desktop character in [`src/desktop/`](../../src/desktop), and `Tropo.exe` in [`windows/terminal/`](../../windows/terminal). Logic tests are in [`tests/unit/`](../../tests/unit), virtual machine tests in [`tests/vm/`](../../tests/vm).
