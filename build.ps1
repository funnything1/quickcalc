# Builds QuickCalc.exe into %LOCALAPPDATA%\QuickCalc with the C# compiler that ships with Windows.
$fw  = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$out = Join-Path $env:LOCALAPPDATA "QuickCalc"
New-Item -ItemType Directory -Force $out | Out-Null
Get-Process QuickCalc -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
& "$fw\csc.exe" /nologo /optimize+ /target:winexe "/out:$out\QuickCalc.exe" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    "/r:$fw\WPF\UIAutomationClient.dll" "/r:$fw\WPF\UIAutomationTypes.dll" "/r:$fw\WPF\WindowsBase.dll" `
    "$PSScriptRoot\QuickCalc.cs" "$PSScriptRoot\AnswerPane.cs"
if ($LASTEXITCODE -eq 0) { "Built $out\QuickCalc.exe" }
