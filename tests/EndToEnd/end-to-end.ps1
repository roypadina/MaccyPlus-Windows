<#
Runs the real app like a user would, on a Windows desktop: copy, press the shortcut, look at what a stand-in for ntfy received;
open the pop-up and paste with the keyboard. For CI and for a test PC (Windows PowerShell 5.1 or 7).
It takes the keyboard for about a minute, uses invented text only, never prints what was on the clipboard before, and puts it back.
It does not start when it cannot save the whole clipboard first; with -DropClipboard it empties the clipboard at the end instead.
It starts only on Windows, and outside CI only with -OutsideCi: use that on a test PC, never on a computer someone works on.
It refuses to run beside existing MaccyPlus data and removes the data it made. Exit code 0: all checks passed.
#>
param(
    [Parameter(Mandatory)][string]$Program,  # the folder with MaccyPlus.exe
    [string]$Shots,                          # a folder for pictures of the screen; leave it out on a PC someone uses
    [switch]$DropClipboard,
    [switch]$OutsideCi                       # this is a test PC
)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Refused: this check runs on Windows only.' }
if ($env:CI -ne 'true' -and !$OutsideCi) { throw 'Refused: this check takes over the desktop. On a test PC, add -OutsideCi.' }
if ([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') { throw 'Run this with -STA.' }
[Console]::OutputEncoding = New-Object Text.UTF8Encoding $false  # what the command writes
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Namespace EndToEnd -Name Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, System.UIntPtr extra);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr window);
[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(System.IntPtr window, System.Text.StringBuilder text, int size);
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(System.IntPtr window, out uint process);
'@

$Program = (Get-Item -LiteralPath $Program).FullName
$app = Join-Path $Program 'MaccyPlus.exe'
$cli = Join-Path $Program 'bin\maccyplus.exe'
$data = Join-Path $env:LOCALAPPDATA 'MaccyPlus'
foreach ($file in $app, $cli) { if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Not found: $file" } }
if (Get-Process MaccyPlus -ErrorAction SilentlyContinue) { throw 'MaccyPlus is running. Quit it first.' }
if (Test-Path -LiteralPath $data) { throw 'MaccyPlus data exists for this user. This check needs a user without it.' }

$script:failed = 0
function Check([string]$What, [bool]$Ok) {
    if ($Ok) { "ok    $What" } else { $script:failed++; "FAIL  $What" }
}
function Wait-For([scriptblock]$Condition, [double]$Seconds = 10) {
    $end = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        [Windows.Forms.Application]::DoEvents()
        if (& $Condition) { return $true }
        Start-Sleep -Milliseconds 50
    } while ([DateTime]::UtcNow -lt $end)
    $false
}
function Wait-Quiet([double]$Seconds) { $null = Wait-For { $false } $Seconds }
function Send-Keys([byte[]]$Keys) {
    foreach ($key in $Keys) { [EndToEnd.Native]::keybd_event($key, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 30 }
    [Array]::Reverse($Keys)
    foreach ($key in $Keys) { [EndToEnd.Native]::keybd_event($key, 0, 2, [UIntPtr]::Zero); Start-Sleep -Milliseconds 30 }
}
function Set-Copy([Windows.Forms.DataObject]$Copy) { [Windows.Forms.Clipboard]::SetDataObject($Copy, $true, 20, 50) }
function New-TextCopy([string]$Text) {
    $copy = New-Object Windows.Forms.DataObject
    $copy.SetText($Text)
    $copy
}
function Read-Texts {
    $json = & $cli history list --full --limit 100 | Out-String
    if ($LASTEXITCODE -ne 0) { throw 'The history could not be read.' }
    @(($json | ConvertFrom-Json) | ForEach-Object { $_ } | ForEach-Object { $_.text })
}
function Test-Answers {
    $ErrorActionPreference = 'Continue'  # with Stop, Windows PowerShell 5.1 ends the script at a program's first line on stderr
    & $cli history list 2>$null | Out-Null
    $LASTEXITCODE -eq 0
}
function Get-Request {
    $request = $null
    $null = Wait-For { $got.Count -ge 1 }
    if ($got.TryDequeue([ref]$request)) { $request }
}
function Test-Message($Request, [string]$Text, [string]$Topic = 'sample-inbox') {
    $null -ne $Request -and $Request.Method -ceq 'POST' -and $Request.Path -ceq "/$Topic" -and $Request.Text -ceq $Text
}
# No MaccyPlus ran before this check, so each one with this path is the check's own.
function Get-Own { @(Get-Process MaccyPlus -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $app }) }
function Stop-Own([string]$What) {
    & $app --quit | Out-Null
    $ended = Wait-For { !(Get-Own) } 15
    Check $What $ended
    if (!$ended) { Get-Own | Stop-Process -Force; if (!(Wait-For { !(Get-Own) } 10)) { throw 'MaccyPlus could not be ended. Its data was left in place.' } }
}
function Save-Shot([string]$Name) {
    if (!$Shots) { return }
    $null = New-Item -ItemType Directory -Force $Shots
    $area = [Windows.Forms.SystemInformation]::VirtualScreen
    $picture = New-Object Drawing.Bitmap $area.Width, $area.Height
    $paint = [Drawing.Graphics]::FromImage($picture)
    try {
        $paint.CopyFromScreen($area.Location, [Drawing.Point]::Empty, $area.Size)
        $picture.Save((Join-Path $Shots "$Name.png"))
    } catch { "      no picture of the screen: $($_.Exception.GetType().Name)" } finally { $paint.Dispose(); $picture.Dispose() }
}

# What was on the clipboard goes back at the end.
$before = $null
if (!$DropClipboard) {
    $old = [Windows.Forms.Clipboard]::GetDataObject()
    $formats = @(if ($old) { $old.GetFormats($false) })
    if ($formats.Count) { $before = New-Object Windows.Forms.DataObject }
    foreach ($format in $formats) {
        $value = $null
        try { $value = $old.GetData($format, $false) } catch { }
        if ($null -eq $value) { throw 'What is on the clipboard now cannot be saved whole. Copy a plain text first, or use -DropClipboard. Nothing was changed.' }
        $before.SetData($format, $false, $value)
    }
}

# The stand-in for ntfy: keeps each request.
$port = 28123
$got = [Collections.Concurrent.ConcurrentQueue[object]]::new()
$listener = New-Object Net.HttpListener
$listener.Prefixes.Add("http://localhost:$port/")
$listener.Start()
$server = [PowerShell]::Create()
$null = $server.AddScript({
    param($listener, $got)
    while ($listener.IsListening) {
        try { $context = $listener.GetContext() } catch { break }
        $body = New-Object IO.MemoryStream
        $context.Request.InputStream.CopyTo($body)
        $got.Enqueue([pscustomobject]@{
            Method = $context.Request.HttpMethod; Path = $context.Request.Url.AbsolutePath
            Text = [Text.Encoding]::UTF8.GetString($body.ToArray()); Bytes = $body.ToArray()
        })
        $answer = [Text.Encoding]::UTF8.GetBytes('{"id":"sample","time":1,"event":"message","topic":"sample-inbox"}')
        $context.Response.ContentType = 'application/json'
        $context.Response.OutputStream.Write($answer, 0, $answer.Length)
        $context.Response.Close()
    }
}).AddArgument($listener).AddArgument($got)
$serving = $server.BeginInvoke()

$ctrl = 0x11; $alt = 0x12; $shift = 0x10; $win = 0x5B; $down = 0x28; $enter = 0x0D; $escape = 0x1B; $f9 = 0x78; $c = 0x43
$form = $null
$ruleFile = [IO.Path]::GetTempFileName()
try {
    # The copy from before the start must not go out by itself.
    Set-Copy (New-TextCopy 'Sample copied before the start')
    Start-Process -FilePath $app -ArgumentList '--background'
    Check 'The app starts and answers its command line' (Wait-For { Test-Answers } 30)

    [IO.File]::WriteAllText($ruleFile, @"
{ "name": "Send sample to ntfy",
  "conditions": [{ "id": "468BFC90-5A7E-4270-9523-CD6E579D39F0", "provider": "builtin.regex", "params": { "pattern": "." } }],
  "actions": [{ "provider": "builtin.ntfy", "params": { "server": "http://localhost:$port", "topic": "sample-inbox" }, "shortcut": "ctrl+alt+shift+f9" }],
  "autoRunDefault": false }
"@)
    & $cli rules add --file $ruleFile | Out-Null
    Check 'A rule with a shortcut is added from the command line' ($LASTEXITCODE -eq 0)
    Wait-Quiet 2

    $hebrew = -join [char[]](0x5E9, 0x5DC, 0x5D5, 0x5DD)
    $text = "First sample $hebrew 100% & `"quoted`""
    Set-Copy (New-TextCopy $text)
    Check 'A copied text is in the history' (Wait-For { (Read-Texts) -ccontains $text })
    Check 'Nothing was sent before the shortcut' ($got.Count -eq 0)
    Send-Keys $ctrl, $alt, $shift, $f9
    Check 'The shortcut sends one message' (Wait-For { $got.Count -ge 1 })
    Wait-Quiet 2
    Check 'It is sent once' ($got.Count -eq 1)
    Check 'The message is the whole text, sent to the chosen topic' (Test-Message (Get-Request) $text)

    $second = 'Second sample'
    Set-Copy (New-TextCopy $second)
    $null = Wait-For { (Read-Texts) -ccontains $second }
    Send-Keys $ctrl, $alt, $shift, $f9
    Check 'The shortcut sends the newest copy' (Test-Message (Get-Request) $second)

    # A password manager's mark.
    $private = New-TextCopy 'Sample password'
    $private.SetData('ExcludeClipboardContentFromMonitorProcessing', $false, [IO.MemoryStream]::new([byte[]](1, 0, 0, 0)))
    Set-Copy $private
    Wait-Quiet 2
    Send-Keys $ctrl, $alt, $shift, $f9
    Wait-Quiet 3
    Check 'A private copy is not kept' (!((Read-Texts) -ccontains 'Sample password'))
    Check 'A private copy is not sent, and nothing older in its place' ($got.Count -eq 0)

    $picture = New-Object Drawing.Bitmap 40, 30
    $paint = [Drawing.Graphics]::FromImage($picture); $paint.Clear([Drawing.Color]::SteelBlue); $paint.Dispose()
    $copy = New-Object Windows.Forms.DataObject
    $copy.SetImage($picture)
    Set-Copy $copy
    Wait-Quiet 2
    Send-Keys $ctrl, $alt, $shift, $f9
    $request = Get-Request
    $sent = $null
    if ($request) { try { $sent = [Drawing.Image]::FromStream([IO.MemoryStream]::new($request.Bytes)) } catch { } }
    Check 'A picture is sent as a PNG file' ($sent -and $request.Method -ceq 'PUT' -and $sent.RawFormat.Guid -eq [Drawing.Imaging.ImageFormat]::Png.Guid -and $sent.Width -eq 40 -and $sent.Height -eq 30)
    if ($sent) { $sent.Dispose() }

    # The pop-up, with the keyboard, into another window.
    & $cli settings set pasteByDefault true | Out-Null
    Check 'A setting is changed from the command line' ($LASTEXITCODE -eq 0)
    Set-Copy (New-TextCopy 'Older sample'); $null = Wait-For { (Read-Texts) -ccontains 'Older sample' }
    Set-Copy (New-TextCopy 'Newer sample'); $null = Wait-For { (Read-Texts) -ccontains 'Newer sample' }
    $form = New-Object Windows.Forms.Form -Property @{ Text = 'Sample window'; Width = 500; Height = 160; StartPosition = 'CenterScreen'; TopMost = $true }
    $box = New-Object Windows.Forms.TextBox -Property @{ Dock = 'Fill'; Multiline = $true }
    $form.Controls.Add($box)
    $form.Show()
    [EndToEnd.Native]::keybd_event($alt, 0, 0, [UIntPtr]::Zero); [EndToEnd.Native]::keybd_event($alt, 0, 2, [UIntPtr]::Zero)
    $null = [EndToEnd.Native]::SetForegroundWindow($form.Handle)
    $form.Activate(); $null = $box.Focus()
    Check 'The sample window has the keyboard' (Wait-For { [EndToEnd.Native]::GetForegroundWindow() -eq $form.Handle } 5)
    $started = @((Get-Process MaccyPlus).Id)  # the plugin worker has the same name
    $popupHasKeys = { $owner = [uint32]0; $null = [EndToEnd.Native]::GetWindowThreadProcessId([EndToEnd.Native]::GetForegroundWindow(), [ref]$owner); $started -contains $owner }
    Send-Keys $win, $alt, $c
    Check 'Win+Alt+C opens the pop-up' (Wait-For $popupHasKeys 5)
    Wait-Quiet 1
    Save-Shot 'popup'
    Send-Keys $down
    Send-Keys $enter
    Check 'Enter pastes the chosen clip into the window' (Wait-For { $box.Text -ceq 'Older sample' } 5)
    Check 'The clip is on the clipboard' ([Windows.Forms.Clipboard]::GetText() -ceq 'Older sample')
    Save-Shot 'pasted'
    Send-Keys $win, $alt, $c
    Check 'It opens again' (Wait-For $popupHasKeys 5)
    Send-Keys $escape
    Check 'Escape closes the pop-up and gives the keyboard back' (Wait-For { [EndToEnd.Native]::GetForegroundWindow() -eq $form.Handle } 5)
    Check 'Picking a clip sent nothing' ($got.Count -eq 0)

    Send-Keys $win, $alt, $c
    $null = Wait-For $popupHasKeys 5
    Wait-Quiet 0.5
    Send-Keys $ctrl, 0xBC
    $title = { $words = New-Object Text.StringBuilder 200; $null = [EndToEnd.Native]::GetWindowText([EndToEnd.Native]::GetForegroundWindow(), $words, 200); "$words" }
    Check 'Ctrl+, in the pop-up opens Settings' (Wait-For { (& $title) -eq 'MaccyPlus Settings' } 8)
    Wait-Quiet 1
    Save-Shot 'settings'
    Send-Keys $alt, 0x73
    Check 'Alt+F4 closes Settings, and the app goes on' ((Wait-For { (& $title) -ne 'MaccyPlus Settings' } 5) -and (Test-Answers))

    # What an agent's shell does, with the lines of the maccyplus-clipboard skill.
    $env:CLAUDE_CODE_SESSION_ID = 'sample-1234567890'
    $env:MACCYPLUS_CHECK = '1'  # agent.ps1 and agent.sh refuse without it
    $agentText = "SELECT `"$hebrew`"`nFROM orders WHERE note = `"open`";"
    $shells = [ordered]@{ 'Windows PowerShell' = { powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot/agent.ps1" } }
    if (Get-Command pwsh -ErrorAction SilentlyContinue) { $shells['PowerShell 7'] = { pwsh -NoProfile -File "$PSScriptRoot/agent.ps1" } }
    $bash = Join-Path $env:ProgramFiles 'Git/bin/bash.exe'
    if (Test-Path -LiteralPath $bash) { $shells['Git Bash'] = { & $bash "$PSScriptRoot/agent.sh" } }
    foreach ($shell in $shells.Keys) {
        & $shells[$shell] | Out-Null
        $added = $LASTEXITCODE -eq 0
        $clip = (& $cli history list --full --limit 1 | Out-String | ConvertFrom-Json) | ForEach-Object { $_ } | Select-Object -First 1
        Check "$shell leaves a whole text with label and note" ($added -and $clip -and $clip.text.Replace("`r", '').TrimEnd() -ceq $agentText -and
            $clip.label.EndsWith([char]0xB7 + 'sample-1') -and $clip.note.Contains([char]0x2192 + ' prod (read-only)'))
        & $cli history delete $clip.id | Out-Null
    }
    if ($bash -and $clip) { Check 'Git Bash leaves a note that starts with a slash as it is' (!$shells.Contains('Git Bash') -or ([string]$clip.note).StartsWith('/api/orders')) }
    $userPath = { @([Environment]::GetEnvironmentVariable('Path', 'User') -split ';') -contains (Join-Path $Program 'bin') }
    Check 'New terminals find the command by its name' (& $userPath)

    # A rule that runs by itself: once for each new copy, never for the start, the app's own writes or private copies.
    [IO.File]::WriteAllText($ruleFile, @"
{ "name": "Send samples at once",
  "conditions": [{ "id": "B2B5F0A4-7E0B-4F39-9B7C-3E0C1B0C5D11", "provider": "builtin.regex", "params": { "pattern": "^Auto " } }],
  "actions": [{ "provider": "builtin.ntfy", "params": { "server": "http://localhost:$port", "topic": "sample-auto" } }],
  "autoRunDefault": true }
"@)
    & $cli rules add --file $ruleFile | Out-Null
    Check 'A rule that runs by itself is added' ($LASTEXITCODE -eq 0)
    Wait-Quiet 1
    Set-Copy (New-TextCopy 'Auto sample')
    Check 'It sends a new copy by itself' (Test-Message (Get-Request) 'Auto sample' 'sample-auto')
    $private = New-TextCopy 'Auto password'
    $private.SetData('ExcludeClipboardContentFromMonitorProcessing', $false, [IO.MemoryStream]::new([byte[]](1, 0, 0, 0)))
    Set-Copy $private
    Wait-Quiet 2
    & $cli history add --text 'Auto from the command line' --copy | Out-Null
    Check 'A clip is put on the clipboard from the command line' ($LASTEXITCODE -eq 0 -and [Windows.Forms.Clipboard]::GetText() -ceq 'Auto from the command line')
    Wait-Quiet 3
    Check 'Private copies and the app''s own writes are not sent' ($got.Count -eq 0)
    Send-Keys $win, $alt, $c
    if (Wait-For $popupHasKeys 5) { Send-Keys $down; Send-Keys $enter }
    Check 'An older clip is picked while such a rule is on' (Wait-For { [Windows.Forms.Clipboard]::GetText() -ceq 'Auto sample' } 5)
    Wait-Quiet 3
    Check 'It is not sent again' ($got.Count -eq 0)

    Stop-Own 'The app quits when asked'
    $null = Test-Answers
    Check 'The command says 2 when the app is closed' ($LASTEXITCODE -eq 2)
    Set-Copy (New-TextCopy 'Auto while it was closed')
    Start-Process -FilePath $app -ArgumentList '--background'
    Check 'It starts again' (Wait-For { Test-Answers } 30)
    Check 'The history is there after a restart' ((Read-Texts) -ccontains 'Newer sample')
    Wait-Quiet 3
    Check 'A copy from before the start is not sent' ($got.Count -eq 0)
    Send-Keys $ctrl, $alt, $shift, $f9
    Check 'The shortcut sends it when asked' (Test-Message (Get-Request) 'Auto while it was closed')
    Wait-Quiet 3
    Check 'It still does not go out by itself' ($got.Count -eq 0)
} finally {
    try {
        if ($form) { $form.Dispose() }
        Stop-Own 'The app has ended'
        if ($script:failed -and (Test-Path -LiteralPath (Join-Path $data 'logs'))) {
            Get-ChildItem -LiteralPath (Join-Path $data 'logs') -File | ForEach-Object { "--- $($_.Name)"; Get-Content -LiteralPath $_.FullName -Tail 60 }
        }
        $cleanup = Start-Process -FilePath $app -ArgumentList '--cleanup' -PassThru -Wait
        Check 'It takes back what it registered in Windows' ($cleanup.ExitCode -eq 0 -and !(@([Environment]::GetEnvironmentVariable('Path', 'User') -split ';') -contains (Join-Path $Program 'bin')))
        if (Test-Path -LiteralPath $data) { Remove-Item -LiteralPath $data -Recurse -Force }
        Check 'Its test data is gone' (!(Test-Path -LiteralPath $data))
    } finally {
        if ($before) { Set-Copy $before } else { [Windows.Forms.Clipboard]::Clear() }
        $env:MACCYPLUS_CHECK = $null
        Remove-Item -LiteralPath $ruleFile -Force
        $listener.Stop(); $listener.Close(); $server.Dispose()
    }
}
if ($script:failed) { "$($script:failed) checks failed."; exit 1 }
'All checks passed.'
