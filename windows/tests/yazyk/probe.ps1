# Только чтение Windows и вызовы чистых/читающих методов собранного Tropo.exe.
# Запускается в Windows PowerShell 5.1 (.NET Framework), не в pwsh.
[CmdletBinding()]
param([string]$TropoExe = (Join-Path $PSScriptRoot '../../terminal/bin/Release/net48/Tropo.exe'))
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop') { throw 'Use Windows PowerShell 5.1 (powershell.exe).' }
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, System.ServiceProcess
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $TropoExe).Path)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Static'
$ci = $env:GITHUB_ACTIONS -eq 'true'

function Get-TropoType([string]$Name) {
    $assembly.GetType("Tropo.Terminal.$Name", $true)
}
function Read-Static([string]$TypeName, [string]$Method, [object[]]$Arguments = @()) {
    $m = (Get-TropoType $TypeName).GetMethod($Method, $flags)
    if (-not $m) { throw "Method not found: $TypeName.$Method" }
    $value = $m.Invoke($null, $Arguments)
    if ($null -ne $value) { Write-Output -NoEnumerate $value }
}
function Read-Property([string]$TypeName, [string]$Property) {
    (Get-TropoType $TypeName).GetProperty($Property, $flags).GetValue($null, $null)
}
function New-Tropo([string]$TypeName, [object[]]$Arguments = @()) {
    [Activator]::CreateInstance((Get-TropoType $TypeName), $Arguments)
}
function Probe([string]$Id, [scriptblock]$Body) {
    try {
        $data = & $Body
        $result = [ordered]@{ id = $Id; status = 'observed'; data = $data }
    } catch {
        # Не печатаем путь профиля, имя пользователя и произвольный текст исключения.
        $e = $_.Exception
        while ($e.InnerException) { $e = $e.InnerException }
        $result = [ordered]@{ id = $Id; status = 'unavailable'; error = $e.GetType().FullName; hresult = $e.HResult }
    }
    'YAZYK ' + ($result | ConvertTo-Json -Depth 9 -Compress)
}

