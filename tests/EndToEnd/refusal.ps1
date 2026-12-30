# The checks here drive the real app. On a computer someone works on they must stop before they start anything.
# Runs anywhere with PowerShell 7. Exit code 0: every script refused.
$ErrorActionPreference = 'Stop'
$env:LOCALAPPDATA = Join-Path ([IO.Path]::GetTempPath()) "no-maccyplus-$([Guid]::NewGuid())"  # nothing to find, should one not refuse
$env:MACCYPLUS_CHECK = $null
$script:failed = 0
function Test-Refusal([string]$What, [scriptblock]$Run) {
    $said = & $Run 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -and $said.Contains('Refused:')) { "ok    $What" } else { $script:failed++; "FAIL  $What" }
}
$desktop = { pwsh -NoProfile -File "$PSScriptRoot/end-to-end.ps1" -Program $env:LOCALAPPDATA }
$env:CI = $null
Test-Refusal 'The desktop check refuses outside CI' $desktop
if ($env:OS -ne 'Windows_NT') {
    $env:CI = 'true'
    Test-Refusal 'The desktop check refuses on another system, in CI too' $desktop
}
Test-Refusal 'agent.ps1 refuses on its own' { pwsh -NoProfile -File "$PSScriptRoot/agent.ps1" }
$bash = if ($env:OS -eq 'Windows_NT') { Join-Path $env:ProgramFiles 'Git/bin/bash.exe' } else { '/bin/bash' }
Test-Refusal 'agent.sh refuses on its own' { & $bash "$PSScriptRoot/agent.sh" }
exit [int]($script:failed -gt 0)
