# Undoes install-inside.ps1: removes the Program Files copy and the trusted certificate,
# and points "start at sign-in" back at the plain copy (answer beside the panel).
# Asks for admin rights.
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    Start-Process powershell -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    $plain = Join-Path $env:LOCALAPPDATA "QuickCalc\QuickCalc.exe"
    if (Test-Path $plain) {
        Set-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name QuickCalc -Value "`"$plain`""
        Start-Process $plain
    }
    return
}
Get-Process QuickCalc -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
Remove-Item (Join-Path $env:ProgramFiles "QuickCalc") -Recurse -Force -ErrorAction SilentlyContinue
Get-ChildItem Cert:\LocalMachine\Root | Where-Object { $_.Subject -eq "CN=QuickCalc Local Signing" } | Remove-Item
