# Tropo for Windows: one Tropo.exe that repairs Windows from plain-language requests

**[Читать по-русски: README.md](README.md)** · English · [About Tropoklad OS](../../README.md)

Tropo for Windows is a free program in a single file, `Tropo.exe`, that finds common faults in Windows 10 and 11, suggests one step at a time, waits for a yes and can undo the last step. It is the Windows version of Tropo, the assistant from Tropoklad OS. Version 0.3.0.

**Know this first:**
- Tropo speaks Russian. It has only been tested on Russian Windows.
- The file has no paid developer signature, so Windows calls the publisher unknown.
- It runs on Windows 10 version 1903 or newer and on Windows 11. Nothing to install: .NET Framework 4.8 is already part of both.

## How to download and check Tropo.exe

1. Download `Tropo.exe` from the [tropo-windows-0.3.0 release](../../../../releases/tag/tropo-windows-0.3.0).
2. Open PowerShell in the folder with the file and run

   ```
   Get-FileHash .\Tropo.exe
   ```

   The `Hash` line has to match the SHA256 sum on the release page. Letter case does not matter. If it differs, do not run the file.
3. Double-click the file. If a blue SmartScreen window appears, choose "More info", then "Run anyway".

Windows asks for administrator rights only after you have said yes to a step that needs them. If you did not ask for a change, answer No.

To remove Tropo, close it and delete the file. Its journal and settings are in `%LOCALAPPDATA%\Tropo`.

## Does it update itself?

No. While the terminal or the character is open, Tropo asks GitHub about new versions once a day. GitHub sees the computer's IP address and the Tropo version. Tropo mentions a new version once, and reminds you a day later if you skipped a security fix. The button opens the release page: you download and replace the file yourself. `не проверяй обновления` ("don't check for updates") turns the check off.

## What can it do?

| Type this | Meaning | What happens |
|---|---|---|
| `проверь компьютер` | check my computer | looks at disk space, memory, startup programs, internet and sound. Changes nothing |
| `нет звука` | no sound | finds muted sound, volume near zero or a stopped audio service |
| `нет интернета` | no internet | finds a disabled adapter, a dead proxy, a DNS server entered by hand, or no address from the router |
| `мало места` | low disk space | shows what fills the disk. Deletes only temporary files older than a day |
| `поставь vlc` | install vlc | installs through winget and shows the exact package name before you agree |
| `принтер не печатает`, `не видит флешку` | printer does not print, USB stick not seen | tells you what Windows knows about it and opens the right settings page. Does not repair these itself |
| `покажи, где включается звук` | show me where to turn sound on | opens Windows settings and points at the volume with a green cursor |
| `отмени` | undo | reverts the last step. Deleted temporary files cannot be restored |
| `история` | history | lists the changes |
| `позови малыша` | call the character | puts Tropo in the lower right corner of the screen |
| `ключ` | key | connects an AI model |

The terminal also recognises some English words: `no sound`, `no internet`, `disk space`, `clean`, `check`, `install vlc`, `undo`, `help`, `exit`, and `yes` as consent. The answers are still in Russian.

The desktop character opens programs, folders and websites, changes the volume, controls the player, sets timers and switches desktops. It does these at once, without a question, and "undo" does not revert them. Such requests have to be in Russian. It also answers questions about Windows, such as how to take a screenshot, from its own help text, without an AI model.

It writes files too: documents (`.docx`, or `.txt` if no program is registered for `.docx`), tables (`.csv`, or an `.html` page if no program is registered for `.csv`), single-file web pages (`.html`) and programs. They go to `Documents → Тропо`. An existing file is never overwritten, a new version gets a number. `.js`, `.bat` and other dangerous types that Windows would run on a double click are saved as `.txt`. `.py` and `.svg` are kept as they are: Tropo does not run them, but Windows can open them on a double click. It never runs the programs it writes.

Without a key it can talk, write files, work with the mouse and show "press here" through our server. It asks once about talking and writing, and every time before it takes the mouse.

## Which AI does it use, and where do my words go?

None at first. Ordinary phrases are handled by code. If Tropo does not understand a phrase, it asks for permission to send it through our server to a third-party AI model. Only the server is ours.

- In the terminal our server receives the phrase and a fingerprint that tells one computer from another. The computer name and the Windows ID are not sent. Only the phrase goes on to the model, which only picks an action from a list. Tropo still waits for your yes before it changes Windows.
- Through our server the desktop character can talk, write files, work with the mouse and show "press here", after your permission. Our server receives your phrases, the last lines of the conversation, the last things you asked for, notes about you, the time and the computer's load, plus the same fingerprint. For a file it receives the name and your whole request, and when you ask for a change, the text of the last file the character wrote. For mouse work it receives the text of the window it works in: buttons, labels, fields and the open document, plus the names of open programs. On the desktop these are icon names, on the taskbar window titles. For "press here" it receives your question and the labels of that one window, without the text in its fields. No pictures go through our server. For "press here", if you have not yet been asked about talking through our server, it asks that first and then its own question. All of this goes on to a third-party model.
- Text that looks like a password or a key is cut out first. This works by pattern and can miss an unusual one, so do not type passwords. No screen pictures go through our server. No files from your disk do either, except the last file the character wrote itself in `Documents → Тропо` (it does not read links or subfolders) and the start of a document open in the window where it works with the mouse. Notes and the earlier conversation are sent only from the character's conversation, not from the terminal.
- If you refuse once, Tropo does not ask again. "ключ" turns it back on. Refusing the terminal phrases also turns off conversation through our server. "забудь ключ" turns both off.
- There is one daily limit for everything: about 200 such phrases, or 50 answers in a conversation, or 10 tasks with files and the mouse. A big window or a long file uses more. Computers behind one router share the limit.