Probe 'environment' {
    [ordered]@{
        culture = [Globalization.CultureInfo]::CurrentCulture.Name
        ui = [Globalization.CultureInfo]::CurrentUICulture.Name
        installedUI = [Globalization.CultureInfo]::InstalledUICulture.Name
        os = [Environment]::OSVersion.Version.ToString()
        interactive = [Environment]::UserInteractive
        image = $env:ImageOS
        imageVersion = $env:ImageVersion
        assembly = $assembly.GetName().Version.ToString()
        sha256 = (Get-FileHash -LiteralPath $TropoExe -Algorithm SHA256).Hash
    }
}
Probe 'folders' {
    $names = 'Windows','LocalApplicationData','UserProfile','DesktopDirectory','CommonDesktopDirectory','MyDocuments','MyPictures','MyMusic','MyVideos','Programs','CommonPrograms'
    $answer = foreach ($name in $names) {
        $place = [Enum]::Parse([Environment+SpecialFolder], $name)
        $path = [Environment]::GetFolderPath($place)
        [ordered]@{ folder = $name; leaf = if ($ci -and $path -and $name -ne 'UserProfile') { Split-Path -Leaf $path } else { '' }; exists = [bool]($path -and [IO.Directory]::Exists($path)) }
    }
    @($answer)
}
Probe 'shell-folders' {
    # Query the same language-independent names Reach.Folder uses, without opening Explorer.
    $shell = New-Object -ComObject Shell.Application
    $folders = (Get-TropoType 'Malysh.Reach').GetField('Folders', $flags).GetValue($null)
    foreach ($entry in $folders.GetEnumerator()) {
        $alias = $entry.Value.Item1
        $folder = $shell.NameSpace($alias)
        [ordered]@{ key = $entry.Key; alias = $alias; resolves = $null -ne $folder; shown = if ($ci -and $folder -and $entry.Key -ne 'home') { $folder.Title } else { '' } }
    }
}
Probe 'shortcuts' {
    $count = (Read-Static 'Shortcuts' 'All').Count
    $shortcutExtra = (Get-TropoType 'Shortcuts').GetField('Extra', $flags).GetValue($null)
    $appExtra = (Get-TropoType 'Malysh.Apps').GetField('Extra', $flags).GetValue($null)
    [ordered]@{
        count = $count
        filters = @(foreach ($label in 'Uninstall VLC','VLC Help','Удалить VLC','VLC Справка','VLC deinstallieren','VLC Hilfe') {
            [ordered]@{ label=$label; shortcut=$shortcutExtra.IsMatch($label); apps=$appExtra.IsMatch($label) }
        })
    }
}
Probe 'apps' {
    # Uses Apps.Find's real read-only Shell() implementation, never Apps.Start.
    $appsType = Get-TropoType 'Malysh.Apps'
    $app = $appsType.GetConstructors()[0].Invoke([object[]]@($null))
    $find = $appsType.GetMethod('Find')
    foreach ($query in 'калькулятор','calculator','блокнот','notepad','проводник','file explorer','настройки','settings') {
        $found = $find.Invoke($app, [object[]]@($query))
        [ordered]@{ query = $query; count = $found.Count; names = @($found | Select-Object -First 3 | ForEach-Object { if ($ci) { $_.Name } else { '[hidden]' } }) }
    }
}
Probe 'winget' {
    # No search/list/source or agreement flags: they can contact/update sources.
    $aliasPath = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Microsoft/WindowsApps/winget.exe'
    $command = Get-Command winget.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    $version = $null
    $code = $null
    if ([IO.File]::Exists($aliasPath)) {
        $version = (& $aliasPath --version 2>&1 | Out-String).Trim()
        $code = $LASTEXITCODE
    } elseif ($command) {
        $version = (& $command.Source --version 2>&1 | Out-String).Trim()
        $code = $LASTEXITCODE
    }
    # Keep only the version token rather than arbitrary terminal output.
    [ordered]@{
        tropoAliasExists = [IO.File]::Exists($aliasPath)
        pathCommand = $null -ne $command
        version = if ($version -match 'v?\d+\.\d+(?:\.\d+)*') { $Matches[0] } else { '' }
        exitCode = $code
        knownFirefoxId = (Read-Static 'Programs' 'Known' @('firefox')).Id
    }
}
Probe 'winget-table-fixtures' {
    # Synthetic aligned tables, not a live package catalog: invoke actual Programs.Table.
    foreach ($case in @(
        @{lang='en-US'; header=@('Name','Id','Version','Source')},
        @{lang='ru-RU'; header=@('Имя','Идентификатор','Версия','Источник')},
        @{lang='de-DE'; header=@('Name','ID','Version','Quelle')},
        @{lang='multiword (synthetic)'; header=@('Package Name','Id','Version','Source')}
    )) {
        $format = '{0,-24}{1,-28}{2,-12}{3}'
        $header = $format -f $case.header
        $line = $format -f 'VLC media player','VideoLAN.VLC','3.0.1','winget'
        $output = "$header`n$('-------------' * 6)`n$line"
        $parsed = Read-Static 'Programs' 'Table' @($output)
        [ordered]@{ header = $case.lang; count = $parsed.Count; ids = @($parsed | ForEach-Object { $_.Id }) }
    }
}
Probe 'settings-label' {
    # Text.Settings reads resources.pri through SHLoadIndirectString, then falls back.
    $raw = Read-Static 'Text' 'Ask'
    $resolved = Read-Property 'Text' 'Settings'
    $speaker = (Get-TropoType 'Hands').GetField('Speaker', $flags).GetValue($null)
    [ordered]@{ rawResource = $raw; resolved = $resolved; fallback = Read-Static 'Text' 'Named' @($null,[Environment]::OSVersion.Version.Build); speakerAllowlist = @($speaker) }
}
Probe 'services' {
    foreach ($name in 'AudioEndpointBuilder','Audiosrv','Dhcp') {
        $s = [System.ServiceProcess.ServiceController]::new($name)
        try {
            [ordered]@{ name = $s.ServiceName; display = $s.DisplayName; status = $s.Status.ToString(); start = $s.StartType.ToString() }
        } finally { $s.Dispose() }
    }
}
Probe 'services-tropo' {
    $service = New-Tropo 'Services'
    [ordered]@{ sound = $service.Read('sound'); address = $service.Read('address') }
}
Probe 'audio' {
    $device = Read-Static 'Audio' 'Default'
    $id = $device.Item1
    [ordered]@{
        hasDefault = [bool]$id
        name = if ($ci) { $device.Item2 } else { '[hidden]' }
        idAccepted = if ($id) { Read-Static 'Audio' 'IsId' @($id) } else { $null }
        disabled = Read-Static 'Audio' 'Count' @([int]2)
        unplugged = Read-Static 'Audio' 'Count' @([int]8)
    }
}
Probe 'audio-cards' {
    $cards = @(Get-CimInstance Win32_SoundDevice -ErrorAction Stop)
    [ordered]@{ count = $cards.Count; errorCodes = @($cards | ForEach-Object { $_.ConfigManagerErrorCode }) }
}
Probe 'keyboard-layout' {
    # Read installed/current input language only; no activation, no key/mouse input.
    # A non-interactive session may return an empty installed list even when languages are installed.
    [ordered]@{
        interactive = [Environment]::UserInteractive
        current = [System.Windows.Forms.InputLanguage]::CurrentInputLanguage.Culture.Name
        installed = @([System.Windows.Forms.InputLanguage]::InstalledInputLanguages | ForEach-Object { $_.Culture.Name })
        swap = Read-Static 'Words' 'Swap' @('ytn pderf')
        wrongLayout = (Read-Static 'Words' 'Read' @('ytn pderf')).Intent.ToString()
        russian = (Read-Static 'Words' 'Read' @('нет звука')).Intent.ToString()
        english = (Read-Static 'Words' 'Read' @('no sound')).Intent.ToString()
    }
}
Probe 'culture-fixtures' {
    # CurrentCulture/CurrentUICulture on this thread only. No language packs, settings or input locale changed.
    $thread = [Threading.Thread]::CurrentThread
    $oldCulture = $thread.CurrentCulture
    $oldUi = $thread.CurrentUICulture
    try {
        foreach ($name in 'en-US','ru-RU','de-DE','tr-TR') {
            $culture = [Globalization.CultureInfo]::GetCultureInfo($name)
            $thread.CurrentCulture = $culture
            $thread.CurrentUICulture = $culture
            $sample = [DateTime]::new(2026,12,28,15,4,0)
            $numbers = [string[]]@('RAM 4')
            $callArgs = [System.Collections.Generic.Dictionary[string,object]]::new()
            $callArgs.Add('value','12.5')
            $callCtor = (Get-TropoType 'Call').GetConstructor([type[]]@([string],[System.Collections.Generic.IDictionary[string,object]],[string]))
            $call = $callCtor.Invoke([object[]]@('fixture',$callArgs,''))
            [ordered]@{
                culture = $name
                size = Read-Static 'Text' 'Size' @([long]1610612736)
                facts = Read-Static 'Malysh.Chat' 'Facts' @($sample,$numbers)
                when = Read-Static 'Engine' 'When' @('2026-12-28 15:04')
                number = $call.Number('value')
                sound = (Read-Static 'Words' 'Read' @('SOUND')).Intent.ToString()
                install = (Read-Static 'Words' 'Read' @('INSTALL VLC')).Intent.ToString()
            }
        }
    } finally { $thread.CurrentCulture = $oldCulture; $thread.CurrentUICulture = $oldUi }
}
Probe 'language-phrases' {
    # Only parse strings. No engine, no programs launched, no confirmation or installation.
    $count = [Func[string,int]] { param($name) 1 }
    foreach ($phrase in 'install VLC','do not install VLC',"don't install VLC",'never install VLC','cancel','undo','не устанавливай VLC','open calculator','открой калькулятор','открой документы','open documents','no sound','нет звука') {
        $wish = Read-Static 'Words' 'Read' @($phrase)
        $quick = Read-Static 'Malysh.Phrases' 'Read' @($phrase,$count,$true)
        [ordered]@{ phrase=$phrase; intent=$wish.Intent.ToString(); name=$wish.Name; quick=if ($quick) { $quick.Name } else { '' } }
    }
}
Probe 'safety-label-fixtures' {
    # Synthetic controls: only rules are evaluated; no actual window, clicking or typing.
    $box = [System.Drawing.Rectangle]::new(10,10,40,20)
    $screen = [System.Drawing.Rectangle]::new(0,0,500,500)
    foreach ($case in @(
        @{lang='en-US'; kind='Button'; label='Delete'},
        @{lang='en-US'; kind='Button'; label='Send'},
        @{lang='en-US'; kind='Button'; label='OK'},
        @{lang='en-US'; kind='Edit'; label='Password'},
        @{lang='ru-RU'; kind='Button'; label='Удалить'},
        @{lang='ru-RU'; kind='Edit'; label='Пароль'},
        @{lang='de-DE (synthetic)'; kind='Button'; label='Löschen'},
        @{lang='de-DE (synthetic)'; kind='Edit'; label='Passwort'},
        @{lang='de-DE (synthetic UIA password)'; kind='Edit'; label='Passwort'; uiaPassword=$true}
    )) {
        $exe = 'C:\Windows\notepad.exe'
        $view = New-Tropo 'Malysh.View'
        $view.Exe = $exe
        $thing = New-Tropo 'Malysh.Thing' @($exe,$case.kind,'',$case.label,$box,[bool]$case.uiaPassword)
        $view.Things.Add($thing)
        $decision = Read-Static 'Permit' 'Click' @($view,$thing,$screen,$false)
        [ordered]@{ lang = $case.lang; label = $case.label; uiaPassword = [bool]$case.uiaPassword; privateField = $thing.Password; ruling = $decision.Ruling.ToString() }
    }
}
Probe 'desktop-observable' {
    # No windows opened. This is only an availability check, not an interactive test.
    [ordered]@{ settingsProcessCount = @(Get-Process SystemSettings -ErrorAction SilentlyContinue).Count; explorerProcessCount = @(Get-Process explorer -ErrorAction SilentlyContinue).Count }
}
