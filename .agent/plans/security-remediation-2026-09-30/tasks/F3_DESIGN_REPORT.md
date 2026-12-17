# F3 / AUD-005 — design-отчёт (шаг A1, read-only)

```text
Шаг:            A1 (F3 design), read-only
Репозиторий:    W:\Projects\Windows\LzmaSharp
Ветка:          fix/sec002-multivolume-transaction
HEAD:           042ffeb («Безопасность: запретить изменение опубликованного Manifest»)
Выполнено:      только чтение файлов, git status --short, git branch --show-current, grep/find
НЕ выполнялось: dotnet build, dotnet test (design-only по условию шага); никакие файлы,
                кроме этого отчёта, не изменялись
```

> Числа тестов в отчёте **не приводятся как результат прогона** (прогон не выполнялся).
> Там, где они упомянуты, это либо цитата документа с указанием источника, либо статический
> подсчёт атрибутов `[Fact]`.

---

## 0. Расхождения с заданием (проверено фактически, до выводов)

Задание и аудиторские таблицы содержат ссылки, которые не подтверждаются на HEAD `042ffeb`.
Все расхождения проверены `grep`/`find`/чтением файлов; ниже — фактические значения.

| Утверждение в задании/планах | Факт на HEAD `042ffeb` | Проверка |
|---|---|---|
| `Path.GetFullPath` для дубликатов — `:192`, для коллизий — `:222`, «резервирование» — `:268` | `Path.GetFullPath` вызывается **ровно в двух местах**: `src/Lzma.Ui/Services/StagedVolumeSet.cs:150` (дубликаты) и `:164` (коллизия с финальным путём). Третьего вызова («резервирование») в файле нет | `grep -n "GetFullPath" src/Lzma.Ui/Services/StagedVolumeSet.cs` → 2 строки |
| `_manifest` сохраняет исходные строки — `:159` | `_manifest.AddRange(stagedVolumePaths)` — `:176` | `grep -n "_manifest"` |
| `Commit()` — `:279` | `public void Commit()` — `:201` | `grep -n` по сигнатурам |
| `Dispose()` — `:324` | `public void Dispose()` — `:462` | `grep -n` по сигнатурам |
| Ссылки в `05_EXTERNAL_AUDIT_VERIFICATION.md:73` (`:151`, `:181`, `:231`, `:437`, `:503`) | Фактически `:150`, `:176`, `:228`–`:236`, `:432`–`:439`, `:480`–`:503` | чтение файла |
| Тест-образец `tests/Lzma.Core.Tests/SevenZip/Decoder/SevenZipDecodingOptionsTests.CurrentDirectory_DoesNotChangeDecodingResult` с `ProcessStartInfo` + `WorkingDirectory` | **Не существует**: `find . -name "SevenZipDecodingOptionsTests*"` → 0 файлов; `find . -name "*DecodingOptions*"` → 0 файлов; `grep -rn "WorkingDirectory" --include=*.cs tests/ src/` → 0 совпадений | `find`, `grep` |
| xUnit-тесты `VolumeManifestTests` (строки ~141–152) меняют CWD | **Не существует**: `find . -name "VolumeManifestTests*"` → 0 файлов. `grep -rn "Environment.CurrentDirectory\|SetCurrentDirectory\|Directory.GetCurrentDirectory" --include=*.cs src/ tests/` → **0 совпадений**: CWD в репозитории не меняет ни один код | `find`, `grep` |
| M5.2 связан с `DirectoryNotFoundException` | `grep -rn "DirectoryNotFoundException" src/ tests/ docs/ .agent/` → **0 совпадений**. Маркер `SEC002-M5.2` в коде — pre-mutation conflict check (`StagedVolumeSet.cs:238`–`:245`), он бросает `StagedVolumeConflictException` (`:244`). Отсутствующий каталог сегодня даёт `FileNotFoundException`, что явно описано комментарием `:226` («каталог считается отсутствующим, т.к. `File.Exists` для него false») | `grep`, чтение |
| Тест `StagedVolumeSetTests.Manifest_RetainsSuppliedOrderAndStrings:157` | Такого теста нет (`grep -rn "Manifest_Retains\|RetainsSuppliedOrder"` → 0). Фактические pin-проверки контракта `Manifest`: `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs:1387`, `:1481`, `:1488`, `:1504`–`:1517`, `:1569` (+ требование immutability `:1558`–`:1566`). Строка `:157` — это `File.WriteAllBytes(staged003, …)` внутри теста `Commit_BackupFailureOnFirstMove_PreservesOriginalSet` (`:120`–`:188`) | `grep`, чтение |
| `StagedDestination.cs:208`/`:284` как call sites | В файле `src/Lzma.Ui/Services/StagedDestination.cs` всего **111 строк** (`wc -l`); таких строк нет. Фактические call sites — в `LzmaArchiveService.cs` (см. §1) | `wc -l`, `grep` |
| AUD-005 — High | Внутренняя перепроверка зафиксировала «Medium (conditional)» (`01_AUDIT_SUMMARY.md:63`); `05_EXTERNAL_AUDIT_VERIFICATION.md:73` даёт статус `CONFIRMED+CORR` без severity. На выводы дизайна оценка не влияет | чтение |

Существующий в репозитории паттерн дочернего процесса — только запуск внешнего `7z.exe`
без `WorkingDirectory`: `tests/Lzma.Core.Tests/BZip2/BZip2Encoder.Tests.cs:131`–`:141`
(`ProcessStartInfo(exe, args)` с `RedirectStandardOutput/Error`, `UseShellExecute = false`),
аналогично `tests/Lzma.Core.Tests/Ppmd/Ppmd7Encoder.Tests.cs:122`,
`tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterLzma2.Tests.cs:222` и др.
То есть **готового образца CWD-теста в дочернем процессе в репозитории нет** — его придётся
создавать (варианты хоста: §5.2).

---

## 1. Реальные call sites (file:line)

### 1.1. Production: создание `StagedVolumeSet`

Единственное место создания в production:

- `src/Lzma.Ui/Services/LzmaArchiveService.cs:218` —
  `StagedVolumeSet? stagedVolumes = volumeSize > 0 ? new StagedVolumeSet(destinationPath) : null;`
  внутри `CreateArchiveToFileAsync` (`:200`–`:283`), параметр `destinationPath` объявлен на `:202`.
- Заполнение manifest и commit: `LzmaArchiveService.cs:257` (`stagedVolumes.SetVolumes(spanning!.VolumePaths())`)
  и `:258` (`stagedVolumes.Commit()`), оба — только при `result == SevenZipArchiveWriteResult.Ok` (`:250`).
- Cleanup: `LzmaArchiveService.cs:280` (`stagedVolumes?.Dispose()` в `finally` `:276`–`:281`).
- Staged-база передаётся в поток записи: `LzmaArchiveService.cs:226`
  (`new VolumeSpanningWriteStream(stagedVolumes!.StagedBasePath, volumeSize)`);
  сами staged-пути строятся как `$"{basePath}.{index + 1:D3}"`
  (`src/Lzma.Core/SevenZip/Writing/VolumeSpanningWriteStream.cs:41`, `:51` — `VolumePaths()`,
  `:129` — открытие тома).

