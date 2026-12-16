[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $UiPilotRunnerPath,
    [Parameter(Mandatory)][string] $PlaygroundPath
)

$ErrorActionPreference = 'Stop'
foreach ($path in @($UiPilotRunnerPath, $PlaygroundPath)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "File not found: $path" }
}
$uiPilotRunner = (Resolve-Path -LiteralPath $UiPilotRunnerPath).Path
$playground = (Resolve-Path -LiteralPath $PlaygroundPath).Path
$rendererNames = @{ vulkan = 'Vulkan'; gdi = 'GDI' }
$frameNames = @{ native = 'native'; gubb = 'Gubb-drawn'; frameless = 'frameless' }
$rows = @(
    foreach ($frame in @('native', 'gubb', 'frameless')) {
        foreach ($renderer in @('vulkan', 'gdi')) {
            [pscustomobject]@{
                Label = "$frame / $renderer"
                Case = 'combined-gallery'
                Renderer = $renderer
                Frame = $frame
                Arguments = @('--combined-themes', '--renderer', $renderer, '--frame', $frame)
            }
        }
    }
    foreach ($case in @('win7-caption-actions', 'win7-caption-minimise', 'xp-win7-controls')) {
        foreach ($renderer in @('gdi', 'vulkan')) {
            [pscustomobject]@{
                Label = "$case / $renderer"
                Case = $case
                Renderer = $renderer
                Frame = 'gubb'
                Arguments = @('--combined-themes', '--renderer', $renderer, '--frame', 'gubb')
            }
        }
    }
    foreach ($theme in @('xp-blue', 'windows7')) {
        foreach ($renderer in @('gdi', 'vulkan')) {
            [pscustomobject]@{
                Label = "context-menu-overflow / $theme / $renderer"
                Case = 'context-menu-overflow'
                Renderer = $renderer
                Frame = 'gubb'
                Arguments = @('--context-menu-form', '--short-initial', '--theme', $theme, '--renderer', $renderer)
            }
        }
    }
)
$failures = 0

foreach ($row in $rows) {
    $start = [System.Diagnostics.ProcessStartInfo]::new($uiPilotRunner)
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in @($row.Case, '--app', $playground, '--') + $row.Arguments) {
        [void] $start.ArgumentList.Add($argument)
    }
    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $start
    try {
        [void] $process.Start()
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $runnerExitCode = $process.ExitCode
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        $receipt = $null
        foreach ($line in ($stdout -split "`r?`n")) {
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            try { $candidateReceipt = ConvertFrom-Json -InputObject $line -ErrorAction Stop } catch { continue }
            if ($null -ne $candidateReceipt -and
                $null -ne $candidateReceipt.PSObject.Properties['Outcome'] -and
                $null -ne $candidateReceipt.PSObject.Properties['Window']) {
                $receipt = $candidateReceipt
            }
        }
        $unresolvedCaptionStep = $null
        if ($null -ne $receipt -and $null -ne $receipt.PSObject.Properties['Steps']) {
            $unresolvedCaptionSteps = @($receipt.Steps | Where-Object {
                $_.Status -ceq 'caption-press-unresolved'
            } | Select-Object -First 1)
            if ($unresolvedCaptionSteps.Count -gt 0) { $unresolvedCaptionStep = $unresolvedCaptionSteps[0] }
        }
        if ($null -ne $unresolvedCaptionStep) {
            $failures++
            Write-Host "STOP $($row.Label): the exact caption press remains unresolved; no later desktop row will run."
            Write-Host "Unresolved step: $($unresolvedCaptionStep.Action) / $($unresolvedCaptionStep.Phase) ($($unresolvedCaptionStep.ObservedText))"
            Write-Host ($receipt | ConvertTo-Json -Depth 8 -Compress)
            if ($stderr) { Write-Host $stderr.TrimEnd() }
            break
        }
        $expectedRenderer = $rendererNames[$row.Renderer]
        $expectedFrame = $frameNames[$row.Frame]
        $window = if ($null -ne $receipt) { $receipt.Window } else { $null }
        $exitPassed = $runnerExitCode -eq 0
        $receiptPassed = $null -ne $receipt -and $receipt.Outcome -eq 'passed'
        $hostPassed = $null -ne $window -and $window.Host -eq 'Win32'
        $rendererPassed = $null -ne $window -and $window.Renderer -eq $expectedRenderer
        $framePassed = $null -ne $window -and $window.Frame -eq $expectedFrame
        $valid = [bool]($exitPassed -and $receiptPassed -and $hostPassed -and $rendererPassed -and $framePassed)
        if ($valid) {
            Write-Host "PASS $($row.Label) (Host=$($window.Host), Renderer=$($window.Renderer), Frame=$($window.Frame))"
        } else {
            $failures++
            $observedOutcome = if ($null -ne $receipt) { $receipt.Outcome } else { '<no receipt>' }
            $observedHost = if ($null -ne $window) { $window.Host } else { '<none>' }
            $observedRenderer = if ($null -ne $window) { $window.Renderer } else { '<none>' }
            $observedFrame = if ($null -ne $window) { $window.Frame } else { '<none>' }
            Write-Host "FAIL $($row.Label) (exit=$runnerExitCode; expected Outcome=passed, Host=Win32, Renderer=$expectedRenderer, Frame=$expectedFrame; observed Outcome=$observedOutcome, Host=$observedHost, Renderer=$observedRenderer, Frame=$observedFrame)"
            if ($receipt) { Write-Host ($receipt | ConvertTo-Json -Depth 8 -Compress) }
            if ($stderr) { Write-Host $stderr.TrimEnd() }
            if (-not $receipt -and $stdout) { Write-Host $stdout.TrimEnd() }
        }
    } catch {
        $failures++
        Write-Host "FAIL $($row.Label) ($($_.Exception.Message))"
    } finally {
        $process.Dispose()
    }
}

if ($failures -gt 0) { exit 1 }
Write-Host "PASS all $($rows.Count) catalogue matrix combinations"
