# Отчёт B3b-1 — аддитивное значение enum + pre-flight проверка свободного места (ZIP)

> Исполнитель: мидл (`worker`). HEAD: `fcc7b9e`, ветка `fix/sec002-multivolume-transaction`.

## 0. СТАТУС

**DONE**. Все изменения в allowlist, сборка зелёная, тесты пройдены.

## 1. Что изменено по файлам

### `src/Lzma.Core/Zip/ZipExtractResult.cs`

Добавлено одно значение в конец enum (строки 20–24):

```csharp
  /// <summary>
  /// На томе назначения недостаточно свободного места для распаковываемых данных.
  /// Возвращается до первой записи на диск; существующие файлы не изменяются.
  /// </summary>
  InsufficientSpace = 4,
```

### `src/Lzma.Core/Zip/ZipExtractor.cs`

1. **Сигнатура `ExtractCore`** (строка 66): добавлен последний параметр `Func<int, long>? sizeAt = null`.
2. **In-memory вызов** (строка 49): передан `i => entries[i].Bytes.LongLength` последним аргументом.
3. **Pre-flight проверка** (строки 104–116): стоит после цикла валидации путей (строки 93–102) и строго до `var journal = ...` (строка 118) и `Directory.CreateDirectory(root)` (строка 123).
4. **Помощники** (строки 228–260): `TryGetAvailableFreeSpace` (private static) и `HasInsufficientSpace` (internal static).

### `src/Lzma.Core/Zip/ZipStreamExtractor.cs`

Stream-вызов `ExtractCore` (строка 64): передан `i => entries[i].UncompressedSize` последним аргументом.

### `tests/Lzma.Core.Tests/Zip/ZipExtractPreFlightSpace.Tests.cs` (НОВЫЙ)

5 тестов:
1. `ExtractCore_РазмерыНеПереданы_ПроверкаМестаПропускается`
2. `HasInsufficientSpace_ТребуетсяБольшеЧемСвободно_ВозвращаетTrue`
3. `HasInsufficientSpace_ТребованиеНоль_ВозвращаетFalse`
4. `ExtractToDirectory_НехваткаМеста_ВозвращаетInsufficientSpace_ИНичегоНеСоздаёт`
5. `ZipExtractResult_НовоеЗначение_АддитивноИВКонце`

## 2. Как обеспечено «проверка до первой мутации»

Порядок в `ExtractCore` (фактические строки после изменения):

```
 93: string[] fullPaths = new string[count];    ← начало валидации путей
 ...
102: fullPaths[i] = fp;                         ← конец валидации путей
104: // Pre-flight: ...
107: if (sizeAt is not null)                     ← проверка места
114:   if (HasInsufficientSpace(root, required))
115:     return ZipExtractResult.InsufficientSpace;
118: var journal = new StagedExtractionJournal();
123: Directory.CreateDirectory(root);           ← ПЕРВАЯ МУТАЦИЯ
```

Проверка места (строки 104–116) стоит **строго до** `Directory.CreateDirectory(root)` (строка 123).

## 3. Фактические числа прогонов

| Команда | Результат |
|---------|-----------|
| `dotnet build LzmaSharp.sln -c Release --no-incremental` | 0 ошибок, 67 предупреждений |
| `dotnet test tests/Lzma.Core.Tests -c Release --no-build` | 1710 passed / 0 failed / 0 skipped |
| `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` | 226 passed / 0 failed / 0 skipped |
| `dotnet test ... --filter "FullyQualifiedName~ZipExtractPreFlightSpace"` | 5 passed / 0 failed / 0 skipped |

N = 5 новых тестов. Baseline 1705 + 5 = 1710 ✓

## 4. Доказательства по DoD

### Публичный API — только аддитивно

```
$ git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |internal |enum )"
+  internal static bool HasInsufficientSpace(string root, long requiredBytes)
```

Новый член enum `InsufficientSpace = 4` — аддитивное расширение `public enum ZipExtractResult`.
`HasInsufficientSpace` — `internal`, не `public`. Новых `public`-типов/методов нет.

### Проверка до мутации

Подтверждена порядком строк в §2 (строки 104–116 до строки 123).

### `git diff --name-only`

```
src/Lzma.Core/Zip/ZipExtractResult.cs
src/Lzma.Core/Zip/ZipExtractor.cs
src/Lzma.Core/Zip/ZipStreamExtractor.cs
```

Плюс новый файл: `tests/Lzma.Core.Tests/Zip/ZipExtractPreFlightSpace.Tests.cs`

Только 4 файла из allowlist ✓

### `git diff --check`

Пусто ✓

### `git status --short`

```
 M src/Lzma.Core/Zip/ZipExtractResult.cs
 M src/Lzma.Core/Zip/ZipExtractor.cs
 M src/Lzma.Core/Zip/ZipStreamExtractor.cs
?? tests/Lzma.Core.Tests/Zip/ZipExtractPreFlightSpace.Tests.cs
```

Коммит НЕ создан, push НЕ выполнен ✓

## 5. Отклонения от spec-pack

Отклонений нет. Все фрагменты кода применены дословно (best-effort семантика сохранена).

Единственное отклонение от лимита микро-шага (3 production-файла вместо 2) — зафиксировано
тимлидом в §3 spec-pack: `ZipExtractResult.cs` (один член enum) + `ZipExtractor.cs` (параметр +
проверка + помощники) + `ZipStreamExtractor.cs` (передать размеры).

## 6. Остаточные ограничения и неясности

- Проверка best-effort: квоты, резерв ext4, параллельные процессы могут привести к тому, что
  место закончится после проверки. Откат при IOException в середине записи остаётся обязательным
  (обеспечен `StagedExtractionJournal`).
- UNC-пути и неготовые тома: `TryGetAvailableFreeSpace` возвращает `false`, проверка пропускается,
  операция не блокируется.
- `PathTooLong` не добавлен в этом шаге (будет в B3b-2).
- 7z-маршрут не затронут (значение `InsufficientSpace` для `SevenZipArchiveDecodeResult` — в B5).
