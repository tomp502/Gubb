[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Windows', 'Linux')][string] $Platform,
    [Parameter(Mandatory)][string] $ArtifactRoot,
    [string[]] $Case,
    [switch] $All,
    [string] $UiPilotRunnerPath,
    [string] $PlaygroundPath,
    [string] $JobsDeskPath,
    [string] $PaintPath,
    [string] $VmRunnerPath,
    [string] $VmStatePath,
    [string] $GuestRoot
)

# Run one shared subset, for example:
#   $runner = 'D:\build\tools\Gubb.UiPilot.Runner.exe'
#   $playground = 'D:\build\samples\Gubb.Playground.Win32.exe'
#   .\tools\Invoke-GubbControlJourneys.ps1 -Platform Windows -All -UiPilotRunnerPath $runner -PlaygroundPath $playground -JobsDeskPath ... -PaintPath ... -ArtifactRoot (Join-Path $env:TEMP 'controls-windows-01')
#   .\tools\Invoke-GubbControlJourneys.ps1 -Platform Linux -Case data-grid-editing,combo-box-popup -VmRunnerPath 'D:\VMs\Gubb-Linux\Control\publish\win\Gubb.VmRunner.exe' -VmStatePath 'D:\VMs\Gubb-Linux\Control\state' -GuestRoot candidate-42 -ArtifactRoot (Join-Path $env:TEMP 'controls-linux-01')
# The Linux guest must have runner/Gubb.UiPilot.Runner under GuestRoot. Upload
# JobsDesk and Paint apphosts with VmRunner's `put --executable` operation.

$ErrorActionPreference = 'Stop'

function Get-UiPilotReceipts([string] $text) {
    foreach ($line in ($text -split "`r?`n")) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        try { $candidate = ConvertFrom-Json -InputObject $line -ErrorAction Stop } catch { continue }
        if ($null -ne $candidate.PSObject.Properties['Outcome'] -and
            $null -ne $candidate.PSObject.Properties['Window'] -and
            $null -ne $candidate.PSObject.Properties['Steps']) {
            $candidate
        }
    }
}

$caseRows = @(
    [pscustomobject]@{ Name = 'data-grid-editing'; App = 'gallery'; Arguments = @('--data-grid-form') }
    [pscustomobject]@{ Name = 'combo-box-popup'; App = 'gallery'; Arguments = @(); LinuxArguments = @('--combo-box') }
    [pscustomobject]@{ Name = 'collections-acceptance'; App = 'gallery'; Arguments = @('--collections-acceptance') }
    [pscustomobject]@{ Name = 'list-view-resize'; App = 'gallery'; Arguments = @('--list-view') }
    [pscustomobject]@{ Name = 'combined-gallery'; App = 'gallery'; Arguments = @('--combined-themes'); WindowsArguments = @('--combined-themes', '--renderer', 'gdi', '--frame', 'gubb') }
    [pscustomobject]@{ Name = 'slider-values'; App = 'gallery'; Arguments = @('--slider-form') }
    [pscustomobject]@{ Name = 'jobs-desk-quantity'; App = 'jobs'; Arguments = @() }
    [pscustomobject]@{ Name = 'paint-actions'; App = 'paint'; Arguments = @() }
    [pscustomobject]@{ Name = 'popup-controls'; App = 'gallery'; Arguments = @('--popup-controls') }
    [pscustomobject]@{ Name = 'data-grid-virtualised-editing'; App = 'gallery'; Arguments = @(); ExpectedOutcomes = @('passed', 'failed') }
    [pscustomobject]@{ Name = 'data-grid-wheel'; App = 'gallery'; Arguments = @('--data-grid-form', '--large') }
    [pscustomobject]@{ Name = 'calendar-date'; App = 'gallery'; Arguments = @('--html-form', '--date-picker-proof') }
    [pscustomobject]@{ Name = 'property-grid-form'; App = 'gallery'; Arguments = @('--property-grid-form', '--test-proof'); ExpectedOutcomes = @('failed') }
    [pscustomobject]@{ Name = 'clipboard-shortcuts'; App = 'gallery'; Arguments = @('--clipboard-form', '--clipboard-shortcuts', '--seed-sentinel') }
)
if ($All -and $null -ne $Case -and $Case.Count -gt 0) { throw 'Use either -All or -Case, not both.' }
if ($All) { $Case = @($caseRows.Name) }
if ($null -eq $Case -or $Case.Count -eq 0) {
    throw 'Select one or more shared UiPilot cases with -Case. No desktop case runs by default.'
}

$unknownCases = @($Case | Where-Object { $_ -cnotin $caseRows.Name })
if ($unknownCases.Count -gt 0) {
    throw "Unknown case name(s): $($unknownCases -join ', ')."
}

$selectedRows = @(
    foreach ($row in $caseRows) {
        if ($Case -ccontains $row.Name) { $row }
    }
)

$runDirectory = [System.IO.Path]::GetFullPath($ArtifactRoot)
if (Test-Path -LiteralPath $runDirectory) {
    throw "Artifact directory already exists: $runDirectory"
}