Вызывающая сторона (единственная в production):

- `src/Lzma.Ui/ViewModels/MainViewModel.cs:1828` — `await _archiveService.CreateArchiveToFileAsync(entries, path, …, SelectedVolumeSize, password)`;
  `path` получен на `MainViewModel.cs:1784` — `await _saveFilePicker.PickSavePathAsync(UseZipFormat ? "archive.zip" : "archive.7z")`.
- Реализация picker: `src/Lzma.Ui/Services/AvaloniaSaveFilePicker.cs:16`–`:35`, возврат —
  `file.TryGetLocalPath()` (`:33`), при пустом значении — `null` (`:34`).
- Других источников пути назначения в production нет: `src/Lzma.Ui/Program.cs:12` принимает `args`,
  но передаёт их только в `StartWithClassicDesktopLifetime(args)`; `grep -rn "GetCommandLineArgs"` в
  `src/Lzma.Ui/` даёт только эту строку.

### 1.2. Production: создание `StagedDestination`

- `src/Lzma.Ui/Services/LzmaArchiveService.cs:172` — в `WriteArchiveAsync` (`:166`–`:197`); вызов из `MainViewModel.cs:1734`.
- `src/Lzma.Ui/Services/LzmaArchiveService.cs:217` — однотомная ветка `CreateArchiveToFileAsync` (`volumeSize <= 0`); commit `:262`, dispose `:279`.
- `src/Lzma.Ui/Services/LzmaArchiveService.cs:406` — в `CreateZipToFileAsync` (`:392`–`:441`); commit `:420`, dispose `:436`; вызов из `MainViewModel.cs:1912`.

`StagedDestination` не имеет manifest и не нормализует путь вообще: staged-путь строится один раз
в конструкторе (`StagedDestination.cs:39`) через `BuildStagedPath` (`:100`–`:110`), где для
относительного пути без каталога явно подставляется `"."` (`:104`–`:107`); `OpenWrite` (`:53`),
`Commit` (`:63`) и `Dispose` (`:73`) используют одну и ту же строку `_stagedPath`.
То есть у `StagedDestination` нет validate/use-расхождения (валидации путей там нет),
но CWD-зависимость относительного назначения присутствует так же.

### 1.3. Тестовые call sites

`StagedVolumeSet` создаётся только в `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs`
(28 вызовов конструктора — все с инъекцией fake): `:59`, `:159`, `:232`, `:315`, `:407`, `:502`, `:593`, `:683`,
`:776`, `:859`, `:913`, `:966`, `:993`, `:1030`, `:1069`, `:1077`, `:1085`, `:1119`, `:1128`,
`:1164`, `:1173`, `:1224`, `:1296`, `:1360`, `:1418`, `:1474`, `:1499`, `:1555`.

Все вызовы `SetVolumes` в тестах (`:60`, `:160`, `:233`, `:316`, `:408`, `:503`, `:594`, `:684`,
`:777`, `:860`, `:914`, `:967`, `:996`, `:1033`, `:1040`, `:1070`, `:1078`, `:1086`, `:1121`,
`:1131`, `:1166`, `:1176`, `:1225`, `:1297`, `:1375`, `:1380`, `:1476`, `:1486`, `:1508`, `:1556`)
получают **абсолютные** пути: они построены как `Path.Combine(dir, …)`, где
`dir = Path.Combine(Path.GetTempPath(), "lzmasharp-sec002-staged-" + Guid.NewGuid().ToString("N"))`
(например `:23`+`:46`–`:47`, `:123`+`:150`–`:153`, `:649`+`:678`–`:679`, `:1108`+`:1120`,
`:1129`–`:1130`, `:1153`+`:1174`). Единственный «неканонический» вход — `:1130`
`Path.Combine(dir, ".", "staged.001")`, и он используется только для проверки отклонения дубликата
после нормализации (`:1131`), до сохранения в manifest.

Относительные пути в тестах встречаются только для `StagedDestination`:
`tests/Lzma.Ui.Tests/StagedDestinationTests.cs:71`–`:76` —
`StagedPath_ОтносительныйПутьБезКаталога_ИспользуетТекущийКаталог`, вход `"archive.7z"` (`:73`),
утверждение `Assert.Equal(".", Path.GetDirectoryName(staged.StagedPath))` (`:75`).
Это **закреплённый тестом контракт** поддержки относительного пути sibling-типом.

Сервисные тесты: все назначения абсолютные (`LzmaArchiveServiceCreateVolumesPreservationTests.cs:32`,
`LzmaArchiveServiceCreateToFileTests.cs:28`, `:76`, `LzmaArchiveServiceCreatePreservationTests.cs:31`, `:78`,
`LzmaArchiveServiceCreateZipToFileTests.cs:27`, `:71`, `:106`, `LzmaArchiveServiceWriteArchiveTests.cs:25`, `:52`, `:83`,
`LzmaArchiveServiceRoundTripTests.cs:30`). Многотомные вызовы (`volumeSize: 1024`) — только
`LzmaArchiveServiceCreateVolumesPreservationTests.cs:47`, `:62`, `:118`, `:139`, база — `:32` (абсолютная).
Особый случай: `LzmaArchiveServiceRealFolderTests.cs:37` передаёт **абсолютный, но неканонический**
путь `Path.Combine(root, "..", "archive_auto_repro.7z")` при `volumeSize` по умолчанию `0`
(вызов `:40`) → это ветка `StagedDestination`, а не manifest.

### 1.4. Инвентарь: все использования `_manifest` и staged-путей после `SetVolumes`

Поле объявлено на `StagedVolumeSet.cs:55` (`private readonly List<string> _manifest = [];`),
заполняется на `:176`. Колонка «CWD» означает: разрешается ли строка относительно
`Environment.CurrentDirectory` на момент вызова (актуально только для не-rooted строк).

