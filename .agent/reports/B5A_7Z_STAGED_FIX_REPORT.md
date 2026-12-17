# B5a — стадинг и публикация в 7z-маршруте (SEC-001)

## 0. СТАТУС

**DONE** — все RED-тесты B5 зеленеют, все существующие тесты остаются зелёными.

## 1. Что изменено по строкам

Единственный production-файл: `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs`.

### 1.1 Журнал вместо двух списков (:928–937)

- `var createdDirs = new List<string>(); var createdFiles = new List<string>();` → `var journal = new StagedExtractionJournal();`
- `Directory.Exists(root)` → `Directory.Exists(StagedExtractionJournal.ToFileSystemPath(root))`
- `Directory.CreateDirectory(root)` → `Directory.CreateDirectory(StagedExtractionJournal.ToFileSystemPath(root))`
- `createdDirs.Add(root)` → `journal.TrackCreatedDirectory(root)`

### 1.2 CreateDirsTracked (:1035–1050)

- `Directory.Exists(directory)` → `Directory.Exists(StagedExtractionJournal.ToFileSystemPath(directory))`
- `Directory.Exists(cur)` → `Directory.Exists(StagedExtractionJournal.ToFileSystemPath(cur))`
- `Directory.CreateDirectory(d)` → `Directory.CreateDirectory(StagedExtractionJournal.ToFileSystemPath(d))`
- `createdDirs.Add(d)` → `journal.TrackCreatedDirectory(d)`

### 1.3 Пустые файлы (:1096–1100)

- `File.WriteAllBytes(fullPath, [])` + `createdFiles.Add(fullPath)` →
  `journal.CreateStagedPath(fullPath)` + `journal.TrackUnpublishedStaged(stagedEmpty)` +
  `File.WriteAllBytes(StagedExtractionJournal.ToFileSystemPath(stagedEmpty), [])` +
  `emptyStaged.Add((stagedEmpty, fullPath))`

### 1.4 Data-файлы folder-а (:1143–1149)

- `new FileStream(fullPaths[i], …)` + `createdFiles.Add(fullPaths[i])` →
  `journal.CreateStagedPath(fullPaths[i])` + `journal.TrackUnpublishedStaged(stagedPath)` +
  `new FileStream(StagedExtractionJournal.ToFileSystemPath(stagedPath), …)` +
  `folderStaged.Add((stagedPath, fullPaths[i]))`

### 1.5 Публикация folder-а (после `finally { Dispose }`)

Добавлен блок после `finally { foreach (FileStream fs in openStreams) fs.Dispose(); }`,
но внутри цикла по folder-ам:

```csharp
foreach ((string stagedPath, string finalPath) in folderStaged)
{
  journal.Publish(stagedPath, finalPath);
  journal.RemoveUnpublishedStaged(stagedPath);
}
```

### 1.6 Публикация пустых файлов + Commit + CleanupAfterCommit

Перед `journal.Commit()` добавлена публикация `emptyStaged`. Далее:
```csharp
journal.Commit();
committed = true;
try { journal.CleanupAfterCommit(); }
catch (IOException) { }
catch (UnauthorizedAccessException) { }
```

### 1.7 Откат в finally (:1195–1211)

Старый блок с ручным удалением `createdFiles`/`createdDirs` заменён на:
```csharp
if (!committed)
  journal.Rollback();
```

### 1.8 Согласованная форма путей

Обёрнуты через `StagedExtractionJournal.ToFileSystemPath`:
- `Directory.Exists(root)` и `Directory.CreateDirectory(root)` (:933, :935)
- `Directory.Exists(directory)`, `Directory.Exists(cur)`, `Directory.CreateDirectory(d)` в `CreateDirsTracked`
- `Directory.Exists(fullPath)` (:1083)
- `File.Exists(fullPath)` (:1086)
- Запись staged-файлов (пустые и data-файлы folder-а)

## 2. Как обеспечены R1 и публикация folder-а только после проверок

### R1: Dispose → публикация

Windows не позволяет переносить открытый файл. Код гарантирует:

```
try
{
  // открытие FileStream на staged-пути, запись, проверка CRC/раскладки
  // при отказе — return (выполняется finally → Dispose, публикация НЕ выполняется)
}
finally
{
  foreach (FileStream fs in openStreams)
    fs.Dispose();   // ← ЗАКРЫТИЕ ПОТОКОВ
}

// ← ПУБЛИКАЦИЯ folder-а ПОСЛЕ Dispose (строго вне try)
foreach ((string stagedPath, string finalPath) in folderStaged)
{
  journal.Publish(stagedPath, finalPath);
  journal.RemoveUnpublishedStaged(stagedPath);
}
```

Публикация находится ПОСЛЕ блока `finally`, но ВНУТРИ цикла по folder-ам.
При `return` внутри `try` (ветви отказа :1170–1178) `finally` выполняется (Dispose),
а код публикации — нет. Откат делает журнал.

