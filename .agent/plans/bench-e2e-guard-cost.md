# План: end-to-end замер цены security-guard'ов (A/B 1.3.0 ↔ HEAD)

**Создан:** 2026-12-29
**Задача:** `bench-e2e-guard-cost`
**Ветка/база:** `main`, HEAD `bb7297a`; сторона A — тег `core/1.3.0` (`cbdd4f3`)
**Авторизация:** владелец выбрал направление «End-to-end замер цены guard'ов» в чате 2026-12-29 и утвердил
план («Утвердить, выполнить всё сейчас»), маршруты — **7z + ZIP**. Коммиты без явной команды запрещены (AGENTS.md §7) —
коммитов не делалось.
**Текущий микрошаг:** задача завершена (E1–E5 `done`). **Следующее действие:** решение владельца по двум
пунктам вне allowlist — статус раздела 7 `.agent/MANUAL_TASKS.md` и пересъёмка `bench/BASELINE.md`.
**Результат:** `.agent/reports/BENCH_E2E_GUARD_COST_20261229.md` — измеримой цены guard'ов на маршрутах
извлечения по умолчанию не обнаружено (дельты времени −0.2%…+3.5% с несогласованными знаками,
аллокации 7z идентичны 516.61 МиБ, ZIP +0.03%).

---

## Goal

Измерить фактическую цену guard'ов фазы C (C7/C8/SEC-012/RES-003/C14, `ExtractionBudget`, проверки
свободного места / длины пути / reparse-point) на **реальной операции извлечения «архив → файлы на диске»**,
через чередующийся back-to-back A/B между `core/1.3.0` и HEAD, и записать результат с честной границей
достоверности.

Причина: существующие бенчмарки (`bench/Lzma.Core.Benchmarks`) измеряют примитивы кодеков и **не покрывают
маршруты извлечения**, где guard'ы и живут. Прогоны 2026-12-29 это показали
(`.agent/reports/BENCH_RUN_20261229_REPORT.md`, раздел 5).

## Факты, установленные до плана

- `git diff cbdd4f3..HEAD` по measured-коду кодеков пуст, кроме `BZip2/BZip2Decoder.cs` (+109/−6, SEC-012b/c)
  и добавленной перегрузки в `SevenZip/Decoding/SevenZipFolderDecoder.cs`.
- Изменены маршруты, которые бенчмарками не измеряются: `SevenZip/Decoding/*` (7 файлов),
  `SevenZip/Reading/*` (2), `Zip/ZipExtractor.cs`, `Zip/ZipReader.cs`, `Zip/ZipStreamExtractor.cs`,
  новый `src/Lzma.Core/ExtractionBudget.cs`, `Zip/ZipReadOptions.cs`, UI (`LimitWindow`, `AvaloniaLimitPrompt`).
- `SevenZipArchiveDecoder.ExtractToDirectory(ReadOnlySpan<byte>, string, bool = false)` **идентичен**
  по сигнатуре и телу-делегированию в `cbdd4f3` и HEAD → один harness может компилироваться против обеих ревизий.
- В bench-проекте уже есть не-BenchmarkDotNet режимы в `Program.cs` (`ratio`, `verify-deflate`) и образец
  отдельного сценария `RatioReport.cs` — новый сценарий повторяет эту конвенцию.
- `bench/results/` в `.gitignore` — сырые свидетельства не коммитируются.

## E1: факты разведки (выполнено 2026-12-29)

**Диск:** `W:` = DeviceId 4 = **MSI M480 PRO 1TB, NVMe SSD**, NTFS, 86.9 ГБ свободно из 931.5 ГБ.
Быстрый NVMe → запись на диск не должна полностью заглушать стоимость decode, но decode-only вариант
всё равно оставляем как более чувствительный.

**Маршруты для harness'а — сигнатуры идентичны в `cbdd4f3` и HEAD:**

- 7z: `SevenZipArchiveDecoder.ExtractToDirectoryFromStream(Stream archive, SevenZipDecodeOptions options,`
  `string destinationDirectory, bool overwrite = false, IProgress<SevenZipProgress>?, CancellationToken,`
  `IProgress<string>?, Func<string, bool>?)`. Тела различаются (у HEAD `ReadHeader(archive, options, …)`),
  сигнатура — нет.
- ZIP: `ZipStreamReader.ReadCentralDirectory(Stream archive, out ZipStreamEntry[] entries)` +
  `ZipStreamExtractor.ExtractToDirectory(Stream archive, IReadOnlyList<ZipStreamEntry> entries,`
  `string destinationDirectory, bool overwrite = false, IProgress<string>?, CancellationToken,`
  `IProgress<SevenZipProgress>?, byte[]? password)`.
