$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$results = Join-Path ([System.IO.Path]::GetTempPath()) ("localexchange-mail-coverage-" + [Guid]::NewGuid().ToString("N"))
dotnet test --project tests/LocalExchange.MailMcp.McpTests --no-build --results-directory $results --coverlet --coverlet-include '[LocalExchange.MailMcp.Application]*' --coverlet-output-format cobertura
$report = @(Get-ChildItem -LiteralPath $results -Filter 'coverage.cobertura*.xml')
if ($report.Count -ne 1) {
    throw "Expected one Application coverage report in $results."
}
[xml]$coverage = Get-Content -LiteralPath $report[0].FullName
$covered = [int]$coverage.coverage.'lines-covered'
$total = [int]$coverage.coverage.'lines-valid'
if ($total -le 0 -or $covered / $total -le 0.80) {
    throw "Application line coverage must exceed 80%. Covered $covered of $total lines."
}
Write-Output ("Application line coverage: {0:P2} ({1}/{2})" -f ($covered / $total), $covered, $total)
