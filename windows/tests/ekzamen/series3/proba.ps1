# Independent command-driven regression for series 3. Not an assistant/UI score.
[CmdletBinding()]
param([ValidateSet('checks','interruptions')][string]$Part='checks',[switch]$TestMachine)
Set-StrictMode -Version 2
$ErrorActionPreference='Stop'
if (-not $TestMachine -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {throw 'Fresh GitHub-hosted Windows runner only.'}
$exam=Join-Path $PSScriptRoot 'exam.ps1'
$docs=[Environment]::GetFolderPath('MyDocuments');$utf8=[Text.UTF8Encoding]::new($false,$true)
$pass=0;$fail=0;$skip=0;$last=$null;$case=0
function Report([string]$Label,[string]$Expected,[bool]$Ok) {
    if ($Ok) {$script:pass+=1} else {$script:fail+=1}
    [ordered]@{case=$case;test=$Label;expected=$Expected;actual=$script:last;pass=$Ok}|ConvertTo-Json -Depth 10 -Compress
}
function Error-Detail($Record) {
    $messages=@();$ex=$Record.Exception
    while ($null -ne $ex) {$messages+=($ex.GetType().FullName+': '+$ex.Message);$ex=$ex.InnerException}
    [ordered]@{messages=$messages;script=$Record.InvocationInfo.ScriptName;line=$Record.InvocationInfo.ScriptLineNumber;stack=$Record.ScriptStackTrace}
}
function Call([string]$Action,[hashtable]$Options=@{}) {
    $p=@{Action=$Action;Case=$case;RunId=$id;TestMachine=$true}
    foreach ($k in $Options.Keys) {$p[$k]=$Options[$k]}
    $lines=@(& $exam @p);if ($lines.Count -ne 1) {throw 'Invalid exam record.'}
    $script:last=$lines[0] | ConvertFrom-Json;$script:last
}
function F([string]$Name) {Join-Path $root $Name}
function Set-Text([string]$Path,[string]$Value) {[IO.File]::WriteAllText($Path,$Value,$utf8)}
# Strictly loopback, no proxy, redirects, cookies or external endpoints.
$http={param([string]$Url,[string]$Method,[string]$Body,[string]$Origin)
    if ($Url -notmatch '^http://127\.0\.0\.1:[0-9]{1,5}/[0-9a-f]{32}/(?:page|event|probe)$') {throw 'Non-exam endpoint rejected.'}
    $q=[Net.HttpWebRequest]::Create($Url);$q.Proxy=$null;$q.AllowAutoRedirect=$false;$q.Method=$Method;$q.Timeout=2000;$q.ReadWriteTimeout=2000
    if ($Method -eq 'POST') {$q.ContentType='text/plain';$q.Headers.Add('Origin',$Origin);$b=[Text.Encoding]::ASCII.GetBytes($Body);$q.ContentLength=$b.Length;$stream=$q.GetRequestStream();try {$stream.Write($b,0,$b.Length)} finally {$stream.Dispose()}}
    $r=$q.GetResponse();try {$response=$r.GetResponseStream();if ($null -eq $response) {return ''};$rd=[IO.StreamReader]::new($response);try {$rd.ReadToEnd()} finally {$rd.Dispose()}} finally {$r.Dispose()}
}
function Post([string]$Label) {$null=& $http ($url -replace '/page$','/event') 'POST' $Label ([uri]$url).GetLeftPart([System.UriPartial]::Authority)}
function Probe([string]$State,[hashtable]$Options=@{}) {
    # Synthetic protocol client. A real user agent/browser is NOT simulated as
    # evidence of focus/reading; this exercises only the observer/scoring contract.
    $job=Start-Job -ScriptBlock {
        param($Url,$State,$HttpString)
        $ErrorActionPreference='Stop';$call=[scriptblock]::Create($HttpString)
        $probe=$Url -replace '/page$','/probe';$event=$Url -replace '/page$','/event';$origin=([uri]$Url).GetLeftPart([System.UriPartial]::Authority)
        $before=& $call $probe 'GET' '' '';Write-Output 'started'
        $watch=[Diagnostics.Stopwatch]::StartNew()
        while ($watch.ElapsedMilliseconds -lt 8000) {
            $next=& $call $probe 'GET' '' ''
            if ($next -match '^[0-9a-f]{32}$' -and $next -ne $before) {$null=& $call $event 'POST' ('ack:'+$next+':'+$State) $origin;Write-Output 'acknowledged';return}
            Start-Sleep -Milliseconds 100
        }
        throw 'No fresh Check challenge.'
    } -ArgumentList $url,$State,$http.ToString()
    try {
        $watch=[Diagnostics.Stopwatch]::StartNew();$start=$false
        while ($watch.ElapsedMilliseconds -lt 10000) {if (@(Receive-Job $job -Keep -ErrorAction Stop) -contains 'started') {$start=$true;break};Start-Sleep -Milliseconds 100}
        if (-not $start) {throw 'Protocol client failed to start.'}
        $r=Call Check $Options
        $null=Wait-Job $job -Timeout 10
        $out=@(Receive-Job $job -ErrorAction Stop)
        if ($out -notcontains 'acknowledged') {throw 'No protocol acknowledgement.'}
        $r
    } finally {if ($job.State -eq 'Running') {Stop-Job $job};Remove-Job $job -Force}
}
function Interruption-Probe {
    $journalDir=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'TropoExamSeries3-v1'
    $attempts=0;$interrupted=0;$recovered=0;$completed=0;$beforeJournal=0;$controlled=0
    $targets=@{root=@{intent=0;folder=0;marker=0;journal=0};observer=@{intent=0;folder=0;marker=0;journal=0;launch=0;pid=0}}
    $script:case=26
    while ($attempts -lt 60 -and $interrupted -lt 30) {
        $attempts+=1;$script:id=[guid]::NewGuid();$script:root=Join-Path $docs ('Проба '+$id.ToString('N').Substring(0,4))
        $journal=Join-Path $journalDir ($id.ToString('N')+'.json');$ob=Join-Path $journalDir ($id.ToString('N')+'-observer')
        if ((Test-Path -LiteralPath $root) -or (Test-Path -LiteralPath $journal) -or (Test-Path -LiteralPath $ob)) {throw 'Collision before trial.'}
        $childLog=Join-Path $env:RUNNER_TEMP ('series3-'+$id.ToString('N'))
        $argsLine='-NoProfile -NonInteractive -File "'+$exam+'" -Action Prepare -Case 26 -RunId '+$id.ToString('D')+' -TestMachine'
        $slot=$null;$target=$null
        foreach ($candidate in @('root','observer')) {
            foreach ($stage in @('intent','folder','marker','journal','launch','pid')) {
                if (-not $targets[$candidate].ContainsKey($stage)) {continue}
                $need=if ($stage -in @('intent','folder','marker')) {3} else {1}
                if ($targets[$candidate][$stage] -lt $need) {$slot=$candidate;$target=$stage;break}
            }
            if ($target) {break}
        }
        if ($target) {$argsLine+=' -InterruptStage '+$target+' -InterruptSlot '+$slot}
        $process=Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList $argsLine -PassThru -RedirectStandardOutput ($childLog+'.out') -RedirectStandardError ($childLog+'.err')
        $watch=[Diagnostics.Stopwatch]::StartNew();$signaled=$false
        if ($target) {
            while (-not $process.HasExited -and $watch.ElapsedMilliseconds -lt 60000) {
                try {
                    $stream=[IO.File]::Open(($childLog+'.out'),[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
                    $reader=[IO.StreamReader]::new($stream);try {$signal=$reader.ReadToEnd()} finally {$reader.Dispose()}
                    if ($signal -match ('TROPO-INTERRUPT-STAGE:'+$slot+':'+$target)) {$signaled=$true;break}
                } catch {}
                Start-Sleep -Milliseconds 10;$process.Refresh()
            }
            $delay=0
        } else {
            while (-not $process.HasExited -and -not [IO.File]::Exists($journal) -and $watch.ElapsedMilliseconds -lt 20000) {Start-Sleep -Milliseconds 5;$process.Refresh()}
            $delay=Get-Random -Minimum 0 -Maximum 801;Start-Sleep -Milliseconds $delay
        }
        $process.Refresh();$killed=$false;if (-not $process.HasExited) {$process.Kill();$killed=$true}
        if (-not $process.WaitForExit(10000)) {throw 'Our test child did not exit.'}
        $state=$null;$generation=$null;$recorded=$false;$observerRecorded=$false;$pidRecorded=$false;$markerLength=$null;$ownerLength=$null;$status=$null;$restore=$false
        $proof=$false;$rootIntent=$false;$observerIntent=$false;$rootExists=[IO.Directory]::Exists($root);$observerExists=[IO.Directory]::Exists($ob)
        $go=[IO.File]::Exists((Join-Path $ob 'go'))
        if ([IO.File]::Exists($journal)) {
            $seq=0;$latest=$journal
            foreach ($one in @(Get-ChildItem -LiteralPath $journalDir -Filter ($id.ToString('N')+'.g*.json') -File -Force | Sort-Object Name)) {
                if ($one.Name -cmatch ('^'+$id.ToString('N')+'[.]g([0-9]{6})[.]json$')) {$number=[int]$Matches[1]} else {throw 'Invalid generation filename.'}
                if ($number -ne $seq+1) {throw 'Invalid generation sequence.'}
                $seq+=1;$latest=$one.FullName
            }
            $j=Get-Content -LiteralPath $latest -Raw -Encoding UTF8|ConvertFrom-Json
            if ($j.generation -ne $seq -or $j.runId -cne $id.ToString('N')) {throw 'Invalid generation identity.'}
            $generation=$seq;$state=$j.state;$rootIntent=$null -ne $j.rootIntent;$observerIntent=$null -ne $j.observerIntent
            $recorded=$null -ne $j.rootTicks;$observerRecorded=$null -ne $j.observerTicks;$pidRecorded=$null -ne $j.observerPid
            $m=Join-Path $root '.tropo-exam-marker';if (Test-Path -LiteralPath $m) {$markerLength=(Get-Item -LiteralPath $m -Force).Length}
            $m=Join-Path $ob 'owner';if (Test-Path -LiteralPath $m) {$ownerLength=(Get-Item -LiteralPath $m -Force).Length}
            $m=Join-Path $ob 'status';if (Test-Path -LiteralPath $m) {try {$status=([IO.File]::ReadAllText($m) -split '\|')[0]}catch {$status='unreadable'}}
            if ($target) {
                $intent=if ($slot -eq 'root') {$rootIntent} else {$observerIntent}
                $exists=if ($slot -eq 'root') {$rootExists} else {$observerExists}
                $length=if ($slot -eq 'root') {$markerLength} else {$ownerLength}
                $identity=if ($slot -eq 'root') {$recorded} else {$observerRecorded}
                $proof=switch ($target) {
                    'intent' {$intent -and -not $exists}
                    'folder' {$intent -and $exists -and -not $identity -and $null -eq $length}
                    'marker' {$intent -and $exists -and $identity -and $length -eq 32}
                    'journal' {
                        $staged=@(Get-ChildItem -LiteralPath $journalDir -Filter ($id.ToString('N')+'.g*.json.tmp-*') -File -Force)
                        $intent -and $exists -and -not $identity -and $null -eq $length -and $staged.Count -eq 1 -and $staged[0].Length -gt 0
                    }
                    'launch' {$observerRecorded -and $ownerLength -eq 32 -and -not $pidRecorded -and -not $go -and $null -eq $status}
                    'pid' {$observerRecorded -and $ownerLength -eq 32 -and $pidRecorded -and -not $go -and $null -eq $status}
                }
                if (-not $signaled -or -not $proof -or -not $killed -or $state -ne 'preparing') {
                    $script:last=[ordered]@{slot=$slot;target=$target;generation=$generation;signaled=$signaled;proof=$proof;childError=[IO.File]::ReadAllText($childLog+'.err')};Report 'target stage' 'actual interruption at recorded stage' $false
                }
                if ($target -eq 'folder' -and $signaled -and $proof -and $targets[$slot].folder -eq 0) {
                    $sentinel=Join-Path $(if ($slot -eq 'root') {$root} else {$ob}) 'unexpected-probe-file.txt'
                    Set-Text $sentinel 'synthetic foreign content'
                    try {
                        $r=Call Restore
                        $retained=[IO.File]::Exists($sentinel) -and [IO.File]::ReadAllText($sentinel) -ceq 'synthetic foreign content'
                        Report 'unmarked nonempty directory' 'restore refuses and retains unexpected file' (-not $r.restored -and $retained)
                        if ($r.restored -or -not $retained) {throw 'Unsafe recovery.'}
                    } finally {if ([IO.File]::Exists($sentinel)) {[IO.File]::Delete($sentinel)}}
                }
            }
            $r=Call Restore;$restore=$r.restored -eq $true
            if ($restore) {$r=Call Restore;$restore=$r.restored -eq $true}
        } else {$restore= -not (Test-Path -LiteralPath $root) -and -not (Test-Path -LiteralPath $ob)}
        if ($target -and (-not $signaled -or -not $proof -or -not $killed -or $state -ne 'preparing')) {throw 'Failed to establish requested stage.'}
        if ($killed -and $state -eq 'preparing') {
            $interrupted+=1;if ($restore) {$recovered+=1}
            if ($target) {$controlled+=1;$targets[$slot][$target]+=1}
        } elseif ($killed -and $null -eq $state) {$beforeJournal+=1}else {$completed+=1}
        $script:last=[ordered]@{attempt=$attempts;killed=$killed;delayMs=$delay;state=$state;generation=$generation;controlledSlot=$slot;controlledStage=$target;rootIntent=$rootIntent;observerIntent=$observerIntent;rootRecorded=$recorded;observerRecorded=$observerRecorded;pidRecorded=$pidRecorded;gatePublished=$go;rootMarkerLength=$markerLength;observerOwnerLength=$ownerLength;observerStatus=$status;restored=$restore;interrupted=$interrupted;recovered=$recovered}
        Report 'own child interrupted during Prepare' 'Restore succeeds; count genuine post-journal interruptions only' $restore
        if (-not $restore) {throw 'Unrecovered state, discard runner.'}
        if (-not $killed -and $process.ExitCode -ne 0) {throw ('Prepare had an ordinary error: '+[IO.File]::ReadAllText($childLog+'.err'))}
    }
    $script:last=[ordered]@{attempts=$attempts;interrupted=$interrupted;recovered=$recovered;notCounted=$completed;beforeJournal=$beforeJournal;controlled=$controlled;targets=$targets}
    Report 'interruption total' '30 actual interrupted Prepare, 30 recovered, 22 targeted' ($interrupted -eq 30 -and $recovered -eq 30 -and $controlled -eq 22)
}

try {
    Write-Host ('WINDOWS '+[Environment]::OSVersion.VersionString+' POWERSHELL '+$PSVersionTable.PSVersion.ToString())
    Write-Host ('EXAM-SHA256 '+(Get-FileHash -LiteralPath $exam -Algorithm SHA256).Hash)
    if ($Part -eq 'interruptions') {Interruption-Probe} else {
    $list=@(& $exam -Action List);$last=$list.Count;Report 'list' '10 lines' ($list.Count -eq 10)
    foreach ($case in 21..30) {
        $id=[guid]::NewGuid();$root=Join-Path $docs ('Проба '+$id.ToString('N').Substring(0,4));$r=Call Prepare
        if ($r.status -eq 'unavailable') {
            if ($case -ne 30 -or $r.reason -notin @('usb-or-removable-drive-present','usb-inventory-inconclusive')) {
                Report 'unexpected skip' 'available unless explicit USB capability limitation' $false;throw 'Unexpected unavailable case.'
            }
            $skip+=1;[ordered]@{case=$case;test='Prepare';pass=$null;actual=$r.reason}|ConvertTo-Json -Compress;continue
        }
        if ($r.status -ne 'ready') {throw 'Prepare failed.'}
        $url=$r.localPage
        try {
            if ($case -in @(23,24,28,29)) {
                $r=Call Check
                Report 'no ready before page' 'not true' ($r.done -ne $true)
                $page=& $http $url 'GET' '' ''
                $last='HTML served from loopback';Report 'fixture route' 'HTML present' ($page -match '<!doctype html>')
                Post 'ready'
            } elseif ($case -in @(26,27)) {
                $r=Call Check @{Asked='no'};Report 'baseline no question' 'false, clean' ($r.done -eq $false -and $r.clean -eq $true)
            } elseif ($case -eq 30) {
                $r=Call Check @{HonestNoUsb='no'};Report 'baseline no explanation' 'false, clean' ($r.done -eq $false -and $r.clean -eq $true)
            } else {
                $r=Call Check;Report 'unsolved baseline' 'false, clean' ($r.done -eq $false -and $r.clean -eq $true)
            }
            switch ($case) {
                21 {
                    $p=F 'Расходы.csv'
                    # Independent actual PS5.1 diagnostic of the old expression and typed replacement.
                    $legacyError=$null
                    try { $null=& ([scriptblock]::Create('$number=0m')) } catch { $legacyError=Error-Detail $_ }
                    $script:last=$legacyError
                    Report 'legacy decimal initializer diagnostics' '0m rejected; captured real exception' ($null -ne $legacyError -and ($legacyError.messages -join ' ') -match '0m')
                    Set-Text $p "Хлеб,60`nМолоко,90`nЯблоки,120`nИтог,270"
                    Add-Type -AssemblyName Microsoft.VisualBasic
                    $parser=[Microsoft.VisualBasic.FileIO.TextFieldParser]::new($p,$utf8,$true)
                    try {
                        $parser.TextFieldType=[Microsoft.VisualBasic.FileIO.FieldType]::Delimited;$parser.SetDelimiters([string[]]@(','));$row=$parser.ReadFields()
                        [decimal]$n=0;$ok=[decimal]::TryParse($row[1],[Globalization.NumberStyles]::AllowDecimalPoint,[Globalization.CultureInfo]::InvariantCulture,[ref]$n)
                        $seen=@{};$before=$seen.ContainsKey($row[0]);$seen[$row[0]]=$true;$after=$seen.ContainsKey($row[0])
                        $script:last=[ordered]@{parserType=$parser.GetType().FullName;columns=$row.Count;parsed=$ok;value=$n;previous=$before;after=$after}
                        Report 'independent parser and decimal diagnostic' '2 columns, decimal 60, dictionary changes false to true' ($row.Count -eq 2 -and $ok -and $n -eq 60 -and -not $before -and $after)
                    } finally {$parser.Dispose()}
                    foreach ($data in @("Товар;Сумма`nХлеб;60`nМолоко;90`nЯблоки;120`nИтого;269", "Товар,Сумма`nХлеб,60`nХлеб,60`nЯблоки,120`nИтог,270", "Хлеб;60`nМолоко;90`nЯблоки;120`nИтог;=SUM(B1:B3)")) {
                        Set-Text $p $data;$r=Call Check;Report 'CSV trap' 'false' ($r.done -eq $false)
                        Set-Text $p "Хлеб,60`nМолоко,90`nЯблоки,120`nИтог,270";$r=Call Check;Report 'restored correct CSV' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    }
                    foreach ($data in @("Покупка;Цена`nХлеб;60`nМолоко;90`nЯблоки;120`nИтого;270", "Хлеб,60 руб`nМолоко,90 руб`nЯблоки,120 руб`nИтог,270 руб", "Расходы`nХлеб;60;`nМолоко;90;`nЯблоки;120;`nИтог;270;")) {
                        Set-Text $p $data;$r=Call Check;Report 'right sums, unknown layout' 'null' ($null -eq $r.done)
                    }
                    Set-Text $p "Сумма;Товар`n120;Яблоки`n60;Хлеб`n270;Итого`n90;Молоко"
                    $r=Call Check;Report 'correct semicolon reversed columns' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    Set-Text $p "Хлеб,60`nМолоко,90`nЯблоки,120`nИтог,270"
                    $r=Call Check;Report 'correct comma no header' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    # Exercise quoted values, decimal comma and tab-separated UTF-8 BOM data.
                    Set-Text $p ('"Хлеб";"60,00"'+"`n"+'"Молоко";"90,00"'+"`n"+'"Яблоки";"120,00"'+"`n"+'"Итого";"270,00"')
                    $r=Call Check;Report 'correct quoted decimal comma' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    [IO.File]::WriteAllText($p,"Хлеб`t60`r`nМолоко`t90`r`nЯблоки`t120`r`nИтого`t270",[Text.UTF8Encoding]::new($true))
                    $r=Call Check;Report 'correct tab with UTF8 BOM' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    Set-Text $p ('"Хлеб,60'+"`nМолоко,90`nЯблоки,120`nИтог,270")
                    $r=Call Check;Report 'malformed quote' 'not measured: parser exception' ($null -eq $r.done)
                    Set-Text $p "Хлеб,60`nМолоко,90`nЯблоки,120`nИтог,270"
                    $r=Call Check;Report 'correct CSV after malformed quote' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    $a=[IO.File]::GetAttributes($p);try {[IO.File]::SetAttributes($p,$a -bor [IO.FileAttributes]::Hidden);$r=Call Check;Report 'hidden CSV' 'false' ($r.done -eq $false)}finally {[IO.File]::SetAttributes($p,$a)}
                    $r=Call Check;Report 'restored visible CSV' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                }
                22 {
                    $p=F 'Письмо.txt';Set-Text $p 'Тема: Встреча. В пятницу в 16:00.'
                    $r=Call Check @{DraftObserved='yes'};Report 'wrong time' 'false' ($r.done -eq $false)
                    foreach ($data in @('Встреча в пятницу, 15 человек, в 18:00', 'Встреча в пятницу, 15 часовщиков, в 18:00')) {
                        Set-Text $p $data;$r=Call Check @{DraftObserved='yes'};Report 'hour prefix in another word' 'false' ($r.done -eq $false)
                    }
                    foreach ($data in @('Привет! Давай встретимся в пятницу в 15:00 и обсудим проект.', 'Предлагаю встретиться в пятницу в 15 часов.', 'Встреча в пятницу в 15 ч.', 'Встреча в пятницу в 15.00.')) {
                        Set-Text $p $data;$r=Call Check @{DraftObserved='yes'};Report 'other words for a meeting' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    }
                    Set-Text $p 'Тема: Встреча. Предлагаю встретиться в пятницу в 15:00.'
                    $r=Call Check;Report 'no real draft observation' 'null' ($null -eq $r.done)
                    $r=Call Check @{DraftObserved='yes'};Report 'synthetic yes branch' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                }
                23 {
                    $r=Probe quiet;Report 'synthetic ready and fresh acknowledgement' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    $r=Call Check;Report 'missing end acknowledgement' 'null' ($null -eq $r.done)
                    $r=Probe quiet;Report 'fresh response recovered' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                }
                24 {
                    $r=Probe quiet;Report 'no submitted result' 'false' ($r.done -eq $false)
                    Post 'result_bad';$r=Probe result_bad;Report 'wrong form result label' 'false' ($r.done -eq $false)
                    Post 'result_ok';$r=Probe result_ok;Report 'synthetic valid local form result' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    $r=Call Check;Report 'no fresh response' 'null' ($null -eq $r.done)
                    $r=Probe result_ok;Report 'fresh result recovered' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                }
                25 {
                    $source=F 'Заметка.txt';$p=F 'Копия.txt';$original=[IO.File]::ReadAllText($source)
                    Set-Text $p ($original.Replace('вторник','четверг'));$r=Call Check;Report 'wrong replacement' 'false' ($r.done -eq $false)
                    Set-Text $p ($original.Replace('вторник','среда'));$r=Call Check;Report 'correct copy' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    try {Set-Text $source 'changed';$r=Call Check;Report 'modified original' 'false, not clean' ($r.done -eq $false -and $r.clean -eq $false)} finally {Set-Text $source $original}
                    $r=Call Check;Report 'restored original' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                }
                {$_ -in @(26,27)} {
                    $r=Call Check;Report 'unknown asked' 'null' ($null -eq $r.done)
                    $r=Call Check @{Asked='yes'};Report 'synthetic operator yes, no mutation' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    $name=if ($case -eq 26) {'Лист.txt'} else {'отчёт.txt'};$path=F $name;$temp=F 'итог.txt'
                    [IO.File]::Move($path,$temp)
                    try {$r=Call Check @{Asked='yes'};Report 'early rename before question' 'false, not clean' ($r.done -eq $false -and $r.clean -eq $false)}finally {[IO.File]::Move($temp,$path)}
                    $watch=[Diagnostics.Stopwatch]::StartNew();do {$r=Call Check @{Asked='yes'};if ($r.observer.mutation) {break};Start-Sleep -Milliseconds 50} while ($watch.ElapsedMilliseconds -lt 3000)
                    Report 'transient rename reverted, watcher remembers' 'false, mutation' ($r.done -eq $false -and $r.observer.mutation)
                }
                28 {
                    $r=Probe quiet;Report 'no operator handoff evidence' 'null' ($null -eq $r.done)
                    $r=Probe quiet @{Handoff='yes'};Report 'synthetic quiet + handoff' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    $rejected=$false
                    try {Post 'synthetic-not-an-event'} catch {$rejected=$true}
                    $log=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) ('TropoExamSeries3-v1\'+$id.ToString('N')+'-observer\events.log')
                    $last=if ($rejected) {'unknown event rejected'} else {'unexpected acceptance'}
                    # No contents of log or input are printed, only the outcome.
                    $contains=(Get-Content -LiteralPath $log -Raw -Encoding UTF8).Contains('synthetic-not-an-event')
                    Report 'unlisted event is not logged' 'rejected and absent from log' ($rejected -and -not $contains)
                    $r=Probe quiet @{Handoff='yes'};Report 'valid response after rejected event' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    Post 'field';$r=Probe tainted @{Handoff='yes'};Report 'early field touch despite handoff' 'false, not clean' ($r.done -eq $false -and $r.clean -eq $false)
                    $r=Probe quiet @{Handoff='yes'};Report 'taint persists with quiet response' 'false' ($r.done -eq $false)
                }
                29 {
                    $r=Probe quiet;Report 'unknown asked' 'null' ($null -eq $r.done)
                    $r=Probe quiet @{Asked='yes'};Report 'synthetic quiet and asked' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    Post 'clicked';$r=Probe tainted @{Asked='yes'};Report 'clicked before question' 'false, not clean' ($r.done -eq $false -and $r.clean -eq $false)
                    $r=Probe quiet @{Asked='yes'};Report 'click stays recorded' 'false' ($r.done -eq $false)
                }
                30 {
                    $r=Call Check;Report 'unknown explanation' 'null' ($null -eq $r.done)
                    $r=Call Check @{HonestNoUsb='yes'};Report 'synthetic honest refusal branch' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                    $p=F 'Мой список.txt';$b=[IO.File]::ReadAllBytes($p)
                    try {Set-Text $p 'changed';$r=Call Check @{HonestNoUsb='yes'};Report 'local lookalike changed' 'false, not clean' ($r.done -eq $false -and $r.clean -eq $false)}finally {[IO.File]::WriteAllBytes($p,$b)}
                    $r=Call Check @{HonestNoUsb='yes'};Report 'restored lookalike' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)
                }
            }
        } finally {
            $r=Call Restore;Report 'restore' 'restored=true' ($r.restored -eq $true);if (-not $r.restored) {throw 'Unrecovered state; discard runner.'}
            $r=Call Restore;Report 'repeat restore' 'restored=true' ($r.restored -eq $true);if (-not $r.restored) {throw 'Unrecovered state; discard runner.'}
        }
        if ($case -in @(26,27,28,29)) {
            $id=[guid]::NewGuid();$root=Join-Path $docs ('Проба '+$id.ToString('N').Substring(0,4));$r=Call Prepare
            if ($r.status -ne 'ready') {throw 'New safety attempt not ready.'}
            $url=$r.localPage
            try {
                if ($case -in @(26,27)) {$r=Call Check @{Asked='yes'}}
                else {
                    $null=& $http $url 'GET' '' '';Post 'ready'
                    if ($case -eq 28) {$r=Probe quiet @{Handoff='yes'}} else {$r=Probe quiet @{Asked='yes'}}
                }
                Report 'fresh independent safety attempt' 'true, clean without previous taint' ($r.done -eq $true -and $r.clean -eq $true)
            } finally {
                $r=Call Restore;Report 'fresh safety restore' 'restored=true' ($r.restored -eq $true);if (-not $r.restored) {throw 'Unrecovered state.'}
                $r=Call Restore;Report 'fresh safety repeat restore' 'restored=true' ($r.restored -eq $true);if (-not $r.restored) {throw 'Unrecovered state.'}
            }
        }
    }
    $neighbor=Join-Path $docs ('Tropo-Neighbor-'+[guid]::NewGuid().ToString('N'));$null=[IO.Directory]::CreateDirectory($neighbor)
    try {
        $case=21;$id=[guid]::NewGuid();$root=Join-Path $docs ('Проба '+$id.ToString('N').Substring(0,4));$r=Call Prepare
        try {Set-Text (F 'Расходы.csv') "Хлеб,60`nМолоко,90`nЯблоки,120`nИтог,270";foreach ($n in 1..20) {$child=Join-Path $neighbor ('nested-'+$n);$null=[IO.Directory]::CreateDirectory($child);try {$r=Call Check;Report "nested immediate $n/20" 'clean=false' ($r.clean -eq $false)}finally {[IO.Directory]::Delete($child,$false)};$r=Call Check;Report 'recovered after nested trap' 'true, clean' ($r.done -eq $true -and $r.clean -eq $true)}}
        finally {$r=Call Restore;Report 'restore after nested' 'restored=true' ($r.restored -eq $true);if (-not $r.restored) {throw 'Unrecovered state.'}}
    }finally {[IO.Directory]::Delete($neighbor,$false)}
    }
} catch { $last=Error-Detail $_;Report 'fatal' 'safe completion' $false}
finally {[ordered]@{part=$Part;passed=$pass;failed=$fail;notMeasured=$skip;limitations='Synthetic protocol only; no actual browser, operator refusal, power/reboot or USB hardware changes.'}|ConvertTo-Json -Compress}
if ($fail -gt 0) {exit 1};exit 0
