@echo off
setlocal
set "FLOOXFLUID_SCR=%~dp0Flooxfluid.scr"
powershell.exe -NoLogo -NoProfile -NonInteractive -Command "$p=New-Object System.Diagnostics.ProcessStartInfo -ArgumentList $env:FLOOXFLUID_SCR,'/s'; $p.UseShellExecute=$false; [void][System.Diagnostics.Process]::Start($p)"