You can connect your own model instead: any service with an `https://…/v1` address, or Ollama on the same computer at `http://127.0.0.1:11434/v1`. The key is encrypted with Windows DPAPI. With it, the character can also send screen pictures. Without a key, the character can talk, write files, work with the mouse and show "press here" through our server, text only. What a cloud service then sees:

- **In conversation:** your words, the earlier conversation, notes about you, recent tasks, the time and the computer's load.
- **When it writes a file:** the file name and your whole request, and for a change also the text of the last file it wrote.
- **When it works with the mouse,** after your yes: the names of open programs, then the window it works in: its title, labels, the text in its fields, the start of an open document. Your own model also gets a picture of that window, our server never does. On the desktop and the taskbar it takes no picture, but it sends the names of all icons, which are the names of your files and folders, plus the taskbar buttons, window titles on the taskbar and the icons near the clock. If it finds a password field in that window, it takes no picture and does not read the field.
- **When you ask where to press,** after your yes and only if it did not find the button itself: your question and the labels of that one window, without a picture and without the text in its fields. If you have not yet been asked about talking through our server, it asks that first and then its own question.
- **From the terminal:** only the phrase Tropo did not understand.

Text that looks like a password or a key is cut out here too, by the same patterns. Nothing is cut out of the picture itself, so close anything private in that window first. With a local Ollama all of this stays on the computer.

## Can it control the mouse?

Yes, with your own AI model or through our server without a key, and after a yes each time. With your own model it sees the names of open programs, and after that only the program it works in, including its menus and pop-up windows: the list of controls and a picture. Through our server it gets only text, with no pictures. On the desktop and the taskbar it reads the names of icons, buttons and window titles on the taskbar and takes no picture. Move the mouse or press a key and it stops. It may take a very small movement for jitter. The Stop button and Esc also stop it.

It does not press buttons for payment, sending, publishing, deleting, installing, signing in or out, shutting down, restarting or sleep: it recognises them by their labels and tells you what to press. If a label says turn off or restart and it does not know what exactly, it asks. Before a plain Yes or OK, signing up or subscribing, a button in a language it does not know, or a button without a label, it asks you first. It does not open terminals, the registry editor, the task manager, password managers, remote access programs or windows with administrator rights. One task is limited to 30 questions to the model, 80 actions and about 8 minutes. It can replace text in a document and save it, so make a copy of anything important.

**It changes Windows settings by mouse** if you ask: night light, dark theme, taskbar, notifications, sound, display, power, mouse, keyboard and accessibility. One yes covers the whole request. At the end it says what the setting was and what it is now, or that it could not check. "Undo" does not revert these. Updates, reset, security, camera and file access, accounts, proxy, VPN and remote access it only shows.

**It can also just show you the place.** Ask "where do I press to print?" in Russian and it draws a frame around the button. You press it yourself, the click goes through the frame. It never frames buttons that delete, pay, send, install, sign in or agree to something, and gives no hints next to a password field. Not tested on real computers yet.

We tested this with `qwen3.5:9b` in Ollama. It manages simple tasks but sometimes gets confused and gives up. Start Ollama with `OLLAMA_CONTEXT_LENGTH=32768`.

## What it cannot do

It does not install drivers, switch the sound output device without the mouse, repair cables, routers or the provider's network, or remove programs it did not install. There is no voice input on Windows yet.

## What has been tested?

| Where | What |
|---|---|
| Windows 10, Russian, virtual machine | version 0.1.0: everything it could do then, and undo of every step that can be undone. A build before 0.2.0: AI without a key, the desktop character, sound repair and undo. Version 0.2.2: mouse and keyboard on a practice window, 16 tasks out of 16. No AI took part there, its answers were written in advance. Version 0.3.0 without a key, with a real AI model: conversation, a CV and a change in it, a table, a web page, a program, a sum in Calculator, a list in Notepad, dark mode, a folder on the desktop, "press here", the answer "no", and "забудь ключ" from another window in the middle of a task. Word and Excel were not installed there |
| Windows 11 Pro 25H2, Russian, ordinary computer | version 0.1.0: sound, internet, disk space. The system was healthy, so there was nothing to repair |
| Windows 11 Home 25H2, Russian, ordinary computer | builds before 0.2.0: mouse control with `qwen3.5:9b`, computer check, volume, reminders, deleting temporary files |

Not tested: version 0.3.0 on Windows 11, the finished files in Word and Excel, installing programs and repairs on Windows 11, the AI without a key in the Tropo window on Windows 11, Windows in any language other than Russian, mouse work on websites, stopping the mouse with a real hand, the media player, switching desktops, two monitors, display scaling above 125%, Windows on ARM, stronger AI models.

## How is it built?

Only [`Engine.cs`](Engine.cs) changes the system, with one exception: switches in the Windows settings window, which the character presses by mouse under the rules in [`malysh/Tuning.cs`](malysh/Tuning.cs). In `Engine` the order is always the same: question, a journal entry with the previous state, action, check of the result, a "done" entry. Phrases are parsed in [`Words.cs`](Words.cs), the connection to our server is in [`Gate.cs`](Gate.cs), and the mouse rules are in [`malysh/Rules.cs`](malysh/Rules.cs).

To build it, run this in the `windows` folder:

```
dotnet build -c Release
terminal-tests\bin\Release\net48\TerminalTests.exe
terminal\bin\Release\net48\Tropo.exe
```

`Tropo.exe --version` prints the version. The license is [MIT](../../LICENSE).