- `SevenZipArchiveDecoder.ExtractToDirectory(ReadOnlySpan<byte>, string, bool)` — идентичен (проверено ранее).
- `SevenZipDecodeOptions.cs` **изменён** (C10a1 opt-in пределы, C14a потолок операции), но
  `SevenZipDecodeOptions.Default` существует в обеих ревизиях → harness использует `Default`,
  то есть меряется поведение **по умолчанию**, без opt-in пределов.

**Создание фикстуры — API идентичен** (`git diff cbdd4f3..HEAD` по `SevenZip/Writing/*`,
`Zip/ZipStreamWriter.cs`, `Zip/ZipStreamReader.cs`, `Zip/ZipWriter.cs` **пуст**):

- 7z: `SevenZipArchiveWriter.BuildArchive(IReadOnlyList<SevenZipArchiveWriterEntry>, SevenZipWriterCompressionMethod |`
  `SevenZipCompressionOptions, out byte[] archive, IProgress<SevenZipProgress>? = null, CancellationToken = default)`;
  `SevenZipArchiveWriterEntry(string Name, byte[] Content, bool IsDirectory = false, uint? WindowsAttributes = null,`
  `DateTime? LastWriteTimeUtc = null)`.
- ZIP: `ZipStreamWriter.Write(IReadOnlyList<ZipStreamingEntry>, Stream output, IProgress<SevenZipProgress>? = null,`
  `CancellationToken = default, IProgress<string>? = null, int maxDegreeOfParallelism = 0, byte[]? password = null)`;
  `ZipStreamingEntry(string Name, long Length, Func<Stream> OpenRead, bool IsDirectory = false)`.

**Следствие:** один файл сценария компилируется против обеих ревизий без правок → основной риск E3 снят.
Конвенция запуска — как у `ratio`/`verify-deflate` в `Program.cs` (до `BenchmarkSwitcher`).

## Constraints

- **AGENTS.md §5–6:** микрошаг = одна причина изменения, ≤2 production-файлов, allowlist; выход за allowlist → `BLOCKED`.
- **Production-код и публичный API не изменяются.** Сценарий живёт только в `bench/`.
- **Шум диска может превышать эффект.** Извлечение пишет реальные файлы; возможна честная итоговая
  формулировка «различие не различимо при данном шуме». Выдавать её за «регресса нет» запрещено (§9).
- **Машина должна быть свободна** (условие владельца): замеры только при низкой загрузке CPU, с фиксацией
  загрузки и паузами на остывание. Гибридный i9-13900F: ориентир — min/median, не среднее при N=3.
- **Фикстура архива создаётся один раз** (сборкой HEAD) и переиспользуется обеими сторонами A/B, чтобы
  входные байты были идентичны. Хранится в gitignored каталоге, по завершении удаляется.
- **Не проверено (закрывается в E1):** сигнатуры `ExtractToDirectoryFromStream`,
  `ZipStreamExtractor.ExtractToDirectory`, `ZipExtractor.ExtractToDirectory` на `cbdd4f3`; API создания
  архива `SevenZipArchiveWriter`; тип/скорость диска `W:`; есть ли готовые .7z-фикстуры в тестах.
- Runtime 10.0.9 (окружение базы `BASELINE.md`) на машине не установлен — A/B проводится на одном и том же
  текущем runtime, поэтому версия runtime в этом замере НЕ конфаундер (в отличие от сравнения с BASELINE).

## Plan

**E1. Разведка и фиксация методики (read-only). — `done` 2026-12-29**
Действие: снять точные сигнатуры нужных API на обеих ревизиях (`git show cbdd4f3:...`), выбрать боевой
маршрут извлечения (файл/поток), установить тип диска `W:`, посмотреть существующие фикстуры в тестах.
Артефакт: раздел «Факты» этого плана пополнен, неизвестные закрыты.
Проверка: каждая сигнатура процитирована из обеих ревизий; вывод `Get-PhysicalDisk`/`fsutil fsinfo` приложен.