if ($Platform -eq 'Windows') {
    if ([string]::IsNullOrWhiteSpace($UiPilotRunnerPath) -or
        -not (Test-Path -LiteralPath $UiPilotRunnerPath -PathType Leaf)) {
        throw "Windows runs require an existing UiPilot runner executable: $UiPilotRunnerPath"
    }
    foreach ($row in $selectedRows) {
        $appPath = switch ($row.App) {
            'gallery' { $PlaygroundPath }
            'jobs' { $JobsDeskPath }
            'paint' { $PaintPath }
        }
        if ([string]::IsNullOrWhiteSpace($appPath) -or -not (Test-Path -LiteralPath $appPath -PathType Leaf)) {
            throw "Windows case '$($row.Name)' requires an existing $($row.App) apphost: $appPath"
        }
    }
} else {
    if ([string]::IsNullOrWhiteSpace($VmRunnerPath) -or -not (Test-Path -LiteralPath $VmRunnerPath -PathType Leaf)) {
        throw "Linux runs require an existing Gubb.VmRunner executable: $VmRunnerPath"
    }
    if ([string]::IsNullOrWhiteSpace($VmStatePath)) {
        throw 'Linux runs require -VmStatePath for the private VM state directory.'
    }
    foreach ($stateFile in @('host-state.json', 'credential.bin')) {
        $path = Join-Path $VmStatePath $stateFile
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Linux runs require an existing private VM state file: $path"
        }
    }
    if ([string]::IsNullOrWhiteSpace($GuestRoot)) { throw 'Linux runs require -GuestRoot, the shared guest build directory name.' }
    $guestRootParts = $GuestRoot.Replace('\', '/').Split('/')
    if ([System.IO.Path]::IsPathRooted($GuestRoot) -or $guestRootParts.Count -ne 1 -or
        [string]::IsNullOrWhiteSpace($guestRootParts[0]) -or $guestRootParts[0] -in @('.', '..')) {
        throw '-GuestRoot must be one ordinary directory name beneath the VM transfer root.'
    }
}

$null = New-Item -ItemType Directory -Path $runDirectory
$failures = 0
$results = [System.Collections.Generic.List[object]]::new()

