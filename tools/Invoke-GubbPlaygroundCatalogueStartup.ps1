[CmdletBinding(DefaultParameterSetName = 'Win32')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Win32')]
    [Parameter(Mandatory, ParameterSetName = 'WSLg')]
    [string] $UiPilotRunnerPath,
    [Parameter(Mandatory, ParameterSetName = 'Win32')][string] $PlaygroundPath,
    [Parameter(Mandatory, ParameterSetName = 'WSLg')][string] $Distribution,
    [Parameter(Mandatory, ParameterSetName = 'WSLg')][string] $LinuxApphostPath,
    [Parameter(Mandatory, ParameterSetName = 'WSLg')][string] $LinuxRelayPath,
    [Parameter(ParameterSetName = 'WSLg')][string] $LinuxApphostProvenancePath,
    [Parameter(ParameterSetName = 'WSLg')][string] $LinuxRelayProvenancePath,
    [string] $ArtifactRoot = (Join-Path $PSScriptRoot 'artifacts/playground-catalogue-startup'),
    [ValidateRange(10, 600)][int] $CaseTimeoutSeconds = 90
)

$ErrorActionPreference = 'Stop'
$isWslg = $PSCmdlet.ParameterSetName -eq 'WSLg'

if ($isWslg) {
    if ([string]::IsNullOrWhiteSpace($Distribution) -or $Distribution.Contains([char]0)) {
        throw 'WSLg requires a named distribution.'
    }
    foreach ($path in @($LinuxApphostPath, $LinuxRelayPath)) {
        if ([string]::IsNullOrWhiteSpace($path) -or -not $path.StartsWith('/') -or $path.Contains([char]0)) {
            throw "WSLg application and relay paths must be absolute Linux paths: $path"
        }
    }
}

$requiredPaths = if ($isWslg) { @($UiPilotRunnerPath) } else { @($UiPilotRunnerPath, $PlaygroundPath) }
foreach ($path in $requiredPaths) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "File not found: $path" }
}

$uiPilotRunner = (Resolve-Path -LiteralPath $UiPilotRunnerPath).Path
$playground = if ($isWslg) { $null } else { (Resolve-Path -LiteralPath $PlaygroundPath).Path }
$cataloguePath = Join-Path $PSScriptRoot '..\samples\Shared\PlaygroundCatalogue.cs'
if (-not (Test-Path -LiteralPath $cataloguePath -PathType Leaf)) { throw "Catalogue source not found: $cataloguePath" }
$cataloguePath = (Resolve-Path -LiteralPath $cataloguePath).Path

# Read the checked-in C# catalogue so this runner does not maintain a second mode list.
$catalogueSource = [System.IO.File]::ReadAllText($cataloguePath)
$cataloguePattern = 'new\("(?<Mode>--[^"\\]+)",\s*"[^"]*",\s*"[^"]*",\s*"(?<Group>[^"]+)",\s*(?<Win32>true|false),\s*(?<Wayland>true|false),'
$catalogueRows = @([regex]::Matches($catalogueSource, $cataloguePattern) | ForEach-Object {
    [pscustomobject]@{
        Mode = $_.Groups['Mode'].Value
        Group = $_.Groups['Group'].Value
        Win32 = $_.Groups['Win32'].Value -ceq 'true'
        Wayland = $_.Groups['Wayland'].Value -ceq 'true'
    }
})
if ($catalogueRows.Count -eq 0) { throw 'No Playground catalogue rows were read from the checked-in C# metadata.' }
$catalogueRowStarts = [regex]::Matches($catalogueSource, '(?m)^\s*new\("--').Count
if ($catalogueRows.Count -ne $catalogueRowStarts) {
    throw "The checked-in Playground catalogue has $catalogueRowStarts row starts, but only $($catalogueRows.Count) rows could be parsed. Refusing an incomplete run."
}
if (@($catalogueRows | Select-Object -ExpandProperty Mode -Unique).Count -ne $catalogueRows.Count) {
    throw 'The checked-in Playground catalogue contains duplicate mode rows.'
}