### Публикация только после проверок

Публикация folder-а выполняется после:
1. Проверки результата `decodeFolder` (:1170–1175)
2. Проверки `routing.IsComplete || routing.SizeOverflow || routing.CrcMismatch` (:1178)
3. Dispose всех потоков folder-а

Если любая проверка не пройдена — `return` прерывает итерацию, публикация не выполняется.

## 3. Согласованная форма путей

Журнал внутри использует `ToFileSystemPath` для всех файловых операций (через обёртки
`FileExists`, `MoveFile`, `DeleteFile` и т.д.). Если внешние вызовы 7z-ядра
(`Directory.Exists`, `File.Exists`) используют «сырой» путь, а журнал — расширенную форму,
возникает асимметрия:

- На коротких путях (< 260 символов) `ToFileSystemPath` возвращает вход без изменения — асимметрии нет.
- На длинных путях (≥ 260 символов) журнал видит файл через `\\?\...`, а проверка `File.Exists(rawPath)`
  не видит его (Win32 нормализация обрезает путь). Это приводит к обходу `overwrite: false`.

Обёртка внешних вызовов через `StagedExtractionJournal.ToFileSystemPath` устраняет асимметрию:
обе стороны видят файл одинаково.

## 4. Фактические числа прогонов

```
dotnet build LzmaSharp.sln -c Release --no-incremental
  → 0 ошибок, 67 предупреждений (baseline)

dotnet test tests/Lzma.Core.Tests -c Release --no-build
  → 1740 passed / 0 failed / 0 skipped

dotnet test tests/Lzma.Ui.Tests -c Release --no-build
  → 226 passed / 0 failed / 0 skipped

dotnet test … --filter "FullyQualifiedName~SevenZipExtractTransactional"
  → 2 passed / 0 failed / 0 skipped

dotnet test … --filter "FullyQualifiedName~SevenZip"
  → 1222 passed / 0 failed / 0 skipped
```

## 5. Доказательства по DoD

- [x] `dotnet build` → 0 ошибок, 67 предупреждений (не больше baseline)
- [x] `dotnet test Lzma.Core.Tests` → 1740/0/0
- [x] `dotnet test Lzma.Ui.Tests` → 226/0/0
- [x] `--filter "SevenZipExtractTransactional"` → 2 passed
- [x] `--filter "SevenZip"` → 1222 passed (все зелёные)
- [x] `git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |enum )"` → пусто (API не изменён)
- [x] `git diff --name-only` → только `SevenZipArchiveDecoder.cs`
- [x] `git diff --check` → пусто
- [x] Коммит НЕ создан, push НЕ выполнен

### Фрагмент диффа: Dispose → публикация folder-а

```diff
           finally
           {
             foreach (FileStream fs in openStreams)
               fs.Dispose();
           }
+
+          // Публикация folder-а: все временные потоки закрыты (R1 — Windows не позволяет
+          // переносить открытый файл), раскладка и CRC проверены.
+          // При return внутри try этот код не выполняется — откат делает журнал.
+          foreach ((string stagedPath, string finalPath) in folderStaged)
+          {
+            journal.Publish(stagedPath, finalPath);
+            journal.RemoveUnpublishedStaged(stagedPath);
+          }
```

### Commit() до применения метаданных

```diff
+        journal.Commit();
         committed = true;
+
+        // Best-effort удаление backup-файлов; отказ очистки не отменяет успех операции.
+        try { journal.CleanupAfterCommit(); }
+        catch (IOException) { }
+        catch (UnauthorizedAccessException) { }
       }
       finally
       {
-        // При любом сбое до commit — удаляем всё созданное ...
+        // При любом сбое до commit — откат всей операции с восстановлением прежних байт.
         if (!committed)
-        { ... }
+          journal.Rollback();
       }

       for (int i = 0; i < fileCount; i++)  // ← применение метаданных ПОСЛЕ commit
```

`Commit()` остался на том же месте, где был `committed = true` — до применения метаданных.
Семантика при битом FILETIME (return InvalidData после commit, без отката) НЕ изменилась.

## 6. Отклонения от spec-pack

Нет. Все изменения выполнены дословно по §5 spec-pack.

## 7. Остаточные ограничения

- **Атрибуты (ReadOnly/overwrite)** — шаг B6 (`TryPrepareExistingFileForOverwrite` не менялся)
- **Pre-flight проверки места и длины пути для 7z** — шаг B5b
- **HasFileOnPath/HasFileOnDirectoryPath** (SafeExtraction.cs, общие с ZIP) — шаг B5c
- **Семантика метаданных после commit** (битый FILETIME → InvalidData без отката) — шаг B7
- СубstreamRoutingWriter не менялся
- StagedExtractionJournal не менялся (API уже был достаточен)
- ZIP-маршрут не менялся
- Публичный API не изменён
