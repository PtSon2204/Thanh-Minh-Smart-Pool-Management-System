param(
    [ValidateSet('All','Unit','Integration','System','Acceptance')][string]$Level = 'All',
    [string]$CaseId,
    [string]$RetryFromTrx,
    [ValidateSet(1,2,3)][int]$Round = 1,
    [switch]$ListTests
)
$ErrorActionPreference = 'Stop'
$taskArguments = @((Join-Path $PSScriptRoot 'Safety.TestCatalog/run_audited.py'), '--level', $Level, '--round', "$Round")
if ($CaseId) { $taskArguments += @('--case-id', $CaseId) }
if ($RetryFromTrx) { $taskArguments += @('--retry-from-trx', (Resolve-Path -LiteralPath $RetryFromTrx).Path) }
if ($ListTests) { $taskArguments += '--list-tests' }
& python @taskArguments
exit $LASTEXITCODE
