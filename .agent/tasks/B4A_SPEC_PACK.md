# SPEC-PACK B4a — покрытие отката для ZIP in-memory и потокового маршрута на длинном пути

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Шаг ТЕСТОВЫЙ: production-код не менять. Все `file:line` сверены тимлидом на HEAD `4565fc8`.
> Валидация отрицательных Zip64-размеров — отдельный шаг **B4b** (другой reason for change).

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      4565fc8 «Док: отразить расширенные пути Windows и снятие интерим-ограничения»
Worktree:  CLEAN (HEAD == origin)
Baseline:  ЗЕЛЁНЫЙ. Windows: Lzma.Core.Tests 1731 passed / 0 failed / 0 skipped,
           Lzma.Ui.Tests 226/0/0 (итого 1957); Rebuild — 0 ошибок, 67 уникальных предупреждений.
           CI run 39050282290 (03adfd8) и 39051520646 (4565fc8) — success на трёх ОС.
Фреймворк: xunit.v3 3.2.2 (Assert.Skip доступен), TFM тестов net10.0, Lzma.Core — net8.0.
```

## 2. Зачем этот шаг

Кросс-семейные ревью B3 и B3b-2b зафиксировали два пробела покрытия:

1. **TX-EX-03 (дизайн SEC-001, раздел 5.4 отчёта B1):** откат всей операции для ZIP **in-memory**
   маршрута не покрыт — отказ на N-м элементе после успешной публикации первых N−1.
   `ZipExtractor.ExtractCore` общий для обоих ZIP-маршрутов, поэтому staged-фикс шага B3
   предположительно покрывает in-memory сразу. Это нужно **подтвердить тестом**, а не считать
   выполненным: если тест окажется зелёным сразу, он фиксируется как characterization-тест
   (это допустимо и честно), а не как RED.
2. **Потоковый маршрут на длинном пути:** обёртка `ZipStreamExtractor.cs:98` (единственный
   файловый вызов этого файла) не имеет ни одного теста — интеграционные тесты длинных путей
   идут через in-memory `ExtractCore`.

## 3. Allowlist (строго)

```text
tests/Lzma.Core.Tests/Zip/ZipExtractorRollback.Tests.cs     — НОВЫЙ файл (откат in-memory)
tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs     — добавить ОДИН тест (stream + длинный путь)
.agent/reports/B4A_ROLLBACK_COVERAGE_REPORT.md              — отчёт (инкрементально)
```

Запрещено: менять production-код (`src/**`), существующие тесты (кроме добавления одного нового
теста в указанный файл — править уже написанные тесты нельзя), `ZipStreamReader.cs` (это B4b),
csproj/sln, `.github/**`, `docs/**`, план-файлы; package references; подавление предупреждений;
коммиты и push.

## 4. Line map и факты (сверено на HEAD 4565fc8)

```text
src/Lzma.Core/Zip/ZipExtractor.cs (349 строк)
  :26   public static ZipExtractResult ExtractToDirectory(IReadOnlyList<ZipEntry> entries,
          string destinationDirectory, bool overwrite = false,
          IProgress<string>? currentFile = null, CancellationToken token = default)
  :36   return ExtractCore(...)   — in-memory передаёт writeAt: (i, stagedPath) =>
  :42     File.WriteAllBytes(StagedExtractionJournal.ToFileSystemPath(stagedPath), entries[i].Bytes)
  :57   internal static ZipExtractResult ExtractCore(int count, Func<int,string> nameAt,
          Func<int,bool> isDirAt, Func<int,string,ZipExtractResult> writeAt,
          string destinationDirectory, bool overwrite, IProgress<string>? currentFile,
          CancellationToken token, Func<int,long>? sizeAt = null)
  :129–141 pre-flight проверки (место, затем длина пути) — до первой мутации
  :147–150 создание root (ПЕРВАЯ МУТАЦИЯ) + journal.TrackCreatedDirectory(root)
  :186–197 staged-запись: CreateStagedPath → TrackUnpublishedStaged → writeAt(i, stagedPath) →
          при written != Ok немедленный return → Publish → RemoveUnpublishedStaged
  :199–205 journal.Commit(); committed = true; best-effort CleanupAfterCommit()
  :207–211 finally при !committed → journal.Rollback()
  :213–223 граница ошибок: OperationCanceledException → throw; IOException → IOError;
          UnauthorizedAccessException → IOError
  :230–246 поэлементные проверки: Directory.Exists(fullPath) → InvalidData;
          File.Exists(fullPath) && !overwrite → InvalidData

src/Lzma.Core/Zip/ZipStreamExtractor.cs (266 строк)
  :33–41 public static ZipExtractResult ExtractToDirectory(Stream archive,
          IReadOnlyList<ZipStreamEntry> entries, string destinationDirectory, bool overwrite = false,
          IProgress<string>? currentFile = null, CancellationToken token = default,
          IProgress<SevenZipProgress>? progress = null, byte[]? password = null)
  :98   using var file = new FileStream(StagedExtractionJournal.ToFileSystemPath(stagedPath),
          FileMode.Create, FileAccess.Write);   ← ЕДИНСТВЕННЫЙ файловый вызов файла

src/Lzma.Core/Zip/ZipEntry.cs:7
  public readonly record struct ZipEntry(string Name, byte[] Bytes, bool IsDirectory);
src/Lzma.Core/Lzma.Core.csproj:36
  <InternalsVisibleTo Include="$(MSBuildProjectName).Tests" />  ⇒ internal ExtractCore доступен тестам
```

Образцы конвенций: `tests/Lzma.Core.Tests/Zip/ZipExtractor.Tests.cs` (4 теста in-memory маршрута),
`tests/Lzma.Core.Tests/Zip/ZipStreamExtractorTransactional.Tests.cs` (helper'ы `F`, `TempDir`,
`MakeFilled`; создание архива через `ZipStreamWriter.Write(...)`; чтение каталога через
`ZipStreamReader.ReadCentralDirectory`), `tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs`
(`NewTempDir`, `MakePath`, обёртка `StagedExtractionJournal.ToFileSystemPath` для длинных путей).

## 5. Требуемые тесты

### 5.1 Новый файл `ZipExtractorRollback.Tests.cs` (namespace `Lzma.Core.Tests.Zip`)

**Тест 1 — `ExtractCore_ОтказНаВторомЭлементе_ПрежниеБайтыОбоихФайловВосстановлены`** (TX-EX-03)

- Два элемента: `file0.bin` (байты `D0`) и `file1.bin` (байты `D1`), оба ненулевого размера.
- В каталоге назначения заранее существуют `file0.bin` == sentinel `S0` и `file1.bin` == sentinel `S1`
  (sentinel-байты отличаются от `D0`/`D1`; проверить это в setup через `Assert.NotEqual`).
- Вызов **internal** `ZipExtractor.ExtractCore` с `overwrite: true` и делегатом `writeAt`, который:
  - для `i == 0` реально пишет байты в staged-путь и возвращает `Ok`;
  - для `i == 1` **бросает `IOException`** (имитация отказа записи; seam не нужен — делегат тестовый).
  Запись в staged-путь выполнять через `StagedExtractionJournal.ToFileSystemPath(stagedPath)`,
  чтобы тест не обходил механизм (урок MAJOR 2 из ревью B3b-2b).
- Ожидания (именно в этом порядке, до cleanup):
  - `Assert.Equal(ZipExtractResult.IOError, result)` — `IOException` маппится границей `:213–223`;
  - `file0.bin` существует и его байты == `S0` (первый элемент был опубликован, затем откачен);
  - `file1.bin` существует и его байты == `S1`;
  - в каталоге назначения нет `*.tmp` и `*.bak` (`Directory.GetFiles(..., SearchOption.AllDirectories)`);
  - успех НЕ сообщается (это покрывается первым assertion, но зафиксировать комментарием).
- **Важно для отчёта:** тест ожидается ЗЕЛЁНЫМ сразу (staged-фикс B3 уже в общем ядре). Если он
  упадёт — это реальная находка: вернуть `BLOCKED` с фактическим текстом ошибки, НЕ подгонять тест.

**Тест 2 — `ExtractCore_ОтрицательныйРезультатНаВторомЭлементе_ОткатываетПервый`**

- То же, но делегат для `i == 1` возвращает `ZipExtractResult.InvalidData` (не бросает).
- Ожидания: результат `InvalidData`; оба sentinel-файла восстановлены; остатков `*.tmp`/`*.bak` нет.
- Цель: покрыть ветвь «отрицательный результат» отдельно от ветви «исключение».

**Тест 3 — `ExtractCore_НовыеФайлы_ПриОткатеУдаляются_ИПрежниеНеТронуты`**

- В назначении существует только `keep.bin` == sentinel `S` (его НЕТ в архиве).
- Архив: `new0.bin` и `new1.bin`; делегат пишет `new0.bin` успешно, на `new1.bin` бросает `IOException`.
- Ожидания: `IOError`; `new0.bin` НЕ существует (опубликованный `CreatedNew` удалён откатом);
  `keep.bin` существует и байты == `S` (файл без backup не удаляется никогда);
  остатков `*.tmp`/`*.bak` нет.

### 5.2 Один новый тест в `ZipExtractPathLength.Tests.cs`

**`ExtractToDirectory_Stream_ДлинныйПуть_ИзвлекаетУспешно`**

- Реальный ZIP-архив в seekable `MemoryStream` через `ZipStreamWriter.Write(...)` (без шифрования),
  один элемент `file.txt`.
- Каталог назначения суммарной длиной ~300 символов с короткими компонентами (каждый < 234),
  как в существующем интеграционном тесте этого файла.
- Если `StagedExtractionJournal.IsPathTooLongForStaging(testFilePath)` — видимый `Assert.Skip`
  с явной причиной (тихий `return` запрещён).
- Извлечение через **публичный** `ZipStreamExtractor.ExtractToDirectory(read, entries, dest,
  overwrite: false, currentFile: null, token: default, progress: null, password: null)`.
- Ожидания: `ZipExtractResult.Ok`; содержимое прочитано (через `ToFileSystemPath`) и совпадает;
  в каталоге назначения нет `*.tmp`/`*.bak`.
- Cleanup в `finally` через `ToFileSystemPath` (иначе удаление длинного пути может отказать).
- Править существующие тесты этого файла ЗАПРЕЩЕНО — только добавить новый.

## 6. Критерии приёмки (DoD)

- [ ] `dotnet build LzmaSharp.sln -c Release --no-incremental` → 0 ошибок, **не больше 67**
      уникальных предупреждений (новые перечислить; подавление запрещено).
- [ ] `dotnet test tests/Lzma.Core.Tests -c Release --no-build` → **1731 + 4 = 1735 passed /
      0 failed / 0 skipped** (если интеграционный stream-тест пропущен на какой-либо ОС — привести
      фактические числа и причину из `Assert.Skip`).
- [ ] `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 226/0/0.
- [ ] Точечный прогон обоих файлов приложить к отчёту.
- [ ] `git diff --name-only` → только два тестовых файла (один новый); `git diff --check` пусто;
      production-код не изменён (`git status --short` не содержит `src/**`); коммит НЕ создан.
- [ ] В отчёте явно зафиксировано: какие тесты оказались зелёными сразу (characterization) и
      почему это ожидаемо (общее ядро `ExtractCore` уже переведено на staged-запись в B3).

## 7. Команды (приложить фактический вывод)

```bash
git status --short
git diff --name-only
git diff --check
dotnet build LzmaSharp.sln -c Release --no-incremental
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~ZipExtractorRollback"
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~ZipExtractPathLength"
```

## 8. Отчёт и финальный ответ

Отчёт `.agent/reports/B4A_ROLLBACK_COVERAGE_REPORT.md` писать **ИНКРЕМЕНТАЛЬНО** («0. СТАТУС»
первым, сохранение после каждого раздела). Разделы: 0 СТАТУС; 1 что добавлено (файлы, имена тестов);
2 какие тесты зелёные сразу и почему это characterization, а не RED; 3 фактические числа прогонов;
4 самопроверка по DoD; 5 отклонения от spec-pack; 6 неясности.

Финальный ответ текстом, на русском:

```text
1. STATUS: DONE | BLOCKED
2. TASK: B4a — покрытие отката in-memory (TX-EX-03) и потокового маршрута на длинном пути
3. CHANGED FILES:
4. VERIFICATION: (фактические числа; git diff --name-only; git diff --check; git status --short)
5. SELF REVIEW: (какие инварианты закреплены; почему часть тестов зелёная сразу; что не покрыто)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид
7. NEXT ACTION: (верификация тимлида → коммит → push → CI → B4b: валидация Zip64-размеров)
```

Если якорь не совпадает дословно, тест неожиданно падает или нужна правка вне allowlist —
вернуть `BLOCKED` с фактическими строками и текстом ошибки; scope самостоятельно не расширять
и тесты под поведение не подгонять.
