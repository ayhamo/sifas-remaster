# Runs a player embedded in an off-screen host window (Unity -parentHWND), so a test run never shows a window or takes the
# screen (user 2026-11-21: players blacked out the screen). Frames are byte-identical to a normal windowed run (minstart test).
# Usage: powershell -File hidden_run.ps1 <exe> <timeout s> <width> <height> <args file: one player arg per line>   (exit = the player's, 124 on timeout)
param([string]$Exe, [int]$Timeout, [int]$W, [int]$H, [string]$ArgFile)
$rest = @(Get-Content -LiteralPath $ArgFile -Encoding UTF8)
Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace HR -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int c); [DllImport("user32.dll")] public static extern bool SetWindowPos(System.IntPtr h, System.IntPtr a, int x, int y, int cx, int cy, uint f);'
$f = New-Object System.Windows.Forms.Form
$f.ShowInTaskbar = $false; $f.FormBorderStyle = 'None'; $f.StartPosition = 'Manual'
$f.Location = New-Object System.Drawing.Point(-16000, -16000); $f.ClientSize = New-Object System.Drawing.Size($W, $H)
$hw = $f.Handle
[void][HR.U]::SetWindowPos($hw, [IntPtr]::Zero, -16000, -16000, $W, $H, 0x0010)   # SWP_NOACTIVATE
[void][HR.U]::ShowWindow($hw, 4)                                                    # SW_SHOWNOACTIVATE: off-screen, never focused
$quoted = $rest | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }
$argLine = "-parentHWND $hw delayed " + ($quoted -join ' ')
$p = Start-Process $Exe -ArgumentList $argLine -PassThru
$t0 = Get-Date
while (-not $p.HasExited) {
    [System.Windows.Forms.Application]::DoEvents()
    if (((Get-Date) - $t0).TotalSeconds -gt $Timeout) { $p.Kill(); $f.Close(); exit 124 }
    Start-Sleep -Milliseconds 50
}
$f.Close()
exit $p.ExitCode
