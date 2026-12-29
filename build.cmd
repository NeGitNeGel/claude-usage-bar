@echo off
rem Builds ClaudeUsageBar.exe with the C# compiler that ships with Windows.
cd /d "%~dp0"
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FW%\csc.exe" echo .NET Framework 4 compiler not found: %FW%& exit /b 1
"%FW%\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ "/lib:%FW%\WPF" /r:UIAutomationClient.dll,UIAutomationTypes.dll,WindowsBase.dll,System.Web.Extensions.dll,System.Windows.Forms.dll,System.Drawing.dll /out:ClaudeUsageBar.exe ClaudeUsageBar.cs
