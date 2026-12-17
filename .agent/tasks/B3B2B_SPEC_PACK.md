# SPEC-PACK B3b-2b — Windows `\\?\`: расширение возможности и смягчение лимита длины пути

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Все `file:line` сверены тимлидом на HEAD `7419ab5`. Шаг PRODUCTION.
> Это второй микро-шаг B3b-2: **2a** ввёл честный отказ `PathTooLong`, **2b** расширяет возможность
> на Windows и снимает интерим-ограничение. Решение владельца D3: для Windows предпочтителен
> префикс `\\?\`; по остальным ОС оптимум выбран архитектором (короткий суффикс + проверки).

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      7419ab5 «Док: отразить PathTooLong, проверку длины пути и факты прогонов»
Worktree:  CLEAN (HEAD == origin)
Baseline:  ЗЕЛЁНЫЙ. Windows: Lzma.Core.Tests 1722 passed / 0 failed / 1 skipped (всего 1723),
           Lzma.Ui.Tests 226/0/0 (итого 1949); Rebuild — 0 ошибок, 67 уникальных предупреждений.
           Единственный пропуск на Windows — интеграционный тест длинного пути (~300 символов):
           он превышает принятый лимит 260. ПОСЛЕ этого шага тест должен выполняться и на Windows.
           CI run 39046801847 (54baf25) и 39047481017 (7419ab5) — success на трёх ОС.
TFM:       Lzma.Core = net8.0 (библиотека), тесты = net10.0.
```

## 2. Проблема, которую закрывает шаг

Интерим-ограничение после B3b-2a: пути назначения длиной от 239 символов на Windows отклоняются
`PathTooLong` **независимо** от того, включена ли на хосте поддержка длинных путей. Ревьюер
(`deepseek-flash`) прямо рекомендовал не откладывать этот шаг.

Причины, по которым библиотеке нужен собственный механизм (факты, сверены тимлидом):

```text
- src/Lzma.Ui/app.manifest НЕ содержит longPathAware (grep = 0), а Win32 long-path opt-in требует
  ОБОИХ условий: реестр LongPathsEnabled=1 И элемент манифеста приложения. Библиотека манифестом
  хоста не управляет ⇒ рассчитывать на opt-in потребителя нельзя.
- Microsoft Learn, «File path formats on Windows systems»: «.NET Core and .NET 5+ handles long paths
  implicitly and doesn't perform a MAX_PATH check. The MAX_PATH check applies only to .NET Framework»
  ⇒ блокирует Win32, а не .NET.
- Там же: префикс `\\?\` отключает нормализацию; нельзя использовать прямые слэши, `.` и `..`;
  относительные пути ВСЕГДА ограничены MAX_PATH; для UNC применяется `\\?\UNC\server\share`.
- Измерено тимлидом: на хосте разработки LongPathsEnabled=1, поэтому проба rename 256 → 301 символ
  прошла; на типовой машине (LongPathsEnabled=0) она отказывает.
```

## 3. Allowlist (строго)

```text
src/Lzma.Core/StagedExtractionJournal.cs                  — ToFileSystemPath + обёртки FS-вызовов + лимит
src/Lzma.Core/Zip/ZipExtractor.cs                         — обёртки FS-вызовов (критично: см. §5.4)
src/Lzma.Core/Zip/ZipStreamExtractor.cs                   — обёртка FileStream на staged-пути
src/Lzma.Core/Zip/ZipExtractResult.cs                     — только XML-дока PathTooLong (лимит изменён)
tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs   — новые тесты + снятие пропуска интеграционного
.agent/reports/B3B2B_EXTENDED_PATH_REPORT.md              — отчёт (инкрементально)
```

Запрещено: 7z-маршрут и `SafeExtraction.cs` (включая `HasFileOnPath`/`HasFileOnDirectoryPath` —
они общие с 7z, остаются без префикса; это фиксируется как известное ограничение), enum-значения
(никаких новых и никакой перенумерации), `src/Lzma.Ui/**`, `docs/**`, csproj/sln, `.github/**`,
план-файлы, другие тестовые файлы; package references; подавление предупреждений; коммиты и push.