| file:line | Операция | Источник строки | CWD-зависимость |
|---|---|---|---|
| `:99` | `Manifest => _manifest.AsReadOnly()` | оригинальные строки | нет (только чтение, observable-контракт) |
| `:214` | `_manifest.Count == 0` в тексте `InvalidOperationException` (`:213`–`:216`) | только количество | нет |
| `:228`–`:230` | `foreach (string stagedPath in _manifest) { if (!_fileOperations.Exists(stagedPath))` — pre-mutation existence precheck (M6.3B, `:223`–`:227`) | **оригинальные строки** | **ДА** (`StagedVolumeFileOperations.cs:26` → `File.Exists`) |
| `:232`–`:234` | `throw new FileNotFoundException(…, stagedPath)` | оригинальная строка попадает в `FileName` | нет (сообщает оригинал) |
| `:241`–`:242` | `firstAdditional = VolumePath(_destinationBasePath, _manifest.Count)` + `Exists` (M5.2 conflict probe) | `_destinationBasePath` (поле `:49`, присвоено в ctor `:88`) + `_manifest.Count` | **ДА**, если `destinationBasePath` не-rooted |
| `:244` | `throw new StagedVolumeConflictException(firstAdditional)` | то же | сообщение содержит не-rooted строку |
| `:290`–`:294` | публикация: `Move(_manifest[i], finalPath, overwrite: false)`, `finalPath = VolumePath(_destinationBasePath, i)` (`:292`) | **оригинальные строки** manifest + destination | **ДА** для обоих операндов |
| `:378`–`:380` | `RollbackPublish` шаг 3: `foreach (string staged in _manifest) TryDelete(staged, errors)` → `Delete` (`:387`–`:401`) | **оригинальные строки** | **ДА** |
| `:413`–`:423` | `BackupFinalVolumes`: `for i < _manifest.Count`, `finalPath = VolumePath(_destinationBasePath, i)` (`:415`), `Exists` (`:416`), `Move(finalPath, backupPath)` (`:422`) | destination (+ длина manifest) | **ДА** при не-rooted destination; `BuildBackupPath` (`:444`–`:453`) при пустом каталоге подставляет `"."` (`:447`–`:450`) |
| `:434`–`:438` | `RestoreBackups`: `Move(backupPath, finalPath)` | backup-пути, производные от destination | **ДА** косвенно |
| `:322`–`:332` | post-commit cleanup: `Delete(backupPath)` | backup-пути | **ДА** косвенно |
| `:480` | `Dispose`: `var victims = new List<string>(_manifest)` | **оригинальные строки** | **ДА** (через `Delete` `:493`) |
| `:481`–`:487` | dedupe: `foreach (string path in ProbeStagedVolumes()) if (!victims.Contains(path))` | manifest-строки vs probe-строки | сравнение ordinal (не `PathComparer` `:43`); при не-rooted путях после freeze множества строк могут разойтись (см. §6.4) |
| `:489`–`:503` | `Delete(path)` для victims, best-effort catch `IOException`/`UnauthorizedAccessException` | оба источника | **ДА** |
| `:511`–`:526` | `ProbeStagedVolumes`: `path = VolumePath(_stagedBasePath, i)` (`:516`) + `Exists` (`:517`) | `_stagedBasePath` (поле `:52`, присвоено в ctor `:89`) | **ДА** при не-rooted destination |
| `:533`–`:544` | `BuildStagedBasePath(destinationBasePath)`: `Path.GetDirectoryName` (`:535`), при пустом — `"."` (`:536`–`:540`), `Path.Combine` (`:543`) | аргумент конструктора | **ДА**; вызывается **в конструкторе** (`:89`), а не после `SetVolumes`, и `_manifest` **не использует** (уточнение к п.3 задания) |

Итог по механизму дефекта: нормализация выполняется только на `:150` и `:164` и **нигде не
сохраняется**; все поздние I/O-операции по staged-путям manifest (`:230`, `:293`, `:380`, `:480`→`:493`)
идут по оригинальным строкам. При не-rooted staged-пути множество, проверенное в `SetVolumes`
(относительно CWD на момент `:150`), и множество, над которым выполняется I/O (относительно CWD
на момент `:230`/`:293`/`:380`/`:493`), могут различаться. Это и есть validate/use inconsistency
(подтверждено ранее внешней сверкой: `05_EXTERNAL_AUDIT_VERIFICATION.md:73`).

---

## 2. Ответы на обязательные вопросы

### a) Есть ли сейчас реальные relative-path call sites в production?

**Не найдены.** Цепочка единственная: `MainViewModel.cs:1784` (picker) → `:1828`
(`CreateArchiveToFileAsync`) → `LzmaArchiveService.cs:218` (`new StagedVolumeSet(destinationPath)`)
→ `:226` (`StagedBasePath` как база потока записи) → `:257` (`SetVolumes(spanning.VolumePaths())`).
Путь приходит из `AvaloniaSaveFilePicker.cs:33` (`file.TryGetLocalPath()`); CLI-путь назначения
в production не строится (`Program.cs:12`, других источников нет). staged-пути, попадающие в
manifest, — производные от `StagedBasePath` (`VolumeSpanningWriteStream.cs:41`, `:51`), т.е. они
не-rooted **только если** не-rooted `destinationPath` (`BuildStagedBasePath`, `:533`–`:544`).

Оговорка (честность формулировки): формальной гарантии абсолютности в коде нет —
`grep -rn "IsPathRooted" --include=*.cs src/` даёт **0 совпадений**, нормализации/проверки
`destinationPath` в `LzmaArchiveService` нет, а `IArchiveService` — публичный контракт
(`src/Lzma.Ui/Services/IArchiveService.cs:153`, `:161`, `:217`), поэтому внешний вызывающий код
может передать относительный путь. Поведение `AvaloniaSaveFilePicker` (гарантированно абсолютный
локальный путь) в рамках этого шага не проверялось по исходникам Avalonia — утверждать это как
факт не могу.

**Вывод:** дефект латентный (defense-in-depth / hardening контракта), а не эксплуатируемый сегодня.
Это согласуется с внутренней оценкой «Medium (conditional)» (`01_AUDIT_SUMMARY.md:63`); внешняя
карточка AUD-005 помечена High (см. §0 и §7 F3-Q6).

В тестах относительные staged-пути **не передаются** (§1.3); относительный путь закреплён только
для `StagedDestination` (`StagedDestinationTests.cs:71`–`:76`).

### b) Может ли `Environment.CurrentDirectory` измениться между `SetVolumes` и `Commit` / `Dispose`?

Факты по репозиторию:

1. **Никто в коде CWD не меняет.** `grep -rn "SetCurrentDirectory\|Environment\.CurrentDirectory\|Directory\.GetCurrentDirectory" --include=*.cs src/ tests/` → 0 совпадений.
2. `VolumeManifestTests` в репозитории **нет** (`find` → 0 файлов) — ссылка задания на строки ~141–152 не подтверждается (см. §0).
3. `Path.GetTempFileName()` в репозитории **не используется** (`grep` → 0 совпадений; используется только `Path.GetTempPath()`). Утверждение о том, что он меняет CWD, в задании не подтверждается ничем в коде; по семантике BCL он создаёт нулевой файл во временном каталоге и CWD процесса не меняет (это утверждение о BCL, а не о репозитории).
4. UI-код CWD не меняет (п.1). Поведение сторонних компонентов (Avalonia `StorageProvider`, нативные диалоги платформы) в этом шаге не исследовалось — утверждать не могу.

Окна, в которых изменение CWD другим потоком повлияло бы на разрешение (CWD — состояние процесса,
а `Commit`/`Dispose` выполняются на thread-pool потоке внутри `Task.Run`):

- короткое окно `SetVolumes` → `Commit`: `LzmaArchiveService.cs:257` → `:258` (подряд, внутри одного делегата);
- короткое окно `SetVolumes` → `Dispose`: `:257` → `finally` `:280`;
- **длинное и практически значимое окно — вся фаза записи томов** `:225`–`:247`: тома открываются по
  путям из `StagedBasePath` (`VolumeSpanningWriteStream.cs:129`, `:41`), т.е. разрешаются
  относительно CWD **в момент открытия каждого тома**. При смене CWD во время записи разные тома
  могут физически оказаться в разных каталогах, а `SetVolumes` (`:257`) будет валидировать их
  относительно нового CWD. Минимальный freeze manifest это окно **не закрывает** (см. §7 F3-Q3).

