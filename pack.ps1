param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version, [string]$InnoCompiler)
$ErrorActionPreference = 'Stop'
if (-not $InnoCompiler) {
    $InnoCompiler = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $InnoCompiler) { throw 'Inno Setup 6 was not found. Install it from https://jrsoftware.org/isdl.php' }
}
& "$PSScriptRoot\publish.ps1" "-p:Version=$Version"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$release = "$PSScriptRoot\artifacts\release"
New-Item -ItemType Directory -Force $release | Out-Null
$files = @(Get-ChildItem "$PSScriptRoot\artifacts\UE Launcher" -File) + (Get-Item "$PSScriptRoot\LICENSE.txt")
Compress-Archive $files "$release\UE-Launcher-win-x64.zip" -Force
& $InnoCompiler /Qp "/DVersion=$Version" "$PSScriptRoot\installer.iss"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Get-ChildItem $release | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
