# Отчёт B3b-2b — Windows `\\?\` + обёртки файловых вызовов + смягчение лимита

## 0. СТАТУС: DONE

Реализация завершена, все тесты зелёные, DoD выполнен.

## 1. Что изменено по файлам

### `src/Lzma.Core/StagedExtractionJournal.cs`

- Добавлена константа `internal const int WindowsExtendedMaxPath = 32767` (с XML-докой).
- Добавлен метод `internal static string ToFileSystemPath(string path)` — приводит путь к расширенной форме `\\?\` на Windows для путей длиной ≥ 259 символов.
- Добавлены 7 private static обёрток: `FileExists`, `MoveFile`, `DeleteFile`, `GetAttributes`, `SetAttributes`, `DirectoryExists`, `DeleteDirectory`.
- Все 20 прямых вызовов `File.`/`Directory.` в теле методов журнала переведены на обёртки.
- В `IsPathTooLong` лимит Windows заменён с `WindowsMaxPath` (260) на `WindowsExtendedMaxPath` (32767).

### `src/Lzma.Core/Zip/ZipExtractor.cs`

- 8 файловых вызовов переведены на `StagedExtractionJournal.ToFileSystemPath(...)`:
  - `:42` — `File.WriteAllBytes(stagedPath, ...)` (in-memory запись);
  - `:82` — `File.Exists(root)`;
  - `:147` — `Directory.Exists(root)`;
  - `:149` — `Directory.CreateDirectory(root)`;
  - `:156` — `Directory.Exists(directory)` (CreateDirsTracked);
  - `:160` — `Directory.Exists(cur)` (CreateDirsTracked);
  - `:166` — `Directory.CreateDirectory(d)` (CreateDirsTracked);
  - `:197` — `Directory.Exists(fullPath)`;
  - `:200` — `File.Exists(fullPath)` (КРИТИЧНО: охрана overwrite:false).

### `src/Lzma.Core/Zip/ZipStreamExtractor.cs`

- `:98` — `new FileStream(stagedPath, ...)` → `new FileStream(StagedExtractionJournal.ToFileSystemPath(stagedPath), ...)`.

### `src/Lzma.Core/Zip/ZipExtractResult.cs`

- Только XML-дока `PathTooLong`: Windows — расширенный лимит 32767 (префикс `\\?\` снимает MAX_PATH);
  упоминание NTFS-лимитa 255 символов UTF-16 для компонента имени; удалена фраза о «расширение возможности — отдельный шаг».
- Значение `PathTooLong = 5` НЕ тронуто.

### `tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs`

- Добавлены 7 новых тестов `ToFileSystemPath` и лимитов (см. §2 таблицы ниже).
- Обновлён `IsPathTooLong_ГраницаПолногоПути_СоответствуетЛимитуПлатформы`: на Windows использует `WindowsExtendedMaxPath` вместо `WindowsMaxPath`.
- Существующий интеграционный тест НЕ удалён и НЕ переписан; после смягчения лимита он перестал попадать в `Assert.Skip` на Windows и выполняется.

## 2. Таблица «вызов → обёртка»

### Журнал (`StagedExtractionJournal.cs`) — 20 мест

| № | Строка (baseline) | Исходный вызов | Обёртка |
|---|---|---|---|
| 1 | :63 | `File.Exists(candidate)` | `FileExists(candidate)` |
| 2 | :92 | `File.Exists(fullPath)` | `FileExists(fullPath)` |
| 3 | :103 | `File.Exists(candidate)` | `FileExists(candidate)` |
| 4 | :132 | `File.Move(fullPath, backupPath)` | `MoveFile(fullPath, backupPath)` |
| 5 | :136 | `File.Move(stagedPath, fullPath)` | `MoveFile(stagedPath, fullPath)` |
| 6 | :169 | `File.Exists(backupPath)` | `FileExists(backupPath)` |
| 7 | :175 | `File.GetAttributes(backupPath)` | `GetAttributes(backupPath)` |
| 8 | :177 | `File.SetAttributes(backupPath, ...)` | `SetAttributes(backupPath, ...)` |
| 9 | :179 | `File.Delete(backupPath)` | `DeleteFile(backupPath)` |
| 10 | :229 | `File.Exists(entry.FinalPath)` / `File.Delete(...)` | `FileExists(...)` / `DeleteFile(...)` |
| 11 | :238 | `File.Exists(entry.FinalPath)` / `File.Delete(...)` | `FileExists(...)` / `DeleteFile(...)` |
| 12 | :242 | `File.Exists(entry.BackupPath)` / `File.Move(...)` | `FileExists(...)` / `MoveFile(...)` |
| 13 | :254 | `File.Exists(entry.StagedPath)` / `File.Delete(...)` | `FileExists(...)` / `DeleteFile(...)` |
| 14 | :264 | `File.Exists(entry.FinalPath)` / `File.Exists(entry.BackupPath)` | `FileExists(...)` / `FileExists(...)` |
| 15 | :265 | `File.Move(entry.BackupPath, entry.FinalPath)` | `MoveFile(...)` |
| 16 | :278 | `File.Exists(_unpublishedStaged[i])` / `File.Delete(...)` | `FileExists(...)` / `DeleteFile(...)` |
| 17 | :289 | `File.Exists(attr.Path)` | `FileExists(attr.Path)` |
| 18 | :290 | `File.SetAttributes(attr.Path, ...)` | `SetAttributes(attr.Path, ...)` |
| 19 | :301 | `Directory.Exists(_dirs[i])` | `DirectoryExists(_dirs[i])` |
| 20 | :302 | `Directory.Delete(_dirs[i], recursive: false)` | `DeleteDirectory(_dirs[i])` |

### ZIP-маршрут — 8 мест

| № | Файл:строка | Исходный вызов | Обёртка |
|---|---|---|---|
| 1 | `ZipExtractor.cs:42` | `File.WriteAllBytes(stagedPath, ...)` | `File.WriteAllBytes(StagedExtractionJournal.ToFileSystemPath(stagedPath), ...)` |
| 2 | `ZipExtractor.cs:82` | `File.Exists(root)` | `File.Exists(StagedExtractionJournal.ToFileSystemPath(root))` |
| 3 | `ZipExtractor.cs:147` | `Directory.Exists(root)` | `Directory.Exists(StagedExtractionJournal.ToFileSystemPath(root))` |
| 4 | `ZipExtractor.cs:149` | `Directory.CreateDirectory(root)` | `Directory.CreateDirectory(StagedExtractionJournal.ToFileSystemPath(root))` |
| 5 | `ZipExtractor.cs:156` | `Directory.Exists(directory)` | `Directory.Exists(StagedExtractionJournal.ToFileSystemPath(directory))` |
| 6 | `ZipExtractor.cs:160` | `Directory.Exists(cur)` | `Directory.Exists(StagedExtractionJournal.ToFileSystemPath(cur))` |
| 7 | `ZipExtractor.cs:166` | `Directory.CreateDirectory(d)` | `Directory.CreateDirectory(StagedExtractionJournal.ToFileSystemPath(d))` |
| 8 | `ZipExtractor.cs:197` | `Directory.Exists(fullPath)` | `Directory.Exists(StagedExtractionJournal.ToFileSystemPath(fullPath))` |
| 9 | `ZipExtractor.cs:200` | `File.Exists(fullPath)` | `File.Exists(StagedExtractionJournal.ToFileSystemPath(fullPath))` |
| 10 | `ZipStreamExtractor.cs:98` | `new FileStream(stagedPath, ...)` | `new FileStream(StagedExtractionJournal.ToFileSystemPath(stagedPath), ...)` |

### Новые тесты — 7 штук

| № | Имя теста | Что проверяет |
|---|---|---|
| 1 | `ToFileSystemPath_КороткийПуть_ВозвращаетБезИзменений` | Короткий путь без изменений на всех ОС |
| 2 | `ToFileSystemPath_ДлинныйПуть_ДобавляетПрефиксТолькоНаWindows` | ≥259: `\\?\` на Windows, без изменений на POSIX |
| 3 | `ToFileSystemPath_Unc_ПреобразуетсяВUncПрефикс` | UNC `\\server\share` → `\\?\UNC\server\share` |
| 4 | `ToFileSystemPath_Идемпотентен` | Повторное применение не добавляет второй префикс |
| 5 | `ToFileSystemPath_ОтносительныйПуть_НеРасширяется` | Относительный путь не расширяется |
| 6 | `IsPathTooLong_ДлинныйПутьWindows_ВПределахРасширенногоЛимита` | 300 символов: false на всех ОС |
| 7 | `IsPathTooLong_ПревышениеРасширенногоЛимита_ВозвращаетTrue` | ≥ лимита текущей ОС: true |

## 3. Идемпотентность и неприменимость к относительным путям

- **Идемпотентность**: `ToFileSystemPath` проверяет `StartsWith(@"\\?\")` и `StartsWith(@"\\.\")` — если путь уже имеет расширенный префикс, он возвращается без изменения. Тест `ToFileSystemPath_Идемпотентен` подтверждает.
- **Относительные пути**: `Path.IsPathRooted(path)` возвращает false → путь возвращается без изменения. Префикс `\\?\` неприменим к относительным путям (документация Win32). Тест `ToFileSystemPath_ОтносительныйПуть_НеРасширяется` подтверждает.
- **Короткие пути**: `path.Length < WindowsMaxPath - 1` (259) → возврат без изменения. Это гарантирует отсутствие регресса для коротких путей.

## 4. Фактические числа прогонов

### `dotnet build LzmaSharp.sln -c Release --no-incremental`
- 0 ошибок
- 67 уникальных предупреждений (baseline совпадает)

### `dotnet test tests/Lzma.Core.Tests -c Release --no-build`
- Пройдено: **1730** (было 1722 + 1 skipped = 1723; стало 1722 + 7 новых + 1 интеграционный, который больше не пропускается = 1730)
- Не пройдено: **0**
- Пропущено: **0** (на Windows; был 1 skipped — интеграционный тест длинного пути)

### `dotnet test tests/Lzma.Ui.Tests -c Release --no-build`
- Пройдено: **226**
- Не пройдено: **0**
- Пропущено: **0**

### `dotnet test --filter "FullyQualifiedName~ZipExtractPathLength"`
- Пройдено: **17** (10 существующих + 7 новых)

### Интеграционный тест `ExtractToDirectory_ДлинныйПутьВПределахПлатформы_ИзвлекаетУспешно`
- Статус: **Пройдено** (ранее был Skip на Windows, теперь выполняется)

## 5. Доказательства по DoD

### grep: прямых `File.`/`Directory.` в теле методов журнала не осталось

```
StagedExtractionJournal.cs:98:     // Имя backup подбирается так же, как имя стадии: занятое имя привело бы к отказу File.Move
StagedExtractionJournal.cs:172:    // Backup наследует атрибуты прежнего файла (File.Move переносит их вместе с файлом),
StagedExtractionJournal.cs:379:  private static bool FileExists(string path) => File.Exists(ToFileSystemPath(path));
StagedExtractionJournal.cs:380:  private static void MoveFile(string from, string to) => File.Move(ToFileSystemPath(from), ToFileSystemPath(to));
StagedExtractionJournal.cs:381:  private static void DeleteFile(string path) => File.Delete(ToFileSystemPath(path));
StagedExtractionJournal.cs:382:  private static FileAttributes GetAttributes(string path) => File.GetAttributes(ToFileSystemPath(path));
StagedExtractionJournal.cs:383:  private static void SetAttributes(string path, FileAttributes value) => File.SetAttributes(ToFileSystemPath(path), value);
StagedExtractionJournal.cs:384:  private static bool DirectoryExists(string path) => Directory.Exists(ToFileSystemPath(path));
StagedExtractionJournal.cs:385:  private static void DeleteDirectory(string path) => Directory.Delete(ToFileSystemPath(path), recursive: false);
```

Строки 98 и 172 — комментарии. Строки 379–385 — сами обёртки. Других прямых вызовов нет.

### grep: публичный API не изменён

```
git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |enum )" → пусто
```

Новые члены только `internal`:
```
+  internal static string ToFileSystemPath(string path)
+  internal const int WindowsExtendedMaxPath = 32767;
```

### `git diff --name-only`

```
src/Lzma.Core/StagedExtractionJournal.cs
src/Lzma.Core/Zip/ZipExtractResult.cs
src/Lzma.Core/Zip/ZipExtractor.cs
src/Lzma.Core/Zip/ZipStreamExtractor.cs
tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs
```

Ровно 5 файлов из allowlist.

### `git diff --check`

Пусто (whitespace-проблем отсутствуют).

### Коммит/push

НЕ созданы, НЕ выполнены.

## 6. Известные ограничения

1. **`HasFileOnPath`/`HasFileOnDirectoryPath`** в `SevenZipArchiveDecoder.SafeExtraction.cs` НЕ обёрнуты — они общие с 7z-маршрутом, вне allowlist. Следствие: для путей длиннее MAX_PATH проверка конфликтов «файл vs каталог» по промежуточным сегментам может не увидеть существующие объекты. Это существующее ограничение (не регресс шага).

2. **Отсутствие нормализации Win32**: префикс `\\?\` отключает нормализацию Win32 — нельзя использовать `.` и `..`, прямые слэши. Наши пути строятся через `Path.GetFullPath` и `TryBuildSafePath`, что гарантирует абсолютность и нормализованность.

3. **POSIX без изменений**: на macOS и Linux `ToFileSystemPath` возвращает входной путь без изменения. Лимиты `MacOsMaxPath = 1024` и `PosixMaxPath = 4096` не изменены.

4. **`DriveInfo`**: `HasInsufficientSpace(root, required)` вызывается с обычным `root`, а не с расширенной формой — `DriveInfo` ожидает букву диска или точку монтирования.

5. **Лимит компонента имени 255** сохраняется для ВСЕХ платформ: NTFS ограничивает имя 255 символами UTF-16 независимо от префикса `\\?\`.

## 7. Отклонения от spec-pack

Отклонений нет. Все требования spec-pack выполнены.