**E2. Сценарий E2E в bench-проекте. — `done` 2026-12-29**
Действие: новый `bench/Lzma.Core.Benchmarks/ExtractE2EReport.cs` + режим в `Program.cs`
(`extract-e2e [create|run] [--variant A|B] [--repeats N]`), по образцу `RatioReport`/`verify-deflate`.
Создание фикстуры: 7z (LZMA2) и ZIP (Deflate) объёмом порядка 64–128 МиБ, много файлов разного размера.
Замер: N повторов извлечения в свежий каталог; метрики — wall-clock (min/median/p90), пик WorkingSet,
`GC.GetTotalAllocatedBytes`, число файлов и байт; дополнительно чувствительный вариант «decode-only в память»
(без записи на диск), где эффект guard'ов виднее. Результат — CSV/MD в каталог прогона.
Проверка: `dotnet build bench/Lzma.Core.Benchmarks -c Release` → 0 ошибок; прогон на HEAD возвращает `Ok`;
хеши извлечённых файлов совпадают с исходными (сценарий сверяет сам).

> **Факт выполнения E2:** build 0 ошибок / 0 предупреждений; smoke-прогон (4 МиБ, 16 файлов) — обе стороны `Ok`,
> 0 расхождений хешей. **Отклонения от плана (зафиксированы):** (1) CLI позиционный —
> `extract-e2e <workDir> <variant> [repeats] [sizeMiB] [files]`; (2) вариант «decode-only в память» НЕ реализован —
> не понадобился: аллокации и так измеримы точно (разброс 0.00–0.03%), а in-memory маршруты остались вне scope;
> (3) вместо p90 при N=5 печатается max; (4) добавлен незаписываемый прогрев на маршрут и пауза 1.5 с + `GC.Collect`
> перед каждым замером; (5) фикстуру строит потоковый `SevenZipArchiveWriter.BuildLzma2ArchiveToStream`
> (in-memory `BuildArchive(..., Lzma2, out byte[])` даёт форму, которую потоковый маршрут извлечения отклоняет
> как `InvalidData` — это поймал self-check сценария).

**E3. A/B-стенд. — `done` 2026-12-29**
Действие: `git worktree add` на `cbdd4f3` вне основного дерева (`.agent/worktrees/e2e-130`), копирование в
него **только** файлов сценария из E2, сборка Release обеих сторон.
Проверка: обе сборки 0 ошибок; harness собрался против 1.3.0 **без правок**. Если нужна правка — стоп:
значит API разошёлся, план пересматривается (E2/E3), а не молча правится.

> **Факт выполнения E3:** worktree создан (`.agent/worktrees/` покрыт `.gitignore` → статус основного дерева чист);
> сторона A собралась 0 ошибок (62 предупреждения — существующие в 1.3.0); harness компилируется против 1.3.0
> **без правок** (прогноз E1 подтверждён); сторона A извлекла общую фикстуру с `Ok` и 0 расхождений хешей,
> provenance подтверждён путём `Lzma.Core.dll` из worktree.

**E4. Прогон. — `done` 2026-12-29**
Действие: чередующиеся серии A/B/A/B… (≥5 повторов на сторону), на свободной машине, с фиксацией загрузки
CPU и паузами между сериями; запись в `bench/results/<метка>-e2e/`.
Проверка: коды выхода 0; извлечённые данные идентичны на обеих сторонах (хеши); диапазоны A и B построены
по min/median, а не по одному замеру.

> **Факт выполнения E4:** каталог `bench/results/e2e-ab/`; фикстура 64 МиБ / 128 файлов
> (7z 12 827 095 байт, zip 12 806 854 байт), создана один раз стороной B; серии B1,A1,B2,A2,B3,A3 по 5 повторов
> → N=15 на сторону на маршрут; загрузка CPU перед стартом 6.2%, свободно 86.7 ГБ; все 30 замеров `Ok`,
> 0 расхождений хешей. Серия 1 медленнее ~в 1.5× **у обеих сторон** — состояние машины, учтено парным сравнением.

**E5. Отчёт и уборка. — `done` 2026-12-29**
Действие: `.agent/reports/BENCH_E2E_GUARD_COST_20261229.md` — таблица A/B по каждому маршруту и метрике,
дельты с интервалами, явная граница достоверности, честная формулировка по §9 AGENTS.md;
`git worktree remove`, удаление фикстуры.
Проверка: `git status --short` → только файлы из allowlist; `git worktree list` не содержит стенда;
`git diff --check` чисто; production-код не изменён.

> **Факт выполнения E5:** отчёт записан; `git worktree remove --force` + `prune` → в `git worktree list`
> только основное дерево; фикстура удалена, CSV-свидетельства сохранены; `git status --short` = только
> `M bench/Lzma.Core.Benchmarks/Program.cs`, `?? ExtractE2EReport.cs`, `??` план и два отчёта; `git diff --check` чисто.
> **Итог:** измеримой цены guard'ов на маршрутах извлечения по умолчанию не обнаружено (время −0.2%…+3.5%
> с несогласованными знаками; аллокации 7z идентичны 516.61 МиБ, ZIP +0.03%).

