@echo off
setlocal
set "APP=%LOCALAPPDATA%\Programs\ClaudeUsageBar"
taskkill /im ClaudeUsageBar.exe /f >nul 2>&1 && ping -n 2 127.0.0.1 >nul
reg delete HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v ClaudeUsageBar /f >nul 2>&1
del /q "%APP%\ClaudeUsageBar.exe" "%APP%\settings.txt" 2>nul
echo Uninstalled.
if /i not "%~dp0"=="%APP%\" del /q "%APP%\uninstall.cmd" 2>nul & rmdir "%APP%" 2>nul & exit /b 0
cd /d "%TEMP%"
(goto) 2>nul & del /q "%~f0" & rmdir "%~dp0." 2>nul
