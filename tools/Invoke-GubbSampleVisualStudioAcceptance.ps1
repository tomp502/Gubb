[CmdletBinding()]
param(
    [string] $SolutionPath,
    [Parameter(Mandatory)] [string] $ProjectPath,
    [string] $ConfigurationName,
    [string] $LaunchProfile,
    [Parameter(Mandatory)] [string] $StartupSource,
    [Parameter(Mandatory)] [string] $StartupFunction,
    [Parameter(Mandatory)] [int] $StartupLine,
    [Parameter(Mandatory)] [string] $ReadySource,
    [Parameter(Mandatory)] [string] $ReadyFunction,
    [Parameter(Mandatory)] [int] $ReadyLine,
    [Parameter(Mandatory)] [string] $ReceiptDirectory,
    [ValidateRange(1, 300)] [int] $DemoSeconds = 12,
    [ValidateRange(10, 600)] [int] $TimeoutSeconds = 120
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$progIdKey = Get-Item -LiteralPath 'Registry::HKEY_CLASSES_ROOT\VisualStudio.DTE.18.0\CLSID' -ErrorAction Stop
$ideClsid = [string]$progIdKey.GetValue('')
$localServerKey = Get-Item -LiteralPath "Registry::HKEY_CLASSES_ROOT\CLSID\$ideClsid\LocalServer32" -ErrorAction Stop
$localServerCommand = [string]$localServerKey.GetValue('')
if ($localServerCommand -notmatch '^\s*"(?<exe>[^"]+\\devenv\.exe)"') { throw 'Could not resolve the registered VisualStudio.DTE.18.0 devenv.exe path.' }
$devenvPath = $Matches.exe
$interopPath = Join-Path ([IO.Path]::GetDirectoryName($devenvPath)) 'PublicAssemblies/Microsoft.VisualStudio.Interop.dll'
if (-not (Test-Path -LiteralPath $interopPath -PathType Leaf)) { throw "Visual Studio interop metadata not found: $interopPath" }
$referenceDirectory = Join-Path $PSHOME 'ref'
$referenceAssemblies = [Collections.Generic.List[string]]::new()
$interopDirectory = [IO.Path]::GetDirectoryName($interopPath)
foreach ($referencePath in @(
        $interopPath,
        (Join-Path $interopDirectory 'Microsoft.VisualStudio.Imaging.Interop.14.0.DesignTime.dll'),
        (Join-Path $interopDirectory 'stdole.dll'))) {
    if (-not (Test-Path -LiteralPath $referencePath -PathType Leaf)) { throw "Visual Studio interop reference not found: $referencePath" }
    $referenceAssemblies.Add($referencePath)
}
foreach ($referenceName in @('mscorlib.dll', 'netstandard.dll', 'System.dll', 'System.Runtime.dll',
        'System.Runtime.Extensions.dll', 'System.Collections.dll', 'System.Collections.NonGeneric.dll',
        'System.Runtime.InteropServices.dll')) {
    $referencePath = Join-Path $referenceDirectory $referenceName
    if (-not (Test-Path -LiteralPath $referencePath -PathType Leaf)) { throw "PowerShell reference assembly not found: $referencePath" }
    $referenceAssemblies.Add($referencePath)
}
[void][Reflection.Assembly]::LoadFrom($interopPath)
if (-not ('Gubb.SampleAcceptance.DteFacade' -as [type])) {
    Add-Type -ReferencedAssemblies $referenceAssemblies.ToArray() -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using EnvDTE;
using EnvDTE80;

namespace Gubb.SampleAcceptance {
    public sealed class BreakpointSnapshot {
        public string File { get; set; }
        public int FileLine { get; set; }
        public string FunctionName { get; set; }
    }
    public sealed class ProjectConfigurationSnapshot {
        public string Name { get; set; }
        public string Platform { get; set; }
    }
    public sealed class ErrorRowSnapshot {
        public string Description { get; set; }
        public string File { get; set; }
        public int Line { get; set; }
        public string ErrorLevel { get; set; }
    }
    public sealed class ErrorListSnapshot {
        public int ReportedCount { get; set; }
        public int CapturedCount { get; set; }
        public ErrorRowSnapshot[] Items { get; set; }
    }
    public sealed class WindowIdentitySnapshot {
        public IntPtr Handle { get; set; }
        public uint ProcessId { get; set; }
        public string Caption { get; set; }
    }

    // Keep COM dispatch inside this fixed facade; PowerShell receives managed values only.
    public sealed class DteFacade {
        private readonly DTE2 _dte;
        private Project _targetProject;
        private Property _launchProfileProperty;
        private object _originalStartupProjects;
        private string _originalConfiguration;

        public DteFacade(object dte) { _dte = (DTE2)dte; }
        public void ShowMainWindow() { _dte.MainWindow.Visible = true; }
        public WindowIdentitySnapshot ReadMainWindowIdentity() {
            IntPtr handle = _dte.MainWindow.HWnd;
            uint processId;
            if (handle == IntPtr.Zero || GetWindowThreadProcessId(handle, out processId) == 0)
                throw new InvalidOperationException("Could not read the Visual Studio process for its main window.");
            return new WindowIdentitySnapshot { Handle = handle, ProcessId = processId, Caption = _dte.MainWindow.Caption };
        }

        public void OpenSolution(string path) { _dte.Solution.Open(path); }
        public void CreateSolution(string directory, string name) { _dte.Solution.Create(directory, name); }
        public string SolutionFullName { get { return _dte.Solution.FullName; } }
        public int FindLoadedProject(string fullPath) {
            _targetProject = null;
            int matches = 0;
            VisitProjects(_dte.Solution.Projects, fullPath, ref matches);
            return matches;
        }
        public void AddProjectToSolution(string fullPath) { _targetProject = _dte.Solution.AddFromFile(fullPath, false); }
        public string TargetProjectUniqueName { get { return RequireProject().UniqueName; } }
        public void CaptureStartupProjects() {
            _originalStartupProjects = _dte.Solution.SolutionBuild.StartupProjects;
        }
        public void SetTargetStartupProject() {
            _dte.Solution.SolutionBuild.StartupProjects = new[] { TargetProjectUniqueName };
        }
        public string GetActiveConfiguration() {
            string name = _dte.Solution.SolutionBuild.ActiveConfiguration.Name;
            if (_originalConfiguration == null) _originalConfiguration = name;
            return name;
        }
        public void ActivateConfiguration(string name) {
            SolutionConfiguration config = _dte.Solution.SolutionBuild.SolutionConfigurations.Item(name);
            if (config == null) throw new InvalidOperationException("Solution configuration '" + name + "' is unavailable.");
            config.Activate();
        }
        public ProjectConfigurationSnapshot ReadProjectConfiguration() {
            Configuration config = RequireProject().ConfigurationManager.ActiveConfiguration;
            return new ProjectConfigurationSnapshot { Name = config.ConfigurationName, Platform = config.PlatformName };
        }
        public string ReadActiveDebugProfile() {
            _launchProfileProperty = RequireProject().Properties.Item("ActiveDebugProfile");
            if (_launchProfileProperty == null) throw new InvalidOperationException("The project returned no ActiveDebugProfile property.");
            return Convert.ToString(_launchProfileProperty.Value);
        }
        public void WriteActiveDebugProfile(string value) {
            if (_launchProfileProperty == null) throw new InvalidOperationException("ActiveDebugProfile has not been read.");
            _launchProfileProperty.Value = value;
        }
        public void BuildProject(string configuration) {
            _dte.Solution.SolutionBuild.BuildProject(configuration, TargetProjectUniqueName, false);
        }
        public int BuildState { get { return (int)_dte.Solution.SolutionBuild.BuildState; } }
        public int LastBuildInfo { get { return _dte.Solution.SolutionBuild.LastBuildInfo; } }
        public ErrorListSnapshot ReadErrorList() {
            ErrorItems errors = _dte.ToolWindows.ErrorList.ErrorItems;
            int count = errors.Count;
            int captured = Math.Min(count, 200);
            var rows = new ErrorRowSnapshot[captured];
            for (int i = 1; i <= captured; i++) {
                ErrorItem item = errors.Item(i);
                rows[i - 1] = new ErrorRowSnapshot {
                    Description = item.Description,
                    File = item.FileName,
                    Line = item.Line,
                    ErrorLevel = item.ErrorLevel.ToString()
                };
            }
            return new ErrorListSnapshot { ReportedCount = count, CapturedCount = captured, Items = rows };
        }
        public string ReadBuildOutput() {
            OutputWindowPane pane = _dte.ToolWindows.OutputWindow.OutputWindowPanes.Item("Build");
            TextDocument document = pane.TextDocument;
            EditPoint start = document.StartPoint.CreateEditPoint();
            return start.GetText(document.EndPoint);
        }
        public System.Collections.Generic.Dictionary<string, string> ReadRelevantDiagnosticOutput(int maximumPanes, int maximumCharacters) {
            var result = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            OutputWindowPanes panes = _dte.ToolWindows.OutputWindow.OutputWindowPanes;
            for (int i = 1; i <= panes.Count && result.Count < maximumPanes; i++) {
                OutputWindowPane pane = panes.Item(i);
                string name = pane.Name;
                if (name.IndexOf("debug", StringComparison.OrdinalIgnoreCase) < 0 &&
                    name.IndexOf("wsl", StringComparison.OrdinalIgnoreCase) < 0 &&
                    name.IndexOf("linux", StringComparison.OrdinalIgnoreCase) < 0) continue;
                try {
                    TextDocument document = pane.TextDocument;
                    EditPoint end = document.EndPoint.CreateEditPoint();
                    int length = Math.Max(0, document.EndPoint.AbsoluteCharOffset - 1);
                    string text = length <= 0 ? String.Empty : end.GetText(-Math.Min(maximumCharacters, length));
                    result[name] = text;
                }
                catch (Exception error) {
                    string message = error.Message;
                    if (message.Length > 512) message = message.Substring(0, 512);
                    result[name] = "unavailable: " + message;
                }
            }
            return result;
        }
        public BreakpointSnapshot AddFileBreakpoint(string file, int line) {
            Breakpoints created = _dte.Debugger.Breakpoints.Add(
                "", file, line, 1, "", dbgBreakpointConditionType.dbgBreakpointConditionTypeWhenTrue,
                "", "", 0, "", 0, dbgHitCountType.dbgHitCountTypeNone);
            Breakpoint point = created == null || created.Count == 0 ? null : created.Item(created.Count);
            return ReadBreakpoint(point);
        }
        public int CurrentMode { get { return (int)_dte.Debugger.CurrentMode; } }
        public void Go() { _dte.Debugger.Go(false); }
        public void Stop() { _dte.Debugger.Stop(false); }
        public BreakpointSnapshot ReadLastBreakpoint() {
            Breakpoint point = _dte.Debugger.BreakpointLastHit;
            return point == null ? null : ReadBreakpoint(point);
        }
        public string ReadCurrentStackFrameFunction() { return _dte.Debugger.CurrentStackFrame.FunctionName; }
        public void RestoreLaunchProfile(string value) { if (_launchProfileProperty != null) _launchProfileProperty.Value = value; }
        public bool LaunchProfileEquals(string value) { return _launchProfileProperty != null && Convert.ToString(_launchProfileProperty.Value) == value; }
        public void RestoreConfiguration() {
            if (!String.IsNullOrWhiteSpace(_originalConfiguration)) ActivateConfiguration(_originalConfiguration);
        }
        public bool ConfigurationEquals(string value) { return GetActiveConfiguration() == value; }
        public void RestoreStartupProjects() {
            if (_originalStartupProjects != null) _dte.Solution.SolutionBuild.StartupProjects = _originalStartupProjects;
        }
        public void CloseSolutionWithoutSaving() { _dte.Solution.Close(false); }
        public void Quit() { _dte.Quit(); }
        public void ReleaseReferences() {
            Exception profileError = TryReleaseComObject(_launchProfileProperty); _launchProfileProperty = null;
            Exception projectError = TryReleaseComObject(_targetProject); _targetProject = null;
            Exception dteError = TryReleaseComObject(_dte);
            if (profileError != null || projectError != null || dteError != null) {
                var errors = new Exception[3];
                errors[0] = profileError; errors[1] = projectError; errors[2] = dteError;
                var retained = new System.Collections.ArrayList();
                foreach (Exception error in errors) if (error != null) retained.Add(error);
                throw new AggregateException("Releasing Visual Studio DTE references failed.", (Exception[])retained.ToArray(typeof(Exception)));
            }
        }
        public static void ReleaseObject(object value) { ReleaseComObject(value); }

        private Project RequireProject() {
            if (_targetProject == null) throw new InvalidOperationException("No target project is loaded.");
            return _targetProject;
        }
        private void VisitProjects(Projects projects, string fullPath, ref int matches) {
            for (int i = 1; i <= projects.Count; i++) {
                Project project = projects.Item(i);
                if (String.Equals(project.Kind, "{66A26720-8FB5-11D2-AA7E-00C04F688DDE}", StringComparison.OrdinalIgnoreCase)) {
                    VisitProjectItems(project.ProjectItems, fullPath, ref matches);
                } else VisitOneProject(project, fullPath, ref matches);
            }
        }
        private void VisitOneProject(Project project, string fullPath, ref int matches) {
            if (String.Equals(project.Kind, "{66A26720-8FB5-11D2-AA7E-00C04F688DDE}", StringComparison.OrdinalIgnoreCase)) {
                VisitProjectItems(project.ProjectItems, fullPath, ref matches);
                return;
            }
            if (String.Equals(System.IO.Path.GetFullPath(project.FullName), fullPath, StringComparison.OrdinalIgnoreCase)) {
                matches++;
                _targetProject = project;
            }
        }
        private void VisitProjectItems(ProjectItems items, string fullPath, ref int matches) {
            for (int i = 1; i <= items.Count; i++) {
                Project child = items.Item(i).SubProject;
                if (child != null) VisitOneProject(child, fullPath, ref matches);
            }
        }
        private static BreakpointSnapshot ReadBreakpoint(Breakpoint point) {
            return point == null ? null : new BreakpointSnapshot { File = point.File, FileLine = point.FileLine, FunctionName = point.FunctionName };
        }
        private static Exception TryReleaseComObject(object value) {
            try { ReleaseComObject(value); return null; }
            catch (Exception error) { return error; }
        }
        private static void ReleaseComObject(object value) {
            if (value != null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
        }
        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    }
}
'@
}

# EnvDTE contracts: https://learn.microsoft.com/en-us/dotnet/api/envdte.breakpoints.add?view=visualstudiosdk-2022
# https://learn.microsoft.com/en-us/dotnet/api/envdte.debugger.breakpointlasthit?view=visualstudiosdk-2022
# https://learn.microsoft.com/en-us/dotnet/api/envdte.solutionbuild.buildstate?view=visualstudiosdk-2022
# https://learn.microsoft.com/en-us/dotnet/api/envdte.solution.addfromfile?view=visualstudiosdk-2022
# https://learn.microsoft.com/en-us/dotnet/api/envdte.solution.create?view=visualstudiosdk-2022
# https://learn.microsoft.com/en-us/dotnet/api/envdte.solutionbuild.solutionconfigurations?view=visualstudiosdk-2022
# https://learn.microsoft.com/en-us/dotnet/api/envdte.configurationmanager.activeconfiguration?view=visualstudiosdk-2022

function Wait-ForMode($Facade, [int] $ExpectedMode, [int] $TimeoutSeconds) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        try { $mode = [int](Invoke-ComCall { $Facade.CurrentMode }) }
        catch { throw "Debugger CurrentMode observation failed while waiting for mode ${ExpectedMode}: $($_.Exception.Message)" }
        if ($mode -eq $ExpectedMode) { return $true }
        Start-Sleep -Milliseconds 200
    }
    return $false
}

