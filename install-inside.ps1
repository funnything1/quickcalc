# Builds the copy of QuickCalc that can draw INSIDE the Windows search panel and
# installs it to Program Files. Windows only allows that ("UI access") for a signed
# program in Program Files, so this script:
#   1. compiles QuickCalc with QuickCalc.manifest
#   2. signs it with a new self-signed certificate, then deletes the certificate's
#      private key so nothing else can ever be signed with it
#   3. (admin prompt) trusts that certificate on this PC and copies the exe to Program Files
#   4. points the "start at sign-in" entry at the new copy and starts it
# Run it again after changing QuickCalc.cs or AnswerPane.cs. To undo: uninstall-inside.ps1.
#
# -WebSearchOff also turns off web results in Windows search for this user
# (policy DisableSearchBoxSuggestions; takes effect after Explorer restarts or you sign out).
# To turn web results back on, delete that value from
# HKCU\Software\Policies\Microsoft\Windows\Explorer (needs admin).
param([switch]$AdminStep, [string]$Staged, [string]$CerFile, [switch]$WebSearchOff)

$certName = "QuickCalc Local Signing"
$dest     = Join-Path $env:ProgramFiles "QuickCalc"

if ($AdminStep) {
    # ---- elevated half ----
    Get-ChildItem Cert:\LocalMachine\Root | Where-Object { $_.Subject -eq "CN=$certName" } | Remove-Item
    Import-Certificate -FilePath $CerFile -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
    Get-Process QuickCalc -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 400
    New-Item -ItemType Directory -Force $dest | Out-Null
    Copy-Item $Staged (Join-Path $dest "QuickCalc.exe") -Force
    if ($WebSearchOff) {
        $policy = "HKCU:\Software\Policies\Microsoft\Windows\Explorer"
        New-Item $policy -Force | Out-Null
        Set-ItemProperty $policy -Name DisableSearchBoxSuggestions -Value 1 -Type DWord
    }
    exit 0
}

$fw    = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$stage = Join-Path $env:LOCALAPPDATA "QuickCalc"
$exe   = Join-Path $stage "QuickCalc.signed.exe"
$cer   = Join-Path $stage "QuickCalc.cer"
New-Item -ItemType Directory -Force $stage | Out-Null

& "$fw\csc.exe" /nologo /optimize+ /target:winexe "/out:$exe" "/win32manifest:$PSScriptRoot\QuickCalc.manifest" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    "/r:$fw\WPF\UIAutomationClient.dll" "/r:$fw\WPF\UIAutomationTypes.dll" "/r:$fw\WPF\WindowsBase.dll" `
    "$PSScriptRoot\QuickCalc.cs" "$PSScriptRoot\AnswerPane.cs"
if ($LASTEXITCODE -ne 0) { throw "Build failed" }

$cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=$certName" `
    -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears(20) -KeyExportPolicy NonExportable
try {
    $sig = Set-AuthenticodeSignature -FilePath $exe -Certificate $cert -HashAlgorithm SHA256
    Export-Certificate -Cert $cert -FilePath $cer | Out-Null
} finally {
    Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -DeleteKey
}
"Signed with certificate $($cert.Thumbprint); private key deleted."

$argList = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -AdminStep -Staged `"$exe`" -CerFile `"$cer`""
if ($WebSearchOff) { $argList += " -WebSearchOff" }
$p =Start-Process powershell -Verb RunAs -WindowStyle Hidden -ArgumentList $argList -PassThru -Wait
if ($p.ExitCode -ne 0) { throw "Admin step failed (exit $($p.ExitCode))" }

$installed = Join-Path $dest "QuickCalc.exe"
"Signature on installed copy: " + (Get-AuthenticodeSignature $installed).Status
Set-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name QuickCalc -Value "`"$installed`""
Start-Process $installed
"Installed and started $installed"
