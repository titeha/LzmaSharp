<#
.SYNOPSIS
    Прогон бенчмарков Lzma.Core с записью результатов (для запуска владельцем утром).

.DESCRIPTION
    Скрипт ничего не решает сам: он запускает бенчмарки в Release, пишет окружение,
    загрузку CPU на старте/финише, лог каждого кодека и сводку в bench/results/<метка времени>/.
    Результаты потом читает тимлид.

    Почему важна загрузка CPU: замеры под фоновой нагрузкой (LLM и т.п.) недостоверны.
    Скрипт ФИКСИРУЕТ загрузку, чтобы по ней можно было судить о достоверности, и по умолчанию
    предупреждает, если она высокая. Ключ -WaitForIdle ждёт освобождения машины.

    Порядок по договорённости — по одному кодеку за раз, фокус LZMA2. По умолчанию запускается
    только LZMA2; -Codec All прогоняет все кодеки (список ниже).

.PARAMETER Codec
    Lzma2 (по умолчанию), All, либо имя: BZip2, Bcj2, Crypto, Deflate, Ppmd, WinZipAes.

.PARAMETER WaitForIdle
    Ждать, пока загрузка CPU опустится ниже -IdleThreshold, прежде чем начать замеры.

.PARAMETER IdleThreshold
    Порог загрузки CPU (проценты) для -WaitForIdle. По умолчанию 25.

.PARAMETER IdleTimeoutMinutes
    Сколько максимум ждать освобождения. По умолчанию 120. По истечении — замеры всё равно
    запускаются, но в сводке помечается, что ожидание не дождалось idle.

.PARAMETER OutDir
    Каталог результатов. По умолчанию bench/results/<yyyyMMdd-HHmmss>.

.PARAMETER DryRun
    Пройти весь путь (окружение, загрузка CPU, сборка, сводка), но НЕ запускать замеры.
    Для проверки скрипта без нагрузки на машину.

.EXAMPLE
    pwsh -File bench/run-benchmarks.ps1
    # только LZMA2, результаты в bench/results/<метка>/

.EXAMPLE
    pwsh -File bench/run-benchmarks.ps1 -Codec All -WaitForIdle
    # все кодеки, дождаться освобождения машины