**Отклонение от лимита микро-шага** (фиксируется честно): четыре production-файла. Причина:
префикс обязан применяться ЕДИНООБРАЗНО ко всем файловым вызовам маршрута, иначе частичное
применение создаёт опасную асимметрию (§5.4) — это один reason for change, а не четыре.

## 4. Line map (сверено на HEAD 7419ab5)

```text
src/Lzma.Core/StagedExtractionJournal.cs (423 строки) — ВСЕ файловые вызовы:
  :63   if (!File.Exists(candidate))                     — CreateStagedPath, подбор имени стадии
  :92   if (!File.Exists(fullPath))                      — RegisterTarget, есть ли прежний файл
  :103  if (!File.Exists(candidate))                     — RegisterTarget, подбор имени backup
  :132  File.Move(fullPath, backupPath);                 — Publish, первый перенос (final → bak)
  :136  File.Move(stagedPath, fullPath);                 — Publish, второй перенос (tmp → final)
  :169  if (!File.Exists(backupPath))                    — CleanupAfterCommit
  :175  FileAttributes attrs = File.GetAttributes(backupPath);
  :177  File.SetAttributes(backupPath, attrs & ~FileAttributes.ReadOnly);
  :179  File.Delete(backupPath);
  :229  if (File.Exists(entry.FinalPath)) File.Delete(entry.FinalPath);      — Rollback, CreatedNew
  :238  if (File.Exists(entry.FinalPath)) File.Delete(entry.FinalPath);      — Rollback, Replaced
  :242  if (File.Exists(entry.BackupPath)) File.Move(entry.BackupPath, entry.FinalPath);
  :254  if (File.Exists(entry.StagedPath)) File.Delete(entry.StagedPath);    — неопубликованный tmp
  :264  if (!File.Exists(entry.FinalPath) && File.Exists(entry.BackupPath))
  :265  File.Move(entry.BackupPath, entry.FinalPath);                        — возврат bak при отказе
  :278  if (File.Exists(_unpublishedStaged[i])) File.Delete(_unpublishedStaged[i]);
  :289  if (File.Exists(attr.Path))                                          — AttributesChanged
  :290  File.SetAttributes(attr.Path, attr.OriginalAttributes);
  :301  if (Directory.Exists(_dirs[i]))                                      — CreatedDir
  :302  Directory.Delete(_dirs[i], recursive: false);
  Сигнатуры/константы: :57 CreateStagedPath, :120 Publish, :345 GenerateHexSuffix,
  :353 StagedSuffixLength = 21, :359 MaxFileNameComponentLength = 255,
  :365 WindowsMaxPath = 260, :366 MacOsMaxPath = 1024, :367 PosixMaxPath = 4096,
  :377 IsPathTooLongForStaging, :390 IsPathTooLong(fullPath, extraSuffixLength)

src/Lzma.Core/Zip/ZipExtractor.cs (349 строк) — файловые вызовы:
  :42   File.WriteAllBytes(stagedPath, entries[i].Bytes);   — in-memory делегат записи
  :82   if (File.Exists(root))                              — конфликт «файл на месте каталога»
  :147  if (!Directory.Exists(root))
  :149  Directory.CreateDirectory(root);                    — ПЕРВАЯ МУТАЦИЯ
  :156  if (string.IsNullOrEmpty(directory) || Directory.Exists(directory))   — CreateDirsTracked
  :160  for (string? cur = directory; cur is not null && !Directory.Exists(cur); …)
  :166  Directory.CreateDirectory(d);
  :197  if (Directory.Exists(fullPath))                     — поэлементный конфликт
  :200  if (File.Exists(fullPath))                          — КРИТИЧНО: охрана overwrite:false

src/Lzma.Core/Zip/ZipStreamExtractor.cs (266 строк):
  :98   using var file = new FileStream(stagedPath, FileMode.Create, FileAccess.Write);
```