function Get-ProjectFileRestoreResult([string] $Path, [byte[]] $OriginalBytes, [string] $OwnedProfile,
    [bool] $OwnedProfileMutationAttempted, [bool] $IdeRetired) {
    $result = [ordered]@{ restored = $false; action = 'not verified'; conflict = $null }
    try {
        $currentBytes = [IO.File]::ReadAllBytes($Path)
        if (-not $IdeRetired) {
            $result.action = 'project file restoration unavailable until exact owned Visual Studio retirement is verified'
            $result.conflict = 'The file was read, but cleanup and a restored claim were withheld because the owned IDE may still be active.'
            return $result
        }
        if ([Convert]::ToBase64String($currentBytes) -ceq [Convert]::ToBase64String($OriginalBytes)) {
            $result.restored = $true
            $result.action = 'owned Visual Studio retired; project file matches pre-run bytes'
            return $result
        }
        if ($OwnedProfile -ne 'GDI renderer') {
            $result.action = 'project file changed outside the known owned GDI profile case'
            $result.conflict = 'Project file differs from the pre-run snapshot; no known-profile cleanup was attempted.'
            return $result
        }
        if (-not $OwnedProfileMutationAttempted) {
            $result.action = 'project file changed without a profile mutation owned by this run'
            $result.conflict = 'The exact GDI profile cleanup was not authorised because the script did not change the active profile.'
            return $result
        }

        $originalStream = [IO.MemoryStream]::new($OriginalBytes)
        $originalReader = [IO.StreamReader]::new($originalStream, $true)
        $originalText = $originalReader.ReadToEnd()
        $originalReader.Dispose()
        $originalStream.Dispose()
        $currentText = [IO.File]::ReadAllText($Path)
        if (($OriginalBytes.Length -ge 2 -and $OriginalBytes[0] -eq 0xFF -and $OriginalBytes[1] -eq 0xFE) -or
            ($OriginalBytes.Length -ge 2 -and $OriginalBytes[0] -eq 0xFE -and $OriginalBytes[1] -eq 0xFF)) {
            $result.action = 'project file encoding is not supported for exact-line cleanup'
            $result.conflict = 'The known profile line was not removed because the project file is not UTF-8.'
            return $result
        }
        $element = '<ActiveDebugProfile>' + [Security.SecurityElement]::Escape($OwnedProfile) + '</ActiveDebugProfile>'
        if ([regex]::IsMatch($originalText, '(?m)^\s*' + [regex]::Escape($element) + '\s*$')) {
            $result.action = 'pre-run project already contained the selected profile; changed file preserved'
            $result.conflict = 'Project file changed and the selected profile was not a newly introduced known value.'
            return $result
        }
        $pattern = '(?m)^[ \t]*' + [regex]::Escape($element) + '(?:\r?\n|$)'
        $matches = [regex]::Matches($currentText, $pattern)
        if ($matches.Count -ne 1) {
            $result.action = 'project file changed outside the exact known profile insertion'
            $result.conflict = "Expected one exact '$element' line added by the selected GDI profile; found $($matches.Count)."
            return $result
        }
        $candidateText = [regex]::Replace($currentText, $pattern, '', 1)
        if (-not [string]::Equals($candidateText, $originalText, [StringComparison]::Ordinal)) {
            $result.action = 'project file contains additional edits; preserved'
            $result.conflict = 'Removing the exact known profile line would not restore the pre-run project bytes.'
            return $result
        }
        $encoding = [Text.UTF8Encoding]::new($false)
        if ($OriginalBytes.Length -ge 3 -and $OriginalBytes[0] -eq 0xEF -and $OriginalBytes[1] -eq 0xBB -and $OriginalBytes[2] -eq 0xBF) {
            $encoding = [Text.UTF8Encoding]::new($true)
        }
        [IO.File]::WriteAllText($Path, $candidateText, $encoding)
        $verifiedBytes = [IO.File]::ReadAllBytes($Path)
        if ([Convert]::ToBase64String($verifiedBytes) -ceq [Convert]::ToBase64String($OriginalBytes)) {
            $result.restored = $true
            $result.action = 'removed only the exact owned GDI profile line; pre-run bytes verified'
        }
        else {
            $result.action = 'known-line cleanup did not restore exact pre-run bytes'
            $result.conflict = 'Post-write project bytes differ from the pre-run snapshot.'
        }
    }
    catch { $result.action = 'project file state could not be verified'; $result.conflict = $_.Exception.ToString() }
    return $result
}

