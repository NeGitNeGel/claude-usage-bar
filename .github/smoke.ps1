# End-to-end check on the classic (Windows 10 style) taskbar of Windows Server 2022.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes, WindowsBase
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class U {
  public struct R { public int L, T, Rt, B; }
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string n);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
}
"@
[void][U]::SetProcessDPIAware()
$none = [NullString]::Value
function Rect($h) { $r = New-Object U+R; [void][U]::GetWindowRect($h, [ref]$r); $r }
function Show($n, $h) { $r = Rect $h; Write-Host "$n handle=$h rect=$($r.L),$($r.T),$($r.Rt),$($r.B)" }

$tray = [U]::FindWindow('Shell_TrayWnd', $none)
if ($tray -eq [IntPtr]::Zero) { Start-Process explorer.exe; Start-Sleep 15; $tray = [U]::FindWindow('Shell_TrayWnd', $none) }
if ($tray -eq [IntPtr]::Zero) { throw 'no taskbar on this runner' }
$rebar = [U]::FindWindowEx($tray, 0, 'ReBarWindow32', $none)
$switch = [U]::FindWindowEx($rebar, 0, 'MSTaskSwWClass', $none)
$list = [U]::FindWindowEx($switch, 0, 'MSTaskListWClass', $none)
$startButton = [U]::FindWindowEx($tray, 0, 'Start', $none)
Show 'taskbar' $tray; Show 'start' $startButton; Show 'tasklist' $list

# A stand-in for the Claude app window.
'using System.Windows.Forms;class P{static void Main(){Application.Run(new Form{Text="stand-in"});}}' | Set-Content fake.cs
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /r:System.Windows.Forms.dll /out:fakeclaude.exe fake.cs
$fake = Start-Process .\fakeclaude.exe -PassThru
$app = Start-Process .\ClaudeUsageBar.exe -ArgumentList '--watch', 'fakeclaude.exe' -PassThru
Start-Sleep 20
$bar = [U]::FindWindow($none, 'Claude Usage Bar')
Show 'gauge' $bar

$screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$shot = New-Object System.Drawing.Bitmap $screen.Width, 120
[System.Drawing.Graphics]::FromImage($shot).CopyFromScreen(0, $screen.Height - 120, 0, 0, $shot.Size)
$shot.Save("$PWD\taskbar.png")

$visible = [U]::IsWindowVisible($bar)
$g = Rect $bar; $s = Rect $startButton; $t = Rect $tray; $l = Rect $list
Add-Type -AssemblyName UIAutomationClientsideProviders
[Windows.Automation.ClientSettings]::RegisterClientSideProviderAssembly([UIAutomationClientsideProviders.UIAutomationClientSideProviders].Assembly.GetName())
$items = [Windows.Automation.AutomationElement]::FromHandle($list).FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition)
$buttons = @($items | Where-Object { $r = $_.Current.BoundingRectangle; $r.Width -gt 0 -and $r.Width -lt 200 })
$items | ForEach-Object { Write-Host "  item $($_.Current.ControlType.ProgrammaticName) $($_.Current.BoundingRectangle)" }
$lastRight = ($buttons | ForEach-Object { $_.Current.BoundingRectangle.Right } | Measure-Object -Maximum).Maximum
Write-Host "buttons=$($buttons.Count) lastRight=$lastRight"
Stop-Process $app.Id, $fake.Id
if (-not $visible) { throw 'gauge is not visible' }
if ($buttons.Count -eq 0) { throw 'no task buttons found' }
if ($g.L -lt $lastRight) { throw 'gauge covers a task button' }
if ($g.L -lt $s.Rt) { throw 'gauge covers the Start button' }
if ($g.Rt -gt $l.Rt) { throw 'gauge covers the notification area' }
if ($g.T -gt $t.T + 4 -or $g.B -lt $t.B - 4) { throw 'gauge is not on the taskbar' }
Write-Host 'smoke test passed'