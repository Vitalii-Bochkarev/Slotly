param([switch]$Postgres)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$previousPostgresFlag = $env:SLOTLY_RUN_POSTGRES_TESTS
Push-Location $projectRoot
try {
    # Каждый запуск получает собственный каталог: старые XML не смешиваются с новым результатом.
    $coverageDirectory = Join-Path $projectRoot ('artifacts/coverage/' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    $env:SLOTLY_RUN_POSTGRES_TESTS = if ($Postgres) { '1' } else { '0' }
    dotnet test Slotly.Tests/Slotly.Tests.csproj --no-restore -m:1 -p:UseSharedCompilation=false --collect 'XPlat Code Coverage' --settings coverage.runsettings --results-directory (Join-Path $coverageDirectory 'unit')
    $unitExitCode = $LASTEXITCODE
    dotnet test Slotly.IntegrationTests/Slotly.IntegrationTests.csproj --no-restore -m:1 -p:UseSharedCompilation=false --collect 'XPlat Code Coverage' --settings coverage.runsettings --results-directory (Join-Path $coverageDirectory 'integration')
    $integrationExitCode = $LASTEXITCODE
    & (Join-Path $PSScriptRoot 'Summarize-Coverage.ps1') -ResultsDirectory $coverageDirectory
    if ($unitExitCode -ne 0 -or $integrationExitCode -ne 0) {
        throw "Тесты не прошли: unit=$unitExitCode, integration=$integrationExitCode. Частичные XML оставлены в $coverageDirectory."
    }
} finally {
    $env:SLOTLY_RUN_POSTGRES_TESTS = $previousPostgresFlag
    Pop-Location
}
