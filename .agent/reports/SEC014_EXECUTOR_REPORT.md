# SEC-014 — отчёт исполнителя

> Контракт: `tasks/SEC014_SPEC_PACK.md`. Соответствует находке **MAJOR-3** (внешний ревью
> `BRANCH_REVIEW_phase-C.md`). Числа предела утверждены владельцем 2026-11-19: переиспользование
> действующей политики усиления
> `min(1 ГиБ, max(256 МиБ, 1024 × compSize))` и `NotSupported` при `uncompSize > int.MaxValue`.
> Ветка `fix/sec004-codec-limits`, HEAD eb42523. Не коммитить, не пушить.

---

## 1. STATUS: DONE

in-memory маршрут чтения ZIP (`ZipReader.Read`) перестал выделять содержимое по недоверенному
`uncompSize` из центрального каталога: отказ (`NotSupported`) возвращается **до** аллокации при
`uncompSize > int.MaxValue` и при превышении утверждённой политики усиления. Предел взят из уже
действующей `SevenZipMemoryPolicy.GetMaxUnpackBytes`, новых чисел и констант не введено. Публичный
API не изменён. RED снят фактическим исключением и фактической дельтой до правки, коды результата
совпадают, существующие тесты не тронуты. Полный прогон: **1859 / 5 / 1864**, UI **239 / 0 / 0**,
`-t:Rebuild` **0 ошибок / 67 предупреждений**.

---

## 2. TASK

Публичный `ZipReader.Read(ReadOnlySpan<byte> archive, out ZipEntry[] entries)` — in-memory маршрут
чтения ZIP. Размер `uncompSize` берётся из центрального каталога и **не ограничен длиной входа**;
в ветке Deflate он напрямую уходит в аллокацию `new byte[uncompSize]` до проверки фактического
размера распакованных данных. Две проявления одного дефекта: выделение до 4 ГиБ на файле в сотню
байт и `OverflowException` наружу из публичного API при `uncompSize > int.MaxValue`. Ветка Store
дефекта не имеет (`compSize != uncompSize → InvalidData`, копирование из среза входа).

## 3. CHANGED FILES (ровно два, allowlist)

| Путь | + / − |
| --- | --- |
| `src/Lzma.Core/Zip/ZipReader.cs` | +12 / −0 |
| `tests/Lzma.Core.Tests/Zip/ZipReader.Tests.cs` | +98 / −0 |

Прочие файлы **не менялись**, в т.ч. `SevenZipMemoryPolicy.cs` (политика уже содержит нужные
константы и метод), `ZipStreamReader.cs`, `ZipStreamExtractor.cs`, `ZipExtractor.cs`,
`ZipEntry.cs`. `git status --short` показывает только два файла выше.

---

## 4. VERIFICATION (факты по шагам §6)

### П.1 — прочитаны
`ZipReader.cs` целиком; `SevenZipMemoryPolicy.cs` (метод `GetMaxUnpackBytes`, константы
`FloorBytes = 256 МиБ`, `CapBytes = 1 ГиБ`, `Amplification = 1024`); `ZipReader.Tests.cs` и хелпер
`BclCreateZip`. Дефект локализован в ветке `MethodDeflate` (`:103` — `new byte[uncompSize]`).
`GetMaxUnpackBytes` возвращает `long` в диапазоне `[256 МиБ, 1 ГиБ]`, поэтому сравнение с `uint`
корректно и приведений не нужно. `BLOCKED` не возникает.

### П.2 — Baseline
`dotnet build tests/Lzma.Core.Tests -c Release` → 0 ошибок.
`--filter ZipReader` → **4 / 0 / 4** (исходные тесты `ZipReaderTests`).

### П.3 — RED до правки (фактические значения)
Добавлены хелпер `PatchUncompSize` (запатывает 4 байта `uncompSize` в записи центрального каталога
по сигнатуре `0x02014b50` по смещению `+24`, локальный заголовок не трогает) и тесты §5.1/§5.2,
прогнаны в изоляции **до** правки.

- **§5.1** (`uncompSize = 0xFFFFFFF0`, то есть 4 294 967 280 > `int.MaxValue`):
  `System.OverflowException : Arithmetic operation resulted in an overflow.`
  в `src/Lzma.Core/Zip/ZipReader.cs:line 103` (аллокация `new byte[uncompSize]`). Фактический текст
  исключения совпадает с ожидаемым в контракте.
- **§5.2** (`uncompSize = 0x7FFFFFC0`, то есть 2 147 483 552 байт ≈ 2 ГиБ, больше
  `CapBytes = 1 ГиБ` при любом `compSize`): баговый код выделил массив
  `new byte[0x7FFFFFC0]` (2 147 483 552 байт ≈ 2 ГиБ), прогнал `DeflateDecoder` по крошечному
  сжатому потоку и вернул `ZipReadResult.InvalidData` (факт: тест ждал `NotSupported`, но получил
  `InvalidData` — значит выделение ~2 ГиБ реально произошло, а не было отклонено средой). Дельта
  аллокаций порядка **2 147 483 552 байт**. Среда располагает ~34 ГБ свободной памяти, поэтому
  `OutOfMemoryException` не сработал — в контракте оба варианта считаются RED.