foreach ($row in $selectedRows) {
    $caseDirectory = Join-Path $runDirectory $row.Name
    $null = New-Item -ItemType Directory -Path $caseDirectory
    $stdoutPath = Join-Path $caseDirectory 'stdout.txt'
    $stderrPath = Join-Path $caseDirectory 'stderr.txt'
    $runnerExitCode = -1
    $guestStdoutPath = $null
    $guestStderrPath = $null
    $transportResultPath = $null
    $targetAppPath = $null
    $invocationArguments = @()
    $receiptObjects = @()
    $receiptOutcomes = @()
    $errorText = $null
    $expectedOutcomeProperty = $row.PSObject.Properties['ExpectedOutcomes']
    [string[]]$expectedOutcomes = if ($null -eq $expectedOutcomeProperty) { @('passed') } else { @($expectedOutcomeProperty.Value) }
    $childArguments = @($row.Arguments)
    $platformArguments = $row.PSObject.Properties["$($Platform)Arguments"]
    if ($null -ne $platformArguments) { $childArguments = @($platformArguments.Value) }

    try {
        if ($Platform -eq 'Windows') {
            $appPath = switch ($row.App) {
                'gallery' { $PlaygroundPath }
                'jobs' { $JobsDeskPath }
                'paint' { $PaintPath }
            }
            $targetAppPath = (Resolve-Path -LiteralPath $appPath).Path
            $invocationArguments = @($row.Name, '--app', $targetAppPath)
            if ($childArguments.Count -gt 0) { $invocationArguments += '--'; $invocationArguments += $childArguments }
            $executablePath = (Resolve-Path -LiteralPath $UiPilotRunnerPath).Path
        } else {
            $appDirectory = switch ($row.App) {
                'gallery' { 'gallery/Gubb.Playground.Wayland' }
                'jobs' { 'jobs/Gubb.JobsDesk' }
                'paint' { 'paint/Gubb.Paint' }
            }
            $guestAppPath = "$GuestRoot/$appDirectory"
            $targetAppPath = $guestAppPath
            $vmLogsPath = Join-Path $caseDirectory 'vmrunner'
            $null = New-Item -ItemType Directory -Path $vmLogsPath
            $invocationArguments = @('run', '--state', (Resolve-Path -LiteralPath $VmStatePath).Path,
                '--logs', $vmLogsPath, '--', $row.Name, '--app', $guestAppPath)
            if ($childArguments.Count -gt 0) { $invocationArguments += '--'; $invocationArguments += $childArguments }
            $executablePath = (Resolve-Path -LiteralPath $VmRunnerPath).Path
        }

        $start = [System.Diagnostics.ProcessStartInfo]::new($executablePath)
        $start.UseShellExecute = $false
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        foreach ($argument in $invocationArguments) { [void] $start.ArgumentList.Add($argument) }

        $process = [System.Diagnostics.Process]::new()
        $process.StartInfo = $start
        try {
            if (-not $process.Start()) { throw 'Test runner did not start.' }
            $stdoutTask = $process.StandardOutput.ReadToEndAsync()
            $stderrTask = $process.StandardError.ReadToEndAsync()
            $process.WaitForExit()
            $runnerExitCode = $process.ExitCode
            $stdout = $stdoutTask.GetAwaiter().GetResult()
            $stderr = $stderrTask.GetAwaiter().GetResult()
            [System.IO.File]::WriteAllText($stdoutPath, $stdout, [System.Text.UTF8Encoding]::new($false))
            [System.IO.File]::WriteAllText($stderrPath, $stderr, [System.Text.UTF8Encoding]::new($false))
        } finally {
            $process.Dispose()
        }

        if ($Platform -eq 'Linux') {
            $transportResults = @(Get-ChildItem -LiteralPath $vmLogsPath -Filter '*.runner-result.json' -File)
            if ($transportResults.Count -ne 1) { throw "Expected one VM runner result file; found $($transportResults.Count)." }
            $transportResultPath = $transportResults[0].FullName
            $transportResult = Get-Content -LiteralPath $transportResultPath -Raw | ConvertFrom-Json
            if ($transportResult.status -cne 'completed' -or $transportResult.exitCode -ne 0 -or
                -not $transportResult.cleanupConfirmed -or $transportResult.forcedRetirement -or
                $transportResult.cancelled -or $transportResult.timedOut -or
                $transportResult.stdoutTruncated -or $transportResult.stderrTruncated) {
                throw "VM runner did not report a clean completed process: $($transportResult | ConvertTo-Json -Compress)."
            }

            $guestStdoutFiles = @(Get-ChildItem -LiteralPath $vmLogsPath -Filter '*.stdout.log' -File)
            $guestStderrFiles = @(Get-ChildItem -LiteralPath $vmLogsPath -Filter '*.stderr.log' -File)
            if ($guestStdoutFiles.Count -ne 1 -or $guestStderrFiles.Count -ne 1) {
                throw "Expected one retrieved guest stdout/stderr pair; found $($guestStdoutFiles.Count)/$($guestStderrFiles.Count)."
            }
            $guestStdoutPath = $guestStdoutFiles[0].FullName
            $guestStderrPath = $guestStderrFiles[0].FullName
            $receiptObjects = @(Get-UiPilotReceipts (Get-Content -LiteralPath $guestStdoutPath -Raw))
        } else {
            $receiptObjects = @(Get-UiPilotReceipts $stdout)
        }

        if ($runnerExitCode -ne 0) { throw "Runner exit code was $runnerExitCode." }
        $receiptOutcomes = @($receiptObjects | ForEach-Object { [string]$_.Outcome })
        if ($receiptObjects.Count -eq 0) { throw 'UiPilot stdout contained no receipt with an Outcome.' }
        $uncleanReceipts = @($receiptObjects | Where-Object {
            $_.ChildExitCode -ne 0 -or $_.ForcedTermination -or @($_.CleanupErrors).Count -gt 0
        })
        if ($uncleanReceipts.Count -gt 0) {
            throw "UiPilot reported unclean child shutdown or cleanup in $($uncleanReceipts.Count) receipt(s)."
        }
        $outcomesMatch = $receiptOutcomes.Count -eq $expectedOutcomes.Count
        for ($index = 0; $outcomesMatch -and $index -lt $expectedOutcomes.Count; $index++) {
            $outcomesMatch = $receiptOutcomes[$index] -ceq $expectedOutcomes[$index]
        }
        if (-not $outcomesMatch) {
            throw "UiPilot receipt outcomes were [$($receiptOutcomes -join ', ')]; expected [$($expectedOutcomes -join ', ')] in order."
        }
        Write-Host "PASS $($row.Name) (receipts: $($receiptOutcomes -join ', '))"
    } catch {
        $failures++
        $errorText = $_.Exception.Message
        Write-Host "FAIL $($row.Name): $errorText"
    }

    $result = [pscustomobject]@{
        Case = $row.Name
        Platform = $Platform
        TargetApp = $targetAppPath
        InvocationArguments = @($invocationArguments)
        ExitCode = $runnerExitCode
        ReceiptCount = $receiptOutcomes.Count
        ExpectedReceiptOutcomes = @($expectedOutcomes)
        ReceiptOutcomes = @($receiptOutcomes)
        Passed = $null -eq $errorText
        Error = $errorText
        StdoutPath = $stdoutPath
        StderrPath = $stderrPath
        GuestStdoutPath = $guestStdoutPath
        GuestStderrPath = $guestStderrPath
        TransportResultPath = $transportResultPath
    }
    [System.IO.File]::WriteAllText((Join-Path $caseDirectory 'result.json'),
        (ConvertTo-Json -InputObject $result -Depth 6), [System.Text.UTF8Encoding]::new($false))
    $results.Add($result)
}

[System.IO.File]::WriteAllText((Join-Path $runDirectory 'summary.json'),
    (ConvertTo-Json -InputObject @($results) -Depth 6), [System.Text.UTF8Encoding]::new($false))

if ($failures -gt 0) { exit 1 }
Write-Host "PASS all $($selectedRows.Count) selected $Platform UiPilot journeys. Results: $runDirectory"
