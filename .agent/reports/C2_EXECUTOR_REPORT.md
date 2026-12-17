# C2 — отчёт исполнителя (SEC-010, остаток: переполнение суммы `UncompressedSize` в ZIP-извлечении)

> ВЕРСИЯ 2 контракта (RED через смену кода `InsufficientSpace` → `InvalidData`).
> Шаг C2 выполнен как исполнитель. Не коммитить / не пушить.

## 1. STATUS: DONE

## 2. TASK
Контроль накопления суммы распакованных размеров в `ZipStreamExtractor.ExtractToDirectory`:
отрицательный размер и переполнение `long` при сумме двух и более записей теперь дают
`InvalidData` до начала извлечения (до вызова `ZipExtractor.ExtractCore`). Изменение кода
результата (§0) касается ТОЛЬКО переполнения суммы — реальная нехватка места остаётся
`InsufficientSpace`.

## 3. Разрешённые файлы (allowlist — ровно два)
- `src/Lzma.Core/Zip/ZipStreamExtractor.cs` — production-правка блока накопления `total`.
- `tests/Lzma.Core.Tests/Zip/ZipStreamExtractor.Tests.cs` — 3 новых теста (§5.1, §5.2, §5.4).

`git diff --numstat`:
```
15	2	src/Lzma.Core/Zip/ZipStreamExtractor.cs
103	0	tests/Lzma.Core.Tests/Zip/ZipStreamExtractor.Tests.cs
```
Production-дифф изменяет только блок накопления `total` (`:46`–`:50`); `WriteEntry`, проверки
границ, `Crc32WriteStream`, сигнатуры и `ZipExtractor` не тронуты. `CheckForOverflowUnderflow`
не включён.

## 4. Осознанное изменение поведения (§0) — факты, а не рассуждение

**До правки:** архив из двух Deflate-элементов с заявленным `UncompressedSize = long.MaxValue`
(сумма переполняет `Int64`) → `ZipStreamExtractor.ExtractToDirectory` возвращал
**`InsufficientSpace`**.

> Снят фактическим прогоном RED-теста до правки. Сообщение xUnit:
> `Expected: InvalidData` / `Actual:   InsufficientSpace` (файл теста, строка ~212).

**После правки:** тот же вызов возвращает **`InvalidData`**.

**Почему это не регрессия для легитимных архивов:** легитимных архивов с заявной суммой
распакованных размеров больше ~9,2 ЭиБ не существует — это повреждённый или враждебный
заголовок. Отказ при РЕАЛЬНОЙ нехватке места остаётся `InsufficientSpace` (проверено отдельными
тестами §5.3/§5.4). Инвариант («накопление суммы контролируется на знак и переполнение») теперь
не зависит того, удалось ли best-effort измерить свободное место — раньше корректный отказ от
переполнения суммы получался случайно, за счёт соседнего измерения места, которое пропускается
на UNC-путях и неготовых томах.

## 5. Production-правка (дословно, §4)

```csharp
    long total = 0;
    for (int i = 0; i < entries.Count; i++)
    {
      if (entries[i].IsDirectory)
        continue;

      long size = entries[i].UncompressedSize;
      if (size < 0 || total > long.MaxValue - size)
        return ZipExtractResult.InvalidData;

      total += size;
    }
```
Проверка стоит ДО вызова `ZipExtractor.ExtractCore`, поэтому перехватывает переполнение раньше
pre-flight измерения места — именно это и меняет код результата.

## 6. Тесты (добавлены, §5)

Все 3 новых теста используют существующие хелперы: `ZipWriter.Build`,
`ZipStreamReader.ReadCentralDirectory`, коллектор `SyncProgress`, `NewTempDir()` с удалением.
Записи меняются через `with { UncompressedSize = ... }` (реальные `Crc`, `CompressedSize`,
`LocalHeaderOffset`, метод сохранены). Метод элементов — Deflate (для Store есть отдельная
проверка, мешающая дойти до нужного пути).

