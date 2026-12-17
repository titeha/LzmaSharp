# SPEC-PACK A3 — минимальный production-фикс F3 / AUD-005 (вариант B)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Все `file:line` ниже проверены тимлидом grep/чтением на HEAD `042ffeb` — исполнителю не нужно
> их перепроверять, но при любом расхождении факт важнее spec-pack: остановиться и вернуть `BLOCKED`.

## 1. Репозиторий и состояние

```text
Путь:            W:\Projects\Windows\LzmaSharp
Ветка:           fix/sec002-multivolume-transaction
HEAD:            0690945 «Док: зафиксировать дизайн F3 …» (предыдущий: 042ffeb)
Рабочая копия:   ГРЯЗНАЯ — там незакоммиченные изменения шага A2 (RED-тест + проект-проба +
                 doc-tail). Это ожидаемо. НЕ трогать, НЕ откатывать, НЕ коммитить.
Сборка решения:  UseArtifactsOutput=true (Directory.Build.props) → артефакты в
                 artifacts/bin/<Project>/<configuration>/, не в bin/<Config>/net10.0/
```

## 2. Цель шага

Превратить красный тест A2 в зелёный **минимальным** изменением одного файла: замороженные
(frozen) operational-пути staged-томов вычисляются один раз в `SetVolumes` и используются всеми
поздними файловыми операциями. Observable-контракты не меняются.

Красный тест (уже в репозитории, шаг A2):
`tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` → `SetVolumes_RelativePaths_UseFrozenValidatedPathIdentity`.
Фактический RED сейчас: `Assert.Equal() Failure: Expected: "A1", Actual: "B1"` — том опубликован
из sentinel-файла непроверенного каталога, потому что `Commit` разрешает относительные строки
manifest относительно нового CWD.

## 3. Allowlist (строго)

```text
src/Lzma.Ui/Services/StagedVolumeSet.cs     — единственный изменяемый файл
.agent/reports/A3_FIX_REPORT.md             — отчёт (писать инкрементально)
```

Запрещено менять что-либо ещё: тесты, проект-пробу, `src/Lzma.Ui/Lzma.Ui.csproj`, `LzmaSharp.sln`,
`docs/**`, другие файлы `.agent/`, plan-файлы. Запрещено создавать коммиты, переключать ветки,
запускать `git reset/clean/checkout/stash/add`.

## 4. Точная карта: где `_manifest` используется сейчас (проверено)

| Строка | Код | Что делать в A3 |
|---|---|---|
| `:55` | `private readonly List<string> _manifest = [];` | не менять |
| `:99` | `public IReadOnlyList<string> Manifest => _manifest.AsReadOnly();` | **НЕ менять** (контракт M6.2) |
| `:176` | `_manifest.AddRange(stagedVolumePaths);` | не менять (исходные строки остаются) |
| `:214` | `_manifest.Count == 0` (текст исключения) | не менять (только количество) |
| `:228` | `foreach (string stagedPath in _manifest)` — precheck `Exists` (`:230`), `throw new FileNotFoundException(…, stagedPath)` (`:232`) | **заменить на frozen-пути** |
| `:241` | `VolumePath(_destinationBasePath, _manifest.Count)` — conflict probe | не менять (количество + destination) |
| `:290` | `for (int i = 0; i < _manifest.Count; i++)` — цикл публикации | не менять (количество) |
| `:292` | `string finalPath = VolumePath(_destinationBasePath, i);` | **не менять** (destination-сторона, F3-Q3) |
| `:293` | `_fileOperations.Move(_manifest[i], finalPath, overwrite: false);` | **источник заменить на frozen[i]** |
| `:317` | `_state = State.Committed;` (commit point M4B) | не менять |
| `:378` | `foreach (string staged in _manifest)` — best-effort cleanup staged в `RollbackPublish` (`TryDelete` `:380`) | **заменить на frozen-пути** |
| `:413` | `for (int i = 0; i < _manifest.Count; i++)` — `BackupFinalVolumes` | не менять (количество) |
| `:415` | `string finalPath = VolumePath(_destinationBasePath, i);` | не менять (destination) |
| `:480` | `var victims = new List<string>(_manifest);` — `Dispose` cleanup | **заменить на frozen-пути** |
| `:511` | `ProbeStagedVolumes()` — сканирование по `_stagedBasePath` | не менять (destination-сторона) |
| `:42–43` | `PathComparer` (OS-aware) | **не менять** |

Дополнительные факты:
- `SetVolumes` начинается на `:112`; внутри цикла валидации уже вычисляется
  `string normalized = Path.GetFullPath(path);` на `:150` (дубликаты) — это и есть источник
  frozen-значений, повторно вызывать `GetFullPath` не нужно.
- Успешное завершение `SetVolumes`: `:176` (`AddRange`) и `:177` (`_state = State.Ready;`).
- `Dispose` при `_state == State.Committed` возвращает управление без файловых операций
  (`:472–476`) — не ломать.
- `VolumeSpanningWriteStream.VolumePath(basePath, index)` = `$"{basePath}.{index + 1:D3}"`
  (`src/Lzma.Core/SevenZip/Writing/VolumeSpanningWriteStream.cs:41`).

## 5. Требуемое изменение (вариант B, утверждён владельцем F3-Q1)

1. Добавить приватное поле для замороженных operational-путей (имя в стиле файла, например
   `_operationalPaths`), тип — `List<string>`, инициализация `[]`.
2. В `SetVolumes` накапливать уже вычисленный `normalized` (`:150`) в **локальный** список по ходу
   прохождения проверок; в поле записывать **только после успеха всех проверок**, рядом с `:176`
   (`_operationalPaths.AddRange(localFrozen);`). Порядок элементов обязан совпадать с порядком
   `_manifest`. При отказе валидации поле должно остаться пустым (никаких частичных состояний).
