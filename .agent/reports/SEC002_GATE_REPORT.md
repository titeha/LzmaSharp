# SEC-002 — глобальный gate (отчёт)

## 0. СТАТУС / ИТОГОВЫЙ VERDICT GATE: APPROVE_WITH_FINDINGS

> Разделы 1–9 заполнены по результатам фактической верификации на HEAD `412c563`
> (worktree CLEAN, ветка `fix/sec002-multivolume-transaction`).
> BLOCKING находок нет; MAJOR находок нет; 1 MINOR (документационная рассинхронизация)
> и 2 NIT (границы примитива `VolumeSpanningWriteStream` и остаточная CWD-зависимость
> staged-базы в `Dispose`). Обоснование — раздел 4 и финальный ответ.

---

## 1. No-bypass call graph

### 1.1 Публичные точки, способные создать/перезаписать файл архива на диске

Все четыре публичных create/write-метода живут в `src/Lzma.Ui/Services/LzmaArchiveService.cs`
и реализуют контракт `IArchiveService` (`src/Lzma.Ui/Services/IArchiveService.cs`).
В `MainViewModel` и `Program` прямых файловых записей нет (проверено grep, см. §2 и §9).

| # | Entry point (file:line) | Тип результата | Цепочка до staging | Точка публикации |
|---|---|---|---|---|
| 1 | `LzmaArchiveService.CreateArchiveAsync` `:150` | in-memory `ArchiveCreateOutcome` (byte[]) | `SevenZipArchiveWriter.BuildArchive(…, out byte[] archive, …)` — пишет в память, на диск НЕ пишет | публикации нет (см. 1.2) |
| 2 | `LzmaArchiveService.WriteArchiveAsync` `:166` | `bool` | `new StagedDestination(path)` `:172` → `staged.OpenWrite()` (`StagedDestination.cs:55`) → запись байтов в staged-файл | `staged.Commit()` `:180` → `File.Move(staged→dest, overwrite:true)` (`StagedDestination.cs:65`) |
| 3 | `LzmaArchiveService.CreateArchiveToFileAsync` `:200` | `SevenZipArchiveWriteResult` | `volumeSize==0`: `new StagedDestination(destinationPath)` `:217` → `staged.OpenWrite()`; `volumeSize>0`: `new StagedVolumeSet(destinationPath)` `:218` → `new VolumeSpanningWriteStream(stagedVolumes.StagedBasePath, volumeSize)` `:226` (тома пишутся как `{StagedBasePath}.NNN`, `VolumeSpanningWriteStream.cs:130`) | single: `staged.Commit()` `:262` → `File.Move(… overwrite:true)`; multi: `stagedVolumes.SetVolumes(spanning.VolumePaths())` `:257` → `stagedVolumes.Commit()` `:258` |
| 4 | `LzmaArchiveService.CreateZipToFileAsync` `:392` | `ZipWriteResult` | `new StagedDestination(destinationPath)` `:406` → `staged.OpenWrite()` → `ZipStreamWriter.Write(…, output, …)` | `staged.Commit()` `:420` → `File.Move(… overwrite:true)` |

Вызовы из UI (`src/Lzma.Ui/ViewModels/MainViewModel.cs`), все — через сервис:
- `:1724` → `CreateArchiveAsync` (in-memory сборка);
- `:1734` → `WriteArchiveAsync` (запись собранных байтов);
- `:1828` → `CreateArchiveToFileAsync` (потоковое 7z, single/multi-volume);
- `:1912` → `CreateZipToFileAsync` (потоковый ZIP).

`MainViewModel` прямых `File.*` записей не содержит (grep по
`File.Write|File.Create|File.Move|File.Copy|File.Open|File.Replace|new FileStream|FileMode`
дал 0 совпадений в этом файле). `Program.cs` (`src/Lzma.Ui/Program.cs`) — только bootstrap
Avalonia, записей нет.

### 1.2 In-memory маршрут `CreateArchiveAsync` (`:150`)

