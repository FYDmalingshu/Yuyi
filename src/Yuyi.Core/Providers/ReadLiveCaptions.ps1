param(
    [int]$PollMs = 150
)

$ErrorActionPreference = 'Stop'

try {
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $byId = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
        'CaptionsTextBlock')
    $block = $null
    $deadline = (Get-Date).AddSeconds(12)
    while ($true) {
        try {
            $byClass = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ClassNameProperty,
                'LiveCaptionsDesktopWindow')
            $windows = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $byClass)
            foreach ($window in $windows) {
                $candidate = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $byId)
                if ($null -ne $candidate) { $block = $candidate; break }
            }
            if ($null -eq $block) {
                # Fallback for a different window class in future Windows builds: look for the
                # CaptionsTextBlock id among all top-level windows, without printing any text.
                $all = $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
                foreach ($window in $all) {
                    try {
                        $candidate = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $byId)
                        if ($null -ne $candidate) { $block = $candidate; break }
                    } catch { }
                }
            }
        } catch { }
        if ($null -ne $block) { break }
        if ((Get-Date) -ge $deadline) {
            [Console]::Error.WriteLine('NO_CAPTIONS_BLOCK')
            exit 2
        }
        Start-Sleep -Milliseconds 300
    }

    [Console]::Out.WriteLine('READY')
    [Console]::Out.Flush()
    $last = ''
    while ($true) {
        $name = ''
        try {
            $name = [string]$block.Current.Name
        } catch {
            [Console]::Error.WriteLine('LOST_WINDOW')
            exit 3
        }
        if (-not [string]::Equals($name, $last, [System.StringComparison]::Ordinal)) {
            $last = $name
            $bytes = [System.Text.Encoding]::UTF8.GetBytes($name)
            [Console]::Out.WriteLine([Convert]::ToBase64String($bytes))
            [Console]::Out.Flush()
        }
        Start-Sleep -Milliseconds $PollMs
    }
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
