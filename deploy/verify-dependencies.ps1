$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$report = dotnet list package --no-restore --vulnerable --include-transitive --format json
$scanExit = $LASTEXITCODE
$report
if ($scanExit -ne 0) {
    throw "The package scan exited with code $scanExit."
}
$scan = $report | ConvertFrom-Json
$advisories = @($scan.projects.frameworks | ForEach-Object {
    $_.topLevelPackages.vulnerabilities
    $_.transitivePackages.vulnerabilities
} | Where-Object { $null -ne $_ })
if ($advisories.Count -gt 0) {
    throw "Detected $($advisories.Count) package advisory entries."
}
if (-not $scan.projects -or ($scan.logs | Where-Object { $_.level -in @('warning', 'error') })) {
    throw "The scan did not complete cleanly."
}