`CreateArchiveAsync` вызывает `SevenZipArchiveWriter.BuildArchive(entries, options, out byte[] archive, …)`
и возвращает `new ArchiveCreateOutcome(result, archive)` — байты существуют только в памяти.
Записи на диск в этом методе нет вообще. Усечения существующего файла в этом маршруте не
происходит: persist выполняется отдельным вызовом `WriteArchiveAsync` (`MainViewModel.cs:1734`),
который пишет только в staged-файл и публикует переносом после полной записи.

### 1.3 `WriteArchiveAsync` (`:166`) — где создаётся файл и есть ли truncate

Файл создаётся в `StagedDestination.OpenWrite` (`StagedDestination.cs:55`):
`new FileStream(_stagedPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None)`.
`_stagedPath` — уникальное имя `{destFileName}.{Guid:N}.tmp` в каталоге назначения
(`BuildStagedPath`, `StagedDestination.cs:99`), поэтому `FileMode.Create` усекает только
новый временный файл, а НЕ существующий архив. Конечный путь затрагивается только
`File.Move(_stagedPath, _destinationPath, overwrite: true)` в `Commit` (`:65`), после того как
`using (Stream output = staged.OpenWrite())` закрыл и сбросил поток (`LzmaArchiveService.cs:176-180`).
Truncate существующего архива до публикации отсутствует.

### 1.4 Overwrite-семантика публикации

- `StagedDestination.Commit` (`StagedDestination.cs:65`): `File.Move(staged, dest, overwrite: true)`.
  Одиночный системный перенос с заменой; существующий файл замещается только после полной
  записи и закрытия staged-потока. На NTFS/POSIX это один атомарный rename, но общая гарантия
  атомарности набора томов из этого НЕ следует (см. §6).
- `StagedVolumeSet` публикация (`StagedVolumeSet.cs:310`):
  `_fileOperations.Move(_operationalPaths[i], finalPath, overwrite: false)` — после того как
  backup-фаза (`:439`, `overwrite: false`) переместила существующие конечные тома в `.bak`.
  `overwrite: false` подтверждён: не затирает неожиданно появившийся объект; существующий
  архив не затирается до публикации (его байты в этот момент уже в `.bak`).

---

## 2. Поиск обходных маршрутов (запись конечного архива МИНУЯ staging)

Команда (выполнена, см. §9):

```text
grep -rnE "FileMode\.(Create|CreateNew)|File\.WriteAllBytes|File\.Create|new FileStream|File\.Move|File\.Copy" src/
grep -rnE "File\.(Open|OpenWrite|Replace|AppendAllText|AppendAllLines|WriteAllText|WriteAllLines|AppendText|CreateText)" src/
grep -rnE "new (StreamWriter|BinaryWriter)" src/
grep -rnE "FileMode\.[A-Za-z]+" src/
```

Все вхождения `FileMode.Create` / `WriteAllBytes` / `File.Move` / `new FileStream` в `src/`
классифицированы:

| file:line | вызов | классификация |
|---|---|---|
| `src/Lzma.Ui/Services/StagedDestination.cs:55` | `new FileStream(_stagedPath, FileMode.Create, …)` | staging-внутреннее (запись во временный файл) |
| `src/Lzma.Ui/Services/StagedDestination.cs:65` | `File.Move(_stagedPath, _destinationPath, overwrite: true)` | staging-публикация (`Commit`), единственная точка переноса в конечный одиночный путь |
| `src/Lzma.Ui/Services/StagedVolumeFileOperations.cs:29` | `File.Move(source, destination, overwrite)` | staging-seam (реализация по умолчанию поверх `System.IO.File.Move`), используется `StagedVolumeSet` для backup/publish/restore |
| `src/Lzma.Core/SevenZip/Writing/VolumeSpanningWriteStream.cs:130` | `new FileStream(path, isNew ? FileMode.Create : FileMode.Open, FileAccess.ReadWrite)` | staging-запись томов: сервис передаёт `stagedVolumes.StagedBasePath` (`LzmaArchiveService.cs:226`); класс публичный и сам по себе staging не навязывает — см. NIT-2 в §4 |
| `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1146` | `new FileStream(fullPaths[i], FileMode.Create, FileAccess.Write)` | product, маршрут ИЗВЛЕЧЕНИЯ (запись распакованных файлов), не создание архива |
| `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1098` | `File.WriteAllBytes(fullPath, [])` | product, маршрут извлечения (пустой файл для пустой записи) |
| `src/Lzma.Core/Zip/ZipStreamExtractor.cs:97` | `new FileStream(fullPath, FileMode.Create, FileAccess.Write)` | product, маршрут извлечения ZIP |
| `src/Lzma.Core/Zip/ZipExtractor.cs:42` | `File.WriteAllBytes(fullPath, entries[i].Bytes)` | product, маршрут извлечения ZIP (in-memory) |
| `src/Lzma.Core/README.md:88` | `File.WriteAllBytes("out.7z", archive)` | документация, не исполняемый код |
| `src/Lzma.Ui/Services/LzmaArchiveService.cs:598` | `new FileStream(archivePath, FileMode.Open, FileAccess.Read)` | только чтение (открытие архива на чтение) |
| `src/Lzma.Core/SevenZip/Decoding/VolumeSpanningReadStream.cs:177` | `new FileStream(_paths[index], FileMode.Open, FileAccess.Read)` | только чтение (склейка томов на чтение) |