function Get-DebuggerMode([object] $Facade, [string] $Phase, [int] $ComTimeout = 15) {
    try { return [int](Invoke-ComCall { $Facade.CurrentMode } $ComTimeout) }
    catch { throw "Debugger CurrentMode observation failed during '$Phase': $($_.Exception.Message)" }
}

function Test-OwnedIdeRetired([int] $ProcessId, [DateTime] $StartTime, [int] $TimeoutSeconds = 15) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        $process = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
        if ($null -eq $process) { return $true }
        try { if ($process.StartTime -ne $StartTime) { return $true } }
        catch { return $false }
        Start-Sleep -Milliseconds 200
    }
    return $false
}

function Invoke-ComCall([scriptblock] $Call, [int] $TimeoutSeconds = 15) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        try { return (& $Call) }
        catch {
            $exception = $_.Exception
            while ($null -ne $exception.InnerException -and
                ($exception -is [System.Reflection.TargetInvocationException] -or
                 $exception -is [System.Management.Automation.MethodInvocationException])) {
                $exception = $exception.InnerException
            }
            if ($exception.HResult -ne -2147418111) { throw }
            Start-Sleep -Milliseconds 200
        }
    }
    throw "Visual Studio COM remained busy for $TimeoutSeconds seconds (RPC_E_CALL_REJECTED)."
}

