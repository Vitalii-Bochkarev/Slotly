$ErrorActionPreference = 'Stop'
# Файл должен сохраняться как UTF-8 с BOM: Windows PowerShell 5.1 без BOM выбирает ANSI,
# и кириллица в строках может превратиться в типографские кавычки и вызвать ложные ошибки скобок.
# Значения конфигурации читаются только в память. Ни git diff/show, ни содержимое JSON не выводятся.
function Read-GitOutput([string[]]$GitArguments) {
    $processInfo = [Diagnostics.ProcessStartInfo]::new('git')
    $processInfo.UseShellExecute = $false
    # Process.Start не наследует Push-Location как обычный вызов Git из PowerShell.
    # Явно выбираем корень проекта, даже если скрипт запущен из другого каталога.
    $processInfo.WorkingDirectory = (Get-Location).ProviderPath
    $processInfo.RedirectStandardOutput = $true
    $processInfo.RedirectStandardError = $true
    $processInfo.StandardOutputEncoding = [Text.Encoding]::UTF8
    $processInfo.StandardErrorEncoding = [Text.Encoding]::UTF8
    # В .NET Framework нет ArgumentList. Arguments требует Windows-экранирования:
    # удваиваем обратные слеши перед кавычкой и перед закрывающей кавычкой аргумента.
    # Shell не используется, а реквизиты никогда не передаются через командную строку.
    $quotedArguments = foreach ($argument in $GitArguments) {
        $escaped = [regex]::Replace($argument, '(\\*)"', '$1$1\"')
        $escaped = [regex]::Replace($escaped, '(\\+)$', '$1$1')
        '"' + $escaped + '"'
    }
    $processInfo.Arguments = $quotedArguments -join ' '
    $process = $null
    try {
        $process = [Diagnostics.Process]::Start($processInfo)
        # Оба канала читаются параллельно: заполненный stderr не должен заблокировать Git.
        # Его текст подавляется, потому что сообщения внешней программы могут содержать чувствительные данные.
        $outputTask = $process.StandardOutput.ReadToEndAsync()
        $errorTask = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $output = $outputTask.GetAwaiter().GetResult()
        [void]$errorTask.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 0) { throw 'Не удалось прочитать метаданные Git. Содержимое не выводилось.' }
        return $output
    } finally {
        if ($null -ne $process) { $process.Dispose() }
    }
}
function Has-ConnectionPassword([string]$Content) {
    # Проверяется формат, а не действительность реквизитов; к PostgreSQL скрипт не подключается.
    return $Content -match '(?i)(?:Host|Server)\s*=' -and $Content -match '(?i)(?:Password|Pwd)\s*=\s*[^;"\s][^;"\r\n]*'
}
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $tracked = (Read-GitOutput @('ls-files', '-z')).Split([char]0, [StringSplitOptions]::RemoveEmptyEntries)
    $configurationPaths = @($tracked | Where-Object { $_ -match '(?i)(appsettings.*\.json|launchSettings\.json|\.config|\.ya?ml|\.env(?:\..*)?|\.runsettings|dotnet-tools\.json)$' })
    $currentFindings = @($configurationPaths | Where-Object {
        (Test-Path -LiteralPath $_) -and (Has-ConnectionPassword ([IO.File]::ReadAllText((Join-Path (Get-Location) $_))))
    })
    $commits = (Read-GitOutput @('rev-list', '--all')).Split("`n", [StringSplitOptions]::RemoveEmptyEntries)
    $findings = [Collections.Generic.List[object]]::new()
    $checkedBlobs = @{}
    foreach ($commit in $commits) {
        $tree = (Read-GitOutput @('ls-tree', '-r', '-z', $commit.Trim())).Split([char]0, [StringSplitOptions]::RemoveEmptyEntries)
        foreach ($entry in $tree) {
            if ($entry -notmatch '^\d+ blob ([0-9a-f]+)\t(.+)$') { continue }
            $blob = $Matches[1]; $path = $Matches[2]
            if ($path -notmatch '(?i)(\.json|\.config|\.ya?ml|\.env(?:\..*)?|\.cs|\.md|\.ps1|\.props|\.targets|\.runsettings)$') { continue }
            if (-not $checkedBlobs.ContainsKey($blob)) {
                $checkedBlobs[$blob] = Has-ConnectionPassword (Read-GitOutput @('cat-file', 'blob', $blob))
            }
            if ($checkedBlobs[$blob]) { $findings.Add([pscustomobject]@{ Commit = $commit.Trim(); Path = $path; Blob = $blob }) }
        }
    }
    [pscustomobject]@{
        TrackedConfigurationFiles = $configurationPaths
        WorkingTreeFilesWithConnectionPassword = $currentFindings
        ReachableCommitsChecked = $commits.Count
        DistinctTextBlobsChecked = $checkedBlobs.Count
        HistoricalFilesWithConnectionPassword = @($findings.Path | Sort-Object -Unique)
        CommitsWithConnectionPassword = @($findings.Commit | Sort-Object -Unique)
        HistoricalFindingCount = $findings.Count
        Scope = 'Все коммиты локальных refs (--all). Недостижимые объекты, reflog, удалённые серверы и резервные копии не проверялись.'
    } | ConvertTo-Json -Depth 6
} catch {
    # Исключение парсера/процесса не должно случайно включить строку с реквизитами.
    throw 'Проверка секретов не завершена; значения конфигурации и содержимое Git не выводились.'
} finally { Pop-Location }