`File.Copy` — 0 вхождений. `File.Create(...)`/`File.CreateText`/`File.OpenWrite`/`File.Open`/
`File.Replace`/`File.Append*`/`WriteAllText`/`WriteAllLines`/`StreamWriter`/`BinaryWriter` — 0 вхождений
в `src/`.

**Вывод:** в маршрутах СОЗДАНИЯ архива запись конечного пути происходит только через
`StagedDestination.Commit` (`File.Move` с `overwrite:true`) и `StagedVolumeSet.Commit`
(backup → `File.Move` с `overwrite:false` → publish → cleanup). Прямой записи/truncate конечного
архива МИНУЯ staging в `src/` не найдено. Оставшиеся `FileMode.Create`/`WriteAllBytes` — это
маршруты ИЗВЛЕЧЕНИЯ (вне SEC-002, относятся к SEC-001/безопасному overwrite извлечения — см. §6).

---

## 3. Полный прогон (фактические числа)

Команды (§9):

```text
dotnet build LzmaSharp.sln -c Release
dotnet test LzmaSharp.sln -c Release --no-build
```

Фактический вывод:

```text
Предупреждений: 67
Ошибок: 0

Пройден! : не пройдено 0, пройдено 1699, пропущено 0, всего 1699, длительность 2 s. - Lzma.Core.Tests.dll (net10.0)
Пройден! : не пройдено 0, пройдено  225, пропущено 0, всего  225, длительность 2 s. - Lzma.Ui.Tests.dll (net10.0)
```

Сводка:

- `Lzma.Core.Tests`: **1699 passed, 0 failed, 0 skipped**;
- `Lzma.Ui.Tests`: **225 passed, 0 failed, 0 skipped**;
- итого: **1924 passed, 0 failed, 0 skipped**;
- build: **0 ошибок**, **67 предупреждений**.

Числа совпадают с ожиданием тимлида (1699 / 225 / 0 / 67). `skipped == 0` в фактическом выводе —
тихих skip в этом прогоне нет. Предупреждения — известный baseline (XML-doc `CS1573`/`CS1734`,
`CA2014`, Avalonia `AVLN5001`, xUnit `xUnit1031`). Повторная полная пересборка
`dotnet build LzmaSharp.sln -c Release --no-incremental` дала те же **67 предупреждений / 0 ошибок**
(подтверждение baseline полной пересборки).

**Interop-тесты с хардкодом `C:\Program Files\7-Zip\7z.exe`** (8 шт.):

1. `tests/Lzma.Core.Tests/BZip2/BZip2Encoder.Tests.cs:98`
2. `tests/Lzma.Core.Tests/Ppmd/Ppmd7Encoder.Tests.cs:77`
3. `tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterAesEncryption.Tests.cs:132`
4. `tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterAesStreaming.Tests.cs:71`
5. `tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterBcj2.Tests.cs:117`
6. `tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterBcj2Streaming.Tests.cs:120`
7. `tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterLzma2.Tests.cs:185`
8. `tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterPpmd.Tests.cs:91`