**Вывод:** в текущем процессе смена CWD не доказана (никто в репозитории её не выполняет) и ничем
не запрещена. Для тест-раннера смена CWD прямо запрещена правилами
(`00_ENVIRONMENT.md:181`, `03_TEST_QUALITY.md:164`–`:166`) → CWD-сценарий допустим только в
отдельном дочернем процессе.

### c) Какие exception semantics изменятся при замораживании канонических путей?

- `FileNotFoundException` (`:232`–`:234`): сегодня `FileName` = **оригинальная** строка manifest
  (`stagedPath` из цикла `:228`). **Рекомендация: `FileName` = frozen-путь**, т.е. та самая строка,
  которая фактически передавалась в `_fileOperations.Exists` (`:230`). Обоснование: `FileName`
  должен описывать path identity, по которой выполнялась проверка; оригинал остаётся доступен через
  observable `Manifest` (`:99`). Текст сообщения (`:233`) не меняется.
  Влияние на тесты: `grep -rn "\.FileName" --include=*.cs tests/Lzma.Ui.Tests/` → **0 совпадений**,
  т.е. ни одна существующая проверка `FileName` не читает; единственный тест на это исключение —
  `StagedVolumeSetTests.cs:1228` (`Assert.Throws<FileNotFoundException>(() => set.Commit())`), он
  проверяет только тип. Сообщения исключений в тестах тоже не утверждаются
  (`grep -n "ex.Message" tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` → 0).
- `ArgumentException` в `SetVolumes` (`:144`–`:146`, `:155`–`:157`, `:168`–`:170`): тексты содержат
  оригинальный `path` и выбрасываются **до** сохранения в manifest → не меняются.
- `InvalidOperationException` (`:213`–`:216`) опирается на `_manifest.Count` → не меняется;
  `ObjectDisposedException` (`:117`, `:208`) → не меняется.
- `StagedVolumeConflictException` (`:244`, тип объявлен `:555`–`:565`): `ConflictingPath` строится из
  `_destinationBasePath` (`:241`) → при минимальном варианте B **не меняется**.
- `AggregateException` (`:275`–`:278`, `:310`–`:312`) и controlled-failure-граница
  (`IsControlledFailure`, `:403`–`:404`) → не меняются.
- **Новых типов исключений freeze не добавляет**: `Path.GetFullPath` уже вызывается сегодня на `:150`
  для каждого входа, поэтому его отказная поверхность (BCL `ArgumentException`/`NotSupportedException`
  на некорректной строке) не увеличивается и не перемещается — то же место, тот же вход.
- Порядок исключений и lifecycle не затрагиваются: disposed-guard `:206`–`:209`, state-guard
  `:211`–`:217`, one-shot `finally` `:334`–`:343`, commit point `:315`–`:317`.

### d) Как сохранить текущее поведение `Manifest` (контракт M6.2)?

Не трогать три места: поле `_manifest` (`:55`), его заполнение (`:176`) и свойство `Manifest`
(`:99`, `_manifest.AsReadOnly()`). Frozen-представление хранится в отдельном внутреннем поле и
наружу не публикуется. Тогда остаются валидными все существующие pin-проверки:
`StagedVolumeSetTests.cs:1387` (`Assert.Equal(firstManifest, set.Manifest)`), `:1481`, `:1488`,
`:1504`–`:1517` (читаемость после Dispose), `:1558`–`:1569` (immutability через приведение к
`IList<string>`, F2/AUD-004, закрыт commit `042ffeb`). Контракт задокументирован в
`docs/plans/CURRENT_WORK_STATE.md:200`–`:204` («оригинальные строки manifest сохраняются — это
действующий контракт M6.2»).

### e) Нужен ли отдельный internal-список/record для operational (frozen) путей?

**Да, но минимальный: один параллельный `List<string>`, без нового типа.**

- Значение `normalized` уже вычисляется в цикле валидации (`:150`) и сегодня выбрасывается.
  Достаточно собрать его в локальный список в том же цикле и после успешной валидации добавить
  рядом с `:176` (например, поле `_operationalManifest` + `_operationalManifest.AddRange(frozen)`).
  Оценка диффа: поле (+2 строки), локальный список и сбор в цикле (+2–3), сохранение (+1),
  замена источника строк в `:228`–`:234`, `:290`–`:293`, `:378`–`:380`, `:480` (4 точечные правки).
- Соответствие «оригинал ↔ frozen» — 1:1 по индексу, порядок зафиксирован контрактом
  (.001, .002, …; `VolumeSpanningWriteStream.cs:47`–`:53`). Инвариант равенства длин обеспечивается
  заполнением в одном месте; класс документирован как не-потокобезопасный (`:19`–`:20`),
  дополнительная защита не нужна.
- Record/кортеж `(Original, Frozen)` в одном списке **не рекомендуется**: он меняет способ
  построения observable `Manifest` (`:99`) и повышает риск задеть F2/M6.2 при том же поведении.
- Соотношение с `VolumeManifest`/`VolumeEntry`: **типы с такими именами в репозитории отсутствуют**
  (`grep -rn "class VolumeManifest\|record VolumeManifest\|class VolumeEntry\|record VolumeEntry\|struct VolumeEntry" --include=*.cs src/ tests/` → 0 совпадений).
  Единственное «manifest»-понятие в этом коде — `_manifest`/`Manifest` в `StagedVolumeSet` (`:55`, `:99`).
  Вопрос задания о соотношении с `VolumeManifest`/`VolumeEntry` к текущему коду не применим.

---

## 3. Сравнение вариантов A / B / C

Обозначения: M6.2 — observable `Manifest` = исходные строки; M6.1B — lifecycle/one-shot
(`:203`–`:219`, `:334`–`:343`); M4B — commit point (`:315`–`:317`); M5.2 — pre-mutation conflict
policy (`:238`–`:245`).