### §5.1 RED-тест (главный) — `Извлечение_ПереполнениеСуммыUncompressedSize_ПослеПравки_InvalidData`
- До правки: фактически `InsufficientSpace` (см. §4) → тест падал.
- После правки: **`InvalidData`** + `Directory.Exists(dest) == false` (отказ до staged-файлов) +
  `Assert.DoesNotContain(reports, r => r.TotalBytes < 0)` (репортов с отрицательным итогом нет —
  отказ до `ExtractCore`).

### §5.2 Отрицательный размер элемента — `Извлечение_ОтрицательныйРазмерЭлемента_InvalidData`
`UncompressedSize = -1` → **`InvalidData`**. Зелёный до и после правки (фиксирует, что ранняя
проверка сохранила прежний код отказа).

### §5.4 Граничный тест — `Извлечение_СуммаРовноLongMaxValue_GuardПропускает_InsufficientSpace`
Два Deflate-элемента: `UncompressedSize = long.MaxValue - 5` и `5` (сумма ровно `long.MaxValue`).
Ожидание: **`InsufficientSpace`** (guard проверяет строгое `>`, поэтому сумма == MaxValue
пропускается; отказ даёт pre-flight места). Граница не подгонялась — ожидание совпало с фактом.

### §5.3 Реальная нехватка места по-прежнему `InsufficientSpace` — без нового теста
Отдельного теста на пути `ZipStreamExtractor.ExtractToDirectory` с ожидаемым `InsufficientSpace`
в репозитории не было, поэтому новый не добавляю (по §5.3). Доказательство складывается из:
- существующих зелёных тестов `ZipExtractPreFlightSpaceTests` (8 из 8, прогнаны), включая
  `ExtractCore_НеваткаМеста_ВозвращаетInsufficientSpace_ИНеПишетДанные` — pre-flight места на
  ядре `ExtractCore` не изменён;
- нового §5.4 на пути `ZipStreamExtractor`: крупная (но не переполняющая) сумма проходит guard и
  возвращает `InsufficientSpace`, что доказывает — новая проверка не перехватывает легитимную
  нехватку места.

## 7. Верификация (фактические результаты)

| Проверка | Результат |
|---|---|
| `dotnet build tests/Lzma.Core.Tests -c Release` (baseline, до правки) | 0 ошибок |
| `Zip*` до правки (baseline) | 1443 passed / 2 skipped |
| RED-тест до правки | FAIL, `Actual: InsufficientSpace` (снят фактическим прогоном) |
| `Zip*` после правки | **1446 passed / 2 skipped** (+3 новых) |
| `ZipStreamExtractorTests` (все, после правки) | **9 passed / 0** |
| `ZipExtractPreFlightSpaceTests` (§5.3) | **8 passed / 0** |
| Полный прогон `Lzma.Core.Tests` | **1848 passed / 5 skipped / 1853** |
| `Lzma.Ui.Tests` | **239 passed / 0 / 0** |
| `dotnet build -c Release -t:Rebuild` | **0 ошибок / 67 предупреждений** |

## 8. Self review
- Production-дифф: изменён только блок накопления `total`; остальное (§9 — `ZipExtractor`, 7z,
  `WriteEntry`, границы, `Crc32WriteStream`) не тронуто.
- RED показан фактическим кодом (`InsufficientSpace`) до правки, `InvalidData` — после.
- Изменение кода результата касается ТОЛЬКО переполнения суммы; нехватка места — `InsufficientSpace`
  (доказано §5.4 + существующие pre-flight тесты).
- Граничный тест §5.4 зелёный, ожидание не подгонялось (факт совпал с ожиданием).
- Ожидания по полному прогону (§7) выполнены полностью: 1848 / 5 / 1853, UI 239 / 0 / 0, rebuild 0 / 67.
- Тесты не пишут гигабайты на диск, не заполняют том, не используют wall-clock / UNC; больших
  аллокаций нет (отказ до создания staged-файлов).
- Формулировки соблюдены; комментарии, имена тестов и отчёт — на русском.

## 9. NEXT ACTION
Сборка, тесты и diff проверены; ровно два файла allowlist изменены. Жду команды тимлида по
коммиту (исполнитель коммитить / пушить не вправе).
