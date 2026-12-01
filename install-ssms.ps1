<#
.SYNOPSIS
    Register (or remove) the SQL DbStat extension in SQL Server Management Studio.

.DESCRIPTION
    SSMS isn't visible to the VSIX installer (which only sees Visual Studio instances),
    so extensions install by dropping the VSIX's contents into SSMS's per-machine
    Extensions folder and restarting SSMS — the same thing SQL Prompt's MSI does under
    the hood. This script extracts the built .vsix there and refreshes the SSMS config.

    Requires an ELEVATED PowerShell (writing under Program Files).

.PARAMETER Version
    SSMS major version to target (21 or 22). Default 22.

.PARAMETER VsixPath
    Path to the built .vsix. Defaults to dist\SqlDbStat-ssms<Version>.vsix.

.PARAMETER Uninstall
    Remove the extension instead of installing.

.EXAMPLE
    # From an elevated PowerShell, after build-all.ps1:
    .\install-ssms.ps1
    .\install-ssms.ps1 -Version 21
    .\install-ssms.ps1 -Uninstall
    # (default is SSMS 22)
#>
[CmdletBinding()]
param(
    [ValidateSet('21','22')] [string] $Version = '22',
    [string] $VsixPath,
    [switch] $Uninstall,
    [string] $SsmsIdeDir
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

# --- elevation check --------------------------------------------------------
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
           ).IsInRole([Security.Principal.WindowsBuiltinRole]::Administrator)
if (-not $isAdmin) {
    throw "This writes under Program Files — run it from an ELEVATED PowerShell (Run as Administrator)."
}

# --- resolve SSMS IDE + Extensions folders ----------------------------------
if (-not $SsmsIdeDir) {
    $SsmsIdeDir = "C:\Program Files\Microsoft SQL Server Management Studio $Version\Release\Common7\IDE"
}
if (-not (Test-Path $SsmsIdeDir)) {
    throw "SSMS $Version IDE folder not found at '$SsmsIdeDir'. Pass -SsmsIdeDir '<path to ...\Common7\IDE>'."
}
$ssmsExe   = Join-Path $SsmsIdeDir 'Ssms.exe'
$extRoot   = Join-Path $SsmsIdeDir 'Extensions'
$extDir    = Join-Path $extRoot 'SqlDbStat'

function Update-SsmsConfig {
    if (Test-Path $ssmsExe) {
        Write-Host "Refreshing SSMS extension cache (Ssms.exe /updateconfiguration)…" -ForegroundColor DarkGray
        try   { Start-Process -FilePath $ssmsExe -ArgumentList '/updateconfiguration' -Wait -WindowStyle Hidden }
        catch { Write-Warning "  /updateconfiguration failed ($($_.Exception.Message)); SSMS will rescan on next start." }
    }
}

# --- uninstall --------------------------------------------------------------
if ($Uninstall) {
    if (Test-Path $extDir) {
        Remove-Item -Recurse -Force $extDir
        Write-Host "Removed $extDir" -ForegroundColor Green
        Update-SsmsConfig
        Write-Host "Restart SSMS to finish removing SQL DbStat." -ForegroundColor Yellow
    } else {
        Write-Host "Nothing to remove — $extDir doesn't exist." -ForegroundColor DarkGray
    }
    return
}

# --- install ----------------------------------------------------------------
if (-not $VsixPath) { $VsixPath = Join-Path $root "dist\SqlDbStat-ssms$Version.vsix" }
if (-not (Test-Path $VsixPath)) {
    throw "VSIX not found at '$VsixPath'. Build it first (.\build-all.ps1) or pass -VsixPath."
}

# Unblock (in case it came from a download) and extract into the Extensions subfolder.
try { Unblock-File -Path $VsixPath -ErrorAction SilentlyContinue } catch {}

if (Test-Path $extDir) { Remove-Item -Recurse -Force $extDir }
New-Item -ItemType Directory -Force -Path $extDir | Out-Null

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::ExtractToDirectory($VsixPath, $extDir)

# The extension DLL + pkgdef must be present for SSMS to load it.
if (-not (Get-ChildItem -Path $extDir -Filter 'SqlDbStat.pkgdef' -Recurse)) {
    Write-Warning "No .pkgdef found in the VSIX — SSMS won't register the package. Check the build output."
}

Write-Host "Installed to $extDir" -ForegroundColor Green
Update-SsmsConfig
Write-Host ""
Write-Host "Done. Restart SSMS $Version, then look under:" -ForegroundColor Yellow
Write-Host "  • Tools ▸ SQL DbStat: Analyze Storage…" -ForegroundColor Yellow
Write-Host "  • right-click a server/database in Object Explorer" -ForegroundColor Yellow
