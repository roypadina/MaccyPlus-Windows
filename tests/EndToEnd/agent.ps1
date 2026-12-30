# They write to the real history: end-to-end.ps1 alone starts these lines.
if ($env:MACCYPLUS_CHECK -ne '1') { [Console]::Error.WriteLine('Refused: start end-to-end.ps1 instead.'); exit 1 }
$M = "$env:LOCALAPPDATA\Programs\MaccyPlus\bin\maccyplus.exe"
$OutputEncoding = [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$id = if ($env:CLAUDE_CODE_SESSION_ID) { $env:CLAUDE_CODE_SESSION_ID } else { $env:CODEX_THREAD_ID }
$L = Split-Path -Leaf (Get-Location)
if ($id) { $L += '·' + $id.Substring(0, 8) }
@'
SELECT "שלום"
FROM orders WHERE note = "open";
'@ | & $M history add --label $L --note 'DataGrip → prod (read-only). Counts orphaned orders.'