Каждый из 8 использует guard:

```csharp
const string sevenZip = @"C:\Program Files\7-Zip\7z.exe";
if (!File.Exists(sevenZip))
    return; // тихий выход → тест «зелёный» без проверки совместимости
```

Факт на этой машине: `C:\Program Files\7-Zip\7z.exe` **существует** (7-Zip 26.03 x64),
поэтому в данном локальном прогоне 8 interop-тестов фактически выполнялись (не тихий skip).
В CI на `ubuntu-latest`/`macos-latest` (и на `windows-latest` без установленного 7-Zip) эти
тесты молча завершатся как passed без проверки — interop-совместимость в CI фактически НЕ
проверяется. Это известный TST-001 → отдельный шаг G2, не дефект данного gate (см. §7, §8).

---

## 4. Adversarial critic диапазона `c718e68..HEAD`

Диапазон (9 коммитов): `042ffeb`, `0690945`, `c789515`, `47f24f9`, `d8c43e7`, `318f91b`,
`e04c90e`, `437edb9`, `412c563`. Фактический диф:

```text
.gitignore-не входит; файлы:
.github/workflows/ci.yml                       |  22 +-
LzmaSharp.sln                                  |  15 +
docs/TESTS_PLAN.md                             |  26 +
docs/plans/CURRENT_WORK_STATE.md               | 145 ++++-
docs/plans/F3_PATH_IDENTITY_DESIGN.md          | 182 ++++++
src/Lzma.Ui/Lzma.Ui.csproj                     |   1 +
src/Lzma.Ui/Services/StagedVolumeSet.cs        |  81 ++-
tests/Lzma.Ui.CwdProbe/Lzma.Ui.CwdProbe.csproj |  23 +
tests/Lzma.Ui.CwdProbe/Program.cs              |  55 ++
tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs    | 790 ++++++++++++++++++++++++-
```

Единственный изменённый production-файл кода — `StagedVolumeSet.cs` (+81/−…, семантика F3+F2+M7);
`Lzma.Ui.csproj` — одна строка `InternalsVisibleTo` для test-only пробы.

### 4.1 Находки по уровням

**BLOCKING:** нет.

**MAJOR:** нет.

**MINOR:**

- **FINDING-M1 (MINOR, документация):** `docs/plans/CURRENT_WORK_STATE.md` рассинхронизирован
  с фактом коммитов. В секции «SEC-011 / G1» осталось «Изменение не закоммичено», а в секции
  «M7 / SEC-002-R1» — «Изменения G1 (матрица ОС в CI) и A8 (тесты матрицы M7) находятся в
  рабочей копии и НЕ закоммичены». Факт: `e04c90e` (CI-матрица), `437edb9` (тесты M7),
  `412c563` (док) уже в `HEAD`. Поле `active_work_commit: d8c43e7` отстаёт от `HEAD 412c563`,
  `last_verified_date: 2026-10-13` не отражает более поздние коммиты. Это не влияет на
  безопасность; устраняется doc-tail (A11). Доказательство: `git log --oneline c718e68..HEAD`
  и чтение `CURRENT_WORK_STATE.md` (см. §9).

**NIT:**

- **FINDING-N1 (NIT, граница примитива):** `VolumeSpanningWriteStream` (`src/Lzma.Core/SevenZip/Writing/VolumeSpanningWriteStream.cs`)
  публичный и в конструкторе сразу открывает `{basePath}.001` с `FileMode.Create` (`:130`,
  усекает существующий том). Сам класс staging не навязывает: при вызове с конечной базой он
  усечёт существующий набор томов. В текущем коде единственный вызов — `LzmaArchiveService.cs:226`
  с `stagedVolumes.StagedBasePath`, поэтому обходного маршрута нет; это контракт по соглашению,
  а не принудительная защита. Не BLOCKING для SEC-002 (scope — сервис), фиксируется как граница.