#>
[CmdletBinding()]
param(
    [string]$Codec = 'Lzma2',
    [switch]$WaitForIdle,
    [int]$IdleThreshold = 25,
    [int]$IdleTimeoutMinutes = 120,
    [string]$OutDir,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

# Корень репозитория = родитель каталога bench, где лежит этот скрипт.
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
if (-not $OutDir) { $OutDir = Join-Path $repoRoot "bench/results/$stamp" }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

$summaryPath = Join-Path $OutDir 'SUMMARY.md'
$envPath = Join-Path $OutDir 'environment.txt'

function Write-Summary([string]$text) {
    Add-Content -Path $summaryPath -Value $text -Encoding utf8
}

# Загрузка CPU: усреднение по нескольким сэмплам, чтобы не поймать случайный пик.
# Win32_Processor.LoadPercentage не зависит от локали счётчиков производительности
# (Get-Counter '\Processor(_Total)\...' на этой машине недоступен — проверено).
function Get-CpuLoad([int]$samples = 5) {
    $values = @()
    for ($i = 0; $i -lt $samples; $i++) {
        try {
            $c = (Get-CimInstance Win32_Processor -ErrorAction Stop |
                  Measure-Object -Property LoadPercentage -Average).Average
            if ($null -ne $c) { $values += [math]::Round($c, 1) }
        } catch {
            return $null
        }
        Start-Sleep -Milliseconds 700
    }
    if ($values.Count -eq 0) { return $null }
    return [math]::Round(($values | Measure-Object -Average).Average, 1)
}

$allCodecs = @('Lzma2', 'BZip2', 'Bcj2', 'Crypto', 'Deflate', 'Ppmd', 'WinZipAes')
if ($Codec -eq 'All') { $targets = $allCodecs }
else {
    $match = $allCodecs | Where-Object { $_ -ieq $Codec }
    if (-not $match) {
        Write-Host "Неизвестный кодек '$Codec'. Допустимо: $($allCodecs -join ', '), All" -ForegroundColor Red
        exit 2
    }
    $targets = @($match)
}

Write-Host "Результаты будут записаны в: $OutDir" -ForegroundColor Cyan
Write-Host "Кодеки: $($targets -join ', ')" -ForegroundColor Cyan

# --- Окружение ---
$dotnetVersion = (& dotnet --version 2>&1 | Out-String).Trim()
$dotnetRuntimes = (& dotnet --list-runtimes 2>&1 | Out-String).Trim()
$cpuName = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name
$coreCount = (Get-CimInstance Win32_ComputerSystem).NumberOfLogicalProcessors
$osCaption = (Get-CimInstance Win32_OperatingSystem).Caption
$gitHead = (& git rev-parse HEAD 2>&1 | Out-String).Trim()
$gitStatus = (& git status --short 2>&1 | Out-String).Trim()

@(
    "date: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')"
    "repo: $repoRoot"
    "git HEAD: $gitHead"
    "git status: $(if ($gitStatus) { $gitStatus } else { '(чисто)' })"
    "dotnet --version: $dotnetVersion"
    "OS: $osCaption"
    "CPU: $cpuName"
    "logical processors: $coreCount"
    ""
    "dotnet --list-runtimes:"
    $dotnetRuntimes
) | Set-Content -Path $envPath -Encoding utf8

Write-Summary "# Прогон бенчмарков $stamp$(if ($DryRun) { ' (DRYRUN — замеры не выполнялись)' })"
Write-Summary ""
Write-Summary "- Кодек: $($targets -join ', ')"
Write-Summary "- Каталог результатов: ``$OutDir``"
Write-Summary "- git HEAD: ``$gitHead``"
Write-Summary "- dotnet SDK: $dotnetVersion"
Write-Summary "- CPU: $cpuName ($coreCount логических)"
Write-Summary ""
Write-Summary "## Достоверность: загрузка CPU"
Write-Summary ""

# --- Ожидание освобождения машины ---
$idleWaited = $false
$idleTimedOut = $false
if ($WaitForIdle) {
    Write-Host "Ожидание загрузки CPU ниже $IdleThreshold% (таймаут $IdleTimeoutMinutes мин)..." -ForegroundColor Yellow
    $deadline = (Get-Date).AddMinutes($IdleTimeoutMinutes)
    while ($true) {
        $load = Get-CpuLoad
        if ($null -eq $load) { Write-Host 'Не удалось измерить загрузку CPU — ожидание пропущено.' -ForegroundColor Yellow; break }
        Write-Host ("  загрузка CPU: {0}%" -f $load)
        if ($load -lt $IdleThreshold) { $idleWaited = $true; break }
        if ((Get-Date) -ge $deadline) { $idleTimedOut = $true; break }
        Start-Sleep -Seconds 20
    }
}

$loadStart = Get-CpuLoad
$loadStartText = if ($null -eq $loadStart) { 'не измерена' } else { "$loadStart%" }
Write-Summary "- Загрузка CPU на старте: **$loadStartText**"
if ($WaitForIdle) {
    Write-Summary "- Ожидание idle: $(if ($idleWaited) { 'дождалось' } elseif ($idleTimedOut) { 'НЕ дождалось (таймаут)' } else { 'пропущено' })"
}
if ($null -ne $loadStart -and $loadStart -ge 40) {
    Write-Summary "- **ВНИМАНИЕ: высокая фоновая нагрузка на старте — цифры могут быть недостоверны.**"
    Write-Host "ВНИМАНИЕ: загрузка CPU $loadStart% — замеры могут быть недостоверны." -ForegroundColor Red
}
Write-Summary ""
Write-Summary "## Сборка"
Write-Summary ""

# --- Сборка Release (fail fast) ---
$buildLog = Join-Path $OutDir 'build.log'
& dotnet build bench/Lzma.Core.Benchmarks -c Release *>&1 | Tee-Object -FilePath $buildLog | Out-Null
$buildExit = $LASTEXITCODE
Write-Summary "- ``dotnet build bench/Lzma.Core.Benchmarks -c Release`` → код $buildExit (лог ``build.log``)"
if ($buildExit -ne 0) {
    Write-Summary "- **Сборка не удалась — замеры НЕ запускались.**"
    Write-Host "Сборка не удалась (код $buildExit). Смотри $buildLog" -ForegroundColor Red
    exit $buildExit
}
Write-Summary ""
Write-Summary "## Замеры"
Write-Summary ""
Write-Summary "| Кодек | Код выхода | Длительность | Лог |"
Write-Summary "|---|---|---|---|"

# --- Прогон по кодекам ---
$results = @()
foreach ($name in $targets) {
    $logPath = Join-Path $OutDir "$name.log"
    $artifacts = Join-Path $OutDir "artifacts-$name"
    Write-Host ""
    Write-Host "=== $name ===" -ForegroundColor Cyan
    $sw = [System.Diagnostics.Stopwatch]::StartNew()

    if ($DryRun) {
        $sw.Stop()
        Set-Content -Path $logPath -Value "DRYRUN: замеры не запускались (ключ -DryRun)." -Encoding utf8
        Write-Summary "| $name | dryrun | 00:00 | ``$name.log`` |"
        $results += [pscustomobject]@{ Codec = $name; Exit = 0; Duration = 'dryrun' }
        Write-Host "  ${name}: DRYRUN — замеры пропущены"
        continue
    }

    # BenchmarkSwitcher: фильтр по имени класса, артефакты в каталог прогона.
    $benchArgs = @(
        'run', '-c', 'Release', '--project', 'bench/Lzma.Core.Benchmarks', '--no-build', '--',
        '--filter', "*${name}Benchmarks*",
        '--artifacts', $artifacts
    )
    try {
        & dotnet @benchArgs *>&1 | Tee-Object -FilePath $logPath | Out-Null
        $exit = $LASTEXITCODE
    } catch {
        Add-Content -Path $logPath -Value "EXCEPTION: $_" -Encoding utf8
        $exit = 1
    }
    $sw.Stop()
    $dur = '{0:mm\:ss}' -f $sw.Elapsed
    Write-Summary "| $name | $exit | $dur | ``$name.log`` |"
    $results += [pscustomobject]@{ Codec = $name; Exit = $exit; Duration = $dur }
    Write-Host ("  {0}: код {1}, {2}" -f $name, $exit, $dur)
}

$loadEnd = Get-CpuLoad
$loadEndText = if ($null -eq $loadEnd) { 'не измерена' } else { "$loadEnd%" }

Write-Summary ""
Write-Summary "## Итог"
Write-Summary ""
Write-Summary "- Загрузка CPU на финише: **$loadEndText**"
$failed = @($results | Where-Object { $_.Exit -ne 0 })
if ($failed.Count -eq 0) {
    Write-Summary "- Все прогоны завершились с кодом 0."
} else {
    Write-Summary "- **Есть прогоны с ненулевым кодом:** $(($failed | ForEach-Object { $_.Codec }) -join ', '). Смотри их логи."
}
Write-Summary ""
Write-Summary "## Сравнение с базой (для тимлида)"
Write-Summary ""
Write-Summary "База: ``bench/BASELINE.md`` (LZMA2, до оптимизации): Encode 1 МиБ 63.9 мс / 14.68 МБ;"
Write-Summary "Decode 1 МиБ 10.3 мс / 2.32 МБ; Encode 64 МиБ 3912.8 мс / 939.15 МБ; Decode 64 МиБ 659.3 мс / 148.25 МБ."
Write-Summary "Окружение базы: i9-13900F, **.NET 10.0.9**, BenchmarkDotNet 0.15.2, ShortRun (3 прогрева + 3 измерения)."
Write-Summary "Текущий SDK: **$dotnetVersion**. Разница версии runtime сама по себе может сдвинуть цифры —"
Write-Summary "при сравнении это надо учесть и не выдавать за эффект security-изменений."
Write-Summary "Цель прогона: проверить, не внесли ли guard'ы/пределы/остановы вывода (C7/C8/SEC-012/RES-003/C14)"
Write-Summary "регресс производительности."
Write-Summary ""
Write-Summary "Артефакты BenchmarkDotNet (полные таблицы, включая Allocated и Gen0/1/2): ``artifacts-<кодек>/results/``."

Write-Host ""
Write-Host "Готово. Сводка: $summaryPath" -ForegroundColor Green
Write-Host "Загрузка CPU: старт $loadStartText, финиш $loadEndText"
if ($failed.Count -gt 0) { exit 1 } else { exit 0 }
