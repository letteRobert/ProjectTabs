param([Parameter(Mandatory=$true)][string]$Fixture, [switch]$Preview)
$ErrorActionPreference = 'Stop'
$binary = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist/v3.5/ProjectTabs.exe'
if ($Preview) { $binary = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist/preview/ProjectTabs.exe' }
if (!(Test-Path -LiteralPath $binary -PathType Leaf)) {
    throw 'Build dist/v3.5/ProjectTabs.exe with build.cmd before running verification.'
}
if (Test-Path -LiteralPath $Fixture) { throw 'Fixture must be a new directory.' }
function Invoke-ProjectTabsTest([string]$Executable, [string]$Target) {
    $assembly = [Reflection.Assembly]::LoadFrom($Executable)
    $parameters = New-Object object[] 1
    $parameters[0] = [string[]]@('--self-test', $Target)
    return [int]$assembly.EntryPoint.Invoke($null, $parameters)
}
$result = Invoke-ProjectTabsTest $binary $Fixture
Get-Content -LiteralPath (Join-Path $Fixture 'results.txt') -Encoding UTF8
if ($result -ne 0) { exit $result }
$setup = Join-Path (Split-Path -Parent $binary) 'ProjectTabs-Setup-v3.5.exe'
if (Test-Path -LiteralPath $setup) {
    $target = Join-Path $Fixture 'setup'
    $install = Invoke-ProjectTabsTest $setup $target
    if ($install -ne 0) { throw 'Installer self-test failed.' }
    if ((Get-FileHash -LiteralPath $binary).Hash -ne (Get-FileHash -LiteralPath (Join-Path $target 'ProjectTabs.exe')).Hash) {
        throw 'Installer payload mismatch. Run build-installer.cmd again.'
    }
    Write-Output 'PASS: installer payload, replacement, shortcut and SHA-256'
}
exit 0