- **FINDING-N2 (NIT, остаточная CWD-зависимость):** `_stagedBasePath` строится из
  `destinationBasePath` (`StagedVolumeSet.cs:562`, `BuildStagedBasePath`) и НЕ замораживается
  `Path.GetFullPath`. `Dispose` (`:491`–`:529`) формирует `victims = _operationalPaths` (frozen)
  и добавляет результат `ProbeStagedVolumes()` (`:540`), который сканирует `VolumePath(_stagedBasePath, i)`
  относительно CWD на момент `Dispose`. При относительном `destinationBasePath` и смене CWD
  сканирование может идти по другому каталогу. Риск — пропуск/ошибочное удаление staged-файлов
  при cleanup (best-effort), не потеря данных прежнего архива. Уже покрыто известным ограничением
  F3-Q3 («destination-сторона остаётся CWD-зависимой»), здесь фиксируется как остаточный факт.

### 4.2 Проверка критериев критика

1. **Обходные маршруты создания** — не найдены (§2). Все path-based create-маршруты идут через
   `StagedDestination`/`StagedVolumeSet`, конечный путь затрагивается только `Commit`.
2. **Потеря данных** — в пределах in-process scope не найдено: single-file публикация — один
   `File.Move(overwrite:true)` после полной записи staged; multi-volume — backup перед публикацией,
   publish `overwrite:false`, restore при отказе, `.bak` при отказе restore не удаляются (M7-Q5).
   Crash/power-loss recovery отсутствует и честно заявлен как ограничение (§6).
3. **Регрессия гарантий** — не найдена (§5).
4. **Расхождение «заявлено ↔ фактически»** — документация в диффе использует честные отрицания
   («никаких гарантий атомарности», «не разрешает symlink», «не становится полностью
   CWD-независимым», «заявлять закрытие SEC-002 оснований нет»). Единственное расхождение —
   FINDING-M1 (статус коммитов в `CURRENT_WORK_STATE.md`).
5. **Тестовая честность** — новые тесты `StagedVolumeSetTests` (+790 строк) проверяют фактическое
   состояние ФС (`File.Exists`/`File.ReadAllBytes`) и журнал вызовов fake, а не только исключения;
   self-referential/assert-only не обнаружено. Тихих skip в новых тестах нет: CWD-проба
   (`tests/Lzma.Ui.CwdProbe/Program.cs`) при отсутствии сборки заставляет тест УПАСТЬ
   (`LocateCwdProbe` бросает `FileNotFoundException`, `StagedVolumeSetTests.cs`), а не пропуститься.
   Матрица M7 покрыта тестами строк 2/7/8 + RED-тест двойного отказа; сценарий F3 CWD — отдельным
   процессом. Прогон: 0 skipped.
6. **CI-матрица** — добавлена (`ubuntu/windows/macos`, `fail-fast:false`, TRX+artifact), но
   фактическим прогоном НЕ подтверждена (push не выполнялся). Это ограничение gate, а не
   доказанная кроссплатформенность (§7).

**Вердикт критика: APPROVE_WITH_FINDINGS** (BLOCKING/MAJOR нет; FINDING-M1, N1, N2 — оформляются
отдельно, не блокируют gate).

---

## 5. Проверка сохранности ранее закреплённых гарантий

Все проверены по текущему коду `StagedVolumeSet.cs` / `StagedDestination.cs`:

- **F1 (disposed-guard раньше null-guard):** `SetVolumes` проверяет
  `_state == State.Disposed → ObjectDisposedException` (`:126`) ДО
  `ArgumentNullException.ThrowIfNull(stagedVolumePaths)` (`:131`). Сохранено.
- **F2 (Manifest immutability):** `Manifest => _manifest.AsReadOnly()` (`:110`); мутация через
  опубликованное значение даёт `NotSupportedException`; тест
  `SetVolumes_ManifestCannotBeMutatedThroughCast` закрепляет. Сохранено.
- **M4B (commit point):** `_state = State.Committed` (`:334`) до cleanup backup (`:340`–`:347`);
  отказ cleanup не откатывает Committed. Сохранено.
- **M5.2 (conflict policy):** pre-mutation проверка первого нумерованного пути за manifest
  (`firstAdditional = VolumePath(…, _manifest.Count)`) и `StagedVolumeConflictException` (`:264`)
  до backup/publish/delete. Сохранено.
