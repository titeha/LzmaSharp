# B5b Execution Report — pre-flight свободного места и длины пути для 7z-маршрута

> Статус: **DONE**
> Ветка: `fix/sec002-multivolume-transaction`, HEAD `fb32437`
> Исполнитель: worker (мидл)

## 1. Подшаг 1: enum-значения (SevenZipArchiveDecodeResult.cs)

**Файл:** `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecodeResult.cs`

Добавлены строго в конец (после `InternalError` = 4):
- `InsufficientSpace` (= 5) — нехватка свободного места на томе назначения
- `PathTooLong` (= 6) — длина пути/компонента превышает лимит платформы

XML-документация в стиле файла, зеркалит семантику `ZipExtractResult.cs`.
Вставка в середину запрещена — значения неявные, сдвиг сломал бы сериализацию.

**Верификация:** `dotnet build src/Lzma.Core -c Release` → 0 ошибок.

## 2. Подшаг 2: internal helper + тесты

**Файл production:** `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs`

Добавлен `internal static long ComputeRequiredSpaceForTests(ExtractPlanEntry[] plan, bool[] selected)` — вычисление требуемого места:
- Сумма `Size` выбранных не-каталогов
- Size ≤ 0 пропускается (недоверенный заголовок)
- Насыщение до `long.MaxValue` при переполнении

**Обоснование решения по тестам (п. c):**
End-to-end-триггер `InsufficientSpace` для 7z отсутствует: нет шва инъекции размеров в публичный API (`ExtractToDirectory` принимает `byte[] archive`, а не делегат `sizeAt` как в ZIP). Заполнение диска запрещено. Решение: вынести вычисление `required` в `internal static` helper и покрыть unit-тестами (по аналогии с «честной границей» ZIP-тестов `ZipExtractPreFlightSpaceTests`).

**Файл тестов:** `tests/Lzma.Core.Tests/SevenZip/SevenZipExtractPreflight.Tests.cs` (новый)

9 тестов:
1. `ExtractToDirectory_СлишкомДлинноеИмяЭлемента_ВозвращаетPathTooLong_ИНеПишетДанные` — end-to-end PathTooLong
2. `SevenZipArchiveDecodeResult_НовыеЗначения_АддитивныИВКонце` — guard enum (5, 6)
3. `ComputeRequiredSpace_ВсеВыбраны_СуммаРазмеров` — базовая сумма
4. `ComputeRequiredSpace_КаталогиПропускаются` — фильтр Directory
5. `ComputeRequiredSpace_НевыбранныеПропускаются` — фильтр selected
6. `ComputeRequiredSpace_РазмерМеньшеРавенНулю_Пропускается` — пропуск ≤ 0
7. `ComputeRequiredSpace_ПереполнениеСуммы_НасыщаетсяДоMaxValue` — насыщение
8. `ComputeRequiredSpace_ПустойПлан_Ноль` — граничный
9. `ComputeRequiredSpace_EmptyFile_Пропускается` — EmptyFile не участвует

## 3. Подшаг 3: RED-фаза (до pre-flight блока)

Прогон новых тестов до вставки pre-flight:
- 8 прошли (helper + enum guard)
- 1 упал: `ExtractToDirectory_СлишкомДлинноеИмяЭлемента_ВозвращаетPathTooLong_ИНеПишетДанные`
  - Expected: `PathTooLong`
  - Actual: `InternalError` (правильная причина отказа — pre-flight отсутствует, ОС отказывает позже)

## 4. Подшаг 4: pre-flight блок (SevenZipArchiveDecoder.cs)

**Точное место вставки:** `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs`

Блок вставлен ВНУТРИ `try` (строка ~1078), первым действием после открытия `try`:
- `bool committed = false;` объявлен ДО `try` (строка ~1033), чтобы `finally` (строка ~1252) вызвал `journal.Rollback()` при раннем return
- Pre-flight место: `ComputeRequiredSpaceForTests(plan, selected)` → `ZipExtractor.HasInsufficientSpace(root, required)` → return `InsufficientSpace`
- Pre-flight длина: `IsPathTooLong(root, 0)` → return `PathTooLong`; цикл per-entry с `extra = IsDirectory ? 0 : StagedSuffixLength`

