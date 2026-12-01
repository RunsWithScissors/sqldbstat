<#
.SYNOPSIS
    Builds the SQL DbStat extension for SSMS 21 and SSMS 22 from the one codebase,
    dropping named .vsix files in .\dist.

.DESCRIPTION
    Uses the SDK-style project (SqlDbStat.Sdk.csproj) by default — it builds under
    both Visual Studio 2022 (v17) and 2026 (v18) and auto-restores. Pass -Legacy to
    build the classic SqlDbStat.csproj instead (only reliable with VS 2022 tooling).

    SSMS 21 runs on the VS 2022 (17.x) shell and SSMS 22 on the VS 2026 (18.x) shell.
    The extension is compiled against the 17.x SDK, which the 18.x shell still loads,
    so the same source builds for both; only the referenced SSMS assemblies differ
    (chosen by /p:SsmsVersion=NN).
    Versions whose SSMS isn't installed are skipped. Override install paths with
    -Ssms21Dir / -Ssms22Dir if needed.

.EXAMPLE
    .\build-all.ps1                     # SDK-style, both versions
    .\build-all.ps1 -Versions 21        # just SSMS 21
    .\build-all.ps1 -Legacy             # classic project (VS 2022)
#>
[CmdletBinding()]
param(
    [ValidateSet('21','22')]
    [string[]] $Versions = @('21','22'),
    [string]   $Configuration = 'Release',
    # -Legacy builds the classic SqlDbStat.csproj (VS 2022 only). Default is SDK-style.
    [switch]   $Legacy,
    [string]   $Ssms21Dir = 'C:\Program Files\Microsoft SQL Server Management Studio 21\Release\Common7\IDE\',
    [string]   $Ssms22Dir = 'C:\Program Files\Microsoft SQL Server Management Studio 22\Release\Common7\IDE\'
)

$ErrorActionPreference = 'Stop'
$root      = Split-Path -Parent $MyInvocation.MyCommand.Path
$projFile  = if ($Legacy) { 'SqlDbStat.csproj' } else { 'SqlDbStat.Sdk.csproj' }
$project   = Join-Path $root "SqlDbStat\$projFile"
$binRoot   = Join-Path $root 'SqlDbStat\bin'
$distDir   = Join-Path $root 'dist'
Write-Host "Project: $projFile$(if($Legacy){' (legacy)'}else{' (SDK-style)'})" -ForegroundColor DarkGray

# --- locate MSBuild ---------------------------------------------------------
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) {
    throw "vswhere.exe not found. Install Visual Studio (2022 or 2026) with the 'Visual Studio extension development' workload."
}
if ($Legacy) {
    # The legacy project needs VS 2022 (v17) tooling; v18 MSBuild can't build it reliably.
    $msbuild = & $vswhere -version '[17.0,18.0)' -requires Microsoft.Component.MSBuild `
                          -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
    if (-not $msbuild) {
        throw "-Legacy needs VS 2022 (v17) MSBuild, which wasn't found. Use the SDK-style build (drop -Legacy), or install VS 2022 with the extension-development workload."
    }
} else {
    # SDK-style builds on any recent MSBuild (VS 2022 or 2026).
    $msbuild = & $vswhere -latest -requires Microsoft.Component.MSBuild `
                          -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
}
if (-not $msbuild) { throw "MSBuild.exe not found via vswhere." }
Write-Host "MSBuild: $msbuild" -ForegroundColor DarkGray

New-Item -ItemType Directory -Force -Path $distDir | Out-Null
$dirFor = @{ '21' = $Ssms21Dir; '22' = $Ssms22Dir }
$results = @()

# A path passed as "/p:Foo=C:\dir\" gets mangled by native arg parsing (the trailing
# \" is read as an escaped quote). Doubling the final backslash makes it survive as one.
function ConvertTo-MsbPath([string]$p) { ($p.TrimEnd('\') + '\\') }

foreach ($v in $Versions) {
    $ssmsDir = $dirFor[$v]
    if (-not (Test-Path $ssmsDir)) {
        Write-Warning "SSMS $v not found at '$ssmsDir' - skipping (pass -Ssms${v}Dir to override)."
        $results += [pscustomobject]@{ Version = $v; Status = 'skipped (not installed)'; Vsix = '' }
        continue
    }

    Write-Host "`n=== Building for SSMS $v ===" -ForegroundColor Cyan
    # -restore ensures packages are present; -t:Rebuild forces a clean compile so the
    # per-version references don't leak between builds. VisualStudioVersion=17.0 keeps
    # the build on the v17 VS SDK even under VS 2026 (v18) MSBuild.
    & $msbuild $project `
        -restore `
        -t:Rebuild `
        /p:Configuration=$Configuration `
        /p:SsmsVersion=$v `
        /p:VisualStudioVersion=17.0 `
        "/p:Ssms21Dir=$(ConvertTo-MsbPath $Ssms21Dir)" `
        "/p:Ssms22Dir=$(ConvertTo-MsbPath $Ssms22Dir)" `
        /v:minimal /nologo
    if ($LASTEXITCODE -ne 0) {
        $results += [pscustomobject]@{ Version = $v; Status = 'BUILD FAILED'; Vsix = '' }
        continue
    }

    # Find the freshly built .vsix (SDK-style emits under bin\<cfg>\net472\, legacy under
    # bin\<cfg>\), newest wins.
    $built = Get-ChildItem -Path $binRoot -Recurse -Filter 'SqlDbStat.vsix' -ErrorAction SilentlyContinue |
             Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $built) {
        $results += [pscustomobject]@{ Version = $v; Status = 'built, .vsix not found'; Vsix = '' }
        continue
    }
    $target = Join-Path $distDir "SqlDbStat-ssms$v.vsix"
    Copy-Item $built.FullName $target -Force
    $results += [pscustomobject]@{ Version = $v; Status = 'ok'; Vsix = $target }
}

Write-Host "`n=== Summary ===" -ForegroundColor Cyan
$results | Format-Table -AutoSize
Write-Host "Output folder: $distDir"
