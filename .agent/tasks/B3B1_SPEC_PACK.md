# SPEC-PACK B3b-1 — аддитивное значение enum + pre-flight проверка свободного места (ZIP)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Все `file:line` сверены тимлидом на HEAD `fcc7b9e`. Решения владельца: D2 = а (новое значение enum,
> изменение публичного API утверждено), `PathTooLong` подтверждён владельцем 2026-10-15, но
> **добавляется в шаге B3b-2**, где он реально используется (мёртвых членов enum не добавляем).
> Шаг B3b разделён на два микро-шага по правилу «один шаг = один reason for change»:
> **B3b-1** — свободное место; **B3b-2** — длина пути (Windows `\\?\` + проверка лимитов).

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      fcc7b9e «Док: отразить транзакционное извлечение ZIP-маршрута и факты прогонов»
Worktree:  CLEAN (HEAD == origin)
Baseline:  ЗЕЛЁНЫЙ. Windows: Lzma.Core.Tests 1705/0/0, Lzma.Ui.Tests 226/0/0 (итого 1931);
           Rebuild — 0 ошибок, 67 уникальных предупреждений.
           CI run 38996552464 (HEAD 4713844) и 38997235346 (HEAD fcc7b9e) — success на трёх ОС.
TFM:       Lzma.Core = net8.0 (библиотека), тесты = net10.0.
```

## 2. Цель шага

До первой мутации назначения убедиться, что на томе назначения достаточно свободного места для
распаковываемых данных, и при нехватке вернуть **отличимое состояние**, а не начинать операцию.

Принцип владельца (2026-10-15): библиотека только возвращает состояние; сообщение человеку,
логгеру или UI — задача вышестоящего слоя.

Корректная арифметика места (evidence `.agent/evidence/PLATFORM_PROBES_2026-10-15.md` §5):
требуется примерно **N** свободного места (объём распаковываемых данных), а не O + N,
поскольку backup создаётся переименованием и дополнительного места не занимает.

## 3. Allowlist (строго)

```text
src/Lzma.Core/Zip/ZipExtractResult.cs                       — одно аддитивное значение enum
src/Lzma.Core/Zip/ZipExtractor.cs                           — параметр sizeAt + pre-flight проверка
src/Lzma.Core/Zip/ZipStreamExtractor.cs                     — передать размеры в ExtractCore
tests/Lzma.Core.Tests/Zip/ZipExtractPreFlightSpace.Tests.cs — НОВЫЙ тестовый файл
.agent/reports/B3B1_PREFLIGHT_SPACE_REPORT.md               — отчёт (инкрементально)
```

Запрещено: менять 7z-маршрут и `SevenZipArchiveDecodeResult` (его значения добавляются в B5,
когда проверка появится там), `StagedExtractionJournal.cs`, `src/Lzma.Ui/**`, `docs/**`,
csproj/sln, `.github/**`, план-файлы, существующие тесты; добавлять package references;
подавлять предупреждения; создавать коммиты и выполнять push.

**Отклонение от лимита микро-шага** (фиксируется честно): три production-файла вместо двух.
Причина: `ZipExtractResult.cs` — добавление одного члена enum, а pre-flight обязан покрывать оба
ZIP-маршрута, которые сходятся в общий `ExtractCore`.

## 4. Line map (сверено на HEAD fcc7b9e)

```text
src/Lzma.Core/Zip/ZipExtractResult.cs (19 строк)
  :6   public enum ZipExtractResult
  :9   Ok = 0,          :12 InvalidData = 1,     :15 IOError = 2,     :18 WrongPassword = 3,
  ⇒ следующее свободное явное значение = 4 (значения в файле ЯВНЫЕ — стиль сохранять)

src/Lzma.Core/Zip/ZipExtractor.cs (211 строк)
  :26  public static ZipExtractResult ExtractToDirectory(IReadOnlyList<ZipEntry> entries, ...)
  :36  return ExtractCore(           ← in-memory вызов общего ядра
  :37–44  аргументы: entries.Count, i => entries[i].Name, i => entries[i].IsDirectory,
         (i, stagedPath) => { File.WriteAllBytes(stagedPath, entries[i].Bytes); return Ok; }
  :56  internal static ZipExtractResult ExtractCore(
         int count, Func<int,string> nameAt, Func<int,bool> isDirAt,
         Func<int,string,ZipExtractResult> writeAt, string destinationDirectory,
         bool overwrite, IProgress<string>? currentFile, CancellationToken token)
  :71  string root = Path.GetFullPath(destinationDirectory);
  :91  string[] fullPaths = new string[count];   ← начало предварительной валидации всех путей
  :107 Directory.CreateDirectory(root);          ← ПЕРВАЯ МУТАЦИЯ (создание корневого каталога)

src/Lzma.Core/Zip/ZipStreamExtractor.cs (265 строк)
  :46–50  long total = 0; цикл: if (!entries[i].IsDirectory) total += entries[i].UncompressedSize;
  :55  return ZipExtractor.ExtractCore(          ← stream-вызов общего ядра

src/Lzma.Core/Zip/ZipEntry.cs
  :7   public readonly record struct ZipEntry(string Name, byte[] Bytes, bool IsDirectory);
src/Lzma.Core/Zip/ZipStreamEntry.cs
  :13–23 public readonly record struct ZipStreamEntry(..., long UncompressedSize, ..., bool IsDirectory, ...)
```

Проверено тимлидом: **исчерпывающих `switch`/`case` по `ZipExtractResult` и
`SevenZipArchiveDecodeResult` в `src` и `tests` нет** (`grep -rn "case ZipExtractResult"` → пусто),
поэтому аддитивное значение не ломает сборку. `DriveInfo` в решении уже используется
(`src/Lzma.Ui/Services/DesktopFileSystemBrowser.cs:18`), в `Lzma.Core` — нет.

## 5. Требуемая реализация

### 5.1 `ZipExtractResult.cs` — одно аддитивное значение

Добавить **в конец** enum (вставка в середину запрещена: значения явные, но порядок читается
потребителем; добавление в конец — единственная безопасная форма):

```csharp
  /// <summary>
  /// На томе назначения недостаточно свободного места для распаковываемых данных.
  /// Возвращается до первой записи на диск; существующие файлы не изменяются.
  /// </summary>
  InsufficientSpace = 4,
```

`PathTooLong` в этом шаге НЕ добавляется (будет использован в B3b-2).

### 5.2 `ZipExtractor.cs` — параметр размеров и pre-flight проверка

1. В сигнатуру `ExtractCore` (:56) добавить **в конец** необязательный параметр:

```csharp
      Func<int, long>? sizeAt = null)
```

   `null` означает «размеры неизвестны» ⇒ проверка места пропускается (обратная совместимость
   внутреннего API и честное поведение: не блокировать операцию, если измерить нельзя).

2. Сразу после предварительной валидации всех путей (после цикла, заполняющего `fullPaths`,
   :91–101) и **строго до** `Directory.CreateDirectory(root)` (:107) вставить проверку:

```csharp
      // Pre-flight: достаточно ли свободного места на томе назначения. Проверка выполняется
      // до первой мутации и носит best-effort характер (квоты, резерв ext4, параллельные
      // процессы), поэтому откат при IOException в середине записи остаётся обязательным.
      if (sizeAt is not null)
      {
        long required = 0;
        for (int i = 0; i < count; i++)
          if (!isDirAt(i))
            required += sizeAt(i);

        if (HasInsufficientSpace(root, required))
          return ZipExtractResult.InsufficientSpace;
      }
```

3. Добавить два **private static** помощника в `ZipExtractor` (чистая логика отдельно от
   измерения — это делает решение тестируемым без заполнения диска):

```csharp
  /// <summary>
  /// Best-effort измерение свободного места на томе, содержащем <paramref name="root"/>.
  /// Возвращает <c>false</c>, если том не определён или измерение недоступно (например, UNC-путь,
  /// том не готов) — в этом случае проверка места пропускается, а операция не блокируется.
  /// </summary>
  private static bool TryGetAvailableFreeSpace(string root, out long availableFreeSpace)
  {
    availableFreeSpace = 0;
    try
    {
      string? volumeRoot = Path.GetPathRoot(root);
      if (string.IsNullOrEmpty(volumeRoot))
        return false;

      var drive = new DriveInfo(volumeRoot);
      if (!drive.IsReady)
        return false;

      availableFreeSpace = drive.AvailableFreeSpace;
      return true;
    }
    catch (ArgumentException) { return false; }
    catch (IOException) { return false; }
    catch (UnauthorizedAccessException) { return false; }
    catch (NotSupportedException) { return false; }
  }

  /// <summary>
  /// Решение о нехватке места: <c>true</c>, если измерение доступно и свободного места меньше
  /// требуемого. Если измерить не удалось — <c>false</c> (операцию не блокируем).
  /// </summary>
  internal static bool HasInsufficientSpace(string root, long requiredBytes)
      => TryGetAvailableFreeSpace(root, out long available) && available < requiredBytes;
```

   `HasInsufficientSpace` делается `internal` (не `public`): тесты видят его через
   `InternalsVisibleTo` (`src/Lzma.Core/Lzma.Core.csproj:36`), публичный API не расширяется.

   > **ПОПРАВКА АРХИТЕКТОРА (2026-10-15, по итогам кросс-семейного ревью).** Исходное утверждение
   > «отрицательные `requiredBytes` невозможны (размеры из заголовков неотрицательны)» было ЛОЖНЫМ:
   > `ZipStreamReader.cs:283` приводит `UInt64` к `long` без проверки диапазона, поэтому
   > Zip64-значение ≥ 2^63 даёт отрицательный `UncompressedSize`, а сумма нескольких таких
   > слагаемых переполняется (арифметика в проекте unchecked). Реализовано: неположительные
   > слагаемые отбрасываются, сумма насыщается до `long.MaxValue`. Валидация самих Zip64-размеров
   > (`InvalidData`) — отдельный reason for change, относится к шагу B4.
   >
   > **BLOCKING ревью (также исправлено):** том назначения нельзя определять через
   > `Path.GetPathRoot` — на POSIX он всегда возвращает `/`, поэтому для назначения на
   > смонтированном томе (внешний диск, NAS, отдельный `/home`) измерялась бы корневая ФС,
   > что давало бы ложный `InsufficientSpace` для валидной операции. Реализован выбор записи
   > `DriveInfo.GetDrives()` с наиболее длинным совпадением префикса пути (на POSIX `Name` —
   > точка монтирования) через internal `TryResolveVolumeRoot`; при отсутствии совпадения
   > (например, UNC) измерение считается недоступным и операция НЕ блокируется. Разрешение тома
   > подтверждается тестом, который выполняется на всех трёх ОС CI.

### 5.3 Оба вызова `ExtractCore` передают размеры

- `ZipExtractor.cs:36` (in-memory) — добавить последним аргументом:

```csharp
        i => entries[i].Bytes.LongLength);
```

- `ZipStreamExtractor.cs:55` (stream) — добавить последним аргументом:

```csharp
        i => entries[i].UncompressedSize);
```

Внимание: аргументы идут в порядке существующей сигнатуры, `sizeAt` — последний
(после `token`). Существующие именованные/позиционные аргументы не переставлять.

### 5.4 Что запрещено менять

- Поведение при `overwrite: false` и предварительную валидацию путей (:91–101) — проверка места
  добавляется ПОСЛЕ них, чтобы небезопасный путь по-прежнему давал `InvalidData`, а не
  `InsufficientSpace`.
- Журнал стадии, публикацию, откат, границу ошибок (`OperationCanceledException` → throw;
  `IOException`/`UnauthorizedAccessException` → `IOError`).
- 7z-маршрут, `StagedExtractionJournal.cs`, UI.
- Публичные сигнатуры: `ExtractToDirectory` обоих классов остаются прежними;
  меняется только `internal` `ExtractCore`.

## 6. Тесты (новый файл `tests/Lzma.Core.Tests/Zip/ZipExtractPreFlightSpace.Tests.cs`)

Тесты детерминированные, БЕЗ заполнения диска и без внешних зависимостей:

1. `ExtractCore_РазмерыНеПереданы_ПроверкаМестаПропускается` — вызов `internal ExtractCore`
   с `sizeAt: null` на реальном маленьком архиве/наборе (можно через публичный
   `ZipExtractor.ExtractToDirectory(entries, dest)`) ⇒ `Ok`, файлы созданы.
   Фиксирует обратную совместимость.
2. `HasInsufficientSpace_ТребуетсяБольшеЧемСвободно_ВозвращаетTrue` — не проверяется через
   реальный том (недетерминированно); вместо этого проверяется **контракт решения** на реальном
   томе с заведомо завышенным требованием:
   `Assert.True(ZipExtractor.HasInsufficientSpace(dest, long.MaxValue / 2))`.
3. `HasInsufficientSpace_ТребованиеНоль_ВозвращаетFalse` —
   `Assert.False(ZipExtractor.HasInsufficientSpace(dest, 0))`.
4. `ExtractToDirectory_НехваткаМеста_ВозвращаетInsufficientSpace_ИНичегоНеСоздаёт` —
   через `internal ExtractCore` с `sizeAt: _ => long.MaxValue / 2`:
   ожидается `ZipExtractResult.InsufficientSpace`, каталог назначения **не создан**
   (`Assert.False(Directory.Exists(dest))`), `writeAt` не вызывался ни разу (счётчик в делегате).
   Это главный тест шага: проверка срабатывает до первой мутации.
5. `ZipExtractResult_НовоеЗначение_АддитивноИВКонце` —
   `Assert.Equal(4, (int)ZipExtractResult.InsufficientSpace);` и проверка, что существующие
   значения не изменились: `Ok == 0`, `InvalidData == 1`, `IOError == 2`, `WrongPassword == 3`.
   Тест защищает правило «только в конец enum».

Конвенции: namespace `Lzma.Core.Tests.Zip`, имена на русском в стиле `Метод_Условие_Ожидание`,
XML-доки, cleanup в `finally`, assertions до cleanup, `TempDir()` как в соседних тестах,
тихий `return` запрещён (при необходимости — `Assert.Skip` с причиной).

## 7. Критерии приёмки (DoD)

- [ ] `dotnet build LzmaSharp.sln -c Release --no-incremental` → 0 ошибок, **не больше 67**
      уникальных предупреждений (новые перечислить и объяснить; подавление запрещено).
- [ ] `dotnet test tests/Lzma.Core.Tests -c Release --no-build` → **1705 + N passed / 0 failed /
      0 skipped**, где N — число новых тестов (привести фактическое число).
- [ ] `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 226/0/0.
- [ ] Публичный API изменён **только аддитивно**: `git diff -U0 -- src/Lzma.Core | grep -E "^\+.*public "`
      показывает только новый член enum с XML-докой; новых `public`-типов/методов нет
      (`HasInsufficientSpace` — `internal`).
- [ ] Проверка места выполняется до `Directory.CreateDirectory(root)` — подтвердить порядком строк
      в диффе (привести фрагмент).
- [ ] `git diff --name-only` → только четыре файла из allowlist; `git diff --check` пусто;
      коммит НЕ создан, push НЕ выполнен.

## 8. Команды (приложить фактический вывод)

```bash
git status --short
git diff --name-only
git diff --check
git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |internal |enum )" | head -20
dotnet build LzmaSharp.sln -c Release --no-incremental
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~ZipExtractPreFlightSpace"
```

## 9. Отчёт и финальный ответ

Отчёт `.agent/reports/B3B1_PREFLIGHT_SPACE_REPORT.md` писать **ИНКРЕМЕНТАЛЬНО** («0. СТАТУС» первым,
сохранение после каждого раздела). Разделы: 0 СТАТУС; 1 что изменено по файлам (со строками);
2 как обеспечено «проверка до первой мутации»; 3 фактические числа прогонов; 4 доказательства
по DoD (включая grep public/internal/enum); 5 отклонения от spec-pack с обоснованием;
6 остаточные ограничения и неясности.

Финальный ответ текстом, на русском:

```text
1. STATUS: DONE | BLOCKED
2. TASK: B3b-1 — аддитивное значение enum + pre-flight проверка свободного места
3. CHANGED FILES:
4. VERIFICATION: (фактические числа; grep public/internal/enum; git diff --name-only; git diff --check)
5. SELF REVIEW: (что не менялось; где остались риски; почему проверка best-effort)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид
7. NEXT ACTION: (верификация тимлида → кросс-семейное ревью → коммит → push → CI → B3b-2 длина пути)
```

Если якорь не совпадает дословно или нужна правка вне allowlist — вернуть `BLOCKED`
с фактическими строками; scope самостоятельно не расширять.