**Важные детали структуры:**
- `finally` с `journal.Rollback()` (строка ~1252) — это finally для внутреннего `try` (строка ~1078), НЕ внешнего
- Поэтому pre-flight вставлен ВНУТРИ внутреннего `try`, чтобы откат сработал
- Root-каталог создаётся РАНЬШЕ (строка ~932) и отслеживается журналом → `Rollback()` удаляет его (пустой, `recursive: false`)
- Новые return находятся внутри `try` с `finally { if (!committed) journal.Rollback(); }` ✓

**Код суммы (file:line):**
```csharp
// Строка ~1083-1089 в SevenZipArchiveDecoder.cs
{
  long required = ComputeRequiredSpaceForTests(plan, selected);
  if (Lzma.Core.Zip.ZipExtractor.HasInsufficientSpace(root, required))
    return SevenZipArchiveDecodeResult.InsufficientSpace;
}
```

Helper `ComputeRequiredSpaceForTests` (конец файла, строка ~1480+):
```csharp
internal static long ComputeRequiredSpaceForTests(ExtractPlanEntry[] plan, bool[] selected)
{
  long required = 0;
  for (int i = 0; i < plan.Length; i++)
  {
    if (!selected[i]) continue;
    if (plan[i].Kind == ExtractEntryKind.Directory) continue;
    long size = plan[i].Size;
    if (size <= 0) continue;
    required = size > long.MaxValue - required ? long.MaxValue : required + size;
  }
  return required;
}
```

## 5. Подшаг 5: зелёный прогон

```
dotnet test --filter "FullyQualifiedName~SevenZipExtractPreflight" → 9/0/0
dotnet test --filter "FullyQualifiedName~SevenZipExtractTransactional" → 2/0/0 (регрессия B5a)
dotnet test Lzma.Core.Tests → 1749/0/0 (1740 + 9 новых)
dotnet test Lzma.Ui.Tests → 226/0/0
dotnet build LzmaSharp.sln -c Release → 0 ошибок, 67 предупреждений (baseline)
```

## 6. Проверки git

```
git diff --numstat:
  32  0  src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecodeResult.cs
  59  1  src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
  (новый) tests/Lzma.Core.Tests/SevenZip/SevenZipExtractPreflight.Tests.cs

git status: только 3 файла allowlist, коммитов нет.
```

## 7. Self Review

- [x] Новые return внутри `try` с `finally { journal.Rollback() }` — да, вставлены ВНУТРИ внутреннего `try`
- [x] Сумма только по выбранным — да, `if (!selected[i]) continue;`
- [x] Порядок enum — да, `InsufficientSpace` и `PathTooLong` строго в конце (5, 6)
- [x] XML-доки обязательны — да, оба значения задокументированы
- [x] Префикс `\\?\` НЕ меняется — да, `ToFileSystemPath` не тронут
- [x] `ZipExtractor.cs` не тронут — да, вызов `ZipExtractor.HasInsufficientSpace` как есть
- [x] `StagedExtractionJournal.cs` не тронут — да
- [x] Порядок создания root НЕ изменён — да, root создаётся до pre-flight (строка ~932)
- [x] Формулировки «атомарно» запрещены — да, не используются

## 8. STATUS: DONE

**TASK:** Pre-flight свободного места и длины пути для 7z-маршрута + аддитивные значения enum

**CHANGED FILES (numstat):**
```
 32   0  src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecodeResult.cs
 59   1  src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
  ??     tests/Lzma.Core.Tests/SevenZip/SevenZipExtractPreflight.Tests.cs (новый)
```

**VERIFICATION:**
- `dotnet build LzmaSharp.sln -c Release` → 0 ошибок, 67 предупреждений (baseline)
- `dotnet test Lzma.Core.Tests -c Release` → 1749/0/0
- `dotnet test Lzma.Ui.Tests -c Release` → 226/0/0
- `--filter "FullyQualifiedName~SevenZipExtractPreflight"` → 9/0/0
- `--filter "FullyQualifiedName~SevenZipExtractTransactional"` → 2/0/0
- `git diff --name-only` → только 3 файла allowlist
- `git status` → вне allowlist ничего, коммитов нет

**SELF REVIEW:** Новые return внутри try с rollback; сумма только по selected; порядок enum сохранён; XML-доки добавлены; запрет «атомарно» соблюден.

**NEXT ACTION:** Ревью тимлидом. После acceptance — коммит тимлида.
