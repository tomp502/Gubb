param(
    [Parameter(Mandatory)]
    [string]$TrxPath,

    [Parameter(Mandatory)]
    [string[]]$RequiredFixture
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $TrxPath -PathType Leaf)) {
    throw "Test result file was not produced: $TrxPath"
}

[xml]$trx = Get-Content -LiteralPath $TrxPath -Raw
$counters = $trx.SelectSingleNode('//*[local-name()="Counters"]')
if ($null -eq $counters -or [int]$counters.GetAttribute('executed') -le 0) {
    throw "Test result file contains no executed tests: $TrxPath"
}

$testClasses = @{}
foreach ($test in $trx.SelectNodes('//*[local-name()="UnitTest"]')) {
    $method = $test.SelectSingleNode('.//*[local-name()="TestMethod"]')
    if ($null -ne $method) {
        $testClasses[$test.GetAttribute('id')] = $method.GetAttribute('className')
    }
}

$passedClasses = @($trx.SelectNodes('//*[local-name()="UnitTestResult"]') |
    Where-Object { $_.GetAttribute('outcome') -ceq 'Passed' } |
    ForEach-Object { $testClasses[$_.GetAttribute('testId')] } |
    Sort-Object -Unique)

foreach ($fixture in $RequiredFixture) {
    if ($fixture -cnotin $passedClasses) {
        throw "Test result file did not pass a test from the required fixture '$fixture': $TrxPath"
    }
}
