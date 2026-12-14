#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Stops and removes UltraChillService and its firewall rule.
#>
$serviceName = "UltraChillService"

if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
    Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $serviceName | Out-Null
    Write-Host "Removed $serviceName." -ForegroundColor Yellow
} else {
    Write-Host "$serviceName is not installed." -ForegroundColor Gray
}

Remove-NetFirewallRule -DisplayName "UltraChill Remote Desktop*" -ErrorAction SilentlyContinue
Write-Host "Cleanup complete." -ForegroundColor Green
