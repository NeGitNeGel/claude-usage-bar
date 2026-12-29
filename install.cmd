@echo off
rem Installs for the current user only. No administrator rights needed.
setlocal
for /f "tokens=3" %%b in ('reg query "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion" /v CurrentBuildNumber') do set "BUILD=%%b"
if %BUILD% LSS 17763 echo Windows 10 ^(1809^) or Windows 11 is required.& goto :fail
set "APP=%LOCALAPPDATA%\Programs\ClaudeUsageBar"
if exist "%~dp0ClaudeUsageBar.cs" call "%~dp0build.cmd" || goto :fail
if not exist "%~dp0ClaudeUsageBar.exe" echo ClaudeUsageBar.exe not found. Extract the whole zip first.& goto :fail
taskkill /im ClaudeUsageBar.exe /f >nul 2>&1 && ping -n 2 127.0.0.1 >nul
if not exist "%APP%" mkdir "%APP%" || goto :fail
copy /y "%~dp0ClaudeUsageBar.exe" "%APP%\" >nul || goto :fail
copy /y "%~dp0uninstall.cmd" "%APP%\" >nul || goto :fail
reg add HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v ClaudeUsageBar /t REG_SZ /d "\"%APP%\ClaudeUsageBar.exe\"" /f >nul || goto :fail
explorer.exe "%APP%\ClaudeUsageBar.exe"
echo Installed to %APP%
echo Open the Claude app to see the gauge.
if not defined CI timeout /t 5 >nul 2>&1
exit /b 0
:fail
echo Installation failed.
if not defined CI pause
exit /b 1
