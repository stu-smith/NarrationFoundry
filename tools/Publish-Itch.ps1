<#
.SYNOPSIS
    Builds the Windows release of Narration Foundry and optionally pushes it to itch.io.

.DESCRIPTION
    Publishes the app (and the MCP server next to it) as a self-contained win-x64 build, so users
    don't need the .NET runtime, runs the tests first, and leaves two things under artifacts/itch/:

        narration-foundry-<version>-win-x64/       the folder butler pushes
        narration-foundry-<version>-win-x64.zip    the same, for a manual upload

    The speech engine itself isn't in the build: the app downloads it on first run. The payload
    gets tools/itch/.itch.toml, tools/itch/readme.txt and LICENSE (as LICENSE.txt).

    With -Push it hands the folder to butler, which diffs it against the previous build so users
    only download what changed. Log in once beforehand with `butler login`.

.PARAMETER Version
    The version to stamp on the exes and report to itch. Defaults to <Version> in Directory.Build.props.

.PARAMETER Push
    Push the build to itch.io with butler.

.PARAMETER Channel
    The itch channel to push to. "windows" is picked up by the itch app as a Windows download.

.PARAMETER SkipTests
    Don't run the tests before publishing.

.EXAMPLE
    ./tools/Publish-Itch.ps1
    ./tools/Publish-Itch.ps1 -Push
    ./tools/Publish-Itch.ps1 -Version 0.3.1 -Push
#>
[CmdletBinding()]
param(
    [string]$Version,
    [switch]$Push,
    [string]$Channel = 'windows',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'

$Target = 'whitelightrising/narration-foundry'
$Runtime = 'win-x64'

$root = Split-Path $PSScriptRoot -Parent
$appProject = Join-Path $root 'src/NarrationFoundry.App/NarrationFoundry.App.csproj'
$testProject = Join-Path $root 'tests/NarrationFoundry.Core.Tests'

function Invoke-Checked {
    param([string]$What, [scriptblock]$Command)
    Write-Host "==> $What" -ForegroundColor Cyan
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$What failed (exit code $LASTEXITCODE)." }
}

if (-not $Version) {
    $Version = (dotnet msbuild $appProject -nologo -getProperty:Version).Trim()
    if ($LASTEXITCODE -ne 0 -or -not $Version) { throw "Couldn't read <Version> from $appProject." }
}

if ($Push -and -not (Get-Command butler -ErrorAction SilentlyContinue)) {
    throw 'butler is not on the PATH. Install it from https://itch.io/docs/butler/ and run `butler login`.'
}

$name = "narration-foundry-$Version-$Runtime"
$outRoot = Join-Path $root 'artifacts/itch'
$outDir = Join-Path $outRoot $name
$zip = "$outDir.zip"

if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }

if (-not $SkipTests) {
    Invoke-Checked 'Tests' { dotnet test $testProject -nologo -c Release }
}

# Not single-file: the MCP server is a second exe that must sit beside the app, sharing its runtime.
# No trimming: WPF doesn't support it.
Invoke-Checked "Publish $Version ($Runtime)" {
    dotnet publish $appProject -nologo -c Release -r $Runtime -o $outDir `
        --self-contained true `
        -p:DebugType=none `
        -p:Version=$Version
}

foreach ($exe in 'NarrationFoundry.exe', 'NarrationFoundry.Mcp.exe', 'engine/ttsengine/worker.py', 'engine/qwen/uv.lock') {
    if (-not (Test-Path (Join-Path $outDir $exe))) { throw "The build is missing $exe." }
}

Copy-Item (Join-Path $PSScriptRoot 'itch/.itch.toml') $outDir
Copy-Item (Join-Path $PSScriptRoot 'itch/readme.txt') $outDir
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $outDir 'LICENSE.txt')

Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zip
Write-Host "Built $outDir" -ForegroundColor Green
Write-Host "Zipped $zip" -ForegroundColor Green

if ($Push) {
    Invoke-Checked "Push to ${Target}:$Channel" {
        butler push $outDir "${Target}:$Channel" --userversion $Version
    }
    Write-Host "Pushed $Version. Check its processing with: butler status ${Target}:$Channel" -ForegroundColor Green
}
