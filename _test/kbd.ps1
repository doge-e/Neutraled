param([string]$Keys = "", [int]$DelayMs = 400)
Add-Type -AssemblyName System.Windows.Forms
Start-Sleep -Milliseconds 300
foreach ($k in $Keys.Split('|')) {
    if ($k.Trim() -eq '') { continue }
    switch ($k.Trim().ToUpper()) {
        'RIGHT'  { [System.Windows.Forms.SendKeys]::SendWait("{RIGHT}") }
        'LEFT'   { [System.Windows.Forms.SendKeys]::SendWait("{LEFT}") }
        'DOWN'   { [System.Windows.Forms.SendKeys]::SendWait("{DOWN}") }
        'UP'     { [System.Windows.Forms.SendKeys]::SendWait("{UP}") }
        'ENTER'  { [System.Windows.Forms.SendKeys]::SendWait("{ENTER}") }
        'F5'     { [System.Windows.Forms.SendKeys]::SendWait("{F5}") }
        default  { [System.Windows.Forms.SendKeys]::SendWait($k) }
    }
    Start-Sleep -Milliseconds $DelayMs
}
Write-Output "keys done: $Keys"
