#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Builds and installs UltraChillService as a hardened Windows Service with automatic restart recovery.
#>
param(
    [string]$InstallDir = "$env:ProgramFiles\UltraChill",
    [int]$Port = 7890
)

$ErrorActionPreference = "Stop"
$dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

$repoRoot = Split-Path -Parent $PSScriptRoot

Write-Host "Publishing UltraChill.App and UltraChill.Service to $InstallDir..." -ForegroundColor Cyan
& $dotnet publish "$repoRoot\src\UltraChill.App\UltraChill.App.csproj" -c Release -o $InstallDir --no-self-contained
& $dotnet publish "$repoRoot\src\UltraChill.Service\UltraChill.Service.csproj" -c Release -o $InstallDir --no-self-contained

$serviceExe = Join-Path $InstallDir "UltraChill.Service.exe"
$serviceName = "UltraChillService"

if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
    Write-Host "Stopping existing $serviceName..." -ForegroundColor Yellow
    Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $serviceName | Out-Null
    Start-Sleep -Seconds 2
}

Write-Host "Creating Windows Service $serviceName (Auto-Start, LocalSystem)..." -ForegroundColor Cyan
sc.exe create $serviceName binPath= "`"$serviceExe`"" start= auto DisplayName= "UltraChill Remote Desktop Watchdog" | Out-Null
sc.exe description $serviceName "Keeps UltraChill remote desktop host active across UAC, lock screen, and unexpected termination." | Out-Null

# Auto-restart after 1 second on any failure (reset failure count never)
sc.exe failure $serviceName reset= 0 actions= restart/1000/restart/1000/restart/1000 | Out-Null

Write-Host "Adding Windows Firewall rule for TCP port $Port (Private/Tailscale)..." -ForegroundColor Cyan
New-NetFirewallRule -DisplayName "UltraChill Remote Desktop ($Port)" -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow -ErrorAction SilentlyContinue | Out-Null

Write-Host "Starting $serviceName..." -ForegroundColor Green
Start-Service -Name $serviceName
Write-Host "Done! UltraChillService is now running and protected." -ForegroundColor Green