## Allowlist

Можно изменять/создавать только:

- `bench/Lzma.Core.Benchmarks/ExtractE2EReport.cs` (новый);
- `bench/Lzma.Core.Benchmarks/Program.cs` (добавление режима);
- `.agent/plans/bench-e2e-guard-cost.md` (этот план);
- `.agent/reports/BENCH_E2E_GUARD_COST_20261229.md` (отчёт);
- вне git: `.agent/worktrees/e2e-130/` (стенд, удаляется в E5), `bench/results/<метка>-e2e/` (gitignored),
  каталог фикстуры и каталог извлечения (gitignored, удаляются).

Всё прочее — `BLOCKED` с объяснением, без молчаливого расширения.

## Риски и откат

- **Эффект меньше шума** → итог «не различимо»; митигируется decode-only вариантом и метриками памяти
  (аллокации/пик), где guard'ы и работают. Откат не нужен.
- **Worktree не собирается на 1.3.0** → `git worktree remove --force`; основное дерево не затрагивается.
- **Долгие замеры на машине владельца** → только в согласованное окно, только при низкой загрузке CPU.
- **Место на диске** под фикстуру и извлечённые копии (порядка нескольких сотен МиБ на повтор) → проверить
  свободное место в E1, удалять каталоги извлечения между повторами.
- **Коммиты/push запрещены** (AGENTS.md §7) — не выполняются ни на одном шаге.

## Definition of Done

1. Сценарий E2E в bench-проекте собирается в Release и self-check'ает корректность извлечения.
2. Выполнен чередующийся A/B ≥5 серий на обеих ревизиях с идентичной фикстурой, результаты записаны.
3. Отчёт фиксирует дельты с интервалами и явную границу достоверности (без запрещённых формулировок).
4. Стенд и фикстура удалены, изменены только файлы allowlist, коммитов нет.
5. Статусы шагов в этом плане обновлены по факту, с ссылками на свидетельства.

## Рекомендации по моделям (профиль `cloud`, только рекомендации)

Каталог: `~/.agentconfig/model-routing.json` (ревизия 20260920.2, `selectedProfile: cloud`,
`allowCrossProfileFallback: false`). **Все записи `qualified: false`, доступность «user-declared; not tested»,
тарифы неизвестны** → рекомендации пробные, не аттестованные. Локальный профиль отключён (все записи
`enabled: false`, runtime не привязан) и в cloud-режиме не используется.

| Шаг | Тип / риск | Исполнитель | Ревью | Обоснование | Проверка | Стоп / эскалация |
|---|---|---|---|---|---|---|
| E1 | routine, read-only | `qwen3.8-flash` | не требуется (самопроверка по цитатам) | only чтение и фиксация фактов, дешёвый класс задачи | цитаты сигнатур из обеих ревизий в плане | API отсутствует на 1.3.0 → пересмотр E2 |
| E2 | standard, новый код замера (не production) | `deepseek-v4-flash` | отдельная сессия `deepseek-v4-pro` или `qwen3.8-max` | код + метрики + self-check; нужен аккуратный исполнитель, ревью обязательно (цифры пойдут в отчёт) | build 0 ошибок, хеши извлечённого совпадают | требуется правка production-кода → `BLOCKED` |
| E3 | standard, повышенный риск (worktree, две сборки) | `deepseek-v4-pro` | `qwen3.8-max` | работа с состоянием репозитория; цена ошибки выше | обе сборки 0 ошибок, harness без правок | harness не собрался на 1.3.0 → стоп, пересмотр плана |
| E4 | routine, прогон по процедуре | `qwen3.8-flash` | не требуется | механический прогон с записью | коды 0, идентичность данных, ≥5 серий | загрузка CPU высокая / сбой серии → повторить серию, не усреднять |
| E5 | standard, риск честности формулировок | `deepseek-v4-pro` | `qwen3.8-max` (doc-honesty по `docs/plans/04_DOCUMENTATION_AUDIT.md`) | итоговые формулировки попадают в документацию проекта | `git status`/`worktree list` чисты, нет запрещённых формулировок | обнаружен запрет на формулировку → переписать, не публиковать вывод |

Стоимость неизвестна (тарифы в каталоге не заданы, `pricingWindow: null`); окна скидок не учитываются —
решение о времени за владельцем. **Диспетчеризация не выполняется:** рекомендации не запускают исполнителей
и не меняют провайдера (AGENTS.md §10, правила `model-routing`).