- **M6.1B (lifecycle/one-shot):** state machine Created→Ready→Committing→Committed/Failed→Disposed;
  `Commit` только из `Ready` (`:226`–`:233`), `finally` фиксирует `Failed` при любом нештатном
  выходе (`:351`–`:356`), retry запрещён. Сохранено.
- **M6.4B (non-controlled не откатывается):** `IsControlledFailure` = `IOException or
  UnauthorizedAccessException` (`:420`); все rollback-catch имеют `when (IsControlledFailure(…))`,
  `RestoreBackups` ловит только контролируемые (`:462`); non-controlled пробрасывается как есть.
  Сохранено.
- **F3 (frozen path identity):** `_operationalPaths` заполняется из `Path.GetFullPath(path)` (`:162`)
  только после всех проверок (`:190`); используется в precheck (`:248`), Move-источнике (`:310`),
  cleanup (`:398`) и `Dispose` (`:509`). Сохранено.
- **M7 (best-effort restore):** `RestoreBackups` возвращает `List<Exception>` (`:452`), per-item
  `try/catch when (IsControlledFailure)` (`:460`–`:463`), цикл продолжается; в backup-catch
  добавлен staged-cleanup (`:286`–`:288`), уцелевшие `.bak` не удаляются. Сохранено.

Регрессий не найдено.

---

## 6. Known limitations (честный список)

- Отсутствует crash/power-loss recovery: журналы staged-томов и backup живут только в памяти
  процесса; после краха посередине multi-volume публикации набор может остаться разделённым
  между `.bak` и конечными именами.
- Набор томов не публикуется атомарно: это серия независимых `File.Move` (single-file публикация —
  один `File.Move`, но это не даёт атомарности всего набора).
- SEC-001 (транзакционное извлечение) не реализован: потеря прежних байтов при overwrite в
  маршрутах извлечения остаётся открытым риском (`ZipExtractor.cs:42`, `ZipStreamExtractor.cs:97`,
  `SevenZipArchiveDecoder.cs:1098`/`:1146`).
- link/reparse/TOCTOU не закрыты (SEC-003, фаза D); freeze путей лексический
  (`Path.GetFullPath`), symlink/reparse не разрешаются, ownership не проверяется.
- Бюджеты ресурсов не реализованы (SEC-004/SEC-010, RES-001/002/003, фаза C).
- Destination-сторона `StagedVolumeSet` остаётся CWD-зависимой (F3-Q3), включая staged-базу
  в `Dispose`/`ProbeStagedVolumes` (NIT-2); окно «CWD меняется во время записи томов»
  (`LzmaArchiveService.cs:225`–`:247`, `VolumeSpanningWriteStream.cs:129`) открыто.
- Уцелевшие `.bak` могут оставаться в каталоге назначения (M7-Q5) — намеренно, чтобы не
  уничтожать последнюю копию данных.
- Interop-совместимость с внешним 7-Zip в CI фактически не проверяется (TST-001 → G2); на
  локальной Windows-машине 7z.exe присутствует, поэтому 8 interop-тестов здесь выполнялись.
- Матрица ОС в CI не подтверждена фактическим прогоном (push не выполнялся).

Формулировки «атомарно», «полностью безопасно», «любого размера», «работает везде»,
«SEC-001/SEC-002 закрыт», «symlink-safe», «mobile supported» НЕ используются как утверждения
о достигнутых гарантиях.

---

## 7. Что gate НЕ доказывает (границы доказательности)

- **CI-матрица ОС не доказана прогоном:** `e04c90e` добавлен, но push не выполнялся — YAML
  проверен только структурно (0 табуляций, баланс `${{`/`}}` 6/6, порядок шагов сохранён);
  фактическая сборка/тесты на ubuntu/macos не подтверждены.
- **Кроссплатформенная совместимость НЕ доказана:** на этой машине прогон Windows-only;
  Avalonia-проект `Lzma.Ui` (WinExe) на windows/macos CI-прогоном не подтверждён.
- **Interop с внешним 7-Zip в CI НЕ доказан:** 8 тестов тихо выходят при отсутствии
  `7z.exe`; на ubuntu/macos они ложно-зелёные. На локальной машине 7z.exe есть, и 8 тестов
  выполнились, но это не переносится на CI.
