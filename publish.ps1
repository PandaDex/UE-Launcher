$ErrorActionPreference = 'Stop'
$out = "$PSScriptRoot\artifacts\UE Launcher"
$exe = "$out\UE Launcher.exe"
if (Get-Process 'UE Launcher' -ErrorAction SilentlyContinue | Where-Object Path -eq $exe) { throw 'UE Launcher is running. Close it first, then publish again.' }
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
dotnet publish "$PSScriptRoot/src/UeLaunch.App" -c Release -r win-x64 -o $out -p:DebugType=none @args
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Move-Item "$out\UeLaunch.exe" $exe -Force
Remove-Item "$out\*.pdb"
Get-ChildItem $out | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
