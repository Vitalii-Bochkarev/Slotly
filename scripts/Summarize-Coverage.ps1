param([Parameter(Mandatory)][string]$ResultsDirectory)
$ErrorActionPreference = 'Stop'
function Get-CoverageMetrics($Classes) {
    $lineCount = 0; $coveredLineCount = 0; $branchCount = 0; $coveredBranchCount = 0
    foreach ($line in $Classes.lines.line) {
        $lineCount++
        if ([int]$line.hits -gt 0) { $coveredLineCount++ }
        if ($line.'condition-coverage' -match '\((\d+)/(\d+)\)') {
            $coveredBranchCount += [int]$Matches[1]
            $branchCount += [int]$Matches[2]
        }
    }
    $linePercent = if ($lineCount) { '{0:F2}%' -f (100 * $coveredLineCount / $lineCount) } else { 'N/A' }
    $branchPercent = if ($branchCount) { '{0:F2}%' -f (100 * $coveredBranchCount / $branchCount) } else { 'N/A' }
    return "$linePercent ($coveredLineCount/$lineCount) | $branchPercent ($coveredBranchCount/$branchCount)"
}
$reportLines = [System.Collections.Generic.List[string]]::new()
$reportLines.Add('# Измеренное покрытие')
$reportLines.Add('')
$reportLines.Add('Отчёты показаны отдельно: проценты branch coverage разных запусков не складываются и не объявляются объединённым покрытием.')
$seenCoverageHashes = [System.Collections.Generic.HashSet[string]]::new()
foreach ($coverageFile in Get-ChildItem -LiteralPath $ResultsDirectory -Filter coverage.cobertura.xml -Recurse) {
    # TRX может сохранить побайтовую копию вложения в дополнительном каталоге. Не показываем её второй раз;
    # разные отчёты не объединяем и исходные файлы не удаляем.
    if (-not $seenCoverageHashes.Add((Get-FileHash -LiteralPath $coverageFile.FullName -Algorithm SHA256).Hash)) { continue }
    [xml]$coverageXml = Get-Content -LiteralPath $coverageFile.FullName -Raw
    $reportLines.Add('')
    $scope = if ($coverageFile.FullName -match '[\\/]unit[\\/]') { 'Unit / component tests' } else { 'HTTP / PostgreSQL integration tests' }
    $reportLines.Add("## $scope")
    $reportLines.Add('')
    $reportLines.Add('| Сборка | Line coverage | Branch coverage |')
    $reportLines.Add('| --- | --- | --- |')
    foreach ($package in $coverageXml.coverage.packages.package) {
        $reportLines.Add("| $($package.name) | $(Get-CoverageMetrics $package.classes.class) |")
    }
    $reportLines.Add('')
    $reportLines.Add('| Ключевой компонент | Line coverage | Branch coverage |')
    $reportLines.Add('| --- | --- | --- |')
    # Async-методы лежат в <Method>d__N: считать только родительский класс означало бы скрыть непокрытую логику.
    foreach ($group in ($coverageXml.coverage.packages.package.classes.class | Group-Object -Property { $_.name.Split('/')[0] })) {
        if ($group.Name -match '(BookingRules|BookingService$|AvailabilityCalculator$|AvailabilityService$|ScheduleRules$|Controller$)') {
            $reportLines.Add("| $($group.Name) | $(Get-CoverageMetrics $group.Group) |")
        }
    }
}
$outputPath = Join-Path $ResultsDirectory 'summary.md'
$reportLines | Set-Content -LiteralPath $outputPath -Encoding utf8
Write-Output $outputPath