function Wait-ForBreakpoint($Facade, [string] $ExpectedFile, [int] $ExpectedLine,
    [string] $ExpectedFunction, [int] $TimeoutSeconds) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        try { $mode = [int](Invoke-ComCall { $Facade.CurrentMode }) }
        catch { throw "Debugger CurrentMode observation failed while waiting for breakpoint '$ExpectedFunction' at $ExpectedFile`:${ExpectedLine}: $($_.Exception.Message)" }
        if ($mode -eq 2) {
            $lastHit = Invoke-ComCall { $Facade.ReadLastBreakpoint() }
            if ($null -eq $lastHit) { Start-Sleep -Milliseconds 200; continue }
            $file = [IO.Path]::GetFullPath([string]$lastHit.File)
            $line = [int]$lastHit.FileLine
            $functionName = [string]$lastHit.FunctionName
            $sameFunction = $functionName.IndexOf($ExpectedFunction, [StringComparison]::OrdinalIgnoreCase) -ge 0
            if ($sameFunction -and [string]::Equals($file, $ExpectedFile, [StringComparison]::OrdinalIgnoreCase) -and $line -eq $ExpectedLine) { return $true }
            Start-Sleep -Milliseconds 200
            continue
        }
        Start-Sleep -Milliseconds 200
    }
    return $false
}