3. Заменить использование исходных строк на frozen в четырёх местах позднего I/O:
   `:228` (precheck `Exists` + `FileNotFoundException.FileName`), `:293` (источник `Move`),
   `:378` (cleanup staged в `RollbackPublish`), `:480` (`victims` в `Dispose`).
4. **F3-Q2:** `FileNotFoundException.FileName` обязан содержать **frozen** (канонический) путь.
   После п.3 это происходит автоматически; дополнительно обновить XML-док `Commit`
   (`:186–200`) явной формулировкой, что путь в исключении — канонический (frozen), а не
   исходная строка manifest.
5. Обновить XML-док `SetVolumes`/`Manifest` только если это необходимо для однозначности
   (минимально; не переписывать документацию wholesale).

## 6. Запрещено (нарушение = REJECT)

- класть нормализованные строки в `_manifest` или менять `Manifest` (`:99`) — это ломает
  контракт M6.2 и pin-тесты `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs:1387`, `:1481`, `:1488`,
  `:1504–1517`, `:1559`, `:1569`;
- замораживать destination-сторону: `_destinationBasePath`, `_stagedBasePath`, `finalPath`
  (`:292`, `:415`), `firstAdditional` (`:241`), `BuildStagedBasePath` (`:533`), `ProbeStagedVolumes`
  (`:511`) — решение **F3-Q3**: не расширять;
- добавлять разрешение symlink/reparse (`ResolveLinkTarget` и подобное), проверки ownership,
  любые TOCTOU-митигации — это SEC-003, другая фаза;
- менять `PathComparer` (`:42–43`), lifecycle-машины (`State`), one-shot `Commit`, M4B commit
  point (`:317`), M5.2 conflict policy (`:241–245`), порядок backup/rollback;
- менять публичный/internal API (сигнатуры, видимость), добавлять новые типы исключений;
- рефакторить соседний код, чистить предупреждения, менять форматирование не затронутых строк;
- создавать коммиты; трогать файлы шага A2 и документацию;
- выдумывать числа тестов: только из фактического прогона.

## 7. Критерии приёмки (DoD)

- [ ] `SetVolumes_RelativePaths_UseFrozenValidatedPathIdentity` **зелёный**.
- [ ] Все остальные тесты `StagedVolumeSetTests` зелёные (pin-тесты `Manifest` не сломаны).
- [ ] `Lzma.Ui.Tests`: **221 пройдено, 0 падений** (до фикса: 220/1).
- [ ] `Lzma.Core.Tests`: **1699 пройдено, 0 падений** (не затронуты).
- [ ] `dotnet build LzmaSharp.sln -c Release`: 0 ошибок; новых предупреждений нет
      (baseline — 67 уникальных при полной пересборке; в изменённом файле — 0).
- [ ] `git diff --name-only` среди production-файлов содержит **только**
      `src/Lzma.Ui/Services/StagedVolumeSet.cs` (плюс уже существовавшие незакоммиченные
      изменения A2 и doc-tail — их состав не изменился).
- [ ] Дифф минимальный: нет попутных правок, нет изменений destination-стороны.
- [ ] Коммит НЕ создан.

## 8. Команды (фактически выполнить и приложить вывод)

```bash
git status --short                      # зафиксировать состав ДО и ПОСЛЕ (должен отличаться
                                        # только строкой M src/Lzma.Ui/Services/StagedVolumeSet.cs)
git diff --stat
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~StagedVolumeSetTests.SetVolumes_RelativePaths_UseFrozenValidatedPathIdentity"
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
git diff src/Lzma.Ui/Services/StagedVolumeSet.cs
git diff --check
```

## 9. Отчёт

Писать **инкрементально** в `.agent/reports/A3_FIX_REPORT.md` (после каждого завершённого пункта,
а не в конце; предыдущие шаги в этой сессии теряли работу из-за таймаута). Разделы:
1) STATUS (обновлять первым), 2) фактический дифф, 3) результаты команд, 4) самопроверка по §7,
5) что осталось неясным.

Финальный ответ текстом — строго по формату:

```text
1. STATUS: DONE | BLOCKED
2. TASK: A3 — production-фикс F3 (вариант B)
3. CHANGED FILES: (список; ожидается один production-файл + отчёт)
4. VERIFICATION: (фактические числа прогонов, вывод git status/diff --stat/diff --check)
5. SELF REVIEW: (что проверено по §7; как именно frozen-пути заполняются и где используются;
   почему destination-сторона не затронута; какие XML-доки обновлены)
6. DOC SYNC: НЕ выполняется исполнителем — doc-tail шага делает тимлид после верификации
   (разделение внутри шага зафиксировано в журнале 02_ROADMAP.md §7)
7. NEXT ACTION: (ожидание верификации тимлида и кросс-семейного ревью диффа)
```

## 10. Ловушки, на которых уже горели (обязательно к прочтению)

- Решение собирается в `artifacts/bin/<Project>/<configuration>/` — не искать сборки в `bin/…`.
- Тест A2 запускает внешний процесс через `dotnet <dll>` пробы; проба уже собрана вместе с
  решением. Если проба не найдена, тест падает с явным сообщением — это **не** дефект фикса,
  пересоберите решение целиком.
- Полная пересборка решения показывает 67 предупреждений baseline (CS1570/CS1573/CS1734/CA2014/
  AVLN5001/xUnit1031) — это не ваши предупреждения; сравнивать нужно по факту появления новых
  в `StagedVolumeSet.cs`.
- Не запускать `git add`/`commit`: коммит делает только владелец.