### П.4 — правка §4 + GREEN
В ветке `MethodDeflate` перед аллокацией добавлены две проверки (дословно §4):
`uncompSize > int.MaxValue → NotSupported` и
`uncompSize > Lzma.Core.SevenZip.SevenZipMemoryPolicy.GetMaxUnpackBytes(compSize) → NotSupported`.
`--filter ZipReader` → **8 / 0 / 8** (4 исходных + 4 новых). Коды результата: после правки §5.1 и
§5.2 возвращают `ZipReadResult.NotSupported` (зафиксировано ассертом в тесте).

### П.5 — позитивные контрольные §5.3/§5.4
- §5.3 (дискриминирующий тест границы политики, крошечный `compSize` → предел = нижняя планка
  256 МиБ):
  - `uncompSize = 256 МиБ + 1` → `NotSupported`, дельта аллокаций < 1 МиБ (отказ до
    `new byte[…]`);
  - `uncompSize = 256 МиБ` → НЕ `NotSupported` (`Assert.NotEqual`), элемент дальше падает по
    CRC/длине на `InvalidData`.
- §5.4 (легитимный `uncompSize` 64 КиБ < предела): `Ok`, содержимое совпадает с исходным.

### П.6 — точечная регрессия
`--filter ...ZipReader|...ZipExtractor|...ZipWriter|...ZipStream` → **79 / 0 / 79**. Изменений в
существующие тесты не вносилось.

### П.7 — полный прогон Core
`dotnet test tests/Lzma.Core.Tests -c Release --no-build` → **1859 passed / 5 skipped / 1864**.
Совпадает с ожиданием контракта (1855 + 4 новых = 1859; 5 skipped без изменений).

### П.8 — UI
`dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → **239 / 0 / 0**.

### П.9 — rebuild
`dotnet build -c Release -t:Rebuild` → **0 ошибок / 67 предупреждений**. Предупреждения
`CheckForOverflowUnderflow` отсутствуют; флаг не включён.

### П.10 — дифф
`git status --short` / `git diff --numstat` — ровно два файла allowlist. В production-диффе (12 +/
0 −) только блок из двух проверок с комментарием в ветке `MethodDeflate` перед `new
byte[uncompSize]`; порядок проверок, ветвь Store, CRC и состав результатов не тронуты. Тестовый
дифф (98 +/ 0 −) чисто добавочный: хелпер `PatchUncompSize` и 4 новых теста, существующие тесты и
хелперы (`BclCreateZip`, `MakePseudoRandom`) не менялись.

---

## 5. SELF REVIEW

- В production-диффе только две проверки перед `new byte[uncompSize]` и комментарий; предел берётся
  из `SevenZipMemoryPolicy.GetMaxUnpackBytes`, новых констант и новых чисел нет.
- Публичный API не изменился; `ZipReadResult` не дополнялся (использован существующий
  `NotSupported`); ветвь Store, CRC и порядок проверок не тронуты.
- RED снят фактическим исключением (`OverflowException`) и фактической дельтой аллокаций
  (~2 ГиБ) до правки.
- Существующие тесты `ZipReader.Tests.cs` и ZIP-регрессия зелёные без правок в них.
- Полный прогон 1859 / 5 / 1864; UI 239 / 0 / 0; `-t:Rebuild` 0 ошибок / 67 предупреждений.
- Ни один тест в постоянном прогоне не выделяет гигабайты.

### Ограничения (честно)
Алокация по заявному `uncompSize` ограничена утверждённой политикой усиления и отказом до
выделения; для описанного входа (файл в сотню байт с `uncompSize` около `int.MaxValue`/больше)
исключён `OutOfMemory`/`OverflowException` из публичного API и отсечено выделение гигабайтов. Это
не гарантирует безопасность для произвольного входа.

### Примечание по §5.3 (дешевизна в прогоне)
Контракт §5.3 требует проверить границу политики. Для входа `uncompSize = 256 МиБ` (ровно нижняя
планка `FloorBytes`) политика память выделяет — проверка `uncompSize > GetMaxUnpackBytes(compSize)`
закрытие не даёт (`256 МиБ > 256 МиБ` ложно), поэтому после правки этот вход реально выделяет до
256 МиБ и падает на `InvalidData` по CRC/длине. В тесте для него утверждается только код
результата (`Assert.NotEqual(NotSupported, …)`), дельта аллокаций не утверждается — см. отчёт.
Гигабайты не выделяются (максимум 256 МиБ на один легитимный по политике вход). Для входа
`uncompSize = 256 МиБ + 1` отказ происходит до аллокации (дельта < 1 МиБ, утверждается).

---

## 6. NEXT ACTION

Шаг SEC-014 завершён. Дальнейшие действия требуют решения тимлида по приёмку (§7 контракта).
Коммит и push не выполнялись.

### Вне объёма (знать)
Суммарный объём содержимого всех элементов in-memory ZIP этим шагом не ограничивается (нижняя
планка 256 МиБ на элемент): это отдельная карточка **SEC-017**. Публичный поток-маршрут ZIP
(`ZipStreamReader`, `ZipStreamExtractor`) тоже объёме не находится — там содержимое пишётся на
диск, а не держится в памяти.