$solutionFullPath = if ([string]::IsNullOrWhiteSpace($SolutionPath)) { $null } else { [IO.Path]::GetFullPath($SolutionPath) }
$projectFullPath = [IO.Path]::GetFullPath($ProjectPath)
$sourceFullPath = [IO.Path]::GetFullPath($StartupSource)
$readySourceFullPath = [IO.Path]::GetFullPath($ReadySource)
$receiptFullPath = [IO.Path]::GetFullPath($ReceiptDirectory)
if ($null -ne $solutionFullPath -and -not (Test-Path -LiteralPath $solutionFullPath -PathType Leaf)) { throw "Solution not found: $solutionFullPath" }
if (-not (Test-Path -LiteralPath $projectFullPath -PathType Leaf)) { throw "Project not found: $projectFullPath" }
if (-not (Test-Path -LiteralPath $sourceFullPath -PathType Leaf)) { throw "Startup source not found: $sourceFullPath" }
if (-not (Test-Path -LiteralPath $readySourceFullPath -PathType Leaf)) { throw "Ready source not found: $readySourceFullPath" }
if ($StartupLine -lt 1 -or $ReadyLine -lt 1) { throw 'StartupLine and ReadyLine must be positive source lines.' }
if ([string]::Equals($sourceFullPath, $readySourceFullPath, [StringComparison]::OrdinalIgnoreCase) -and $StartupLine -eq $ReadyLine) {
    throw 'Entry and post-initialisation breakpoints must use distinct source lines.'
}
if (-not (Test-Path -LiteralPath $receiptFullPath -PathType Container)) {
    New-Item -ItemType Directory -Path $receiptFullPath | Out-Null
}

$receipt = [ordered]@{
    case = [IO.Path]::GetFileNameWithoutExtension($projectFullPath)
    solution = $solutionFullPath
    project = $projectFullPath
    startupSource = $sourceFullPath
    startupFunction = $StartupFunction
    startupLine = $StartupLine
    readySource = $readySourceFullPath
    readyFunction = $ReadyFunction
    readyLine = $ReadyLine
    ideProgId = 'VisualStudio.DTE.18.0'
    build = 'not started'
    buildSucceeded = $false
    buildFailedProjectCount = $null
    buildOutput = ''
    diagnosticOutputPanes = @{}
    diagnosticOutputCaptureError = $null
    errorListSnapshot = $null
    errorListCaptureError = $null
    buildOutputCaptureError = $null
    errorListSemantics = 'Visual Studio aggregate snapshot after this build; it may contain older diagnostics.'
    requestedConfiguration = $ConfigurationName
    originalConfiguration = $null
    selectedConfiguration = $null
    projectConfiguration = $null
    requestedLaunchProfile = $LaunchProfile
    originalLaunchProfile = $null
    selectedLaunchProfile = $null
    launchProfileSelection = if ([string]::IsNullOrWhiteSpace($LaunchProfile)) { 'ordinary project default' } else { 'not selected' }
    activeLaunchProfileBeforeMutation = $null
    activeLaunchProfileReadback = 'not attempted'
    activeLaunchProfileAfterBuild = $null
    activeLaunchProfileAfterFirstF5 = $null
    diagnosticOutputCapture = 'not attempted'
    projectFileSnapshotSha256 = $null
    projectFileRestored = $false
    projectFileCleanup = 'not attempted'
    projectFileConflict = $null
    launchProfileRestoredBeforeClose = $null
    launchProfileRestored = $null
    configurationRestoredBeforeClose = $null
    configurationRestorationObservation = 'pre-close DTE active-configuration readback'
    postIdeConfigurationState = 'unavailable: DTE is retired before post-exit readback; no persisted .suo state proof is available'
    entryBreakpointHit = $false
    readyBreakpointHit = $false
    firstLaunchObservedRunning = $false
    restartEntryBreakpointHit = $false
    restartReadyBreakpointHit = $false
    restartObservedRunning = $false
    cleanup = 'not attempted'
    solutionClosedWithoutSave = $false
    debuggerStop = 'not attempted'
    applicationClose = 'not verified; debugger Stop terminates the debuggee'
    manualGates = @(
        'Desktop driver or human acceptance must verify the actual window/process identity and application demo interaction.',
        'Normal application close needs a separate acceptance; debugger Stop terminates the debuggee.',
        'Visual layout and appearance need human review.',
        'Error List correction and subsequent recovery need an IDE acceptance witness.'
    )
    errors = [Collections.Generic.List[string]]::new()
    phase = 'initialising'
    failureDebuggerObservation = $null
    startedUtc = [DateTime]::UtcNow.ToString('O')
    finishedUtc = $null
}

