# SPEC-PACK B5a — стадинг и публикация в 7z-маршруте (SEC-001)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Шаг PRODUCTION, самый рискованный в фазе B. Все `file:line` сверены тимлидом на HEAD `9340902`.
> Дизайн: `B1_SEC001_DESIGN_REPORT.md` §3.1, §3.4, §3.5; вердикт архитектора `REVIEWER_B1_DESIGN.md`
> (требования R1–R8); решения владельца `B1_AMENDMENT_DECISIONS.md`.

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      9340902 «Тесты: RED для SEC-001 в 7z — прежние байты теряются при отказе извлечения…»
           (ЛОКАЛЬНЫЙ, push задержан до зелёного состояния этого шага)
Worktree:  CLEAN
Baseline:  НАМЕРЕННО КРАСНЫЙ: Lzma.Core.Tests 1738 passed + 2 failed (всего 1740) — падают ровно
           два RED-теста B5 (SevenZipExtractTransactional); Lzma.Ui.Tests 226/0/0;
           Rebuild — 0 ошибок, 67 уникальных предупреждений.
Цель шага: 1740 passed / 0 failed / 0 skipped и 226/0/0 при тех же 67 предупреждениях.
TFM:       Lzma.Core = net8.0. Файл 7z-декодера не менялся с момента дизайна (git diff 009f2f5 HEAD
           по SevenZipArchiveDecoder*.cs и SubstreamRoutingWriter.cs пуст).
```

## 2. Цель шага (один reason for change)

Прекратить потерю прежних байт в 7z-маршруте: запись во временные файлы рядом с назначением,
публикация **только после** успешной проверки folder-а и закрытия потоков, откат всей операции
с восстановлением прежних байт при любом контролируемом отказе.

Уровень гарантии утверждён владельцем (Q10 = а) и не пересматривается.

## 3. Allowlist (строго)

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs   — единственный production-файл
.agent/reports/B5A_7Z_STAGED_FIX_REPORT.md                  — отчёт (инкрементально)
```

`StagedExtractionJournal.cs` менять **не требуется**: нужный API уже есть
(`CreateStagedPath`, `TrackUnpublishedStaged`, `RemoveUnpublishedStaged`, `TrackCreatedDirectory`,
`Publish`, `Commit`, `CleanupAfterCommit`, `Rollback`, `ToFileSystemPath`). Если без нового члена
журнала действительно не обойтись — вернуть `BLOCKED` с обоснованием, самостоятельно не добавлять.

Запрещено: менять `SevenZipArchiveDecoder.SafeExtraction.cs` (включая `TryPrepareExistingFileForOverwrite`,
`HasFileOnPath`, `HasFileOnDirectoryPath` — это шаги B5c/B6), `SubstreamRoutingWriter.cs`,
`StagedExtractionJournal.cs`, ZIP-маршрут, enum'ы и публичный API, `src/Lzma.Ui/**`, тесты
(включая RED-тесты B5 — подгонка запрещена), csproj/sln, `.github/**`, `docs/**`, план-файлы;
package references; подавление предупреждений; коммиты и push.

