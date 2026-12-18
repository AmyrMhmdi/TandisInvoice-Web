@echo off
setlocal
chcp 65001 >nul
where pwsh.exe >nul 2>&1
if errorlevel 1 (
  echo خطا: PowerShell 7 در دسترس نیست. هیچ تغییری انجام نشد.
  pause
  exit /b 1
)
pwsh.exe -NoLogo -NoProfile -STA -File "%~dp0tools\TandisInvoice.LocalHost\Stop-TandisWeb.ps1"
set "TANDIS_EXIT=%errorlevel%"
if not "%TANDIS_EXIT%"=="0" pause
exit /b %TANDIS_EXIT%
