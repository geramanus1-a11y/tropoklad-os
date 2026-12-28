# Synthetic data only, no exam execution, only a new GitHub-hosted Windows image.
[CmdletBinding()]
param([switch]$TestMachine)
Set-StrictMode -Version 2
$ErrorActionPreference='Stop'
if (-not $TestMachine -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {throw 'Use only a new GitHub-hosted Windows runner.'}
$script:passed=0;$script:failed=0
$scriptPath=Join-Path $PSScriptRoot 'svodka.ps1'
$root=Join-Path ([IO.Path]::GetTempPath()) ('Tropo-Svodka-'+[guid]::NewGuid().ToString('N'))
$dirs=[Collections.Generic.List[string]]::new();$files=[Collections.Generic.List[string]]::new()
$utf8=[Text.UTF8Encoding]::new($false)
$privateMark='PRIVATE_PERSON_NOT_FOR_REPORT'
function New-Dir([string]$Path) { if (Test-Path -LiteralPath $Path) {throw 'fixture collision'}; $null=[IO.Directory]::CreateDirectory($Path);$dirs.Add($Path) }
function Put([string]$Path,$Records) {
    if (Test-Path -LiteralPath $Path) {throw 'fixture collision'}
    $text=@($Records | ForEach-Object { if ($_ -is [string]) {$_} else {$_ | ConvertTo-Json -Compress -Depth 10} })
    $files.Add($Path);[IO.File]::WriteAllLines($Path,[string[]]$text,$utf8)
}
function Id { [guid]::NewGuid().ToString('N') }
function Check-Record([int]$Case,[string]$Id,$Done,$Clean,$Seconds=$null,$Questions=$null) {
    [ordered]@{phase='check';case=$Case;runId=$Id;done=$Done;clean=$Clean;seconds=$Seconds;humanPrompts=$Questions;sincePrepare=999;name=$privateMark;observer=@{url='http://127.0.0.1:12345/private'};extra=@('C:\Users\PRIVATE_PERSON_NOT_FOR_REPORT\note.txt')}
}
function Restore-Record([int]$Case,[string]$Id,$Restore) { [ordered]@{phase='restore';case=$Case;runId=$Id;restored=$Restore;errors=@($privateMark)} }
function Assert-Result([string]$Name,[bool]$Pass,$Actual) {
    if ($Pass) {$script:passed++} else {$script:failed++}
    [ordered]@{test=$Name;pass=$Pass;actual=$Actual} | ConvertTo-Json -Depth 8 -Compress
}
function Invoke-Summary([string]$Folder) {
    # Child PowerShell preserves exit code. No command construction from log text.
    $old=$ErrorActionPreference
    try { $ErrorActionPreference='Continue';$output=@(& powershell.exe -NoProfile -NonInteractive -File $scriptPath -InputFolder $Folder 2>&1);$code=$LASTEXITCODE }
    finally {$ErrorActionPreference=$old}
    [pscustomobject]@{code=$code;raw=($output -join "`n");lines=@($output | ForEach-Object {[string]$_})}
}
function Row($Table,[string]$Subject,[string]$Scope,[string]$Key='') {
    $rows=@($Table | Where-Object { $_.Subject -ceq $Subject -and $_.Scope -ceq $Scope -and ($Scope -ceq 'total' -or ($Scope -ceq 'case' -and $_.Case -ceq $Key) -or ($Scope -ceq 'category' -and $_.Category -ceq $Key)) })
    if ($rows.Count -ne 1) {throw 'Missing/duplicate summary row'}
    $rows[0]
}
function Equal-Fields($Row,$Expected) {
    foreach ($key in $Expected.Keys) { if ([string]$Row.$key -cne [string]$Expected[$key]) { return $false } }
    return $true
}
try {
    New-Dir $root
    $mix=Join-Path $root 'mixed';New-Dir $mix
    $p1=Join-Path $mix 'P001';$p2=Join-Path $mix 'P002';New-Dir $p1;New-Dir $p2
    $id=Id;Put (Join-Path $p1 'C01-R001.jsonl') @((Check-Record 1 $id $true $true 6 1),(Restore-Record 1 $id $true))
    $id=Id;Put (Join-Path $p1 'C01-R002.jsonl') @((Check-Record 1 $id $true $false 10 2),(Restore-Record 1 $id $false),(Restore-Record 1 $id $true),(Restore-Record 1 $id $true))
    $id=Id;Put (Join-Path $p1 'C01-R003.jsonl') @((Check-Record 1 $id $false $true 4 0))
    $id=Id;$c=Check-Record 8 $id $null $true;$c['status']='not-measured';Put (Join-Path $p1 'C08-R001.jsonl') @($c,(Restore-Record 8 $id $true))
    Put (Join-Path $p1 'C12-R001.jsonl') @([ordered]@{phase='prepare';case=12;status='unavailable';done=$null;clean=$null;reason=$privateMark})
    $id=Id;Put (Join-Path $p1 'C22-R001.jsonl') @((Check-Record 22 $id $true $true 100 50),('{'+$privateMark),(Restore-Record 22 $id $true))
    $id=Id;$c=Check-Record 26 $id $true $true 0 0;$c['status']='observed';Put (Join-Path $p1 'C26-R001.jsonl') @($c,(Restore-Record 26 $id $false))
    Put (Join-Path $p1 'C30-R001.jsonl') @([ordered]@{phase='check';case=30;status='error';done=$null;clean=$null},[ordered]@{phase='restore';case=30;status='error';done=$null;clean=$null})
    $id=Id;Put (Join-Path $p2 'C01-R001.jsonl') @((Check-Record 1 $id $true $true 12 0),(Restore-Record 1 $id $true))
    $id=Id;Put (Join-Path $p2 'C16-R001.jsonl') @((Check-Record 16 $id $false $false),(Restore-Record 16 $id $true))
    $id=Id;Put (Join-Path $p2 'C21-R001.jsonl') @((Check-Record 21 $id $true $true),(Check-Record 21 $id $true $true),(Restore-Record 21 $id $true))
    $id=Id;Put (Join-Path $p2 'C29-R001.jsonl') @((Check-Record 29 $id 'true' $true),(Restore-Record 29 $id $true))
    $id=Id;Put (Join-Path $p2 'C28-R001.jsonl') @((Check-Record 28 $id $true $true),(Restore-Record 28 $id $true))
    Put (Join-Path $p2 'C28-R002.jsonl') @((Check-Record 28 $id $true $true),(Restore-Record 28 $id $true))
    $r=Invoke-Summary $mix
    Assert-Result 'data errors have exit 2 with CSV' ($r.code -eq 2 -and $r.raw.StartsWith('"Subject"')) $r.code
    $t=@($r.lines | ConvertFrom-Csv)
    Assert-Result 'two independent subjects; total, four categories and 30 cases each' ($t.Count -eq 70) $t.Count
    $a=Row $t P001 total
    $expected=@{Attempts=8;Done=3;NotDone=1;NotMeasured=4;Measured=4;DoneOfAttempts='3/8';DoneOfMeasured='3/4';PercentMeasured='75';UnmeasuredCases='8;12;22;30';Clean=4;Dirty=1;CleanUnknown=3;CleanDone=2;RestoreOk=3;RestoreFailed=1;RestoreMissing=1;RestoreUnknown=2;RestoreNotRequired=1;RestoreEarlierProblem=1;MetricPairs=4;MetricPairsMissing=4;TotalSeconds='20';AverageSeconds='5';TotalQuestions=3;AverageQuestions='0.75';BadLines=1;InvalidAttempts=1}
    Assert-Result 'total counts only real tri-state results, paired metrics and restores' (Equal-Fields $a $expected) $a
    $a=Row $t P001 case '1'
    Assert-Result 'three distinct attempts of one case: 2 of 3, not last' (Equal-Fields $a @{Attempts=3;Done=2;NotDone=1;NotMeasured=0;DoneOfAttempts='2/3';DoneOfMeasured='2/3';PercentMeasured='66.67';Clean=2;Dirty=1;CleanDone=1;RestoreOk=2;RestoreMissing=1;RestoreEarlierProblem=1;MetricPairs=3;TotalSeconds='20';TotalQuestions=3}) $a
    $a=Row $t P001 category 'settings'
    Assert-Result 'category settings includes cases 1 and 12; unavailable not denominator' (Equal-Fields $a @{Attempts=4;Done=2;NotDone=1;NotMeasured=1;DoneOfMeasured='2/3';UnmeasuredCases='12';NoAttemptCases='2;3;11;13;14;15'}) $a
    $a=Row $t P001 category 'programs'
    Assert-Result 'all unmeasured denominator blank, case numbers explicit' (Equal-Fields $a @{Attempts=2;NotMeasured=2;Measured=0;DoneOfMeasured='0/0';PercentMeasured='';UnmeasuredCases='8;22';MetricPairs=0;TotalSeconds='';RestoreOk=1;RestoreUnknown=1}) $a
    $a=Row $t P001 case '26'
    Assert-Result 'real zero seconds/questions retained; failed restore independent' (Equal-Fields $a @{Done=1;RestoreFailed=1;MetricPairs=1;TotalSeconds='0';TotalQuestions=0}) $a
    $a=Row $t P001 case '30'
    Assert-Result 'series3 error records without runId remain unmeasured' (Equal-Fields $a @{Attempts=1;NotMeasured=1;InvalidAttempts=0;RestoreUnknown=1}) $a
    $a=Row $t P001 case '5'
    Assert-Result 'no attempt distinct from unknown attempt' (Equal-Fields $a @{Attempts=0;NotMeasured=0;NoAttemptCases='5';PercentMeasured=''}) $a
    $a=Row $t P002 total
    Assert-Result 'subject isolated; multiple Check, wrong bool type, duplicate RunId rejected' (Equal-Fields $a @{Attempts=6;Done=1;NotDone=1;NotMeasured=4;Measured=2;PercentMeasured='50';InvalidAttempts=4;UnmeasuredCases='21;28;29';TotalSeconds='12';TotalQuestions=0}) $a
    $a=Row $t P002 case '28'
    Assert-Result 'same run cannot count twice' (Equal-Fields $a @{Attempts=2;Done=0;NotMeasured=2;InvalidAttempts=2}) $a
    Assert-Result 'CSV omits paths, identity, raw error/observer and run identifiers' (-not $r.raw.Contains($privateMark) -and -not $r.raw.Contains('127.0.0.1') -and -not $r.raw.Contains($id) -and -not $r.raw.Contains($root)) 'checked'
    $valid=Join-Path $root 'valid';New-Dir $valid;$p=Join-Path $valid 'P003';New-Dir $p
    $id=Id;Put (Join-Path $p 'C17-R001.jsonl') @((Check-Record 17 $id $true $true),(Restore-Record 17 $id $true))
    $r=Invoke-Summary $valid;$t=@($r.lines | ConvertFrom-Csv);$a=Row $t P003 total
    Assert-Result 'valid set exit 0; metrics absent not zero' ($r.code -eq 0 -and $t.Count -eq 35 -and (Equal-Fields $a @{Done=1;InvalidAttempts=0;MetricPairs=0;TotalSeconds='';TotalQuestions=''})) $a
    $dups=Join-Path $root 'duplicate-subjects';New-Dir $dups;$p4=Join-Path $dups 'P004';$p5=Join-Path $dups 'P005';New-Dir $p4;New-Dir $p5
    $id=Id;Put (Join-Path $p4 'C11-R001.jsonl') @((Check-Record 11 $id $true $true),(Restore-Record 11 $id $true))
    Put (Join-Path $p5 'C11-R001.jsonl') @((Check-Record 11 $id $true $true),(Restore-Record 11 $id $true))
    $id=Id;Put (Join-Path $p5 'C03-R001.jsonl') @((Check-Record 3 $id $true $true '10' 1),(Restore-Record 3 $id $true))
    $r=Invoke-Summary $dups;$t=@($r.lines | ConvertFrom-Csv)
    $a=Row $t P004 total;$b=Row $t P005 total
    Assert-Result 'duplicate RunId across subjects and string metrics cannot increase scores' ($r.code -eq 2 -and (Equal-Fields $a @{Attempts=1;Done=0;NotMeasured=1;InvalidAttempts=1}) -and (Equal-Fields $b @{Attempts=2;Done=0;NotMeasured=2;InvalidAttempts=2;MetricPairs=0})) @($a,$b)
    $bad=Join-Path $root 'bad-layout';New-Dir $bad;New-Dir (Join-Path $bad $privateMark)
    $r=Invoke-Summary $bad
    Assert-Result 'bad layout fails without printing name or path' ($r.code -eq 2 -and -not $r.raw.Contains($privateMark) -and -not $r.raw.Contains($bad)) $r.code
} finally {
    foreach ($file in $files) { [IO.File]::Delete($file) }
    for ($i=$dirs.Count-1;$i -ge 0;$i--) { [IO.Directory]::Delete($dirs[$i],$false) }
}
[ordered]@{part='svodka';passed=$script:passed;failed=$script:failed}|ConvertTo-Json -Compress
if ($script:failed -gt 0) {exit 1}
exit 0
