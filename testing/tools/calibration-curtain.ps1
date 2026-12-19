<#
.SYNOPSIS
  Keeps the PC from idling into the MyASUS OLED Care screen saver (which locks Windows after 30 minutes) during a
  long calibration run, while keeping the OLED panel dark.

.DESCRIPTION
  - Covers every screen with a black, topmost window: on an OLED, black pixels are off, so the panel rests.
  - Every -IntervalSeconds it sends a one-pixel mouse move and moves straight back. The ASUS screen saver measures idle
    time with GetLastInputInfo, which only counts keyboard and mouse input, so this keeps it (and its lock) from starting.
  - Closes on a mouse click or any key, after -MaxMinutes, or when its process is stopped. Nothing in MyASUS or
    Windows is changed: once it closes, OLED Care works as before.

.PARAMETER NoCurtain
  Only keep the PC from idling; don't black out the screens.

.EXAMPLE
  powershell -STA -NoProfile -ExecutionPolicy Bypass -File calibration-curtain.ps1 -MaxMinutes 120
#>
param(
    [int]$IntervalSeconds = 240,
    [int]$MaxMinutes = 150,
    [switch]$NoCurtain
)

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class CurtainInput {
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public MOUSEINPUT mi; }
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    const uint INPUT_MOUSE = 0, MOUSEEVENTF_MOVE = 0x0001;
    static INPUT Move(int dx, int dy) { var i = new INPUT { type = INPUT_MOUSE }; i.mi.dx = dx; i.mi.dy = dy; i.mi.dwFlags = MOUSEEVENTF_MOVE; return i; }
    /// One pixel right and straight back: counts as input, leaves the pointer where it was.
    public static uint Nudge() { var a = new[] { Move(1, 0), Move(-1, 0) }; return SendInput(2, a, Marshal.SizeOf(typeof(INPUT))); }
}
"@

$deadline = (Get-Date).AddMinutes($MaxMinutes)
$forms = New-Object System.Collections.Generic.List[System.Windows.Forms.Form]
$script:closing = $false
function Close-Curtain {
    if ($script:closing) { return }
    $script:closing = $true
    foreach ($f in $forms) { try { $f.Close() } catch {} }
    [System.Windows.Forms.Application]::ExitThread()
}

if (-not $NoCurtain) {
    # A fully transparent cursor, so no lit pointer sits on the black screen.
    $blankCursor = New-Object System.Windows.Forms.Cursor((New-Object System.Drawing.Bitmap 32, 32).GetHicon())
    foreach ($screen in [System.Windows.Forms.Screen]::AllScreens) {
        $f = New-Object System.Windows.Forms.Form
        $f.FormBorderStyle = 'None'
        $f.BackColor = [System.Drawing.Color]::Black
        $f.StartPosition = 'Manual'
        $f.Bounds = $screen.Bounds
        $f.TopMost = $true
        $f.ShowInTaskbar = $false
        $f.Cursor = $blankCursor
        $f.KeyPreview = $true
        $f.Add_KeyDown({ Close-Curtain })
        $f.Add_MouseDown({ Close-Curtain })
        $f.Add_FormClosed({ Close-Curtain })
        $forms.Add($f)
    }
}

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = [Math]::Max(5, $IntervalSeconds) * 1000
$timer.Add_Tick({
    if ((Get-Date) -ge $deadline) { Close-Curtain; return }
    [void][CurtainInput]::Nudge()
})
$timer.Start()
[void][CurtainInput]::Nudge()

if ($forms.Count -gt 0) {
    foreach ($f in $forms) { $f.Show() }
    $forms[0].Activate()
    [System.Windows.Forms.Cursor]::Hide()
}
[System.Windows.Forms.Application]::Run()
$timer.Stop()
