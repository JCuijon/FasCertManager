<#
.SYNOPSIS
  Builds the WinUI 3 app and the .NET Framework helper into dist\.
  At run time the app looks for the Citrix DLLs in the FAS install folder first, then next to itself, so nothing needs to be copied
  unless the target machine has no FAS install (use -Bundle).
.EXAMPLE
  .\tools\Build.ps1                      # compiles against C:\Program Files\Citrix\Federated Authentication Service
  .\tools\Build.ps1 -FasSource D:\dlls -Bundle
  .\tools\Build.ps1 -Installer          # build + installer-out\FasCertManager-Setup-<version>.exe (needs Inno Setup 6)
#>
param(
    [string]$FasSource,                    # optional: folder with the Citrix DLLs to compile against (default: FAS install folder, then .\FasModule)
    [switch]$Bundle,                       # also copy the Citrix DLLs to dist\FasModule (they belong to Citrix: do not publish them)
    [switch]$Installer,                    # also build the Setup.exe with Inno Setup (installer-out\)
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root 'dist'
$main = 'Citrix.Authentication.UserCredentialServices.dll'

$candidates = @($FasSource, (Join-Path $env:ProgramFiles 'Citrix\Federated Authentication Service'), (Join-Path $root 'FasModule')) | Where-Object { $_ }
$fas = $candidates | Where-Object { Test-Path (Join-Path $_ $main) } | Select-Object -First 1
if (-not $fas) { throw "Citrix DLLs not found. Looked in: $($candidates -join '; '). Pass -FasSource <folder>." }
Write-Host "Compiling against the Citrix DLLs in $fas"

dotnet build (Join-Path $root 'src\FasCertManager.Helper\FasCertManager.Helper.csproj') -c $Configuration -p:FasModuleDir=$fas
if ($LASTEXITCODE) { throw 'Helper build failed' }

dotnet publish (Join-Path $root 'src\FasCertManager.App\FasCertManager.App.csproj') -c $Configuration -r $Runtime -p:Platform=x64 -o $dist
if ($LASTEXITCODE) { throw 'App build failed' }

$helperOut = Join-Path $root "src\FasCertManager.Helper\bin\$Configuration\net472"
$helperDst = Join-Path $dist 'Helper'
New-Item -ItemType Directory -Force -Path $helperDst | Out-Null
Copy-Item (Join-Path $helperOut '*') $helperDst -Recurse -Force

if ($Bundle) {
    $mod = Join-Path $dist 'FasModule'
    New-Item -ItemType Directory -Force -Path $mod | Out-Null
    Get-ChildItem $fas -Filter 'Citrix.Authentication.*.dll' | ForEach-Object { Copy-Item $_.FullName $mod -Force; Unblock-File (Join-Path $mod $_.Name) }
}
Write-Host "Done: $dist\FasCertManager.exe"

if ($Installer) {
    $iscc = (Get-Command iscc -ErrorAction SilentlyContinue).Source
    if (-not $iscc) {
        $iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
            Where-Object { Test-Path $_ } | Select-Object -First 1
    }
    if (-not $iscc) { throw 'Inno Setup not found. Install it with: winget install JRSoftware.InnoSetup' }

    $csproj = Get-Content (Join-Path $root 'src\FasCertManager.App\FasCertManager.App.csproj') -Raw
    if ($csproj -notmatch '<Version>\s*([^<\s]+)\s*</Version>') { throw 'Could not read <Version> from FasCertManager.App.csproj' }
    $version = $Matches[1]

    $isccArgs = @("/DAppVersion=$version")
    if ($Bundle) { $isccArgs += '/DBundle=1'; Write-Warning 'The installer includes the Citrix DLLs (-Bundle). Do not publish it.' }
    & $iscc @isccArgs (Join-Path $root 'installer\FasCertManager.iss')
    if ($LASTEXITCODE) { throw 'Installer build failed' }

    $outDir = Join-Path $root 'installer-out'
    $versioned = Join-Path $outDir "FasCertManager-Setup-$version.exe"
    # a copy with a fixed name gives a permanent link: https://github.com/OWNER/REPO/releases/latest/download/FasCertManager-Setup.exe
    Copy-Item $versioned (Join-Path $outDir 'FasCertManager-Setup.exe') -Force
    Write-Host "Installer: $versioned"
}
