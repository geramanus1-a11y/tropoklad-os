# No live desktop or exam execution. Own child process only on fresh hosted Windows.
param([switch]$TestMachine)
Set-StrictMode -Version 2
$ErrorActionPreference='Stop'
if (-not $TestMachine -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {throw 'Hosted synthetic test only.'}
$leader=Join-Path $PSScriptRoot 'vedushchij.ps1'
$root=Join-Path ([IO.Path]::GetTempPath()) ('Tropo-Leader-'+[guid]::NewGuid().ToString('N'))
$utf8=[Text.UTF8Encoding]::new($false)
$dirs=[Collections.Generic.List[string]]::new();$script:passed=0;$script:failed=0;$child=$null
function Dir([string]$Path) {if (Test-Path -LiteralPath $Path) {throw 'Synthetic root collision.'};$null=[IO.Directory]::CreateDirectory($Path);$dirs.Add($Path)}
function Answers([string]$Name,[string[]]$Lines) {$p=Join-Path $root $Name;[IO.File]::WriteAllLines($p,$Lines,$utf8);$p}
function Report([string]$Test,[bool]$Pass,$Actual) {if($Pass){$script:passed++}else{$script:failed++};[ordered]@{test=$Test;pass=$Pass;actual=$Actual}|ConvertTo-Json -Compress -Depth 8}
function Invoke-Leader([hashtable]$P) {
    try {$out=@(& $leader @P);[pscustomobject]@{ok=$true;summary=if($out.Count -eq 1){$out[0]|ConvertFrom-Json}else{$null}}}
    catch {[pscustomobject]@{ok=$false;summary=$null;error=$_.Exception.GetType().FullName;line=$_.InvocationInfo.ScriptLineNumber}}
}
function Read-Records([string]$Path) {@(Get-Content -LiteralPath $Path -Encoding UTF8 | ForEach-Object {$_|ConvertFrom-Json})}
try {
    Dir $root;$records=Join-Path $root 'records';$state=Join-Path $root 'state';Dir $records;Dir $state
    # Round 1, case 1 finished; case 4 interrupted during timer, not a result.
    $before=Answers 'before.txt' @('ready','ready','q','q','g','=','ready','yes','ready','ready','interrupt')
    $p=@{RecordsFolder=$records;StateFolder=$state;Subject='P001';Cases=@(1,4,12,24);Repeats=1;Language='ru';TestMachine=$true;ProbeAnswers=$before}
    $r=Invoke-Leader $p
    $subject=Join-Path $records 'P001';$dirs.Add($subject)
    $first=Join-Path $subject 'C01-R001.jsonl';$next=Join-Path $subject 'C04-R001.jsonl'
    $hasFirst=Test-Path -LiteralPath $first;$hasNext=Test-Path -LiteralPath $next
    Report 'graceful interruption: finished result preserved, unfinished absent' (-not $r.ok -and $hasFirst -and -not $hasNext) $r
    if (-not $hasFirst) {throw 'First result not published.'}
    $hash=(Get-FileHash -LiteralPath $first).Hash;$firstRows=@(Read-Records $first)
    Report 'timer counted two questions, one final Check followed by two Restores' ($firstRows.Count -eq 3 -and $firstRows[0].phase -ceq 'check' -and $firstRows[0].humanPrompts -eq 2 -and $firstRows[0].seconds -ge 0 -and $firstRows[1].restored -and $firstRows[2].restored) @{count=$firstRows.Count;questions=$firstRows[0].humanPrompts}
    $aborts=@(Get-ChildItem -LiteralPath $state -Filter 'run-*-aborted.json' -File)
    $markers=@(Get-ChildItem -LiteralPath $state -Filter 'stub-*.txt' -File)
    Report 'finally restored interrupted attempt and marked aborted' ($aborts.Count -eq 1 -and $markers.Count -eq 0) @{aborted=$aborts.Count;remaining=$markers.Count}
    # Resume skips round marker and first result. Case 4 unknown questions;
    # case 12 unavailable; case 24 ready handshake then scored Check.
    $after=Answers 'after.txt' @('ready','g','','ready','ready','no','ready','q','s','=','ready','ready')
    $p.ProbeAnswers=$after;$r=Invoke-Leader $p
    Report 'resume completes selected four cases and invokes summary' ($r.ok -and $null -ne $r.summary -and $r.summary.attempts -eq 4 -and $r.summary.done -eq 2 -and $r.summary.measured -eq 3 -and $r.summary.notMeasured -eq 1 -and $r.summary.aborted -eq 1) $r
    Report 'completed result never rewritten' ((Get-FileHash -LiteralPath $first).Hash -ceq $hash) 'hash'
    $rows=@(Read-Records $next);Report 'unknown questions leave both Check metrics null' ($null -eq $rows[0].seconds -and $null -eq $rows[0].humanPrompts -and $rows[0].done -eq $false) 'tri-state'
    $rows=@(Read-Records (Join-Path $subject 'C12-R001.jsonl'));Report 'unavailable Prepare preserved, no fake Check or Restore' ($rows.Count -eq 1 -and $rows[0].phase -ceq 'prepare' -and $rows[0].status -ceq 'unavailable' -and $null -eq $rows[0].done) $rows.Count
    $timings=@(Get-ChildItem -LiteralPath $state -Filter 'run-*-timing.json' -File | ForEach-Object {Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8|ConvertFrom-Json})
    Report 'stopwatch persisted even when question count unknown' (@($timings | Where-Object {$null -eq $_.questions -and $_.seconds -ge 0}).Count -eq 1) $timings.Count
    $p.Language='en';$r=Invoke-Leader $p
    Report 'changed plan refused without rewriting completed result' (-not $r.ok -and (Get-FileHash -LiteralPath $first).Hash -ceq $hash) $r
    # Hard kill the exact child after its durable final Check but before Restore.
    $r2=Join-Path $root 'records-hard';$s2=Join-Path $root 'state-hard';Dir $r2;Dir $s2
    $a=Answers 'hard.txt' @('ready','ready','g','=','ready')
    $stdout=Join-Path $root 'hard-out.txt';$stderr=Join-Path $root 'hard-err.txt'
    $childArgs=@('-NoProfile','-NonInteractive','-File',('"'+$leader+'"'),'-RecordsFolder',('"'+$r2+'"'),'-StateFolder',('"'+$s2+'"'),'-Subject','P002','-Cases','4','-Repeats','1','-TestMachine','-ProbeAnswers',('"'+$a+'"'),'-ProbePause','after-check')
    $child=Start-Process powershell.exe -ArgumentList $childArgs -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $wait=[Diagnostics.Stopwatch]::StartNew();$gate=@()
    while ($wait.Elapsed.TotalSeconds -lt 20) {
        $child.Refresh();if($child.HasExited){break}
        $gate=@(Get-ChildItem -LiteralPath $s2 -Filter 'run-*-pause-ready.json' -File)
        if($gate.Count -eq 1){break};Start-Sleep -Milliseconds 100
    }
    if ($gate.Count -ne 1 -or $child.HasExited) {throw 'Did not reach controlled synthetic interruption.'}
    $id=(Get-Content -LiteralPath $gate[0].FullName -Raw -Encoding UTF8|ConvertFrom-Json).runId
    $child.Kill();$child.WaitForExit();$child=$null
    $subject2=Join-Path $r2 'P002';$dirs.Add($subject2);$file=Join-Path $subject2 'C04-R001.jsonl'
    Report 'hard stop leaves pending journal and no completed output' ((Test-Path -LiteralPath (Join-Path $s2 ('run-'+$id+'-check.json'))) -and -not (Test-Path -LiteralPath $file) -and (Test-Path -LiteralPath (Join-Path $s2 ('stub-'+$id+'.txt')))) 'pending'
    $a=Answers 'resume-hard.txt' @('ready')
    $p2=@{RecordsFolder=$r2;StateFolder=$s2;Subject='P002';Cases=@(4);Repeats=1;TestMachine=$true;ProbeAnswers=$a}
    $r=Invoke-Leader $p2;$rows=@(Read-Records $file);$intents=@(Get-ChildItem -LiteralPath $s2 -Filter 'run-*-intent.json' -File)
    Report 'hard resume restores same RunId, publishes previous Check once' ($r.ok -and $intents.Count -eq 1 -and $rows.Count -eq 3 -and $rows[0].runId -ceq $id -and $rows[1].restored -and $rows[2].restored -and -not (Test-Path -LiteralPath (Join-Path $s2 ('stub-'+$id+'.txt')))) $r
} finally {
    if ($null -ne $child) {$child.Refresh();if(-not $child.HasExited){$child.Kill();$child.WaitForExit()}}
    # Only the unique synthetic root and known child directories; no recursion through unknown directories or links.
    for($i=$dirs.Count-1;$i -ge 0;$i--) {
        $d=$dirs[$i]
        if(-not (Test-Path -LiteralPath $d)){continue}
        foreach($f in @(Get-ChildItem -LiteralPath $d -Force)) {
            if($f.PSIsContainer -or ($f.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected synthetic directory or link; leave fixtures.'}
            [IO.File]::Delete($f.FullName)
        }
        [IO.Directory]::Delete($d,$false)
    }
}
[ordered]@{part='vedushchij';passed=$script:passed;failed=$script:failed}|ConvertTo-Json -Compress
if($script:failed -gt 0){exit 1};exit 0