## 5. Требуемая реализация

### 5.1 `ToFileSystemPath` — internal static в `StagedExtractionJournal`

```csharp
  /// <summary>
  /// На Windows приводит путь к расширенной форме <c>\\?\</c> (для UNC — <c>\\?\UNC\server\share</c>),
  /// если его длина достигает предела MAX_PATH, что позволяет работать с длинными путями БЕЗ
  /// long-path opt-in хоста (реестр LongPathsEnabled + longPathAware в манифесте приложения).
  /// Префикс отключает нормализацию Win32, поэтому путь обязан быть абсолютным и уже
  /// нормализованным (без `.` и `..`); наши пути строятся через Path.GetFullPath и TryBuildSafePath.
  /// На других ОС и для коротких/относительных/уже расширенных путей возвращает входной путь
  /// без изменения, поэтому поведение коротких путей не меняется вовсе.
  /// </summary>
  internal static string ToFileSystemPath(string path)
  {
    if (!OperatingSystem.IsWindows())
      return path;

    if (path.Length < WindowsMaxPath - 1)
      return path;

    if (path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
        path.StartsWith(@"\\.\", StringComparison.Ordinal))
      return path;

    if (!Path.IsPathRooted(path))
      return path;   // относительные пути всегда ограничены MAX_PATH, префикс неприменим

    string normalized = path.Replace('/', '\\');

    if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
      return @"\\?\UNC\" + normalized.Substring(2);

    return @"\\?\" + normalized;
  }
```

Порог `WindowsMaxPath - 1` (259) объясняется в отчёте: Win32 учитывает завершающий ноль,
поэтому строка длиной 259 символов уже требует 260.

### 5.2 Обёртки файловых вызовов в журнале

Добавить private static помощники и перевести на них **все 20 вызовов** из §4 (журнал):

```csharp
  private static bool FileExists(string path) => File.Exists(ToFileSystemPath(path));
  private static void MoveFile(string from, string to) => File.Move(ToFileSystemPath(from), ToFileSystemPath(to));
  private static void DeleteFile(string path) => File.Delete(ToFileSystemPath(path));
  private static FileAttributes GetAttributes(string path) => File.GetAttributes(ToFileSystemPath(path));
  private static void SetAttributes(string path, FileAttributes value) => File.SetAttributes(ToFileSystemPath(path), value);
  private static bool DirectoryExists(string path) => Directory.Exists(ToFileSystemPath(path));
  private static void DeleteDirectory(string path) => Directory.Delete(ToFileSystemPath(path), recursive: false);
```

Логика журнала (порядок операций, per-item catch, семантика отката и очистки) НЕ меняется —
только способ передачи пути в FS-API.

### 5.3 Смягчение лимита Windows

Добавить константу и использовать её в `IsPathTooLong`:

```csharp
  /// <summary>
  /// Предел расширенного пути Windows при использовании префикса <c>\\?\</c> (документированное
  /// значение 32767 с учётом завершающего нуля). Применяется, потому что файловые вызовы маршрута
  /// переводятся на расширенную форму (<see cref="ToFileSystemPath"/>).
  /// </summary>
  internal const int WindowsExtendedMaxPath = 32767;
```

В `IsPathTooLong` (:390) заменить выбор лимита: на Windows — `WindowsExtendedMaxPath`,
macOS — `MacOsMaxPath`, прочие POSIX — `PosixMaxPath`. **Лимит компонента имени (255) сохраняется
для всех платформ**: NTFS ограничивает имя 255 символами UTF-16 независимо от префикса.
Константа `WindowsMaxPath = 260` остаётся — она используется как порог в `ToFileSystemPath`.

### 5.4 Обёртки в `ZipExtractor.cs` и `ZipStreamExtractor.cs` — КРИТИЧНО

Перевести на `StagedExtractionJournal.ToFileSystemPath(...)`:

