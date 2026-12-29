<#
Runs the real app like a user would, on a Windows desktop: copy, press the shortcut, look at what a stand-in for ntfy received;
open the pop-up and paste with the keyboard. For CI and for a test PC (Windows PowerShell 5.1 or 7).
It takes the keyboard for about a minute, uses invented text only, never prints what was on the clipboard before, and puts it back.
It refuses to run beside existing MaccyPlus data and removes the data it made. Exit code 0: all checks passed.
#>
param(
    [Parameter(Mandatory)][string]$Program,  # the folder with MaccyPlus.exe
    [string]$Shots                           # a folder for pictures of the screen; leave it out on a PC someone uses
)

$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') { throw 'Run this with -STA.' }
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Namespace EndToEnd -Name Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, System.UIntPtr extra);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr window);
[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(System.IntPtr window, out uint process);
'@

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
function Read-Titles { @((& $cli history list --full | Out-String | ConvertFrom-Json) | ForEach-Object { $_ } | ForEach-Object { $_.text }) }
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

# What was on the clipboard goes back at the end.
$before = New-Object Windows.Forms.DataObject
$hadCopy = $false
try {
    $old = [Windows.Forms.Clipboard]::GetDataObject()
    foreach ($format in $old.GetFormats($false)) {
        try { $value = $old.GetData($format, $false); if ($null -ne $value) { $before.SetData($format, $false, $value); $hadCopy = $true } } catch { }
    }
} catch { }

$ctrl = 0x11; $alt = 0x12; $shift = 0x10; $win = 0x5B; $down = 0x28; $enter = 0x0D; $escape = 0x1B; $f9 = 0x78; $c = 0x43
$form = $null
$ruleFile = [IO.Path]::GetTempFileName()
try {
    # The copy from before the start must not go out by itself.
    Set-Copy (New-TextCopy 'Sample copied before the start')
    Start-Process -FilePath $app -ArgumentList '--background'
    Check 'The app starts and answers its command line' (Wait-For { & $cli history list 2>$null | Out-Null; $LASTEXITCODE -eq 0 } 30)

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
    Check 'A copied text is in the history' (Wait-For { (Read-Titles) -ccontains $text })
    Check 'Nothing was sent before the shortcut' ($got.Count -eq 0)
    Send-Keys $ctrl, $alt, $shift, $f9
    Check 'The shortcut sends one message' (Wait-For { $got.Count -ge 1 })
    Wait-Quiet 2
    $request = $null
    Check 'It is sent once' ($got.Count -eq 1)
    $null = $got.TryDequeue([ref]$request)
    Check 'The message has the whole text' ($null -ne $request -and $request.Text.Contains($hebrew) -and $request.Text.Contains('100%'))
    Check 'It goes to the chosen topic' ($null -ne $request -and ($request.Path -eq '/sample-inbox' -or $request.Text.Contains('sample-inbox')))

    $second = 'Second sample'
    Set-Copy (New-TextCopy $second)
    $null = Wait-For { (Read-Titles) -ccontains $second }
    Send-Keys $ctrl, $alt, $shift, $f9
    $null = Wait-For { $got.Count -ge 1 }
    $null = $got.TryDequeue([ref]$request)
    Check 'The shortcut sends the newest copy' ($null -ne $request -and $request.Text.Contains($second))

    # A password manager's mark.
    $private = New-TextCopy 'Sample password'
    $private.SetData('ExcludeClipboardContentFromMonitorProcessing', $false, [IO.MemoryStream]::new([byte[]](1, 0, 0, 0)))
    Set-Copy $private
    Wait-Quiet 2
    Send-Keys $ctrl, $alt, $shift, $f9
    Wait-Quiet 3
    Check 'A private copy is not kept' (!((Read-Titles) -ccontains 'Sample password'))
    Check 'A private copy is not sent, and nothing older in its place' ($got.Count -eq 0)

    $picture = New-Object Drawing.Bitmap 40, 30
    $paint = [Drawing.Graphics]::FromImage($picture); $paint.Clear([Drawing.Color]::SteelBlue); $paint.Dispose()
    $copy = New-Object Windows.Forms.DataObject
    $copy.SetImage($picture)
    Set-Copy $copy
    Wait-Quiet 2
    Send-Keys $ctrl, $alt, $shift, $f9
    $request = $null
    $null = Wait-For { $got.Count -ge 1 }
    $null = $got.TryDequeue([ref]$request)
    Check 'A picture is sent as a PNG file' ($null -ne $request -and $request.Bytes.Length -gt 8 -and $request.Bytes[1] -eq 0x50 -and $request.Bytes[2] -eq 0x4E)

    # The pop-up, with the keyboard, into another window.
    & $cli settings set pasteByDefault true | Out-Null
    Check 'A setting is changed from the command line' ($LASTEXITCODE -eq 0)
    Set-Copy (New-TextCopy 'Older sample'); $null = Wait-For { (Read-Titles) -ccontains 'Older sample' }
    Set-Copy (New-TextCopy 'Newer sample'); $null = Wait-For { (Read-Titles) -ccontains 'Newer sample' }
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
    $null = Wait-For $popupHasKeys 5
    Send-Keys $escape
    Check 'Escape closes the pop-up and gives the keyboard back' (Wait-For { [EndToEnd.Native]::GetForegroundWindow() -eq $form.Handle } 5)
    Check 'Picking a clip sent nothing' ($got.Count -eq 0)

    $running = Get-Process MaccyPlus -ErrorAction SilentlyContinue
    & $app --quit | Out-Null
    Check 'The app quits when asked' (Wait-For { !($running | Where-Object { !$_.HasExited }) } 15)
    Start-Process -FilePath $app -ArgumentList '--background'
    $null = Wait-For { & $cli history list 2>$null | Out-Null; $LASTEXITCODE -eq 0 } 30
    Check 'The history is there after a restart' ((Read-Titles) -ccontains 'Newer sample')
} finally {
    if ($form) { $form.Dispose() }
    & $app --quit | Out-Null
    $null = Wait-For { !(Get-Process MaccyPlus -ErrorAction SilentlyContinue) } 15
    if ($script:failed -and (Test-Path -LiteralPath (Join-Path $data 'logs'))) {
        Get-ChildItem -LiteralPath (Join-Path $data 'logs') -File | ForEach-Object { "--- $($_.Name)"; Get-Content -LiteralPath $_.FullName -Tail 60 }
    }
    if (Test-Path -LiteralPath $data) { Remove-Item -LiteralPath $data -Recurse -Force }
    Remove-Item -LiteralPath $ruleFile -Force
    if ($hadCopy) { Set-Copy $before } else { [Windows.Forms.Clipboard]::Clear() }
    $listener.Stop(); $listener.Close(); $server.Dispose()
}
if ($script:failed) { "$($script:failed) checks failed."; exit 1 }
'All checks passed.'
