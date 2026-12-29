#Requires -Version 7.2
[CmdletBinding()]
param(
    [ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?\z')][string]$Version,
    [Parameter(Mandatory)][string]$Out,
    [string[]]$Properties = @()
)

$ErrorActionPreference = 'Stop'
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
if ([IO.Directory]::Exists($Out) -and (Get-ChildItem -LiteralPath $Out -Force | Select-Object -First 1)) {
    throw "The output folder must be empty: $Out"
}

$work = Join-Path $Out ".publish-$([Guid]::NewGuid().ToString('N'))"
$build = @('-c', 'Release', '-r', 'win-x64', '--self-contained', '-p:DebugType=None', '-p:DebugSymbols=false',
    '-p:CopyOutputSymbolsToPublishDirectory=false', '--artifacts-path', $work)
if ($Version) { $build += "-p:Version=$Version" }

Push-Location $PSScriptRoot
try {
    dotnet publish src/MaccyPlus.App/MaccyPlus.App.csproj @build @Properties -p:PublishSingleFile=false -o $Out
    if ($LASTEXITCODE -ne 0) { throw 'App publish failed.' }

    $bin = Join-Path $Out 'bin'
    dotnet publish src/MaccyPlus.Tool/MaccyPlus.Tool.csproj @build -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $bin
    if ($LASTEXITCODE -ne 0) { throw 'CLI publish failed.' }
    $cli = @(Get-ChildItem -LiteralPath $bin -Force)
    if ($cli.Count -ne 1 -or $cli[0].PSIsContainer -or $cli[0].Name -cne 'maccyplus-cli.exe') {
        throw 'The CLI publish must produce a single maccyplus-cli.exe.'
    }
    Rename-Item -LiteralPath $cli[0].FullName -NewName 'maccyplus.exe'
} finally {
    Pop-Location
    if ([IO.Directory]::Exists($work)) { [IO.Directory]::Delete($work, $true) }
}