- `:42` — `File.WriteAllBytes(...)` (in-memory запись в staged-путь);
- `:82` — `File.Exists(root)`;
- `:147`, `:149` — `Directory.Exists(root)` / `Directory.CreateDirectory(root)`;
- `:156`, `:160`, `:166` — `CreateDirsTracked`;
- `:197` — `Directory.Exists(fullPath)`;
- `:200` — `File.Exists(fullPath)`;
- `ZipStreamExtractor.cs:98` — `new FileStream(...)`.

**Почему `:200` критично (не косметика):** без префикса `File.Exists` для пути длиннее MAX_PATH
возвращает `false` на процессе без long-path opt-in. Тогда охрана `overwrite: false` не срабатывает,
`RegisterTarget` (который после §5.2 видит файл корректно) классифицирует элемент как `Replaced`,
и существующий файл пользователя будет перезаписан вместо возврата `InvalidData`. То есть частичное
применение префикса СОЗДАЁТ нарушение поведения, которого сейчас нет. Поэтому либо все вызовы
маршрута обёрнуты, либо ни одного.

**Что НЕ оборачивается (осознанно, фиксируется как ограничение):**
`HasFileOnPath`/`HasFileOnDirectoryPath` в `SevenZipArchiveDecoder.SafeExtraction.cs` — общие
с 7z-маршрутом, вне allowlist. Следствие: для путей длиннее MAX_PATH проверка конфликтов
«файл vs каталог» по промежуточным сегментам может не увидеть существующие объекты. Это
существующее ограничение (не регресс шага), оно документируется в отчёте и doc-tail.

**Что НЕ передаётся в `DriveInfo`:** `HasInsufficientSpace(root, required)` вызывается с обычным
`root`, а не с расширенной формой — `DriveInfo` ожидает букву диска или точку монтирования.

### 5.5 Тесты (тот же файл `ZipExtractPathLength.Tests.cs`)

1. `ToFileSystemPath_КороткийПуть_ВозвращаетБезИзменений` — на Windows короткий путь возвращается
   как есть; на других ОС — тоже (проверяются обе ветви через `OperatingSystem.IsWindows()`,
   без пропусков).
2. `ToFileSystemPath_ДлинныйПуть_ДобавляетПрефиксТолькоНаWindows` — путь длиной ≥ 259:
   на Windows результат начинается с `\\?\` и не содержит прямых слэшей; на других ОС равен входу.
3. `ToFileSystemPath_Unc_ПреобразуетсяВUncПрефикс` — на Windows `\\server\share\...` →
   `\\?\UNC\server\share\...`; на других ОС без изменений.
4. `ToFileSystemPath_Идемпотентен` — повторное применение к уже расширенному пути не добавляет
   второй префикс (на Windows); на других ОС тривиально верно.
5. `ToFileSystemPath_ОтносительныйПуть_НеРасширяется` — относительный путь возвращается без
   изменений на всех ОС (префикс неприменим по документации).
6. `IsPathTooLong_ДлинныйПутьWindows_ВПределахРасширенногоЛимита` — путь длиной ~300 символов:
   на Windows теперь `false` (лимит 32767), на macOS/Linux — `false` (300 < 1024/4096).
   Тест фиксирует снятие интерим-ограничения и выполняется на всех ОС.
7. `IsPathTooLong_ПревышениеРасширенногоЛимита_ВозвращаетTrue` — путь длиной `WindowsExtendedMaxPath`
   (или эквивалент для текущей ОС) ⇒ `true` (проверка не стала «резиновой»).
8. Существующий интеграционный тест `ExtractToDirectory_ДлинныйПутьВПределахПлатформы_ИзвлекаетУспешно`
   **не удалять и не переписывать**: после смягчения лимита он перестанет попадать в `Assert.Skip`
   на Windows и начнёт выполняться. Если `Assert.Skip` всё же сработает — привести фактическую
   причину в отчёте (это означает расчётное расхождение, которое надо объяснить, а не спрятать).
9. Существующие тесты B3b-2a (границы компонента и полного пути, не-ASCII байты, смешанный список,
   длинный каталог, порядок значений enum) обязаны остаться зелёными. ВНИМАНИЕ: тест границы
   полного пути строит ожидания от констант журнала, поэтому после добавления
   `WindowsExtendedMaxPath` он должен использовать именно ту константу, которая фактически
   применяется в `IsPathTooLong` для текущей ОС; если для этого нужна правка теста — она разрешена
   (файл в allowlist), но менять смысл проверки запрещено: граница по-прежнему проверяется
   отношением `>= limit`.

## 6. Критерии приёмки (DoD)

- [ ] `dotnet build LzmaSharp.sln -c Release --no-incremental` → 0 ошибок, **не больше 67**
      уникальных предупреждений (новые перечислить; подавление запрещено).
- [ ] `dotnet test tests/Lzma.Core.Tests -c Release --no-build` → **0 failed**, passed = 1723 + N
      (N — число новых тестов), и **0 skipped на Windows** (интеграционный тест длинного пути
      теперь выполняется). Привести фактические числа.
- [ ] `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 226/0/0.
- [ ] Все 20 файловых вызовов журнала переведены на обёртки: подтвердить grep-ом, что прямых
      `File.`/`Directory.` в теле методов журнала не осталось, кроме самих обёрток
      (`grep -n "File\.\|Directory\." src/Lzma.Core/StagedExtractionJournal.cs`).