## 4. Line map (сверено на HEAD 9340902)

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs (1445 строк), ядро ExtractHeaderToDirectory (:811):
  :930–931  var createdDirs = new List<string>(); var createdFiles = new List<string>();
  :933–937  if (!Directory.Exists(root)) { Directory.CreateDirectory(root); createdDirs.Add(root); }
  :943      string[] fullPaths = new string[fileCount];
  :1032     bool committed = false;
  :1035–1050 локальная функция CreateDirsTracked(string directory): Directory.Exists / 
            Directory.CreateDirectory(d) + createdDirs.Add(d)
  :1052     try {
  :1056–1101 цикл по entries (каталоги, пустые файлы, проверки конфликтов):
     :1061    fullPath.Length == 0 → InvalidData
     :1065–1072 IsDirectory: HasFileOnPath(root, fullPath, includeSelf: true, cmp) → InvalidData;
                CreateDirsTracked(fullPath); continue;
     :1074–1077 dir = Path.GetDirectoryName(fullPath); null → InvalidData
     :1078–1079 HasFileOnPath(root, fullPath, includeSelf: false, cmp) → InvalidData
     :1081    CreateDirsTracked(dir)
     :1083–1084 Directory.Exists(fullPath) → InvalidData
     :1086–1093 File.Exists(fullPath): !overwrite → InvalidData; иначе
                TryPrepareExistingFileForOverwrite(fullPath) → при false InvalidData   ← НЕ ТРОГАТЬ (B6)
     :1096–1100 plan[i].Kind == ExtractEntryKind.EmptyFile:
                File.WriteAllBytes(fullPath, []);  createdFiles.Add(fullPath);          ← ПЕРВАЯ МУТАЦИЯ
  :1104–1120 подсчёт totalUnpackedBytes; progress?.Report(new SevenZipProgress(0, total))
  :1122     long processedUnpackedBytes = 0;
  :1124     for (int folder = 0; folder < folderCount; folder++) {
  :1126       token.ThrowIfCancellationRequested();
  :1129       if (filterActive && !folderHasSelected[folder]) continue;
  :1131–1132  var openStreams = new List<FileStream>(); var segments = new List<…Segment>(); try {
  :1135–1157    цикл по plan: только DataFile текущего folder-а;
  :1143         if (!filterActive || selected[i]) {
  :1145           folderFirstName ??= plan[i].Name;
  :1146           var fs = new FileStream(fullPaths[i], FileMode.Create, FileAccess.Write);  ← МУТАЦИЯ
  :1147           openStreams.Add(fs);
  :1148           createdFiles.Add(fullPaths[i]);
  :1149           segments.Add(new SubstreamRoutingWriter.Segment(fs, plan[i].Size, plan[i].HasCrc, plan[i].ExpectedCrc));
  :1153         } else segments.Add(new SubstreamRoutingWriter.Segment(Stream.Null, plan[i].Size, …));
  :1160         var routing = new SubstreamRoutingWriter([.. segments]);
  :1168         (fr, written) = decodeFolder(folder, routing, folderProgress, token);
  :1170–1175    fr == InvalidData → InvalidData; NotSupported → NotSupported; != Ok → InternalError
  :1178         if (!routing.IsComplete || routing.SizeOverflow || routing.CrcMismatch) return InvalidData;
  :1180–1183    processedUnpackedBytes += written; progress?.Report(…)
  :1185–1188    } finally { foreach (FileStream fs in openStreams) fs.Dispose(); }
  :1191     }   // конец цикла по folder-ам
  :1193     committed = true;
  :1195–1211 finally при !committed: File.Delete(createdFiles[i]) в обратном порядке, затем
            Directory.Delete(createdDirs[i], recursive: false) в обратном порядке
  :1215–1332 применение метаданных к fullPaths (ПОСЛЕ commit; битый FILETIME → return InvalidData)
  :1334     return SevenZipArchiveDecodeResult.Ok;
  :1336–1351 граница ошибок: IOException/UnauthorizedAccessException → InternalError;
            ArgumentException/NotSupportedException → InvalidData
  :1363     ExtractToDirectoryFromStream — использует то же ядро (правится автоматически)
```

## 5. Требуемая реализация

### 5.1 Журнал вместо двух списков

- `:930–931` заменить на `var journal = new StagedExtractionJournal();`
- `:936` → `journal.TrackCreatedDirectory(root);`
- в `CreateDirsTracked` (`:1048`) → `journal.TrackCreatedDirectory(d);`
- `:1195–1211` (finally) заменить на:
```csharp
      finally
      {
        // При любом сбое до commit — откат всей операции с восстановлением прежних байт.
        if (!committed)
          journal.Rollback();
      }
```
- `:1193` заменить на:
```csharp
      journal.Commit();
      committed = true;

      // Best-effort удаление backup-файлов; отказ очистки не отменяет успех операции.
      try { journal.CleanupAfterCommit(); }
      catch (IOException) { }
      catch (UnauthorizedAccessException) { }
```
**Порядок сохраниться обязан:** `Commit()` остаётся там же, где сегодня `committed = true`
(до применения метаданных `:1215+`). Semantics при битом FILETIME (return InvalidData после commit,
без отката) НЕ меняется — это существующее поведение, его пересмотр относится к B7.

### 5.2 Пустые файлы: стадия вместо записи в конечный путь

Перед циклом по entries (`:1056`) объявить список отложенных публикаций:

```csharp
      // Пустые файлы: данных для проверки нет (empty-stream CRC проверен на этапе плана),
      // поэтому отдельная проверка не нужна, но публикация выполняется вместе с остальными —
      // после успешного декодирования всех folder-ов.
      var emptyStaged = new List<(string Staged, string Final)>();
```

Блок `:1096–1100` заменить на:

```csharp
          if (plan[i].Kind == ExtractEntryKind.EmptyFile)
          {
            string stagedEmpty = journal.CreateStagedPath(fullPath);
            journal.TrackUnpublishedStaged(stagedEmpty);
            File.WriteAllBytes(StagedExtractionJournal.ToFileSystemPath(stagedEmpty), []);
            emptyStaged.Add((stagedEmpty, fullPath));
          }
```

Публикация пустых файлов — сразу перед `journal.Commit()` (то есть после цикла по folder-ам):

```csharp
      foreach ((string stagedEmpty, string finalEmpty) in emptyStaged)
      {
        journal.Publish(stagedEmpty, finalEmpty);
        journal.RemoveUnpublishedStaged(stagedEmpty);
      }
```

### 5.3 Data-файлы folder-а: стадия и публикация ПОСЛЕ проверок и Dispose

Внутри цикла по folder-ам, ДО `try` (`:1132`), добавить список folder-а:

```csharp
        var folderStaged = new List<(string Staged, string Final)>();
```

Блок `:1143–1150` заменить на:

```csharp
              if (!filterActive || selected[i])
              {
                folderFirstName ??= plan[i].Name;
                string stagedPath = journal.CreateStagedPath(fullPaths[i]);
                journal.TrackUnpublishedStaged(stagedPath);
                var fs = new FileStream(StagedExtractionJournal.ToFileSystemPath(stagedPath), FileMode.Create, FileAccess.Write);
                openStreams.Add(fs);
                folderStaged.Add((stagedPath, fullPaths[i]));
                segments.Add(new SubstreamRoutingWriter.Segment(fs, plan[i].Size, plan[i].HasCrc, plan[i].ExpectedCrc));
              }
```

После блока `finally { … Dispose … }` (`:1185–1188`), но **внутри** цикла по folder-ам, добавить:

```csharp
          // Публикация folder-а: все временные потоки закрыты (R1 — Windows не позволяет
          // переносить открытый файл), раскладка и CRC проверены (:1170–1178).
          // При return внутри try этот код не выполняется — откат делает журнал.
          foreach ((string stagedPath, string finalPath) in folderStaged)
          {
            journal.Publish(stagedPath, finalPath);
            journal.RemoveUnpublishedStaged(stagedPath);
          }
```

Критично: `return` внутри `try` (ветви `:1170–1178`) выполняет `finally` (Dispose) и прерывает
итерацию, поэтому публикация folder-а при отказе не выполняется — это и есть требуемое поведение.

### 5.4 Согласованная форма путей (обязательно вместе с журналом)

Журнал внутри использует `ToFileSystemPath`, поэтому внешние вызовы 7z-ядра обязаны использовать
ту же форму — иначе возникает асимметрия (журнал видит существующий файл, а проверка нет),
которая на длинных путях приводит к обходу `overwrite: false`. Обернуть в `ExtractHeaderToDirectory`:

- `:933` `Directory.Exists(root)` и `:935` `Directory.CreateDirectory(root)`;
- в `CreateDirsTracked`: `Directory.Exists(directory)`, `Directory.Exists(cur)`, `Directory.CreateDirectory(d)`;
- `:1083` `Directory.Exists(fullPath)`;
- `:1086` `File.Exists(fullPath)`;
- запись staged-файлов (см. §5.2, §5.3).

Обёртка — `StagedExtractionJournal.ToFileSystemPath(path)`; на не-Windows и для коротких путей
возвращает вход без изменения, поэтому поведение не меняется.

**НЕ оборачивать** в этом шаге: `HasFileOnPath`/`HasFileOnDirectoryPath` (SafeExtraction.cs,
общие с ZIP-маршрутом) и `TryPrepareExistingFileForOverwrite` — это шаги B5c и B6.
`HasInsufficientSpace`/`TryResolveVolumeRoot` в 7z не используются (pre-flight — шаг B5b).

### 5.5 Что НЕ меняется

- Вся предварительная валидация путей и проверок конфликтов (`:943–1030`, `:1056–1084`) — строго
  до первой мутации; `TryPrepareExistingFileForOverwrite` (`:1091`) остаётся (B6);
- поведение при `overwrite: false`; частичное извлечение (`filterActive`, `selected`,
  `Stream.Null` для невыбранных подпотоков) и состав сегментов (порядок обязан сохраниться,
  иначе раскладка folder-а ломается);
- прогресс (`totalUnpackedBytes`, `processedUnpackedBytes`, `folderProgress`) и `currentFile?.Report`;
- применение метаданных (`:1215–1332`) — остаётся ПОСЛЕ commit и работает с `fullPaths[i]`;
- граница ошибок (`:1336–1351`) и все возвращаемые коды; публичные сигнатуры;
- `SubstreamRoutingWriter` и `decodeFolder`.

## 6. Критерии приёмки (DoD)

- [ ] `dotnet build LzmaSharp.sln -c Release --no-incremental` → 0 ошибок, **не больше 67**
      уникальных предупреждений (новые перечислить и объяснить; подавление запрещено).
- [ ] `dotnet test tests/Lzma.Core.Tests -c Release --no-build` → **1740 passed / 0 failed / 0 skipped**
      (RED-тесты B5 зеленеют; все существующие 7z-тесты, включая частичное извлечение
      `SevenZipArchiveDecoderPartialExtract`, прогресс `SevenZipArchiveDecoderProgress`,
      отмену `SevenZipCancellation`, тома `SevenZipVolumes` и реальные фикстуры, остаются зелёными).
- [ ] `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 226/0/0.
- [ ] Точечный прогон `--filter "FullyQualifiedName~SevenZipExtractTransactional"` → 2 passed
      (это главное доказательство закрытия инварианта).
- [ ] Публичный API не изменён: `git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |enum )"` → пусто.
- [ ] `git diff --name-only` → только `SevenZipArchiveDecoder.cs`; `git diff --check` пусто;
      коммит НЕ создан, push НЕ выполнен.
- [ ] В отчёте привести фрагмент диффа, показывающий порядок: Dispose → публикация folder-а;
      и подтвердить, что `Commit()` остался до применения метаданных (семантика не изменилась).

## 7. Команды (приложить фактический вывод)

```bash
git status --short
git diff --name-only
git diff --check
git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |enum )" | head -10
dotnet build LzmaSharp.sln -c Release --no-incremental
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~SevenZipExtractTransactional"
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~SevenZip"
```

## 8. Отчёт и финальный ответ

Отчёт `.agent/reports/B5A_7Z_STAGED_FIX_REPORT.md` писать **ИНКРЕМЕНТАЛЬНО** («0. СТАТУС» первым,
сохранение после каждого раздела; в этой сессии несколько шагов погибли по таймауту). Разделы:
0 СТАТУС; 1 что изменено по строкам; 2 как обеспечены R1 (Dispose → публикация) и публикация
folder-а только после проверок; 3 как обеспечена согласованная форма путей и почему без неё
возникает асимметрия; 4 фактические числа прогонов; 5 доказательства по DoD; 6 отклонения
от spec-pack с обоснованием; 7 остаточные ограничения (атрибуты — B6, pre-flight — B5b,
HasFileOnPath — B5c, семантика метаданных после commit — B7).

Финальный ответ текстом, на русском:

```text
1. STATUS: DONE | BLOCKED
2. TASK: B5a — стадинг и публикация в 7z-маршруте
3. CHANGED FILES:
4. VERIFICATION: (фактические числа; grep public/enum; git diff --name-only; git diff --check)
5. SELF REVIEW: (какие инварианты обеспечены; что НЕ менялось; где остались риски)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид
7. NEXT ACTION: (верификация тимлида → кросс-семейное ревью → коммит → push → CI → B5b)
```

Если якорь не совпадает дословно, RED-тест не зеленеет или нужна правка вне allowlist —
вернуть `BLOCKED` с фактическими строками и текстом ошибки; scope самостоятельно не расширять,
тесты не подгонять.
