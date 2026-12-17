<#
.SYNOPSIS
  Builds the WinUI 3 app and the .NET Framework helper into dist\.
  At run time the app looks for the Citrix DLLs in the FAS install folder first, then next to itself, so nothing needs to be copied
  unless the target machine has no FAS install (use -Bundle).
.EXAMPLE
  .\tools\Build.ps1                      # compiles against C:\Program Files\Citrix\Federated Authentication Service
  .\tools\Build.ps1 -FasSource D:\dlls -Bundle
#>
param(
    [string]$FasSource,                    # optional: folder with the Citrix DLLs to compile against (default: FAS install folder, then .\FasModule)
    [switch]$Bundle,                       # also copy the Citrix DLLs to dist\FasModule (they belong to Citrix: do not publish them)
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