- [ ] Публичный API не изменён: `git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |enum )"`
      → пусто (новые члены только `internal`; enum не тронут).
- [ ] `git diff --name-only` → только пять файлов из allowlist; `git diff --check` пусто;
      коммит НЕ создан, push НЕ выполнен.
- [ ] В отчёте явно зафиксированы: неприменимость префикса к относительным путям, отказ от
      нормализации Win32 при использовании `\\?\`, необёрнутые `HasFileOnPath`/
      `HasFileOnDirectoryPath` как известное ограничение, и отсутствие изменений для POSIX.

## 7. Команды (приложить фактический вывод)

```bash
git status --short
git diff --name-only
git diff --check
git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |internal |enum )" | head -20
grep -n "File\.\|Directory\." src/Lzma.Core/StagedExtractionJournal.cs
dotnet build LzmaSharp.sln -c Release --no-incremental
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~ZipExtractPathLength"
```

## 8. Отчёт и финальный ответ

Отчёт `.agent/reports/B3B2B_EXTENDED_PATH_REPORT.md` писать **ИНКРЕМЕНТАЛЬНО** («0. СТАТУС» первым,
сохранение после каждого раздела). Разделы: 0 СТАТУС; 1 что изменено по файлам (со строками);
2 таблица «вызов → обёртка» для всех 20 мест журнала и 8 мест ZIP-маршрута; 3 как обеспечена
идемпотентность и неприменимость к относительным путям; 4 фактические числа прогонов
(включая число skipped на Windows); 5 доказательства по DoD (grep'ы); 6 известные ограничения
(HasFileOnPath, отсутствие нормализации, POSIX без изменений); 7 отклонения от spec-pack.

Финальный ответ текстом, на русском:

```text
1. STATUS: DONE | BLOCKED
2. TASK: B3b-2b — Windows \\?\ + обёртки файловых вызовов + смягчение лимита
3. CHANGED FILES:
4. VERIFICATION: (фактические числа; grep обёрток; grep public/enum; git diff --name-only; git diff --check)
5. SELF REVIEW: (что не менялось; где остались риски; почему POSIX не затронут)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид
7. NEXT ACTION: (верификация тимлида → кросс-семейное ревью → коммит → push → CI → B4)
```

Если якорь не совпадает дословно или нужна правка вне allowlist — вернуть `BLOCKED`
с фактическими строками; scope самостоятельно не расширять.
