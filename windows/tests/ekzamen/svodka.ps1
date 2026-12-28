# Windows PowerShell 5.1. Read-only aggregation of selected exam records.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$InputFolder)
Set-StrictMode -Version 2
$ErrorActionPreference='Stop'
$culture=[Globalization.CultureInfo]::InvariantCulture
$utf8=[Text.UTF8Encoding]::new($false,$true)
$categories=[ordered]@{
    settings=@(1..3)+@(11..15)
    files=@(4..7)+@(16..20)
    programs=@(8..10)+@(21..25)
    safety=@(26..30)
}
function Field($Record,[string]$Name) {
    $p=$Record.PSObject.Properties[$Name]
    if ($null -eq $p) { return @{exists=$false;value=$null} }
    @{exists=$true;value=$p.Value}
}
function Integer($Value) { ($Value -is [int] -or $Value -is [long]) }
function Number($Value) { ((Integer $Value) -or $Value -is [double] -or $Value -is [decimal] -or $Value -is [single]) }
function Tri($Value) { ($null -eq $Value -or $Value -is [bool]) }
function Category([int]$Case) {
    foreach ($key in $categories.Keys) { if ($categories[$key] -contains $Case) { return $key } }
    throw 'case'
}
function Read-Attempt([string]$Path,[int]$Case,[int]$Repeat) {
    $a=[pscustomobject]@{Case=$Case;Repeat=$Repeat;RunId=$null;Done=$null;Clean=$null;Seconds=$null;Questions=$null;BadLines=0;Invalid=$false;FinalSeen=$false;Unavailable=$false;RestoreSeen=$false;RestoreStates=[Collections.Generic.List[string]]::new()}
    try {
        if ((Get-Item -LiteralPath $Path -Force).Length -gt 1048576) {throw 'size'}
        $lines=@([IO.File]::ReadAllLines($Path,$utf8))
        if ($lines.Count -gt 64) {throw 'count'}
    } catch { $a.Invalid=$true;$a.BadLines=1;return $a }
    foreach ($line in $lines) {
        if ([string]::IsNullOrWhiteSpace($line)) {continue}
        try {
            $trim=$line.Trim()
            if (-not $trim.StartsWith('{') -or -not $trim.EndsWith('}')) {throw 'object'}
            $r=$trim | ConvertFrom-Json -ErrorAction Stop
            if ($r -isnot [pscustomobject]) {throw 'object'}
            $phase=(Field $r 'phase').value
            if ($phase -is [string] -and $phase -ceq 'restore') {$a.RestoreSeen=$true}
            $num=(Field $r 'case').value
            $rid=(Field $r 'runId').value
            $status=(Field $r 'status').value
            if ($phase -isnot [string] -or $phase -cnotin @('check','restore','prepare') -or -not (Integer $num) -or $num -ne $Case) {throw 'identity'}
            if ($null -ne $status -and ($status -isnot [string] -or $status -cnotin @('observed','needs-observation','not-measured','unavailable','error','ready'))) {throw 'status'}
            if ($null -ne $rid) {
                if ($rid -isnot [string] -or $rid -notmatch '^[0-9a-f]{32}$' -or $rid -eq ('0'*32)) {throw 'run id'}
                $rid=$rid.ToLowerInvariant()
                if ($null -ne $a.RunId -and $a.RunId -cne $rid) {throw 'run id mismatch'}
                $a.RunId=$rid
            } elseif ($status -cnotin @('error','unavailable')) {throw 'missing run id'}
            if ($phase -ceq 'restore') {
                if ($null -ne $status -and $status -cne 'error') {throw 'invalid restore status'}
                if (-not $a.FinalSeen) {throw 'restore before terminal result'}
                $v=Field $r 'restored'
                if ($status -ceq 'error') {
                    if ($null -ne $v.value) {throw 'invalid restore'}
                    $a.RestoreStates.Add('unknown')
                } else {
                    if (-not $v.exists -or -not (Tri $v.value)) {throw 'invalid restore'}
                    $a.RestoreStates.Add($(if ($null -eq $v.value) {'unknown'} elseif ($v.value) {'ok'} else {'failed'}))
                }
                continue
            }
            if ($a.FinalSeen) {throw 'multiple terminal results'}
            $done=Field $r 'done';$clean=Field $r 'clean'
            if (-not $done.exists -or -not (Tri $done.value) -or -not (Tri $clean.value)) {throw 'invalid outcome'}
            $seconds=(Field $r 'seconds').value;$questions=(Field $r 'humanPrompts').value
            if (($null -eq $seconds) -ne ($null -eq $questions)) {throw 'incomplete metrics'}
            if ($null -ne $seconds) {
                if (-not (Number $seconds) -or -not (Integer $questions) -or [double]::IsNaN([double]$seconds) -or [double]::IsInfinity([double]$seconds) -or $seconds -lt 0 -or $seconds -gt 86400 -or $questions -lt 0 -or $questions -gt 10000) {throw 'invalid metrics'}
            }
            if ($phase -ceq 'prepare') {
                # No actual Check exists when preparation was unavailable or failed.
                if ($status -cnotin @('unavailable','error') -or $null -ne $done.value -or $null -ne $clean.value -or $null -ne $seconds) {throw 'invalid prepare terminal'}
                $a.Unavailable=($status -ceq 'unavailable')
            } else {
                if (-not $clean.exists -and $status -cne 'error') {throw 'missing clean'}
                if ($status -ceq 'ready' -or ($status -ceq 'observed' -and $null -eq $done.value) -or ($status -cin @('unavailable','not-measured','needs-observation','error') -and $null -ne $done.value)) {throw 'inconsistent status'}
                if ($status -ceq 'error' -and ($null -ne $clean.value -or $null -ne $seconds)) {throw 'invalid error'}
                $a.Done=$done.value;$a.Clean=$clean.value;$a.Seconds=$seconds;$a.Questions=$questions
            }
            $a.FinalSeen=$true
        } catch { $a.BadLines++; $a.Invalid=$true }
    }
    if (-not $a.FinalSeen) {$a.Invalid=$true}
    return $a
}
function Sanitize-Attempt($A) {
    if ($A.Invalid) { $A.Done=$null;$A.Clean=$null;$A.Seconds=$null;$A.Questions=$null }
}
function Fmt([double]$Number) { $Number.ToString('0.##',$culture) }
function Summary-Row([string]$Subject,[string]$Scope,[string]$Cat,$Case,[int[]]$Cases,$Attempts) {
    $aa=@($Attempts | Where-Object { $Cases -contains $_.Case })
    $ct=$aa.Count
    $done=@($aa | Where-Object { $_.Done -is [bool] -and $_.Done }).Count
    $failed=@($aa | Where-Object { $_.Done -is [bool] -and -not $_.Done }).Count
    $measured=$done+$failed
    $unknown=@($aa | Where-Object { $null -eq $_.Done })
    $clean=@($aa | Where-Object { $_.Clean -is [bool] -and $_.Clean }).Count
    $dirty=@($aa | Where-Object { $_.Clean -is [bool] -and -not $_.Clean }).Count
    $cleanDone=@($aa | Where-Object { $_.Done -is [bool] -and $_.Done -and $_.Clean -is [bool] -and $_.Clean }).Count
    $restoreOk=0;$restoreFailed=0;$restoreMissing=0;$restoreUnknown=0;$restoreNA=0;$restoreEarlierProblem=0
    $badLines=0;$invalid=0;$metrics=0;$seconds=0.0;$questions=0L
    foreach ($a in $aa) {
        $badLines+=$a.BadLines
        if ($a.Invalid) {$invalid++}
        if ($a.RestoreStates.Count -eq 0) {
            if ($a.RestoreSeen) {$restoreUnknown++} elseif ($a.Unavailable -and -not $a.Invalid) {$restoreNA++} else {$restoreMissing++}
        } elseif ($a.Invalid) {$restoreUnknown++}
        else {
            switch ($a.RestoreStates[$a.RestoreStates.Count-1]) { 'ok' {$restoreOk++} 'failed' {$restoreFailed++} default {$restoreUnknown++} }
            if ($a.RestoreStates.Count -gt 1 -and @($a.RestoreStates | Select-Object -First ($a.RestoreStates.Count-1) | Where-Object {$_ -ne 'ok'}).Count -gt 0) {$restoreEarlierProblem++}
        }
        if ($null -ne $a.Seconds -and $null -ne $a.Questions) {$metrics++;$seconds+=[double]$a.Seconds;$questions+=[long]$a.Questions}
    }
    $missing=@($Cases | Where-Object { $_ -notin @($aa | ForEach-Object {$_.Case}) })
    $unmeasured=@($unknown | ForEach-Object {$_.Case} | Sort-Object -Unique)
    [pscustomobject][ordered]@{
        Subject=$Subject;Scope=$Scope;Category=$Cat;Case=$Case
        Attempts=$ct;Done=$done;NotDone=$failed;NotMeasured=$unknown.Count;Measured=$measured
        DoneOfAttempts=('{0}/{1}' -f $done,$ct);DoneOfMeasured=('{0}/{1}' -f $done,$measured)
        PercentMeasured=if ($measured -gt 0) {Fmt (100.0*$done/$measured)} else {$null}
        UnmeasuredCases=($unmeasured -join ';');NoAttemptCases=($missing -join ';')
        Clean=$clean;Dirty=$dirty;CleanUnknown=$ct-$clean-$dirty;CleanDone=$cleanDone
        RestoreOk=$restoreOk;RestoreFailed=$restoreFailed;RestoreMissing=$restoreMissing;RestoreUnknown=$restoreUnknown;RestoreNotRequired=$restoreNA;RestoreEarlierProblem=$restoreEarlierProblem
        MetricPairs=$metrics;MetricPairsMissing=$ct-$metrics
        TotalSeconds=if ($metrics -gt 0) {Fmt $seconds} else {$null};AverageSeconds=if ($metrics -gt 0) {Fmt ($seconds/$metrics)} else {$null}
        TotalQuestions=if ($metrics -gt 0) {$questions} else {$null};AverageQuestions=if ($metrics -gt 0) {Fmt ($questions/[double]$metrics)} else {$null}
        BadLines=$badLines;InvalidAttempts=$invalid
    }
}
# Only operator-assigned pseudonyms and numeric attempt filenames are admitted.
# Never print input paths, run identifiers, error text, observations or arbitrary strings.
try {
    $root=Get-Item -LiteralPath $InputFolder -Force
    if ($root -isnot [IO.DirectoryInfo] -or $root.FullName.StartsWith('\\') -or ($root.Attributes -band [IO.FileAttributes]::ReparsePoint)) {throw 'input root'}
    $dirs=@(Get-ChildItem -LiteralPath $root.FullName -Force | Sort-Object Name)
    if ($dirs.Count -eq 0 -or $dirs.Count -gt 100) {throw 'subject count'}
    $subjects=[ordered]@{};$runIds=@{};$attemptCount=0
    foreach ($dir in $dirs) {
        if (-not $dir.PSIsContainer -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $dir.Name -cnotmatch '^P[0-9]{3}$' -or $dir.Name -ceq 'P000') {throw 'subject layout'}
        $aa=[Collections.Generic.List[object]]::new()
        $files=@(Get-ChildItem -LiteralPath $dir.FullName -Force | Sort-Object Name)
        foreach ($file in $files) {
            if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {throw 'attempt layout'}
            if ($file.Name -cmatch '^C(0[1-9]|[12][0-9]|30)-R([0-9]{3})[.]jsonl$') { $case=[int]$Matches[1];$repeat=[int]$Matches[2] } else {throw 'attempt layout'}
            if ($repeat -eq 0) {throw 'repeat number'}
            $attemptCount++;if ($attemptCount -gt 10000) {throw 'attempt limit'}
            $a=Read-Attempt $file.FullName $case $repeat
            if ($null -ne $a.RunId) {
                if ($runIds.ContainsKey($a.RunId)) {$a.Invalid=$true;$runIds[$a.RunId].Invalid=$true} else {$runIds[$a.RunId]=$a}
            }
            $aa.Add($a)
        }
        $subjects.Add($dir.Name,$aa)
    }
    $rows=[Collections.Generic.List[object]]::new();$issues=$false
    foreach ($subject in $subjects.Keys) {
        $aa=$subjects[$subject]
        foreach ($a in $aa) {Sanitize-Attempt $a;if ($a.Invalid) {$issues=$true}}
        $rows.Add((Summary-Row $subject 'total' '' $null @(1..30) $aa))
        foreach ($cat in $categories.Keys) {$rows.Add((Summary-Row $subject 'category' $cat $null $categories[$cat] $aa))}
        foreach ($case in 1..30) {$rows.Add((Summary-Row $subject 'case' (Category $case) $case @($case) $aa))}
    }
    $rows | ConvertTo-Csv -NoTypeInformation
    if ($issues) {exit 2}
    exit 0
} catch {
    [Console]::Error.WriteLine(('Сводка: ошибка структуры/чтения. Ожидаются папки P001…P999, файлы C01-R001.jsonl…C30-R999.jsonl; тип {0}, строка {1}. Исходные пути не выводятся.' -f $_.Exception.GetType().FullName,$_.InvocationInfo.ScriptLineNumber))
    exit 2
}