$excludedModes = @('--app-vulkan', '--two-windows', '--post-result')
$platformLabel = if ($isWslg) { 'Wayland' } else { 'Win32' }
$platformRows = if ($isWslg) {
    @($catalogueRows | Where-Object { $_.Wayland })
} else {
    @($catalogueRows | Where-Object { $_.Win32 })
}
$rows = @($platformRows | Where-Object {
    $_.Group -cne 'redirected' -and $_.Mode -cnotin $excludedModes
} | Sort-Object Mode)
$skippedModes = @($catalogueRows | ForEach-Object {
    if ($isWslg -and -not $_.Wayland) { $reason = 'not supported on Wayland' }
    elseif (-not $isWslg -and -not $_.Win32) { $reason = 'not supported on Win32' }
    elseif ($_.Group -ceq 'redirected') { $reason = 'redirected proof' }
    elseif ($_.Mode -cin $excludedModes) { $reason = 'excluded by catalogue-startup CLI policy' }
    else { $reason = $null }
    if ($null -ne $reason) {
        [pscustomobject]@{ Mode = $_.Mode; Reason = $reason }
    }
})
if ($rows.Count -eq 0) { throw "The checked-in catalogue produced no supported $platformLabel startup modes." }

$runId = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')
$runDirectory = Join-Path $ArtifactRoot $runId
[void] [System.IO.Directory]::CreateDirectory($runDirectory)
$appHash = $null
$appAssemblyPath = $null
$appAssemblyHash = $null
if (-not $isWslg) {
    $appHash = (Get-FileHash -LiteralPath $playground -Algorithm SHA256).Hash.ToLowerInvariant()
    $appAssemblyPath = [System.IO.Path]::ChangeExtension($playground, '.dll')
    $appAssemblyHash = if (Test-Path -LiteralPath $appAssemblyPath -PathType Leaf) {
        (Get-FileHash -LiteralPath $appAssemblyPath -Algorithm SHA256).Hash.ToLowerInvariant()
    } else { $null }
}
$driverHash = (Get-FileHash -LiteralPath $uiPilotRunner -Algorithm SHA256).Hash.ToLowerInvariant()
$driverAssemblyPath = [System.IO.Path]::ChangeExtension($uiPilotRunner, '.dll')
$driverAssemblyHash = if (Test-Path -LiteralPath $driverAssemblyPath -PathType Leaf) {
    (Get-FileHash -LiteralPath $driverAssemblyPath -Algorithm SHA256).Hash.ToLowerInvariant()
} else { $null }
$catalogueHash = (Get-FileHash -LiteralPath $cataloguePath -Algorithm SHA256).Hash.ToLowerInvariant()
$summaryPath = Join-Path $runDirectory 'summary.json'
$encoding = [System.Text.UTF8Encoding]::new($false)
$summary = [ordered]@{
    RunId = $runId
    StartedUtc = [DateTime]::UtcNow.ToString('o')
    Host = if ($isWslg) { 'WSLg' } else { 'Win32' }
    Distribution = if ($isWslg) { $Distribution } else { $null }
    UiPilotRunnerPath = $uiPilotRunner
    UiPilotRunnerSha256 = $driverHash
    UiPilotRunnerAssemblyPath = if ($null -ne $driverAssemblyHash) { $driverAssemblyPath } else { $null }
    UiPilotRunnerAssemblySha256 = $driverAssemblyHash
    PlaygroundPath = $playground
    PlaygroundSha256 = $appHash
    PlaygroundAssemblyPath = if ($null -ne $appAssemblyHash) { $appAssemblyPath } else { $null }
    PlaygroundAssemblySha256 = $appAssemblyHash
    LinuxApphostPath = if ($isWslg) { $LinuxApphostPath } else { $null }
    LinuxApphostSha256 = $null
    LinuxApphostProvenancePath = if ($isWslg) { $LinuxApphostProvenancePath } else { $null }
    LinuxRelayPath = if ($isWslg) { $LinuxRelayPath } else { $null }
    LinuxRelaySha256 = $null
    LinuxRelayProvenancePath = if ($isWslg) { $LinuxRelayProvenancePath } else { $null }
    LinuxBinaryHashStatus = if ($isWslg) { 'not computed on Windows; use the optional provenance paths' } else { $null }
    ProofScope = if ($isWslg) { 'startup and normal close only; no content or input proof' } else { $null }
    CataloguePath = $cataloguePath
    CatalogueSha256 = $catalogueHash
    CatalogueRowCount = $catalogueRows.Count
    SkippedModes = $skippedModes
    CaseTimeoutSeconds = $CaseTimeoutSeconds
    CaseCount = $rows.Count
    ExcludedModes = $excludedModes
    Passed = 0
    Failed = 0
    StoppedForHeldCaptureSafetyMarker = $false
    StoppedForUnreapedRunner = $false
    StoppedForUnprovenLinuxCleanup = $false
    LinuxCleanupStopReason = $null
    Cases = [System.Collections.Generic.List[object]]::new()
}

