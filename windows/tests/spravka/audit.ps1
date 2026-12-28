# Read-only audit of public Windows help. Never execute commands or URI from the input.
[CmdletBinding()]
param([string]$OutputFolder,[switch]$SelfTest)
Set-StrictMode -Version 2
$ErrorActionPreference='Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or [Environment]::OSVersion.Platform -ne 'Win32NT') {throw 'Use Windows PowerShell 5.1.'}
$utf8=[Text.UTF8Encoding]::new($false,$true)
$uriDoc='https://learn.microsoft.com/windows/apps/develop/launch/launch-settings'
$policyDoc='https://learn.microsoft.com/windows/configuration/settings/page-visibility'
$cmdDoc='https://learn.microsoft.com/windows-server/administration/windows-commands/windows-commands'
$appDoc='https://learn.microsoft.com/windows/win32/shell/app-registration'
$controlDoc='https://learn.microsoft.com/windows/win32/shell/controlpanel-canonical-names'
$mmcDoc='https://learn.microsoft.com/windows-server/administration/windows-commands/mmc'
$pathDoc='https://learn.microsoft.com/windows/win32/fileio/naming-a-file'
$psDoc='https://learn.microsoft.com/powershell/module/microsoft.powershell.core/get-command?view=powershell-5.1'
$catalog=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ms-settings-reference.json'),$utf8)|ConvertFrom-Json
$lookup=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach($a in $catalog.addresses){if($a -cnotmatch '^[a-z0-9-]+$' -or -not $lookup.Add($a)){throw 'Invalid URI catalog.'}}
function Audit-Property($Object,[string]$Name){if($null -eq $Object){return $null};$p=$Object.PSObject.Properties[$Name];if($null -ne $p){return $p.Value};$null}
function Audit-Match([string]$Text) {
    # Literal and quoted paths, URI and filenames. Ambiguous text stays in manual list.
    $pattern='(?i)(?<uri>ms-settings:[a-z0-9-]*(?:\?[^\s"»”<>\x60,;]+)?)|(?<quoted>["«“\x60](?<qp>(?:[A-Z]:[\\/]|%[A-Z_][A-Z0-9_()]*%[\\/]|\\\\)[^"»”\x60]+)["»”\x60])|(?<path>(?<![\w])(?:[A-Z]:[\\/]|%[A-Z_][A-Z0-9_()]*%[\\/]|\\\\)[^\s"»”\x60,;!?]+)|(?<file>(?<![\w.\\/-])[A-Z0-9_][A-Z0-9_.-]*\.(?:exe|msc|cpl)(?![\w-]|\.[\w]))'
    $items=[Collections.Generic.List[object]]::new()
    foreach($m in [regex]::Matches($Text,$pattern)){
        $kind='file';$g=$m.Groups['file']
        if($m.Groups['uri'].Success){$kind='uri';$g=$m.Groups['uri']}
        elseif($m.Groups['quoted'].Success){$kind='path';$g=$m.Groups['qp']}
        elseif($m.Groups['path'].Success){$kind='path';$g=$m.Groups['path']}
        $raw=$g.Value
        if($kind -ne 'path' -or -not $m.Groups['quoted'].Success){$raw=$raw.TrimEnd('.',')',']')}
        if($raw){$items.Add([pscustomobject]@{kind=$kind;literal=$raw;position=$g.Index+1;context='literal'})}
    }
    # Unqualified command names only in explicit command context; not "поставь vlc".
    $contextPattern='(?i)(?<host>PowerShell|командн(?:ой|ую)\s+строк(?:е|у)|CMD|Win\s*\+\s*R|«Выполнить»)[^.!?\r\n]{0,80}?(?:введи|выполни|набери|напечатай|запусти)\s*["«“\x60]?(?<name>[A-Za-z][A-Za-z0-9_-]*(?:\.[A-Za-z0-9]+)?)(?![\w])'
    foreach($m in [regex]::Matches($Text,$contextPattern)){
        $g=$m.Groups['name'];$hostText=$m.Groups['host'].Value
        if(@($items|Where-Object {$_.position -eq ($g.Index+1)}).Count -ne 0){continue}
        $context=if($hostText -match 'PowerShell'){'powershell'}elseif($hostText -match 'CMD|командн'){'cmd'}else{'run'}
        $items.Add([pscustomobject]@{kind='command';literal=$g.Value;position=$g.Index+1;context=$context})
    }
    @($items|Sort-Object position,kind)
}
function Audit-Mixed([string]$Text,[string]$Source,[string]$Id,[string]$Field,[int]$Line) {
    $from='ABCEHKMOPTXYabcehkmoptxy';$to='АВСЕНКМОРТХУавсенкмортху'
    foreach($m in [regex]::Matches($Text,'[\p{L}\p{M}]+')){
        if($m.Value -notmatch '[\u0400-\u052f]' -or $m.Value -notmatch '[A-Za-z\u00c0-\u024f]'){continue}
        $replacement=[Text.StringBuilder]::new();$possible=$true
        foreach($ch in $m.Value.ToCharArray()){
            $i=$from.IndexOf($ch)
            if($i -ge 0){$null=$replacement.Append($to[$i])}
            elseif([string]$ch -match '[\u0400-\u052f]'){$null=$replacement.Append($ch)}
            else {$possible=$false;break}
        }
        [pscustomobject]@{source=$Source;article=$Id;field=$Field;line=$Line;position=$m.Index+1;word=$m.Value;suggestion=if($possible){$replacement.ToString()}else{'manual-review'}}
    }
}
function Audit-Words($O,[string]$Field) {
    if($O -is [string]){Audit-Mixed $O 'spravka_slova.json' '-' $Field 0;return}
    if($O -is [array]){for($i=0;$i -lt $O.Count;$i++){Audit-Words $O[$i] ($Field+'['+$i+']')};return}
    if($O -is [pscustomobject]){foreach($p in $O.PSObject.Properties){Audit-Mixed $p.Name 'spravka_slova.json' '-' ($Field+'.key') 0;Audit-Words $p.Value ($Field+'.'+$p.Name)}}
}
function Audit-Settings([string[]]$Lines) {
    $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    for($i=0;$i -lt $Lines.Count;$i++){
        $line=$Lines[$i].Trim()
        if(-not $line -or $line.StartsWith('#')){continue}
        $p=@($line.Split('|')|ForEach-Object {$_.Trim()})
        if($p.Count -notin @(3,4) -or $p[0] -cnotmatch '^[a-z0-9-]+$' -or -not $p[1] -or -not $p[2] -or ($p.Count -eq 4 -and $p[3] -cne '!') -or -not $seen.Add($p[0])){throw ('Malformed or duplicate settings row '+($i+1))}
        [pscustomobject]@{id=$p[0];line=$i+1;name=$p[1];words=$p[2];grave=($p.Count -eq 4);text=$line}
    }
}
function Audit-Os {
    try {
        $os=Get-CimInstance -ClassName Win32_OperatingSystem -Property BuildNumber,ProductType,OSArchitecture,OperatingSystemSKU
        [pscustomobject]@{build=[int]$os.BuildNumber;productType=[int]$os.ProductType;sku=[int]$os.OperatingSystemSKU;architecture=[string]$os.OSArchitecture;process64=[Environment]::Is64BitProcess;client=([int]$os.ProductType -eq 1)}
    } catch {[pscustomobject]@{build=0;productType=0;sku=-1;architecture='unknown';process64=[Environment]::Is64BitProcess;client=$false}}
}
function Audit-Registry([string]$Hive,[string]$SubKey,[string]$Value,[string]$View='Default') {
    $root=$null;$key=$null
    try {
        $root=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]$Hive,[Microsoft.Win32.RegistryView]$View)
        $key=$root.OpenSubKey($SubKey,$false)
        if($null -eq $key){return [pscustomobject]@{status='absent';value=$null}}
        $v=$key.GetValue($Value,$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        [pscustomobject]@{status='present';value=$v}
    } catch {[pscustomobject]@{status='unknown';value=$null}} finally {if($null -ne $key){$key.Dispose()};if($null -ne $root){$root.Dispose()}}
}
function Audit-Policy([string]$Address,[string[]]$Values){
    $unknown=$false
    foreach($v in $Values){
        if(-not $v){continue}
        if($v -notmatch '^(hide|showonly):(.*)$'){$unknown=$true;continue}
        $mode=$Matches[1];$pages=@($Matches[2].Split(';')|ForEach-Object {$_.Trim()})
        if(($mode -ieq 'hide' -and $Address -in $pages) -or ($mode -ieq 'showonly' -and $Address -notin $pages)){return 'hidden'}
    }
    if($unknown){return 'unknown'}
    'not-hidden-by-read-policy'
}
function Audit-Verdict([string]$Status,[string]$Reason,[string]$Suggestion='',[string]$Link='',[string]$Documented='-',[string]$Handler='-',[string]$Policy='-') {
    [pscustomobject]@{status=$Status;reason=$Reason;suggestion=$Suggestion;documentation=$Link;documented=$Documented;handler=$Handler;policy=$Policy}
}
function Audit-Uri([string]$Literal,$Os,[string]$Handler,[string[]]$Policies) {
    if($Literal -notmatch '^ms-settings:([a-z0-9-]*)(\?.*)?$'){return (Audit-Verdict unknown 'invalid-or-ambiguous-uri' '' $uriDoc)}
    $address=$Matches[1].ToLowerInvariant();$query=if($Matches.ContainsKey(2)){$Matches[2]}else{''}
    $listed=if($address -eq '' -or $lookup.Contains($address)){'yes'}else{'no'}
    $policy=Audit-Policy $address $Policies
    $condition=Audit-Property $catalog.conditions $address
    if($policy -eq 'hidden'){return (Audit-Verdict no 'hidden-by-settings-page-visibility' 'Не обходить ограничение; уточнить разрешённую страницу у администратора.' $policyDoc $listed $Handler $policy)}
    if($listed -eq 'no'){return (Audit-Verdict unknown 'not-in-pinned-uri-reference' 'Сверить точное название в списке Microsoft; не угадывать замену.' $uriDoc $listed $Handler $policy)}
    if($Os.client -and $Os.build -ge 22000){
        if($condition -ceq 'removed-win11'){return (Audit-Verdict no 'removed-in-windows-11' 'В Windows 11 режим планшета включается автоматически; не открывать удалённую страницу.' 'https://support.microsoft.com/windows/hardware/input-devices/turn-tablet-mode-on-or-off-in-windows' $listed $Handler $policy)}
        if($condition -ceq 'redirect-win11-display'){return (Audit-Verdict no 'redirects-to-display-not-direct-page' 'ms-settings:display; затем открой дополнительные параметры дисплея вручную.' $uriDoc $listed $Handler $policy)}
        if($condition -ceq 'removed-win11-redirect-sync'){return (Audit-Verdict no 'backup-page-removed-in-windows-11' 'ms-settings:sync; отдельно проверить необходимые параметры резервирования.' $uriDoc $listed $Handler $policy)}
        if($condition -ceq 'win11-24h2' -and $Os.build -lt 26100){return (Audit-Verdict no 'requires-windows-11-24h2' 'Показывать адрес только на поддерживаемой сборке; иначе открыть общие специальные возможности вручную.' $uriDoc $listed $Handler $policy)}
        if($condition -ceq 'win11-build-22624' -and $Os.build -lt 22624){return (Audit-Verdict unknown 'documented-minimum-build-check-servicing' '' $uriDoc $listed $Handler $policy)}
    }
    if($Os.client -and $Os.build -ge 17763 -and $condition -ceq 'removed-win10-1809'){return (Audit-Verdict no 'removed-since-windows-10-1809' 'Убрать устаревшую подсказку; прямой замены этой функции в справочнике нет.' $uriDoc $listed $Handler $policy)}
    $reason='documented-target-not-opened'
    if(-not $Os.client){$reason='documented-client-uri-on-server-or-unknown-sku'}
    if($condition){$reason+=';'+$condition}
    if($query){$reason+=';query-parameters-not-validated'}
    if($Handler -ne 'present'){$reason+=';handler-registration-'+$Handler}
    if($policy -eq 'unknown'){$reason+=';policy-unknown'}
    Audit-Verdict unknown $reason '' $uriDoc $listed $Handler $policy
}
$knownEnv=@{'windir'=$env:WINDIR;'SystemRoot'=$env:SystemRoot;'ProgramFiles'=$env:ProgramFiles;'ProgramFiles(x86)'=[Environment]::GetEnvironmentVariable('ProgramFiles(x86)');'ProgramData'=$env:ProgramData}
$systemRoots=@($knownEnv.Values|Where-Object {$_}|Sort-Object -Unique)
function Audit-Path([string]$Literal) {
    $p=$Literal
    foreach($m in [regex]::Matches($p,'%([^%]+)%')){
        $name=$m.Groups[1].Value
        if(-not $knownEnv.ContainsKey($name) -or -not $knownEnv[$name]){return (Audit-Verdict unknown 'unknown-or-profile-variable' '' $pathDoc)}
        $p=$p.Replace($m.Value,[string]$knownEnv[$name])
    }
    if($p -notmatch '^[A-Za-z]:[\\/]' -or $p.Substring(2) -match '[:*?<>|%]' -or $p -match '(^|[\\/])\.\.([\\/]|$)'){return (Audit-Verdict unknown 'network-device-relative-or-ambiguous-path-not-read' '' $pathDoc)}
    if($p -match '(?i)[\\/](?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:[.\\/]|$)'){return (Audit-Verdict unknown 'reserved-device-name-not-read' '' $pathDoc)}
    try {
        $abs=[IO.Path]::GetFullPath($p)
        $drive=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($abs))
        if($drive.DriveType -ne [IO.DriveType]::Fixed){return (Audit-Verdict unknown 'non-fixed-drive-not-read' '' $pathDoc)}
        if(@($systemRoots|Where-Object {$abs -ieq $_ -or $abs.StartsWith($_.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)}).Count -eq 0){return (Audit-Verdict unknown 'outside-system-roots-not-read' '' $pathDoc)}
        $root=[IO.Path]::GetPathRoot($abs);$at=$root
        foreach($part in $abs.Substring($root.Length).Split('\')){
            if(-not $part){continue};$at=Join-Path $at $part
            try {$item=Get-Item -LiteralPath $at -Force -ErrorAction Stop}
            catch [Management.Automation.ItemNotFoundException] {
                return (Audit-Verdict no 'literal-system-path-not-found' 'Проверить написание и версию Windows; заменить на существующий проверенный системный путь, не создавать его автоматически.' $pathDoc)
            }
            if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){return (Audit-Verdict unknown 'reparse-point-not-followed' '' $pathDoc)}
        }
        if(Test-Path -LiteralPath $abs){return (Audit-Verdict yes ('literal-system-path-exists-only;'+(Audit-Association $abs)) '' $pathDoc)}
        Audit-Verdict unknown 'path-result-inconclusive' '' $pathDoc
    } catch {Audit-Verdict unknown 'path-access-or-api-error' '' $pathDoc}
}
function Audit-Association([string]$Name){
    $ext=[IO.Path]::GetExtension($Name)
    if($ext -notin @('.msc','.cpl')){return 'association-not-applicable'}
    $r=Audit-Registry ClassesRoot $ext ''
    if($r.status -ne 'present' -or $r.value -isnot [string] -or $r.value -notmatch '^[A-Za-z0-9_.-]{1,100}$'){return 'association-unverified'}
    $handler=Audit-Registry ClassesRoot ($r.value+'\shell\open\command') ''
    if($handler.status -eq 'present'){return 'open-registration-key-present'}
    'open-registration-unverified'
}
function Audit-Command([string]$Literal,[string]$Context) {
    if($Literal -cnotmatch '^[A-Za-z][A-Za-z0-9_.-]{0,79}$'){return (Audit-Verdict unknown 'ambiguous-command' '' $cmdDoc)}
    if($Context -eq 'cmd' -and $Literal -iin @('dir','cd','chdir','copy','move','ren','rename','del','erase','type','echo','set','cls','exit','md','mkdir','rd','rmdir','start','ver','vol','path','pushd','popd','assoc','ftype','call','if','for')){
        return (Audit-Verdict yes 'documented-cmd-builtin-name-only' '' $cmdDoc)
    }
    if($Context -eq 'powershell'){
        $found=@(Get-Command -Name $Literal -ListImported -CommandType Alias,Cmdlet -ErrorAction SilentlyContinue)
        if($found.Count -gt 0){return (Audit-Verdict yes 'imported-powershell-command-name-only' '' $psDoc)}
    }
    $names=@($Literal)
    if($Literal -notmatch '\.[A-Za-z0-9]+$'){$names=@(($Literal+'.exe'),($Literal+'.com'),($Literal+'.cmd'),($Literal+'.bat'))}
    $dirs=@((Join-Path $env:SystemRoot 'System32'),$env:SystemRoot)
    if([Environment]::Is64BitOperatingSystem){$dirs+=Join-Path $env:SystemRoot 'SysWOW64'}
    foreach($d in @($env:PATH -split ';'|ForEach-Object {$_.Trim().Trim('"')}|Where-Object {$_ -match '^[A-Za-z]:[\\/]' })){
        if(@($systemRoots|Where-Object {$d -ieq $_ -or $d.StartsWith($_.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)}).Count -gt 0){$dirs+=$d}
    }
    foreach($name in $names){
        foreach($d in @($dirs|Sort-Object -Unique)){
            $v=Audit-Path (Join-Path $d $name)
            if($v.status -eq 'yes'){
                $link=if($Literal -match '\.msc$'){$mmcDoc}elseif($Literal -match '\.cpl$'){$controlDoc}else{$appDoc}
                return (Audit-Verdict yes ('local-file-found;launch-not-tested;'+(Audit-Association $Literal)) '' $link)
            }
        }
        if($name -notmatch '\.exe$'){continue}
        foreach($h in @('LocalMachine','CurrentUser')){
            foreach($view in @('Registry64','Registry32')){
                $r=Audit-Registry $h ('SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\'+$name) '' $view
                if($r.status -eq 'present' -and $r.value -is [string]){
                    $v=Audit-Path (([string]$r.value).Trim('"'))
                    if($v.status -eq 'yes'){return (Audit-Verdict yes 'app-paths-registered-local-file;launch-not-tested' '' $appDoc)}
                }
            }
        }
    }
    $help=if($Literal -match '\.msc$'){$mmcDoc}elseif($Literal -match '\.cpl$'){$controlDoc}elseif($Context -eq 'powershell'){$psDoc}else{$cmdDoc}
    Audit-Verdict unknown 'not-found-in-safe-local-search;other-contexts-unverified' 'Сверить точное имя с документацией; не заменять догадкой.' $help
}
function Audit-Test([string]$Name,[bool]$Pass){
    [pscustomobject]@{test=$Name;pass=$Pass}|ConvertTo-Json -Compress
    if(-not $Pass){$script:testFailed++}
}
if($SelfTest){
    $script:testFailed=0
    $r=@(Audit-Match 'Нажми Win + R, введи notepad. Открой «%SystemRoot%\Some Directory\test.exe». ms-settings:display, затем gpedit.msc и appwiz.cpl.')
    Audit-Test 'extract-machine-literals' ($r.Count -eq 5 -and $r[0].literal -ceq 'notepad' -and $r[0].context -ceq 'run' -and $r[1].literal -ceq '%SystemRoot%\Some Directory\test.exe' -and $r[2].literal -ceq 'ms-settings:display')
    Audit-Test 'labels-hotkeys-install-not-commands' (@(Audit-Match 'Нажми Win + E. Найди «Принтеры и сканеры». Напиши «поставь vlc».').Count -eq 0)
    $v=@(Audit-Mixed 'масштaб, автoобновление, Windows и Wi-Fi' 'test' 'a' 'word' 1)
    Audit-Test 'mixed-word-confusable-not-separate-languages' ($v.Count -eq 2 -and $v[0].suggestion -ceq 'масштаб' -and $v[1].suggestion -ceq 'автообновление')
    Audit-Test 'policy-hide' ((Audit-Policy 'display' @('hide:display;other')) -ceq 'hidden')
    Audit-Test 'policy-showonly' ((Audit-Policy 'display' @('showonly:about')) -ceq 'hidden')
    $win11=[pscustomobject]@{client=$true;build=26100};$server=[pscustomobject]@{client=$false;build=26100}
    Audit-Test 'documented-not-confirmed' ((Audit-Uri 'ms-settings:display' $win11 'present' @()).status -eq 'unknown')
    Audit-Test 'removed-client-with-replacement' ((Audit-Uri 'ms-settings:tabletmode' $win11 'present' @()).status -eq 'no')
    Audit-Test 'server-not-client-version' ((Audit-Uri 'ms-settings:tabletmode' $server 'present' @()).status -eq 'unknown')
    Audit-Test 'redirect-not-direct-page' ((Audit-Uri 'ms-settings:display-advanced' $win11 'present' @()).status -eq 'no')
    Audit-Test 'unknown-uri-not-false-green' ((Audit-Uri 'ms-settings:tropo-nonexistent-fixture' $win11 'present' @()).documented -eq 'no')
    Audit-Test 'network-path-refused' ((Audit-Path '\\example.invalid\share\file.exe').status -eq 'unknown')
    Audit-Test 'unexpanded-profile-path-refused' ((Audit-Path '%USERPROFILE%\secret.txt').status -eq 'unknown')
    Audit-Test 'live-system-cmd-exists' ((Audit-Path '%SystemRoot%\System32\cmd.exe').status -eq 'yes')
    Audit-Test 'live-missing-system-literal' ((Audit-Path ('%SystemRoot%\System32\tropo-'+[guid]::NewGuid().ToString('N')+'.exe')).status -eq 'no')
    Audit-Test 'settings-schema' (@(Audit-Settings @('# comment','display | Дисплей | яркость | !')).Count -eq 1)
    $bad=$false;try{$null=@(Audit-Settings @('display | Дисплей | x','display | Дисплей | y'))}catch{$bad=$true}
    Audit-Test 'duplicate-settings-rejected' $bad
    if($script:testFailed -gt 0){exit 1};exit 0
}
if(-not $OutputFolder){throw 'Use -OutputFolder: an existing empty local folder for the public reports.'}
$out=Get-Item -LiteralPath $OutputFolder -Force
if($out -isnot [IO.DirectoryInfo] -or $out.FullName.StartsWith('\\') -or [IO.DriveInfo]::new($out.Root.FullName).DriveType -ne [IO.DriveType]::Fixed){throw 'Local output folder required.'}
for($at=$out;$null -ne $at;$at=$at.Parent){if($at.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Output reparse directory refused.'}}
if(@(Get-ChildItem -LiteralPath $out.FullName -Force).Count -ne 0){throw 'Output folder must be empty; never overwrite.'}
$helpRoot=Join-Path $PSScriptRoot '..\..\terminal\malysh'
$articles=([IO.File]::ReadAllText((Join-Path $helpRoot 'spravka.json'),$utf8)|ConvertFrom-Json)
$settings=@(Audit-Settings ([IO.File]::ReadAllLines((Join-Path $helpRoot 'nastrojki.txt'),$utf8)))
$words=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\..\..\src\tropo\malysh\spravka_slova.json'),$utf8)|ConvertFrom-Json
$os=Audit-Os
$handlerRead=Audit-Registry ClassesRoot 'ms-settings' 'URL Protocol'
$handler=if($handlerRead.status -eq 'present' -and $handlerRead.value -isnot [string]){'key-only'}else{$handlerRead.status}
$policies=@(foreach($h in @('LocalMachine','CurrentUser')){
    $v=Audit-Registry $h 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer' 'SettingsPageVisibility'
    if($v.status -eq 'unknown'){'unreadable-policy'}elseif($v.value -is [string] -and $v.value){$v.value}
})
$rows=[Collections.Generic.List[object]]::new();$manual=[Collections.Generic.List[object]]::new();$mixed=[Collections.Generic.List[object]]::new()
$ids=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
function Audit-ClientNote([string]$Literal){
    switch($Literal.ToLowerInvariant()){
        'ms-settings:tabletmode' {'Windows 11: removed; automatic tablet mode; https://support.microsoft.com/windows/hardware/input-devices/turn-tablet-mode-on-or-off-in-windows'}
        'ms-settings:display-advanced' {'Windows 11: opens Display rather than advanced page; use ms-settings:display and select advanced display; '+$uriDoc}
        'ms-settings:easeofaccess-hearingaids' {'Windows 11 24H2 introduced; older builds need separate verification; '+$uriDoc}
        'ms-settings:energyrecommendations' {'Windows 11 build 22624+ in docs; servicing and edition need verification; '+$uriDoc}
        'ms-settings:presence' {'Windows 11 build 22624+ in docs; compatible devices need verification; '+$uriDoc}
        default {''}
    }
}
function Audit-Add([string]$Source,[string]$Id,[int]$Line,$Item,$Verdict){
    $rows.Add([pscustomobject][ordered]@{source=$Source;article=$Id;line=$Line;field=if($Source -eq 'spravka.json'){'otvet'}else{'address'};position=$Item.position;kind=$Item.kind;literal=$Item.literal;context=$Item.context;status=$Verdict.status;reason=$Verdict.reason;documented=$Verdict.documented;handler=$Verdict.handler;policy=$Verdict.policy;clientDocumentationNote=(Audit-ClientNote $Item.literal);suggestion=$Verdict.suggestion;documentation=$Verdict.documentation})
}
foreach($a in $articles){
    $win=Audit-Property $a windows
    if($a.id -isnot [string] -or $a.id -cnotmatch '^[a-z][a-z0-9_-]*$' -or -not $ids.Add($a.id) -or $a.otvet -isnot [string] -or -not $a.otvet -or $a.voprosy -isnot [array] -or ($null -ne $win -and $win -notin @(10,11))){throw 'Invalid help article schema.'}
    $find=@(Audit-Match $a.otvet)
    foreach($item in $find){
        $v=switch($item.kind){'uri'{Audit-Uri $item.literal $os $handler $policies};'path'{Audit-Path $item.literal};default{Audit-Command $item.literal $item.context}}
        Audit-Add 'spravka.json' $a.id 0 $item $v
    }
    $key=($a.otvet -match '(?i)\b(?:Win|Ctrl|Alt|Shift|PrtScn|Enter|Esc|Home|End|Tab|F(?:[1-9]|1[0-2]))\b|клавиш|стрелк')
    $ui=($a.otvet -match '«[^»]+»|→')
    $kind=if($key -and $ui){'keyboard-and-ui'}elseif($key){'keyboard'}elseif($ui){'ui-label-or-quoted-text'}else{'context-advice-or-unmarked-ui'}
    $manual.Add([pscustomobject][ordered]@{source='spravka.json';article=$a.id;line=0;windows=if($null -eq $win){'10/11'}else{[string]$win};kind=$kind;machineLiterals=$find.Count;status='manual';text=$a.otvet})
    foreach($v in @(Audit-Mixed $a.otvet 'spravka.json' $a.id 'otvet' 0)){$mixed.Add($v)}
    for($i=0;$i -lt $a.voprosy.Count;$i++){
        if($a.voprosy[$i] -isnot [string]){throw 'Invalid help question.'}
        foreach($v in @(Audit-Mixed $a.voprosy[$i] 'spravka.json' $a.id ('voprosy['+$i+']') 0)){$mixed.Add($v)}
    }
}
foreach($p in $settings){
    $item=[pscustomobject]@{kind='uri';literal=('ms-settings:'+$p.id);position=1;context=if($p.grave){'show-only'}else{'settings'}}
    $v=Audit-Uri $item.literal $os $handler $policies
    Audit-Add 'nastrojki.txt' $p.id $p.line $item $v
    $manual.Add([pscustomobject][ordered]@{source='nastrojki.txt';article=$p.id;line=$p.line;windows='check actual SKU/build';kind='settings-target';machineLiterals=1;status='manual';text=$p.name})
    foreach($v in @(Audit-Mixed $p.text 'nastrojki.txt' $p.id 'line' $p.line)){$mixed.Add($v)}
}
foreach($v in @(Audit-Words $words 'root')){$mixed.Add($v)}
function Audit-Write([string]$Name,[object[]]$Data){
    $json=ConvertTo-Json -InputObject @($Data) -Depth 10
    $f=[IO.File]::Open((Join-Path $out.FullName ($Name+'.json')),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try{$bytes=$utf8.GetBytes($json+[Environment]::NewLine);$f.Write($bytes,0,$bytes.Length)}finally{$f.Dispose()}
    if($Data.Count -gt 0){
        $safe=foreach($row in $Data){$copy=[ordered]@{};foreach($p in $row.PSObject.Properties){$value=$p.Value;if($value -is [string] -and $value -match '^[\s]*[=+\-@]'){$value="'"+$value};$copy[$p.Name]=$value};[pscustomobject]$copy}
        $csv=(@($safe|ConvertTo-Csv -NoTypeInformation) -join [Environment]::NewLine)+[Environment]::NewLine
        $f=[IO.File]::Open((Join-Path $out.FullName ($Name+'.csv')),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        try{$b=([Text.UTF8Encoding]::new($true)).GetPreamble();$f.Write($b,0,$b.Length);$bytes=$utf8.GetBytes($csv);$f.Write($bytes,0,$bytes.Length)}finally{$f.Dispose()}
    }
}
Audit-Write 'findings' @($rows.ToArray());Audit-Write 'manual' @($manual.ToArray());Audit-Write 'mixed' @($mixed.ToArray())
$summary=[pscustomobject][ordered]@{articles=$ids.Count;settings=$settings.Count;articleMachineLiterals=@($rows|Where-Object source -eq 'spravka.json').Count;findings=$rows.Count;documented=@($rows|Where-Object documented -eq 'yes').Count;notInReference=@($rows|Where-Object documented -eq 'no').Count;yes=@($rows|Where-Object status -eq 'yes').Count;no=@($rows|Where-Object status -eq 'no').Count;unknown=@($rows|Where-Object status -eq 'unknown').Count;manual=$manual.Count;mixed=$mixed.Count;os=$os;referenceBlob=$catalog.blob;schemeRegistration=$handler;articleSha256=(Get-FileHash -LiteralPath (Join-Path $helpRoot 'spravka.json')).Hash;settingsSha256=(Get-FileHash -LiteralPath (Join-Path $helpRoot 'nastrojki.txt')).Hash}
Audit-Write 'summary' @($summary)
$summary|ConvertTo-Json -Compress -Depth 6
