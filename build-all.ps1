<#
.SYNOPSIS
    Builds the SQL DbStat extension for SSMS 22 and drops dist\SqlDbStat-ssms22.vsix.

.DESCRIPTION
    Builds SqlDbStat.Sdk.csproj with the newest MSBuild found (Visual Studio 2022 or 2026).
    The extension is compiled against the 17.x VS SDK, which SSMS 22's 18.x shell still
    loads. Pass -Ssms22Dir if SSMS 22 isn't installed in the default folder.

.EXAMPLE
    .\build-all.ps1
    .\build-all.ps1 -Configuration Debug
#>
[CmdletBinding()]
param(
    [string] $Configuration = 'Release',
    [string] $Ssms22Dir = 'C:\Program Files\Microsoft SQL Server Management Studio 22\Release\Common7\IDE\'
)

$ErrorActionPreference = 'Stop'
$root    = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'SqlDbStat\SqlDbStat.Sdk.csproj'
$binRoot = Join-Path $root 'SqlDbStat\bin'
$distDir = Join-Path $root 'dist'

# --- locate MSBuild ---------------------------------------------------------
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) {
    throw "vswhere.exe not found. Install Visual Studio (2022 or 2026) with the 'Visual Studio extension development' workload."
}
$msbuild = & $vswhere -latest -requires Microsoft.Component.MSBuild `
                      -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw "MSBuild.exe not found via vswhere." }
Write-Host "MSBuild: $msbuild" -ForegroundColor DarkGray

if (-not (Test-Path $Ssms22Dir)) {
    throw "SSMS 22 not found at '$Ssms22Dir'. Install it, or pass -Ssms22Dir '<path to ...\Common7\IDE\>'."
}

# A path passed as "/p:Foo=C:\dir\" gets mangled by native arg parsing (the trailing
# \" is read as an escaped quote). Doubling the final backslash makes it survive as one.
function ConvertTo-MsbPath([string]$p) { ($p.TrimEnd('\') + '\\') }

Write-Host "`n=== Building for SSMS 22 ===" -ForegroundColor Cyan
# -t:Rebuild forces a clean compile. VisualStudioVersion=17.0 keeps the build on the
# v17 VS SDK even under VS 2026 (v18) MSBuild.
& $msbuild $project `
    -restore `
    -t:Rebuild `
    /p:Configuration=$Configuration `
    /p:VisualStudioVersion=17.0 `
    "/p:Ssms22Dir=$(ConvertTo-MsbPath $Ssms22Dir)" `
    /v:minimal /nologo
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

$built = Get-ChildItem -Path $binRoot -Recurse -Filter 'SqlDbStat.vsix' -ErrorAction SilentlyContinue |
         Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $built) { throw "Build finished but SqlDbStat.vsix wasn't found under $binRoot." }

New-Item -ItemType Directory -Force -Path $distDir | Out-Null
$target = Join-Path $distDir 'SqlDbStat-ssms22.vsix'
Copy-Item $built.FullName $target -Force
Write-Host "`nBuilt $target" -ForegroundColor Green
