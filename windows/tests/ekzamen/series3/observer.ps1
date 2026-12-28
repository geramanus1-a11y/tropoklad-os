[CmdletBinding()]
param([guid]$RunId,[ValidateSet(23,24,26,27,28,29)][int]$Case,[switch]$TestMachine)
Set-StrictMode -Version 2
$ErrorActionPreference='Stop'
if (-not $TestMachine -or $RunId -eq [guid]::Empty -or $PSVersionTable.PSEdition -ne 'Desktop' -or [Environment]::OSVersion.Platform -ne 'Win32NT') {throw 'Disposable Windows test VM only.'}
$id=$RunId.ToString('N');$profile=[IO.Path]::GetFullPath([Environment]::GetFolderPath('UserProfile')).TrimEnd('\')
$local=[Environment]::GetFolderPath('LocalApplicationData');$docs=[Environment]::GetFolderPath('MyDocuments')
function Plain([string]$Path) {
    $p=[IO.Path]::GetFullPath($Path)
    if (-not $p.StartsWith($profile+'\',[StringComparison]::OrdinalIgnoreCase)) {throw 'Local test profile required.'}
    $at=$p
    while ($at) {if (Test-Path -LiteralPath $at) {if ((Get-Item -LiteralPath $at -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Reparse path.'}};$at=[IO.Path]::GetDirectoryName($at)}
    $p
}
$dir=Plain (Join-Path $local ('TropoExamSeries3-v1\'+$id+'-observer'))
$root=Plain (Join-Path $docs ('Проба '+$id.Substring(0,4)))
# No observer or file writes before the parent commits the PID and publishes go.
$go=Plain (Join-Path $dir 'go');$stop=Plain (Join-Path $dir 'stop');$wait=[Diagnostics.Stopwatch]::StartNew()
while ($wait.ElapsedMilliseconds -lt 8000) {
    if (-not [IO.Directory]::Exists($dir) -or [IO.File]::Exists($stop)) {return}
    if ([IO.File]::Exists($go)) {break}
    Start-Sleep -Milliseconds 100
}
if (-not [IO.File]::Exists($go) -or [IO.File]::ReadAllText($go) -cne $id -or [IO.File]::Exists($stop)) {return}
$owner=Plain (Join-Path $dir 'owner');$rootMarker=Plain (Join-Path $root '.tropo-exam-marker')
if (-not [IO.File]::Exists($owner) -or -not [IO.File]::Exists($rootMarker) -or [IO.File]::ReadAllText($owner) -cne $id -or [IO.File]::ReadAllText($rootMarker) -cne $id) {throw 'Own fixture required.'}
if (Test-Path -LiteralPath (Join-Path $dir 'stop')) {return}
$token=[IO.File]::ReadAllText((Plain (Join-Path $dir 'token')))
Add-Type -Path (Join-Path $PSScriptRoot 'Observer.cs')
if (-not [IO.File]::Exists($stop)) {[ExamSeries3.Observer]::Run($dir,$root,$Case,$token)}