function Save-Summary {
    $summary.CompletedUtc = [DateTime]::UtcNow.ToString('o')
    [System.IO.File]::WriteAllText($summaryPath, (ConvertTo-Json -InputObject $summary -Depth 12), $encoding)
}

foreach ($row in $rows) {
    $caseStem = $row.Mode.TrimStart('-')
    $jsonPath = Join-Path $runDirectory "$caseStem.json"
    $stdoutPath = Join-Path $runDirectory "$caseStem.stdout.txt"
    $stderrPath = Join-Path $runDirectory "$caseStem.stderr.txt"
    $stdout = ''
    $stderr = ''
    $exitCode = $null
    $timedOut = $false
    $runnerError = $null
    $receipt = $null
    $receiptJson = ''
    $safetyMarker = $false
    $processStarted = $false
    $runnerProcessStillAlive = $false

    $start = [System.Diagnostics.ProcessStartInfo]::new($uiPilotRunner)
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $arguments = if ($isWslg) {
        @('wslg-catalogue-startup', '--wslg', '--distribution', $Distribution,
            '--app', $LinuxApphostPath, '--relay', $LinuxRelayPath, '--', $row.Mode)
    } else {
        @('catalogue-startup', '--app', $playground, '--', $row.Mode)
    }
    foreach ($argument in $arguments) {
        [void] $start.ArgumentList.Add($argument)
    }

    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $start
    try {
        [void] $process.Start()
        $processStarted = $true
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($CaseTimeoutSeconds * 1000)) {
            $timedOut = $true
            # This handle belongs to the runner started above; do not search for or stop other processes.
            $process.Kill($true)
            $runnerProcessStillAlive = -not $process.WaitForExit(10000)
        }
        if ([System.Threading.Tasks.Task]::WaitAll([System.Threading.Tasks.Task[]]@($stdoutTask, $stderrTask), 10000)) {
            $stdout = $stdoutTask.GetAwaiter().GetResult()
            $stderr = $stderrTask.GetAwaiter().GetResult()
        } else {
            $runnerError = 'The bounded runner process ended without closing both redirected output streams.'
        }
        if (-not $timedOut) { $exitCode = $process.ExitCode }
    } catch {
        $runnerError = $_.Exception.Message
        if ($processStarted -and -not $process.HasExited) {
            $runnerProcessStillAlive = $true
            try {
                $process.Kill($true)
                $runnerProcessStillAlive = -not $process.WaitForExit(10000)
            } catch { }
        }
    } finally {
        $process.Dispose()
    }

    foreach ($line in ($stdout -split "`r?`n")) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        try { $candidate = ConvertFrom-Json -InputObject $line -ErrorAction Stop } catch { continue }
        if ($null -ne $candidate -and $null -ne $candidate.PSObject.Properties['Outcome'] -and
            $null -ne $candidate.PSObject.Properties['Window']) {
            $receipt = $candidate
            $receiptJson = $line
        }
    }
    if ($null -ne $receipt -and $null -ne $receipt.PSObject.Properties['Steps']) {
        $safetyMarker = @($receipt.Steps | Where-Object { $_.Status -ceq 'caption-press-unresolved' }).Count -gt 0
    }

    $linuxCleanupUnproven = $false
    $linuxCleanupReason = $null
    if ($isWslg) {
        if ($timedOut) {
            $linuxCleanupReason = 'The WSLg runner timed out; Linux child retirement is unproven.'
        } elseif ($null -eq $receipt -or $null -eq $receipt.PSObject.Properties['Wslg'] -or $null -eq $receipt.Wslg) {
            $linuxCleanupReason = 'The WSLg receipt needed to prove Linux child retirement is missing.'
        } elseif ($null -eq $receipt.Wslg.PSObject.Properties['TransportExitCode'] -or $receipt.Wslg.TransportExitCode -ne 0) {
            $linuxCleanupReason = 'The WSLg transport did not report a clean exit.'
        } elseif ($null -eq $receipt.Wslg.PSObject.Properties['LinuxChildStatus'] -or $receipt.Wslg.LinuxChildStatus -cne 'Exited') {
            $linuxCleanupReason = 'The WSLg Linux child status does not confirm retirement.'
        } elseif ($null -eq $receipt.PSObject.Properties['CleanupErrors'] -or @($receipt.CleanupErrors).Count -gt 0) {
            $linuxCleanupReason = 'The WSLg receipt omitted clean cleanup or reported cleanup errors.'
        }
        $linuxCleanupUnproven = $null -ne $linuxCleanupReason
    }

    [System.IO.File]::WriteAllText($jsonPath, $receiptJson, $encoding)
    [System.IO.File]::WriteAllText($stdoutPath, $stdout, $encoding)
    [System.IO.File]::WriteAllText($stderrPath, $stderr, $encoding)
    $expectedHosts = if ($isWslg) { @('Wayland', 'WSLg') } else { @('Win32') }
    $passed = -not $timedOut -and -not $linuxCleanupUnproven -and $null -eq $runnerError -and $exitCode -eq 0 -and
        $null -ne $receipt -and $receipt.Outcome -ceq 'passed' -and
        $null -ne $receipt.Window -and $expectedHosts -ccontains $receipt.Window.Host
    $caseResult = [pscustomobject]@{
        Mode = $row.Mode
        Outcome = if ($passed) { 'passed' } else { 'failed' }
        ExitCode = $exitCode
        TimedOut = $timedOut
        RunnerProcessStillAlive = $runnerProcessStillAlive
        RunnerError = $runnerError
        LinuxCleanupUnproven = $linuxCleanupUnproven
        LinuxCleanupReason = $linuxCleanupReason
        ReceiptOutcome = if ($null -ne $receipt) { $receipt.Outcome } else { $null }
        ObservedHost = if ($null -ne $receipt) { $receipt.Window.Host } else { $null }
        HeldCaptureSafetyMarker = $safetyMarker
        JsonPath = $jsonPath
        StdoutPath = $stdoutPath
        StderrPath = $stderrPath
    }
    $summary.Cases.Add($caseResult)
    if ($passed) { $summary.Passed++ } else { $summary.Failed++ }
    if ($linuxCleanupUnproven) {
        $summary.StoppedForUnprovenLinuxCleanup = $true
        $summary.LinuxCleanupStopReason = $linuxCleanupReason
    }
    Save-Summary

    if ($passed) { Write-Host "PASS $($row.Mode)" }
    else { Write-Host "FAIL $($row.Mode) (exit=$exitCode; timeout=$timedOut; receipt=$($caseResult.ReceiptOutcome))" }

    if ($safetyMarker) {
        $summary.StoppedForHeldCaptureSafetyMarker = $true
        $summary.StopMode = $row.Mode
        Save-Summary
        Write-Host "STOP $($row.Mode): unresolved held-capture safety marker found; later modes were not started."
        break
    }
    if ($runnerProcessStillAlive) {
        $summary.StoppedForUnreapedRunner = $true
        $summary.StopMode = $row.Mode
        Save-Summary
        Write-Host "STOP $($row.Mode): the exact runner process tree did not exit after bounded cleanup; later modes were not started."
        break
    }
    if ($linuxCleanupUnproven) {
        $summary.StopMode = $row.Mode
        Save-Summary
        Write-Host "STOP $($row.Mode): $linuxCleanupReason Later modes were not started."
        break
    }
}

Save-Summary
Write-Host "Summary: $summaryPath"
Write-Host "Run ${runId}: $($summary.Passed) passed, $($summary.Failed) failed, $($summary.Cases.Count) of $($summary.CaseCount) attempted."
if ($summary.Failed -gt 0 -or $summary.StoppedForHeldCaptureSafetyMarker -or
    $summary.StoppedForUnreapedRunner -or $summary.StoppedForUnprovenLinuxCleanup) { exit 1 }
