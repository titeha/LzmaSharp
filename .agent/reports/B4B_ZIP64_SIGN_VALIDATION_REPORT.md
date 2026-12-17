# Отчёт B4b — валидация отрицательных Zip64-размеров

## 0. СТАТУС

**DONE** — production-правки и три теста применены, все проверки DoD пройдены.

HEAD: c2581a1, ветка: fix/sec002-multivolume-transaction, worktree CLEAN до начала.

## 1. Что изменено

### `src/Lzma.Core/Zip/ZipStreamReader.cs`

**XML-дока `TryApplyZip64Extra`** — добавлена одна фраза:

```diff
  /// Разбирает ZIP64 extra-field (<c>0x0001</c>) записи каталога, подставляя 64-битные размеры/смещение
  /// для тех полей, что помечены сентинелом (порядок по APPNOTE: uncompressed, compressed, offset).
+ /// Значения, не помещающиеся в <see cref="long"/> (≥ 2^63), отклоняются как некорректные.
```

**Три проверки знака** — добавлены после каждого приведения `UInt64 → long`:

```diff
  uncompSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));
+ if (uncompSize < 0) return false;   // Zip64-значение ≥ 2^63 не помещается в Int64
  q += 8;
```

```diff
  compSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));
+ if (compSize < 0) return false;     // Zip64-значение ≥ 2^63 не помещается в Int64
  q += 8;
```

```diff
  localOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));
+ if (localOffset < 0) return false;  // Zip64-значение ≥ 2^63 не помещается в Int64
```

Итого: +4 строки (1 док + 3 проверки), 0 удалённых.

### `tests/Lzma.Core.Tests/Zip/ZipStreamReader.Tests.cs`

Добавлены (+127 строк, 0 удалённых):

1. **`BuildZip64FixtureWithExtraValues(ulong, ulong, ulong)`** — приватный helper-строитель
   ZIP-фикстуры с Zip64 extra (копия логики существующего теста
   `ZIP64_ПоэлементныйExtra_РазмерыИСмещениеИзExtra`, но с параметризованными значениями
   uncomp/comp/offset в extra-поле). Существующий тест не изменён.

2. **`ZIP64_Extra_ОтрицательныйUncompressedSize_InvalidData`** — `uncomp = ulong.MaxValue`,
   остальное валидно → `ZipReadResult.InvalidData`, `entries` пуст.

3. **`ZIP64_Extra_ОтрицательныйCompressedSize_InvalidData`** — `comp = 1UL << 63`,
   остальное валидно → `ZipReadResult.InvalidData`, `entries` пуст.

4. **`ZIP64_Extra_ОтрицательныйLocalOffset_InvalidData`** — `offset = ulong.MaxValue`,
   остальное валидно → `ZipReadResult.InvalidData`, `entries` пуст.

## 2. Согласованность с существующими проверками знака

В `ZipStreamReader.cs` уже есть два прецедента проверки знака после приведения `UInt64 → long`:

- **:224–226** (локатор Zip64 EOCD):
  ```csharp
  long zip64EocdOffset = (long)ReadUInt64LittleEndian(...);
  if (zip64EocdOffset < 0 || zip64EocdOffset + Zip64EocdMinSize > archive.Length)
      return ZipReadResult.InvalidData;
  ```

- **:242–247** (Zip64 EOCD):
  ```csharp
  totalEntries = (long)ReadUInt64LittleEndian(...);
  cdSize = (long)ReadUInt64LittleEndian(...);
  cdOffset = (long)ReadUInt64LittleEndian(...);
  if (totalEntries < 0 || cdSize < 0 || cdOffset < 0) return ZipReadResult.InvalidData;
  ```

Новые три проверки в `TryApplyZip64Extra` используют тот же идиоматический паттерн:
`(long)ReadUInt64...` → `if (< 0) return false` (для приватного метода `bool`).
Стиль комментария (`// Zip64-значение ≥ 2^63 не помещается в Int64`) соответствует
стилю файла — короткие поясняющие комментарии на русском.

Таким образом, все семь приведений `UInt64 → long` в `src/Lzma.Core/Zip/ZipStreamReader.cs`
теперь защищены проверкой знака — код согласован с собственной политикой файла.

## 3. Фактические числа прогонов

### Build
```
dotnet build LzmaSharp.sln -c Release --no-incremental
→ 0 ошибок, 67 предупреждений (baseline — не больше 67, совпадает)
```

### Lzma.Core.Tests
```
dotnet test tests/Lzma.Core.Tests -c Release --no-build
→ 1738 passed / 0 failed / 0 skipped (1735 baseline + 3 новых)
```

### Lzma.Ui.Tests
```
dotnet test tests/Lzma.Ui.Tests -c Release --no-build
→ 226 passed / 0 failed / 0 skipped
```

### ZIP64 filter
```
dotnet test --filter "FullyQualifiedName~ZIP64"
→ 10 passed / 0 failed / 0 skipped (7 существующих + 3 новых)
```

### Публичный API
```
git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |enum )"
→ пусто (публичный API не изменён)
```

### Git diff
```
git diff --name-only:
  src/Lzma.Core/Zip/ZipStreamReader.cs
  tests/Lzma.Core.Tests/Zip/ZipStreamReader.Tests.cs
(только 2 файла из allowlist)

git diff --numstat:
  4   0  src/Lzma.Core/Zip/ZipStreamReader.cs
  127 0  tests/Lzma.Core.Tests/Zip/ZipStreamReader.Tests.cs
(0 удалённых строк в тестовом файле — существующие тесты не правились)

git diff --check:
  пусто (нет whitespace-ошибок)
```

## 4. Самопроверка по DoD

- [x] Build: 0 ошибок, 67 предупреждений (≤ baseline 67).
- [x] Lzma.Core.Tests: 1738/0/0 (1735 + 3).
- [x] Lzma.Ui.Tests: 226/0/0.
- [x] ZIP64 filter: все 10 зелёные (старый позитивный + 3 новых).
- [x] Публичный API не изменён (grep пусто).
- [x] `git diff --name-only` → только 2 файла allowlist.
- [x] `git diff --numstat` → 0 удалённых в тестовом файле.
- [x] `git diff --check` → пусто.
- [x] Коммит НЕ создан, push НЕ выполнен.

## 5. Отклонения

Нет. Все правки строго в рамках allowlist и spec-pack.

## 6. Неясности

Нет. Все якоря совпали дословно с spec-pack (§4).

