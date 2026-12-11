param(
    [switch]$Install,
    [switch]$Autostart
)

$ErrorActionPreference = "Stop"

$csc = Get-ChildItem "C:\Windows\Microsoft.NET\Framework64\v4*" -Filter "csc.exe" -Recurse -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty FullName

if (-not $csc) {
    throw "Could not find .NET Framework 4.x csc.exe in C:\Windows\Microsoft.NET\Framework64"
}

$src = Join-Path $PSScriptRoot "MacKeys.cs"
$outExe = Join-Path $PSScriptRoot "MacKeys.exe"

Write-Host "Compiling MacKeys.cs with $csc ..."
& $csc /nologo /target:winexe /optimize+ /platform:x64 /out:$outExe /r:System.Windows.Forms.dll /r:System.Drawing.dll $src
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Write-Host "Built: $outExe"

if ($Install) {
    $installDir = Join-Path $env:LOCALAPPDATA "Programs\MacKeys"
    New-Item -ItemType Directory -Path $installDir -Force | Out-Null

    Get-Process -Name "MacKeys" -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 300

    Copy-Item -Path $src -Destination (Join-Path $installDir "MacKeys.cs") -Force
    Copy-Item -Path $outExe -Destination (Join-Path $installDir "MacKeys.exe") -Force

    if ($Autostart) {
        Set-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "MacKeys" -Value "`"$(Join-Path $installDir 'MacKeys.exe')`""
        Write-Host "Added MacKeys to HKCU Run autostart."
    }

    Start-Process -FilePath (Join-Path $installDir "MacKeys.exe") -WorkingDirectory $installDir
    Write-Host "Installed and started MacKeys from $installDir"
}