| Критерий | A: запретить не-rooted staged-пути | B: два представления (Manifest + frozen) | C1: freeze только не-rooted | C2: frozen в `_manifest`, оригиналы отдельно | C3: freeze и destination/staged-base в ctor |
|---|---|---|---|---|---|
| M6.2 (`Manifest`) | совместим (не трогает `:55`/`:99`/`:176`) | **полностью сохранён** | сохранён | формально сохранён, но observable-свойство строится иначе (`:99`) → выше риск F2-регрессии | сохранён |
| M6.1B lifecycle / M4B commit point | не затрагивает | **не затрагивает** | не затрагивает | не затрагивает | не затрагивает, но меняет значение `StagedBasePath` (`:96`), которое использует `LzmaArchiveService.cs:226` |
| M5.2 conflict policy (`:241`–`:245`) | не затрагивает | **не затрагивает** | не затрагивает | не затрагивает | меняет строку в `StagedVolumeConflictException.ConflictingPath` (`:244`) |
| Exception-тексты | **новый** текст `ArgumentException` (новая ветка отказа) + изменение input-контракта | меняется только `FileNotFoundException.FileName` (`:234`); текст тот же; тесты `.FileName` не читают | как B | как B | как B + изменятся строки в `ConflictingPath` и в путях backup |
| Закрывает validate/use inconsistency manifest | да (абсолютные пути CWD-независимы) | **да** | да для не-rooted; для rooted-неканонических входов валидация (`:150`) и I/O снова используют разные строки | да | да |
| Делает класс CWD-независимым целиком | **нет** (`_destinationBasePath`/`_stagedBasePath` остаются не-rooted: `:88`–`:89`, `:241`, `:292`, `:415`, `:516`, `:535`–`:543`) | **нет** (destination-сторона не трогается) | нет | нет | да, но ценой изменения observable-свойств и места физической записи томов |
| Объём диффа | ~5–8 строк в `SetVolumes` | ~6–12 строк в одном файле | ~6–12 строк | ~10–15 строк + перестройка `:99` | заметно больше: ctor + 5–6 мест + тесты на `StagedBasePath`; фактически выходит за allowlist A3 |
| Совместимость с существующими тестами | низкий риск по manifest (относительных входов нет, §1.3), но **противоречит** закреплённому контракту sibling-типа (`StagedDestinationTests.cs:71`–`:76`) и явному относительному branch `BuildStagedBasePath` (`:536`–`:540`) → рассогласование контрактов внутри одной фичи | риск один: `Path.GetFullPath` может лексически изменить уже-rooted строку (схлопывание `.`/`..`, дублирующихся разделителей, унификация `/`→`\` на Windows), а тесты сравнивают журнал операций посимвольно (`:104`–`:107`, `:338`–`:339`, `:431`–`:436`, `:1306`–`:1309`) и `Path.GetDirectoryName(...)` c `dir` (`:180`, `:1308`–`:1309`). Фактические входы тестов — `Path.Combine(Path.GetTempPath(), …)` + `.001`, т.е. уже канонические; **подтвердить можно только прогоном** (на design-шаге не выполнялся) | нулевой риск для rooted-входов, но нарушает требование `REVIEWER_F3.md:23–24` («валидация и I/O используют одну и ту же frozen path identity») | как B + риск для F2-теста (`:1558`–`:1566`) | требует правки `LzmaArchiveService.cs:226`-поведения и новых тестов → вне allowlist A3 (`A3_F3_fix.md:20–23`) |
| Соответствие allowlist A3 (`src/Lzma.Ui/Services/StagedVolumeSet.cs`) | да | **да** | да | да | нет (нужны другие файлы) |

Вариант «C4: нормализовать пути на границе сервиса (`LzmaArchiveService`)» рассмотрен и отклонён:
прямо запрещён allowlist A3 (`A3_F3_fix.md:20–23`) и не защищает других вызывающих публичного
`IArchiveService`.

---

## 4. Рекомендуемый вариант + обоснование

**Рекомендация: Вариант B** — observable `Manifest` остаётся исходными строками, а для всех поздних
I/O-операций вводится внутренний frozen operational path, вычисленный **один раз** в `SetVolumes`
из уже имеющегося значения `normalized` (`:150`).

Обоснование:

1. **Точно соответствует утверждённому направлению** (`A3_F3_fix.md:25–37`,
   `REVIEWER_F3.md:22–24`): одна и та же path identity для валидации и I/O, observable-контракт
   не меняется, comparer (`:42–43`) не меняется, symlink/reparse-разрешение не добавляется.
2. **Сохраняет все проверяемые контракты**: M6.2 (`:55`, `:99`, `:176` + pin-тесты `:1387`, `:1481`,
   `:1488`, `:1504`–`:1517`, `:1558`–`:1569`), M6.1B lifecycle (`:203`–`:219`, `:334`–`:343`),
   M4B commit point (`:315`–`:317`), M5.2 conflict policy (`:238`–`:245`), M6.3B existence precheck
   (`:223`–`:236`) — меняется только строка, передаваемая в seam.
3. **Минимальный дифф в одном файле** из allowlist A3; новых типов, новых исключений, новых
   отказных режимов не появляется (§2c).
4. **Не ломает поддержку относительных путей как таковую** (в отличие от A): sibling-контракт
   `StagedDestinationTests.cs:71`–`:76` и относительный branch `BuildStagedBasePath` (`:536`–`:540`)
   остаются согласованными.
5. **Вариант A отклонён**: он не закрывает destination-сторону (`:241`, `:292`, `:415`, `:516`),
   то есть не устраняет CWD-зависимость класса, но при этом меняет input-контракт и создаёт
   риск ложного ощущения «F3 закрыт». Запретить не-rooted `destinationBasePath` нельзя без правки
   конструктора и поведения `LzmaArchiveService.cs:218`/`:226` (вне allowlist A3).
6. **C1 отклонён** (разводит identity валидации и I/O для rooted-неканонических входов — прямое
   нарушение критерия ревью `REVIEWER_F3.md:23–24`); **C2 отклонён** (лишний риск для F2/M6.2 при
   том же поведении); **C3 отклонён для этого шага** (меняет observable `StagedBasePath`, `:96`,
   и место физической записи томов, `LzmaArchiveService.cs:226`; выносится как follow-up, §7 F3-Q3).

Границы честности рекомендации (обязательно к фиксации в A3/A11):

- freeze **лексический** (`Path.GetFullPath`): он **не** разрешает symlink/reparse-точки, **не**
  проверяет ownership и **не** устраняет TOCTOU. Это SEC-003 (фаза D), не F3.
- freeze manifest **не** делает `StagedVolumeSet` CWD-независимым целиком: final/backup/conflict/probe
  пути по-прежнему строятся из `_destinationBasePath`/`_stagedBasePath` (§1.4, §7 F3-Q3).
- никаких гарантий атомарности/сохранения существующего архива/обязательной очистки этот шаг
  не добавляет и не подтверждает.

---

## 5. Предлагаемый RED-тест (описание, без кода)

### 5.1. Основной (соответствует A2 и ACCEPTANCE_A)

Имя (согласно `A2_F3_red.md:69`): `SetVolumes_RelativePaths_UseFrozenValidatedPathIdentity`.
Файл: `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` (расширение существующего файла —
`03_TEST_QUALITY.md:178`–`:179`) + дочерний процесс-проба (§5.2).

Ключевое решение сценария: **`destinationBasePath` — абсолютный (`dirA\archive`), staged-пути —
относительные (`"staged.001"`, `"staged.002"`)**. Причина: минимальный вариант B замораживает
только manifest, а final/backup/conflict-пути строятся из `_destinationBasePath` (`:241`, `:292`,
`:415`). При относительном destination тест остался бы красным и после корректного фикса
(публикация уехала бы в dirB) — то есть не различал бы base и future по целевой причине.

Сценарий:

1. Родительский xUnit-тест создаёт в `Path.GetTempPath()` под GUID-каталогом два каталога
   `dirA` и `dirB` (абсолютные пути) и раскладывает файлы с различимыми байтами:
   - `dirA\staged.001 = "A1"`, `dirA\staged.002 = "A2"` (валидные staged-источники);
   - `dirB\staged.001 = "B1-sentinel"`, `dirB\staged.002 = "B2-sentinel"` (sentinel — файлы,
     которыми транзакция **не владеет**);
   - `dirA\archive.001 = "OLD-A1"`, `dirA\archive.002 = "OLD-A2"` (существующий набор назначения —
     проверяет backup/preservation и cleanup `*.bak`);
   - `dirB\archive.001`, `dirB\archive.002` **не создаются**.
2. Родитель запускает дочерний процесс-пробу с аргументами `--dirA <abs> --dirB <abs> --mode commit`
   и `ProcessStartInfo { WorkingDirectory = dirA, UseShellExecute = false, RedirectStandardOutput = true }`
   (паттерн запуска — как в `BZip2Encoder.Tests.cs:131`–`:141`, плюс `WorkingDirectory`).
   **Глобальный CWD раннера не изменяется ни в одной точке теста.**
3. Проба (в своём процессе): устанавливает `Environment.CurrentDirectory = dirA`; создаёт
   `StagedVolumeSet(Path.Combine(dirA, "archive"), <реальный seam>)`; вызывает
   `SetVolumes(["staged.001", "staged.002"])`; затем `Environment.CurrentDirectory = dirB`;
   затем `Commit()`; затем `Dispose()`. В stdout печатает журнал: прочитанные `Manifest`-строки,
   все пути, переданные в `Exists`/`Move`/`Delete` (через декоратор seam), тип/`FileName`
   исключения, если оно было. Завершается с кодом 0 (сценарий отработал) или отличным (проба не
   смогла выполниться — родитель обязан отличить это от assert-падения).
4. Родитель после выхода пробы проверяет **фактическое состояние файловой системы** абсолютными
   путями (assertions до cleanup, cleanup в `finally` — `03_TEST_QUALITY.md:170`–`:171`):
   - **И1**: `dirA\archive.001` содержит `"A1"`, `dirA\archive.002` содержит `"A2"`
     (опубликованы именно те байты, чья path identity была валидирована).
   - **И2**: `dirB\staged.001` и `dirB\staged.002` существуют и содержат `"B1-sentinel"`/`"B2-sentinel"`
     (чужие файлы не тронуты).
   - **И3**: `dirA\staged.001` и `dirA\staged.002` отсутствуют (staged-источники потреблены
     публикацией/очисткой).
   - **И4**: в `dirA` не осталось файлов `*.bak` (backup cleanup после commit point, `:315`–`:332`);
     `"OLD-A1"`/`"OLD-A2"` не являются содержимым опубликованных томов.
   - **И5**: в журнале пробы каждый путь, переданный в seam, — rooted (это же утверждение должно
     выполняться и после фикса; служит негативным контролем «fix действительно заморозил пути»).
   - **И6**: `Manifest` в журнале пробы — исходные относительные строки `"staged.001"`, `"staged.002"`
     (pin M6.2, должен оставаться истинным и на base, и после фикса).
5. Режим `--mode dispose` (вторая часть того же теста или отдельный факт): CWD=`dirA`,
   `SetVolumes(["staged.001"])`, CWD=`dirB`, `Dispose()`. Инварианты: `dirB\staged.001` цел
   с байтами sentinel, `dirA\staged.001` удалён.
6. Режим `--mode control` (негативный контроль, зелёный и на base): тот же сценарий **без** смены
   CWD. Обязан пройти на base-коде → доказывает, что RED вызван именно сменой CWD, а не
   setup/инъекцией/компиляцией (`03_TEST_QUALITY.md:150`–`:152`, `A2_F3_red.md:63–64, :74–77`).

Почему тест красный на base и зелёный после варианта B:

- **base**: `_manifest` содержит `"staged.001"`/`"staged.002"` (`:176`), поэтому
  `Exists(stagedPath)` (`:230`) и `Move(_manifest[i], finalPath)` (`:293`) разрешаются относительно
  CWD=`dirB`. Precheck проходит (sentinel в dirB существует), backup уводит `dirA\archive.00N`
  в `*.bak`, публикация переносит **`dirB\staged.00N`** в `dirA\archive.00N`. Нарушаются сразу три
  инварианта: И1 (`dirA\archive.001` = `"B1-sentinel"`), И2 (`dirB\staged.001` исчез — уничтожен
  файл, которым транзакция не владеет), И3 (`dirA\staged.001` остался — staged-файл утёк).
  Причина падения — именно validate/use inconsistency.
- **после B**: в `SetVolumes` один раз вычисляется frozen-путь (`dirA\staged.00N`), все поздние
  операции (`:230`, `:293`, `:380`, `:480`→`:493`) идут по нему независимо от CWD → И1–И4 выполняются,
  И5 становится истинным, И6 не меняется.

Почему тест не может быть зелёным случайно:

- это не «assert-only»: проверяются байты и состав каталогов в двух независимых каталогах
  (`03_TEST_QUALITY.md:153`–`:155`, `ACCEPTANCE_A.md:29`–`:31`);
- это не self-referential: утверждения делает родитель по реальному состоянию ФС, а не по сообщениям
  production-кода; байты sentinel в `dirB` отличаются от staged-байтов в `dirA`, поэтому «правильный»
  результат недостижим без разрешения путей именно в `dirA`;
- ложно-красный сценарий исключается режимом `control` (п.6) и проверкой exit code/журнала пробы;
- CWD меняется только в дочернем процессе → параллельный xUnit-раннер не затрагивается
  (`00_ENVIRONMENT.md:181`, `03_TEST_QUALITY.md:164`–`:166`).

### 5.2. Хост дочернего процесса (нужно решение владельца — §7 F3-Q4)

Проблема: `StagedVolumeSet` — `internal`, доступ открыт только сборке `Lzma.Ui.Tests`
(`src/Lzma.Ui/Lzma.Ui.csproj:26`–`:28`: `<InternalsVisibleTo Include="Lzma.Ui.Tests" />`),
а готового CWD-образца в репозитории нет (§0). Варианты:

- **H1 (рекомендую, если правка production запрещена):** новый test-only console-проект
  `tests/Lzma.Ui.CwdProbe/` (`OutputType=Exe`, `net10.0`, `ImplicitUsings`/`Nullable enable`),
  который **включает production-исходники компиляцией**:
  `<Compile Include="..\..\src\Lzma.Ui\Services\StagedVolumeSet.cs" />` и
  `StagedVolumeFileOperations.cs` (оба internal-типа в одной сборке → доступны), плюс
  `ProjectReference` на `Lzma.Core` (нужен public `VolumeSpanningWriteStream`,
  `src/Lzma.Core/SevenZip/Writing/VolumeSpanningWriteStream.cs:41`). Production-файлы не меняются.
  Доставка exe в тест: `ProjectReference` из `Lzma.Ui.Tests` (тогда путь детерминирован относительно
  `AppContext.BaseDirectory`) либо явная сборка + capability-probe с явной причиной падения,
  если exe не найден (`03_TEST_QUALITY.md:167`–`:169`; тихий `return;` запрещён —
  `00_ENVIRONMENT.md:184`). Минус: проба исполняет ту же **исходную** копию кода, а не бинарник
  `Lzma.Ui` (дрейф маловероятен — файл один и тот же, но это надо признать в отчёте A2).
- **H2 (проще и честнее по артефакту, но требует разрешения):** одна строка
  `<InternalsVisibleTo Include="Lzma.Ui.CwdProbe" />` в `src/Lzma.Ui/Lzma.Ui.csproj` + пробный
  проект с `ProjectReference` на `Lzma.Ui`. Плюс: тестируется реальный бинарник. Минус: правка
  production-файла вне allowlist A2/A3 (`A2_F3_red.md:12–23`, `A3_F3_fix.md:20–23`) →
  нужно отдельное решение владельца и обновление allowlist.
- **H3 (не рекомендую):** вложенный `dotnet test --filter …` по тому же `Lzma.Ui.Tests`.
  Требует env-guard и тихий пропуск внутреннего факта (иначе он менял бы глобальный CWD раннера),
  что прямо запрещено `00_ENVIRONMENT.md:184` и `03_TEST_QUALITY.md:169`; плюс медленно и хрупко
  (зависимость от CLI, `--no-build`, таймауты).

### 5.3. Дополнительный in-process тест (дешёвая страховка, не замена основному)

Имя: `Commit_UsesFrozenOperationalPaths_ForRelativeStagedInputs` (тот же файл). Идея: передать
относительные staged-строки, снять `Path.GetFullPath`-снимок до `SetVolumes`, вызвать `Commit()`
(и/или `Dispose()`) и утверждать, что каждый путь в журнале seam равен снимку и rooted, при этом
`set.Manifest` — исходные относительные строки. Существующий `StagedFileOperationsFake`
(`StagedVolumeSetTests.cs:1588`) уже журналирует `MoveCalls` (`:1606`) и `DeleteCalls` (`:1608`),
но **не** журналирует `Exists` (`:1610`) → расширение fake это отдельный шаг (TST-003,
`02_ROADMAP.md:71`, `:237`), смешивать с A2 нельзя.
Ограничение: тест доказывает **строки, переданные в seam**, а не фактическое разрешение ОС,
поэтому `ACCEPTANCE_A.md:29`–`:31` (байты sentinel, состав каталогов) он сам по себе не закрывает.
CWD не меняет → правила раннера не нарушает.

---

## 6. Возможные compatibility impacts

1. **`FileNotFoundException.FileName`** (`:234`): original → frozen (решение §2c, подлежит
   утверждению — §7 F3-Q2). Тексты сообщений не меняются. Тестов, читающих `.FileName`, нет.
2. **Журнал seam для не-rooted входов**: аргументы `Exists` (`:230`), source `Move` (`:293`),
   `Delete` (`:380`, `:493`) станут абсолютными. Сегодня таких входов нет ни в production (§2a),
   ни в тестах (§1.3) → видимых изменений нет.
3. **Лексическая нормализация уже-rooted строк** — главный остаточный риск: `Path.GetFullPath`
   может изменить строку (схлопывание `.`/`..`, дублирующихся разделителей, унификация `/`→`\`
   на Windows, возможное изменение регистра буквы диска). Существующие тесты сравнивают журнал
   операций посимвольно (`StagedVolumeSetTests.cs:104`–`:107`, `:338`–`:339`, `:431`–`:436`,
   `:1306`–`:1309`) и `Path.GetDirectoryName(move.Destination)` с `dir` (`:180`, `:1308`–`:1309`).
   Фактические входы (`Path.Combine(Path.GetTempPath(), …)` + суффиксы `.00N`) канонические,
   поэтому ожидаем идентичность, но **подтвердить это можно только прогоном** в A2/A3
   (на design-шаге сборка и тесты не запускались). Особый случай, за которым надо следить:
   `LzmaArchiveServiceRealFolderTests.cs:37` (`Path.Combine(root, "..", …)`) — но это ветка
   `StagedDestination` (volumeSize по умолчанию 0, вызов `:40`), которую A3 не трогает.
4. **Dispose dedupe** (`:480`–`:487`): `victims.Contains(path)` сравнивает строки manifest со
   строками `ProbeStagedVolumes()` (`:516`, строятся из `_stagedBasePath`). При абсолютном
   `destinationBasePath` они совпадают как сегодня; при не-rooted `destinationBasePath` после freeze
   перестанут совпадать → один и тот же физический файл получит два вызова `Delete` (для реального
   `File.Delete` вторая операция — no-op без исключения; для тестового fake — лишний элемент в
   `DeleteCalls`, `:1608`). Существующие тесты используют абсолютные пути → не ломаются.
   Рекомендуется зафиксировать это в XML-doc/отчёте A3 и **не** менять comparer на `:483`
   (ordinal) в рамках F3 — это попутный рефакторинг, запрещённый `AGENTS.md` §1 и `00_ENVIRONMENT.md`.
5. **Observable-свойства** `Manifest` (`:99`), `DestinationBasePath` (`:93`), `StagedBasePath` (`:96`)
   не меняются → `LzmaArchiveService.cs:226` и pin-тесты `:979`–`:980`, `:1505`–`:1516` не затрагиваются.
6. **Публичный API не меняется**: `IStagedVolumeFileOperations`
   (`src/Lzma.Ui/Services/StagedVolumeFileOperations.cs:8`–`:18`) и его реализация (`:24`–`:31`)
   остаются как есть; `IArchiveService` не трогается; production call site `LzmaArchiveService.cs:257`
   не меняется (freeze происходит внутри `SetVolumes`).
7. **Производительность**: дополнительных вызовов `Path.GetFullPath` freeze не добавляет —
   значение уже вычисляется на `:150`. O(N²)-блок коллизий (`:161`–`:172`) — это AUD-007
   (`01_AUDIT_SUMMARY.md:65`), **не трогать** в этом шаге (запрет на смешение дефектов,
   `AGENTS.md` §5).
8. **Чего fix НЕ даёт** (для doc sync A11): класс по-прежнему CWD-зависим по destination-стороне
   (`:241`, `:292`, `:415`, `:516`, `:535`–`:543`) и по фазе записи томов
   (`LzmaArchiveService.cs:225`–`:247`, `VolumeSpanningWriteStream.cs:129`); symlink/reparse/TOCTOU
   не закрываются; атомарность/сохранение существующего архива/гарантированная очистка — не
   заявляются.

---

## 7. Открытые вопросы для владельца

### 7.0 Решения владельца (2026-10-13) — вопросы закрыты

```text
F3-Q1  = Вариант B утверждён (A и C1/C2/C3 отклонены; C3 — отдельный follow-up)
F3-Q2  = FileNotFoundException.FileName содержит frozen (канонический) путь
F3-Q3  = destination-сторона НЕ расширяется; закрытие F3 формулируется ограниченно:
         «validate/use consistency для staged-путей manifest»
F3-Q4  = H2: новый test-only проект tests/Lzma.Ui.CwdProbe + одна строка InternalsVisibleTo
         в src/Lzma.Ui/Lzma.Ui.csproj (прецедент — строка 27 того же файла)
F3-Q4a = проба включается в LzmaSharp.sln и CI; отсутствие бинарника -> capability-skip
         с явной причиной
F3-Q5  = in-process seam-тест отложен до TST-003 (журналирование StagedFileOperationsFake)
F3-Q6  = severity AUD-005 в документации: Medium (conditional) + оговорка про внешнюю High
F3-Q7  = коррекция ссылок выполняется: A1-cite (готово), A1-cite-2 (остальные карточки)
F3-Q8  = окно «CWD меняется во время записи томов» — отдельное известное ограничение,
         в A3 не исправляется
```

Нумерация переименована из `Q*` в `F3-Q*`, чтобы не пересекаться с процессными решениями
владельца Q1–Q15 (2026-10-12). Ниже — исходные формулировки вопросов.

- **F3-Q1 (блокирующий A2/A3).** Утвердить вариант: рекомендация — **B** (§4). A и C1/C2/C3 — отклонены
  с обоснованием; C3 (freeze destination/staged-base) — как отдельный follow-up.
- **F3-Q2.** `FileNotFoundException.FileName` (`:234`): **frozen** (рекомендация, §2c) или original?
  Решение должно быть зафиксировано в XML-doc `Commit` (`A3_F3_fix.md:43–44`) и проверено ревью
  (`REVIEWER_F3.md:23`–`:24`).
- **F3-Q3.** Расширять ли F3 на destination-сторону (`_destinationBasePath`, `_stagedBasePath`,
  final/backup/conflict/probe-пути, `:241`, `:292`, `:415`, `:516`, `:535`–`:543`)? Минимальный A3 —
  нет. Тогда формулировка закрытия F3 обязана быть ограниченной: «validate/use consistency для
  staged-путей manifest», без заявления CWD-независимости класса. Расширение затрагивает observable
  `StagedBasePath` (`:96`) и `LzmaArchiveService.cs:226` → отдельный шаг, отдельные тесты, решение владельца.
- **F3-Q4 (блокирующий A2).** Хост дочернего процесса для CWD-теста: **H1** (новый test-only проект
  `tests/Lzma.Ui.CwdProbe` с compile-include production-исходников, без правки production) или
  **H2** (одна строка `InternalsVisibleTo` в `src/Lzma.Ui/Lzma.Ui.csproj` + `ProjectReference`)?
   **Решено (F3-Q4 = H2, 2026-10-13).** Allowlist A2 обновлён: `A2_F3_red.md:12–23` разрешает
   новый test-only проект `tests/Lzma.Ui.CwdProbe` и ровно одну строку `InternalsVisibleTo` в
   `src/Lzma.Ui/Lzma.Ui.csproj`. **F3-Q4a:** проба включается в `LzmaSharp.sln` и CI; при отсутствии бинарника —
   capability-probe skip с явной причиной (`03_TEST_QUALITY.md:167`–`:169`), тихий `return` запрещён.
- **F3-Q5.** Нужен ли дополнительный in-process seam-тест (§5.3) вместе с child-process тестом?
  Его реализация требует журналирования `Exists` в `StagedFileOperationsFake` (`:1610`), а расширение
  fake — отдельный шаг TST-003 (`02_ROADMAP.md:71`, `:237`).
- **F3-Q6.** Severity-рассогласование AUD-005: `01_AUDIT_SUMMARY.md:63` — «Medium (conditional)»,
  внешняя карточка — High. Какую оценку фиксировать в doc sync (A11)?
- **F3-Q7.** Устаревшие line-ссылки: обновлять ли в A11 ссылки `05_EXTERNAL_AUDIT_VERIFICATION.md:73`,
  `01_AUDIT_SUMMARY.md:63` и `tasks/A1_F3_design.md` на фактические строки HEAD `042ffeb` (§0),
  включая несуществующие `VolumeManifestTests` и `SevenZipDecodingOptionsTests`?
- **F3-Q8.** Нужен ли отдельный тикет на окно «CWD меняется во время записи томов»
  (`LzmaArchiveService.cs:225`–`:247` + `VolumeSpanningWriteStream.cs:129`)? F3 его не закрывает.

---

## 8. Самопроверка по DOD шага A1

| Требование DOD | Статус | Где |
|---|---|---|
| Покрыты все 7 пунктов «ЧТО СДЕЛАТЬ» | да | п.1–2 → §1.4 (файл прочитан целиком, 565 строк); п.2 → §1.2 + `StagedVolumeFileOperations.cs:8`–`:31` (§1.4, §6.6); п.3 → §1.4 (таблица всех использований с CWD-колонкой); п.4 → §1.1–§1.3, §2a; п.5 → §2a–§2e; п.6 → §3–§4; п.7 → §5 |
| Каждое утверждение о call site имеет file:line | да | §0, §1.1–§1.4, §2, §3, §5, §6 |
| Рекомендация явно сохраняет observable original `Manifest`, M6 lifecycle, M4B commit point | да | §4 п.2 (+ §2d, §3) |
| Отчёт не утверждает symlink/TOCTOU-защиту | да | §4 «Границы честности», §6.8 |
| Изменён только один новый Markdown-файл | да | §9 |
| Сборка/тесты не запускались, счётчики не выдуманы | да | шапка отчёта, §6.3, §0 |

---

## 9. Выполненные проверки (фактические команды)

```bash
git status --short            # пусто (до и после создания отчёта)
git branch --show-current     # fix/sec002-multivolume-transaction
git log -1 --format='%H %s'   # 042ffebebe8e7fb6d26a7fe1b493d1691adf698e
```

Чтение файлов: `src/Lzma.Ui/Services/StagedVolumeSet.cs` (полностью, 565 строк),
`src/Lzma.Ui/Services/StagedDestination.cs` (полностью, 111 строк),
`src/Lzma.Ui/Services/StagedVolumeFileOperations.cs` (полностью, 31 строка),
`src/Lzma.Ui/Services/LzmaArchiveService.cs` (`:150`–`:300`, `:380`–`:470`),
`src/Lzma.Ui/Services/AvaloniaSaveFilePicker.cs`, `src/Lzma.Ui/Program.cs`,
`src/Lzma.Ui/Lzma.Ui.csproj`, `src/Lzma.Core/SevenZip/Writing/VolumeSpanningWriteStream.cs` (`:1`–`:70`),
`tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` (выборочно + все вхождения `_manifest`/`SetVolumes`/`Manifest`/fake),
`tests/Lzma.Ui.Tests/StagedDestinationTests.cs`, `tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj`,
`docs/plans/CURRENT_WORK_STATE.md` (`:190`–`:225`), файлы пакета
`.agent/plans/security-remediation-2026-09-30/` (`00`, `01`, `02`, `03`, `05`,
`acceptance/ACCEPTANCE_A.md`, `review/REVIEWER_F3.md`, `tasks/A1_F3_design.md`, `A2_F3_red.md`, `A3_F3_fix.md`).

Поиск: `grep -rn` по `_manifest`, `GetFullPath`, `IsPathRooted`, `CurrentDirectory`,
`SetCurrentDirectory`, `GetTempFileName`, `DirectoryNotFoundException`, `VolumeManifest|VolumeEntry`,
`ProcessStartInfo|WorkingDirectory|Process.Start`, `FileNotFoundException`, `\.FileName`, `ex.Message`,
`CreateArchiveToFileAsync|CreateZipToFileAsync|WriteArchiveAsync`, `PickSavePathAsync`, `volumeSize`;
`find` по `VolumeManifestTests*`, `*DecodingOptions*`, `*Manifest*`; `wc -l`; `cat .gitignore`,
`.git/info/exclude` (подтверждено: `.agent/` исключён локально, поэтому этот отчёт не появляется в
`git status --short`).

**Не выполнялось** (запрещено шагом): `dotnet build`, `dotnet test`, любые git-команды, изменяющие
состояние (commit/checkout/reset/clean/stash), правки любых файлов кроме этого отчёта.