- **Crash/power-loss recovery и атомарность набора томов НЕ доказаны** (не заявлены, см. §6).
- **Извлечение (SEC-001) gate НЕ покрывает:** найденные `FileMode.Create`/`WriteAllBytes` в
  маршрутах извлечения классифицированы как «вне SEC-002» и не устраняются этим gate.

---

## 8. Рекомендации: какие находки оформить отдельными шагами

| id | роль | оценка | суть |
|---|---|---|---|
| FINDING-M1 | doc-tail (тимлид/исполнитель) | MINOR | обновить `CURRENT_WORK_STATE.md`: `active_work_commit=412c563`, убрать «не закоммичено» для G1/A8, дату верификации; выполняется в A11 doc sync |
| FINDING-N1 | аналитик/тимлид | NIT | зафиксировать в плане границу `VolumeSpanningWriteStream` (публичный примитив с `FileMode.Create`); при желании — внутренний контракт/документация «вызывающий обязан передавать staged-базу». Не требуется для SEC-002 merge |
| FINDING-N2 | аналитик (фаза D / SEC-003) | NIT | остаточная CWD-зависимость `_stagedBasePath` в `Dispose`/`ProbeStagedVolumes`; отнести к SEC-003/фазе D, не к gate |
| TST-001 / G2 | исполнитель (тесты) | отдельный шаг | правдивость interop-тестов: заменить тихий `return` на явный skip/require, чтобы CI не был ложно-зелёным |
| CI-прогон | тимлид (после push) | ограничение | первый фактический прогон матрицы ОС после разрешённого push |

---

## 9. Выполненные команды

```text
git status --short                    # пусто (worktree clean; отчёт gitignored)
git branch --show-current             # fix/sec002-multivolume-transaction
git rev-parse HEAD                    # 412c5636abfc071fc0390f17a6c55195d5787db7
git log --oneline -12
git log --oneline c718e68..HEAD
git diff --stat c718e68..HEAD
git diff --name-only c718e68..HEAD
git diff c718e68..HEAD -- src/Lzma.Ui/Services/StagedVolumeSet.cs src/Lzma.Ui/Lzma.Ui.csproj
git diff c718e68..HEAD -- tests/Lzma.Ui.CwdProbe/ .github/workflows/ci.yml LzmaSharp.sln
git diff c718e68..HEAD -- tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
git diff c718e68..HEAD -- docs/plans/CURRENT_WORK_STATE.md docs/TESTS_PLAN.md
grep -rnE "FileMode\.(Create|CreateNew)|File\.WriteAllBytes|File\.Create|new FileStream|File\.Move|File\.Copy" src/
grep -rnE "File\.(Open|OpenWrite|Replace|AppendAllText|AppendAllLines|WriteAllText|WriteAllLines|AppendText|CreateText)" src/
grep -rnE "new (StreamWriter|BinaryWriter)" src/
grep -rnE "FileMode\.[A-Za-z]+" src/
grep -rn "CreateArchiveToFileAsync|CreateZipToFileAsync|WriteArchiveAsync|CreateArchiveAsync" src/
grep -rn "new VolumeSpanningWriteStream|new StagedDestination|new StagedVolumeSet" src/
grep -nE "File\.(Write|Create|Move|Copy|Open|Replace)|new FileStream|FileMode" src/Lzma.Ui/ViewModels/MainViewModel.cs
grep -rn "7z.exe" tests/Lzma.Core.Tests/BZip2/BZip2Encoder.Tests.cs tests/Lzma.Core.Tests/Ppmd/Ppmd7Encoder.Tests.cs tests/Lzma.Core.Tests/SevenZip/Writing/
test -f "/c/Program Files/7-Zip/7z.exe" && "/c/Program Files/7-Zip/7z.exe" | head -1
dotnet build LzmaSharp.sln -c Release
dotnet build LzmaSharp.sln -c Release --no-incremental   # подтверждение baseline полной пересборки
dotnet test LzmaSharp.sln -c Release --no-build
git status --short                    # после записи отчёта: пусто (отчёт в .gitignore)
```