$dte = $null
$facade = $null
$ownsDte = $false
$originalSolutionConfiguration = $null
$originalLaunchProfileValue = $null
$projectFileSnapshot = $null
$ownedIdeStartTime = $null
$profileMutationAttempted = $false
$profileLookupError = $null
$temporarySolutionDirectory = $null
try {
    $projectFileSnapshot = [IO.File]::ReadAllBytes($projectFullPath)
    $receipt.projectFileSnapshotSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($projectFileSnapshot)).ToLowerInvariant()
    $processesBefore = @(Get-Process -Name devenv -ErrorAction SilentlyContinue | ForEach-Object Id)
    $dte = New-Object -ComObject VisualStudio.DTE.18.0
    $facade = New-Object Gubb.SampleAcceptance.DteFacade -ArgumentList $dte
    $identity = Invoke-ComCall { $facade.ReadMainWindowIdentity() }
    $windowHandle = [IntPtr]$identity.Handle
    $ideProcessId = [int]$identity.ProcessId
    $receipt.ideProcessId = $ideProcessId
    if ($processesBefore -contains $ideProcessId) { throw "DTE process $ideProcessId pre-existed; refusing to alter or close an existing Visual Studio session." }
    $ownedIdeStartTime = (Get-Process -Id $ideProcessId -ErrorAction Stop).StartTime
    $ownsDte = $true
    Invoke-ComCall { $facade.ShowMainWindow() }
    $receipt.ideCaption = [string]$identity.Caption
    if ($null -ne $solutionFullPath) {
        Invoke-ComCall { $facade.OpenSolution($solutionFullPath) }
        $matchCount = [int](Invoke-ComCall { $facade.FindLoadedProject($projectFullPath) })
        if ($matchCount -ne 1) { throw "Expected one loaded project at '$projectFullPath'; found $matchCount." }
    }
    else {
        $temporarySolutionDirectory = Join-Path ([IO.Path]::GetTempPath()) ("gubb-sample-vs-" + [Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $temporarySolutionDirectory | Out-Null
        Invoke-ComCall { $facade.CreateSolution($temporarySolutionDirectory, 'GubbSampleAcceptance') }
        Invoke-ComCall { $facade.AddProjectToSolution($projectFullPath) }
    }
    $receipt.solution = if ($null -ne $solutionFullPath) { $solutionFullPath } else { [string](Invoke-ComCall { $facade.SolutionFullName }) }
    Invoke-ComCall { $facade.CaptureStartupProjects() }
    Invoke-ComCall { $facade.SetTargetStartupProject() }

    $originalSolutionConfiguration = [string](Invoke-ComCall { $facade.GetActiveConfiguration() })
    $receipt.originalConfiguration = $originalSolutionConfiguration
    if (-not [string]::IsNullOrWhiteSpace($ConfigurationName)) {
        Invoke-ComCall { $facade.ActivateConfiguration($ConfigurationName) }
    }
    $configuration = [string](Invoke-ComCall { $facade.GetActiveConfiguration() })
    $receipt.selectedConfiguration = $configuration
    $projectConfiguration = Invoke-ComCall { $facade.ReadProjectConfiguration() }
    $receipt.projectConfiguration = [ordered]@{
        name = [string]$projectConfiguration.Name
        platform = [string]$projectConfiguration.Platform
    }

    $profileLookupFailed = $false
    try {
        $originalLaunchProfileValue = [string](Invoke-ComCall { $facade.ReadActiveDebugProfile() })
        $receipt.activeLaunchProfileBeforeMutation = $originalLaunchProfileValue
        $receipt.activeLaunchProfileReadback = 'read through the target project ActiveDebugProfile property'
    }
    catch {
        if ($_.Exception.HResult -eq -2147418111) { throw }
        $profileLookupFailed = $true
        $profileLookupError = $_.Exception.Message
        $receipt.activeLaunchProfileReadback = "unavailable: $($_.Exception.Message)"
    }

    if (-not [string]::IsNullOrWhiteSpace($LaunchProfile)) {
        if ($profileLookupFailed) {
            $receipt.launchProfileSelection = "unsupported: project does not expose ActiveDebugProfile ($profileLookupError)"
        }
        if ($profileLookupFailed) { throw "Requested LaunchProfile '$LaunchProfile' is unsupported for this project; skipping F5 rather than testing its default profile." }
        else {
            $receipt.originalLaunchProfile = $originalLaunchProfileValue
            if ($originalLaunchProfileValue -ne $LaunchProfile) {
                $profileMutationAttempted = $true
                Invoke-ComCall { $facade.WriteActiveDebugProfile($LaunchProfile) }
            }
            else { $receipt.launchProfileRestoredBeforeClose = $true }
            $receipt.selectedLaunchProfile = [string](Invoke-ComCall { $facade.ReadActiveDebugProfile() })
            if ($receipt.selectedLaunchProfile -ne $LaunchProfile) { throw "ActiveDebugProfile read back '$($receipt.selectedLaunchProfile)' instead of '$LaunchProfile'." }
            $receipt.launchProfileSelection = 'selected through exposed ActiveDebugProfile property'
        }
    }

    $receipt.phase = 'building selected project configuration'
    Invoke-ComCall { $facade.BuildProject($configuration) }
    # vsBuildStateDone is 3; NotStarted=1 and InProgress=2.
    $buildWatch = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        $buildState = [int](Invoke-ComCall { $facade.BuildState })
        if ($buildState -eq 3) { break }
        if ($buildWatch.Elapsed.TotalSeconds -ge $TimeoutSeconds) { throw "Visual Studio build did not complete in $TimeoutSeconds seconds." }
        Start-Sleep -Milliseconds 250
    }
    $receipt.build = 'completed'
    $receipt.buildFailedProjectCount = [int](Invoke-ComCall { $facade.LastBuildInfo })
    $receipt.buildSucceeded = ($receipt.buildFailedProjectCount -eq 0)
    try {
        $errors = Invoke-ComCall { $facade.ReadErrorList() }
        $rows = foreach ($row in $errors.Items) {
            [ordered]@{ description = $row.Description; file = $row.File; line = $row.Line; errorLevel = $row.ErrorLevel }
        }
        $receipt.errorListSnapshot = [ordered]@{
            reportedCount = $errors.ReportedCount
            capturedCount = $errors.CapturedCount
            items = @($rows)
        }
    }
    catch { $receipt.errorListCaptureError = $_.Exception.ToString() }
    try { $receipt.buildOutput = [string](Invoke-ComCall { $facade.ReadBuildOutput() }) }
    catch { $receipt.buildOutputCaptureError = $_.Exception.ToString() }
    try {
        $panes = Invoke-ComCall { $facade.ReadRelevantDiagnosticOutput(4, 20000) }
        foreach ($name in $panes.Keys) { $receipt.diagnosticOutputPanes[[string]$name] = [string]$panes[$name] }
        $receipt.diagnosticOutputCapture = if ($panes.Count -eq 0) { 'no matching Debug/WSL/Linux output panes were exposed' } else { 'captured bounded Debug/WSL/Linux output panes' }
    }
    catch { $receipt.diagnosticOutputCaptureError = $_.Exception.ToString() }
    if (-not $receipt.buildSucceeded) { throw "Visual Studio build reported $($receipt.buildFailedProjectCount) failed project(s)." }

    try { $receipt.activeLaunchProfileAfterBuild = [string](Invoke-ComCall { $facade.ReadActiveDebugProfile() }) }
    catch { $receipt.activeLaunchProfileReadback = "post-build readback unavailable: $($_.Exception.Message)" }

    $receipt.phase = 'binding entry and post-initialisation breakpoints'
    $entryBreakpoint = Invoke-ComCall { $facade.AddFileBreakpoint($sourceFullPath, $StartupLine) }
    $readyBreakpoint = Invoke-ComCall { $facade.AddFileBreakpoint($readySourceFullPath, $ReadyLine) }
    if ($null -eq $entryBreakpoint -or $null -eq $readyBreakpoint) { throw 'Visual Studio did not create both requested startup breakpoints.' }
    foreach ($check in @(
        @{ Breakpoint = $entryBreakpoint; File = $sourceFullPath; Line = $StartupLine },
        @{ Breakpoint = $readyBreakpoint; File = $readySourceFullPath; Line = $ReadyLine }
    )) {
        $boundFile = [IO.Path]::GetFullPath([string]$check.Breakpoint.File)
        $boundLine = [int]$check.Breakpoint.FileLine
        if (-not [string]::Equals($boundFile, $check.File, [StringComparison]::OrdinalIgnoreCase) -or $boundLine -ne $check.Line) {
            throw "Breakpoint did not bind to the requested source: $boundFile`:$boundLine"
        }
    }

    $receipt.phase = 'first F5 entry breakpoint'
    Invoke-ComCall { $facade.Go() }
    if (-not (Wait-ForBreakpoint $facade $sourceFullPath $StartupLine $StartupFunction $TimeoutSeconds)) { throw 'First F5 launch did not reach the expected entry function and source line before timeout.' }
    $receipt.entryBreakpointHit = $true
    $receipt.phase = 'first F5 post-initialisation breakpoint'
    Invoke-ComCall { $facade.Go() }
    if (-not (Wait-ForBreakpoint $facade $readySourceFullPath $ReadyLine $ReadyFunction $TimeoutSeconds)) { throw 'Startup did not reach the expected post-initialisation function and source line before timeout.' }
    $receipt.readyBreakpointHit = $true
    $receipt.phase = 'first F5 running observation'
    Invoke-ComCall { $facade.Go() }
    if (-not (Wait-ForMode $facade 3 $TimeoutSeconds)) { throw 'First F5 launch did not resume to running mode before timeout.' }
    $receipt.firstLaunchObservedRunning = $true
    try { $receipt.activeLaunchProfileAfterFirstF5 = [string](Invoke-ComCall { $facade.ReadActiveDebugProfile() }) }
    catch { $receipt.activeLaunchProfileReadback = "post-F5 readback unavailable: $($_.Exception.Message)" }
    Start-Sleep -Seconds $DemoSeconds
    if ((Get-DebuggerMode $facade 'first F5 running observation') -ne 3) { throw 'The first debuggee left running mode during its bounded observation interval.' }
    $receipt.phase = 'first F5 debugger stop'
    Invoke-ComCall { $facade.Stop() }
    if (-not (Wait-ForMode $facade 1 $TimeoutSeconds)) { throw 'First debuggee did not return to design mode after debugger Stop.' }
    $receipt.debuggerStop = 'first debuggee terminated; design mode observed'

    $receipt.phase = 'restart entry breakpoint'
    Invoke-ComCall { $facade.Go() }
    if (-not (Wait-ForBreakpoint $facade $sourceFullPath $StartupLine $StartupFunction $TimeoutSeconds)) { throw 'Restart F5 launch did not reach the expected entry function and source line before timeout.' }
    $receipt.restartEntryBreakpointHit = $true
    $receipt.phase = 'restart post-initialisation breakpoint'
    Invoke-ComCall { $facade.Go() }
    if (-not (Wait-ForBreakpoint $facade $readySourceFullPath $ReadyLine $ReadyFunction $TimeoutSeconds)) { throw 'Restart did not reach the expected post-initialisation function and source line before timeout.' }
    $receipt.restartReadyBreakpointHit = $true
    $receipt.phase = 'restart running observation'
    Invoke-ComCall { $facade.Go() }
    if (-not (Wait-ForMode $facade 3 $TimeoutSeconds)) { throw 'Restart did not resume to running mode before timeout.' }
    $receipt.restartObservedRunning = $true
    Start-Sleep -Seconds $DemoSeconds
    if ((Get-DebuggerMode $facade 'restart running observation') -ne 3) { throw 'The restarted debuggee left running mode during its bounded observation interval.' }
    Invoke-ComCall { $facade.Stop() }
    if (-not (Wait-ForMode $facade 1 $TimeoutSeconds)) { throw 'Restarted debuggee did not return to design mode after debugger Stop.' }
    $receipt.debuggerStop = 'both debuggees terminated; design mode observed'
}
catch {
    $receipt.errors.Add($_.Exception.ToString())
    try {
        if ($null -ne $facade) {
            $debuggerMode = $null
            $frameFunction = $null
            $lastHitFile = $null
            $lastHitLine = $null
            $debuggerModeObservationError = $null
            try { $debuggerMode = [int](Invoke-ComCall { $facade.CurrentMode } 2) }
            catch { $debuggerModeObservationError = $_.Exception.Message }
            try { $frameFunction = [string](Invoke-ComCall { $facade.ReadCurrentStackFrameFunction() } 2) } catch { }
            try {
                $lastHit = Invoke-ComCall { $facade.ReadLastBreakpoint() } 2
                if ($null -ne $lastHit) { $lastHitFile = $lastHit.File; $lastHitLine = [int]$lastHit.FileLine }
            } catch { }
            $receipt.failureDebuggerObservation = [ordered]@{
                currentMode = $debuggerMode
                currentModeObservationError = $debuggerModeObservationError
                currentStackFrameFunction = $frameFunction
                breakpointLastHitFile = $lastHitFile
                breakpointLastHitLine = $lastHitLine
            }
        }
    }
    catch { $receipt.failureDebuggerObservation = "unavailable: $($_.Exception.Message)" }
}
finally {
    if ($null -ne $facade) {
        if ($ownsDte) {
            try { if ((Get-DebuggerMode $facade 'cleanup before debugger stop') -ne 1) { Invoke-ComCall { $facade.Stop() } } }
            catch { $receipt.errors.Add("Debugger stop: $($_.Exception.ToString())") }
            try {
                if ($profileMutationAttempted -and $null -ne $originalLaunchProfileValue) {
                    Invoke-ComCall { $facade.RestoreLaunchProfile($originalLaunchProfileValue) }
                    $receipt.launchProfileRestoredBeforeClose = [bool](Invoke-ComCall { $facade.LaunchProfileEquals($originalLaunchProfileValue) })
                    if (-not $receipt.launchProfileRestoredBeforeClose) { $receipt.errors.Add('Launch profile restoration read back a different value before IDE close.') }
                }
            } catch { $receipt.errors.Add("Launch profile restore: $($_.Exception.ToString())") }
            try {
                if (-not [string]::IsNullOrWhiteSpace($originalSolutionConfiguration)) {
                    Invoke-ComCall { $facade.RestoreConfiguration() }
                    $receipt.configurationRestoredBeforeClose = [bool](Invoke-ComCall { $facade.ConfigurationEquals($originalSolutionConfiguration) })
                    if (-not $receipt.configurationRestoredBeforeClose) { $receipt.errors.Add('Solution configuration restoration read back a different value before IDE close.') }
                }
            } catch { $receipt.errors.Add("Solution configuration restore: $($_.Exception.ToString())") }
            try { Invoke-ComCall { $facade.RestoreStartupProjects() } }
            catch { $receipt.errors.Add("Startup project restore: $($_.Exception.ToString())") }
            try {
                $panes = Invoke-ComCall { $facade.ReadRelevantDiagnosticOutput(4, 20000) }
                foreach ($name in $panes.Keys) { $receipt.diagnosticOutputPanes[[string]$name] = [string]$panes[$name] }
                $receipt.diagnosticOutputCapture = if ($panes.Count -eq 0) { 'no matching Debug/WSL/Linux output panes were exposed' } else { 'captured bounded Debug/WSL/Linux output panes' }
            }
            catch { $receipt.diagnosticOutputCaptureError = $_.Exception.ToString() }
            try { Invoke-ComCall { $facade.CloseSolutionWithoutSaving() }; $receipt.solutionClosedWithoutSave = $true }
            catch { $receipt.errors.Add("Solution close without save: $($_.Exception.ToString())") }
            try {
                Invoke-ComCall { $facade.Quit() }
                if ($null -ne $ownedIdeStartTime -and (Test-OwnedIdeRetired $ideProcessId $ownedIdeStartTime)) {
                    $receipt.cleanup = 'owned Visual Studio DTE instance stopped and quit; exact process exit verified'
                }
                else {
                    $receipt.cleanup = 'DTE Quit returned; exact owned Visual Studio process exit was not verified'
                    $receipt.errors.Add('Owned Visual Studio process remained or could not be observed after DTE Quit; post-IDE file cleanup was not allowed.')
                }
            }
            catch { $receipt.errors.Add("DTE Quit: $($_.Exception.ToString())") }
            if ($null -ne $projectFileSnapshot) {
                $ideRetired = $receipt.cleanup -eq 'owned Visual Studio DTE instance stopped and quit; exact process exit verified'
                $fileResult = Get-ProjectFileRestoreResult $projectFullPath $projectFileSnapshot $LaunchProfile $profileMutationAttempted $ideRetired
                $receipt.projectFileRestored = [bool]$fileResult.restored
                $receipt.projectFileCleanup = [string]$fileResult.action
                $receipt.projectFileConflict = $fileResult.conflict
                if (-not $receipt.projectFileRestored) {
                    $receipt.errors.Add("Post-IDE project file verification failed: $($receipt.projectFileCleanup); $($receipt.projectFileConflict)")
                }
                if (-not [string]::IsNullOrWhiteSpace($LaunchProfile)) {
                    $receipt.launchProfileRestored = [bool]($receipt.launchProfileRestoredBeforeClose -and $receipt.projectFileRestored)
                }
            }
        }
        else { $receipt.cleanup = 'existing Visual Studio session left unchanged; no DTE Quit issued' }
        try { Invoke-ComCall { $facade.ReleaseReferences() } }
        catch { $receipt.errors.Add("DTE release: $($_.Exception.ToString())") }
    }
    elseif ($null -ne $dte) {
        try { [Gubb.SampleAcceptance.DteFacade]::ReleaseObject($dte) }
        catch { $receipt.errors.Add("DTE release: $($_.Exception.ToString())") }
    }
    $receipt.finishedUtc = [DateTime]::UtcNow.ToString('O')
    $receiptPath = Join-Path $receiptFullPath ($receipt.case + '.json')
    $receipt | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $receiptPath -Encoding utf8
}

Write-Output $receiptPath
if ($receipt.errors.Count -gt 0) { exit 1 }
