# Фаза C — SEC-004 + SEC-010 + RES-001/002/003: бюджеты и checked-метаданные

> **Ветка фазы:** `fix/sec004-sec010-resource-budgets` (от `main` после merge фазы A; B и C
> могут идти последовательно — см. `02_ROADMAP.md` §5 «Матрица файловых конфликтов»).
> **Основание:** `01_AUDIT_SUMMARY.md` §3: SEC-004, SEC-010/MET-001, RES-001, RES-002,
> RES-003, AUD-001. Всё подтверждено чтением кода на HEAD `042ffeb…`.
> **Приёмка:** `acceptance/ACCEPTANCE_C.md`. **Ревью:** `review/REVIEWER_BUDGETS.md`.

## Обязательный doc-tail каждого шага

Решение владельца 2026-10-12: **после каждого шага** документация проекта
(`docs/**`, `README.md`, `src/Lzma.Core/README.md`, `<Description>` в
`src/Lzma.Core/Lzma.Core.csproj`, XML-комментарии затронутых членов API) приводится в
соответствие с фактическим состоянием. Норматив, карта документов и чек-лист —
`06_DOC_SYNC_RULE.md`. Doc-tail выполняется тем же исполнителем, проверяется тем же
ревьюером и коммитится **отдельно** от кода (Q7 = в). Шаг без doc-tail не принимается.

## Общий контекст

Подтверждённые точки (file:line на HEAD `042ffeb…`):

```text
MET-001  src/Lzma.Core/Zip/ZipStreamReader.cs:283, :290, :297
             uncompSize/compSize/localOffset = (long)ReadUInt64…  — без проверки < 0
             (сравнить: :246 для ZIP64-EOCD проверка totalEntries<0||cdSize<0||cdOffset<0 есть)
         src/Lzma.Core/Zip/ZipStreamExtractor.cs:50   total += entries[i].UncompressedSize
         src/Lzma.Core/Zip/ZipStreamExtractor.cs:88   dataStart = LocalHeaderOffset + 30 + nameLen + extraLen
         src/Lzma.Core/Zip/ZipStreamExtractor.cs:92   if (dataStart + entry.CompressedSize > archive.Length)
         src/Lzma.Core/Zip/ZipStreamExtractor.cs:73   archive.Position = entry.LocalHeaderOffset
         src/Lzma.Core/Zip/ZipStreamExtractor.cs:128  new byte[entry.CompressedSize]
         CheckForOverflowUnderflow в проекте НЕ включён

RES-001  src/Lzma.Core/SevenZip/Reading/SevenZipSubStreamsInfoReader.cs:197  new ulong[streams]
         src/Lzma.Core/SevenZip/Reading/SevenZipUnpackInfoReader.cs:299      new ulong[outCount]
         src/Lzma.Core/SevenZip/Reading/SevenZipFilesInfoReader.cs:276       new string[fileCount]
         src/Lzma.Core/SevenZip/Reading/SevenZipPackInfoReader.cs:82         new ulong[numPackStreams]
         (отклоняется только значение > int.MaxValue → допустим запрос ~16 ГиБ для ulong[])

RES-002  src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs:740, :762, :796, :1048, :1628
             new byte[expectedUnpackSize] / new byte[expectedSize] — лимит только int.MaxValue
             (подтверждено тимлидом 2026-10-13; рядом нет проверки по размеру входа)
         src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs:285  new byte[(int)regionSize]
             ВНИМАНИЕ: packed-регион ДОПОЛНИТЕЛЬНО ограничен :278 (regionSize > int.MaxValue)
             и :282 (fileOffset < 0 || fileOffset + regionSize > archive.Length) ⇒ сценарий
             «крошечный архив → ~2 ГиБ» для него НЕ подтверждён; проверка политики в :285 —
             defense-in-depth, а не устранение неограниченной аллокации

RES-003  src/Lzma.Core/Ppmd/Ppmd7Decoder.cs:30–31 (константы), :44–45 (отказ при
             memSize < MinMemSize || memSize > MaxMemSize)  memSize ∈ [1<<11 .. 0xFFFFFFFF-36]
         src/Lzma.Core/Ppmd/Ppmd7Model.cs:88            _base = new byte[_alignOffset + memSize]
         src/Lzma.Core/Lzma1/LzmaDictionary.cs:59–61    new byte[size]
         src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs:968, :1043–1044, :1576,
             :1625–1626 — проверки dictionarySize > int.MaxValue ЕСТЬ в ОБЕИХ ветках
             (LZMA2 и LZMA1: TryDecodeLzmaCoder :1024, BCJ2-потребитель) ⇒ утверждение
             «только для LZMA2» ОПРОВЕРГНУТО; отсутствие БЮДЖЕТА памяти подтверждено
             (Lzma1/LzmaDictionary.cs:61 _buffer = new byte[size])

SEC-004  src/Lzma.Core/Zip/ZipStreamExtractor.cs:206–227  InflateToFile: сверка размера ПОСЛЕ записи
         src/Lzma.Core/Zip/ZipStreamExtractor.cs:229–265  Crc32WriteStream: лимита вывода нет
         src/Lzma.Core/SevenZip/Decoding/SubstreamRoutingWriter.cs:54–80 (вывод ограничен только
             заявленными размерами из недоверенного заголовка)
         src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs — лимитов нет вовсе (только Password)

AUD-001  src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1129–1150, :1185–1189
```

Общие запреты фазы:

- **не** включать `CheckForOverflowUnderflow` глобально (codec-арифметика может намеренно
  полагаться на unchecked-семантику);
- **не** вводить все бюджеты одним шагом — один счётчик/один call site за шаг;
- **не** менять wire-format и не снижать поддержку валидных архивов: отказ по бюджету должен
  быть контролируемым результатом (`NotSupported`/`InvalidData`/новое значение — по решению
  design), а не исключением;
- **не** выделять гигабайты в тестах: границы проверять виртуальными потоками с искусственным
  `Length` и small-N моделями (правило 4 в `03_TEST_QUALITY.md`);
- лимиты по умолчанию обязаны пропускать все существующие fixture-архивы
  (`tests/Lzma.Core.Tests/SevenZip/TestData/Real/*`) — иначе шаг ломает interop.

---

## C1. RED+Fix `META-01/02`: ZIP64 extra — неотрицательность и checked-суммы

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`. **Тип:** security fix (robustness).
- **Allowlist:**

```text
src/Lzma.Core/Zip/ZipStreamReader.cs
tests/Lzma.Core.Tests/Zip/ZipStreamReader.Tests.cs
```

**RED (этап 1)**

1. Собрать центральный каталог ZIP вручную (байты) либо модифицировать существующий fixture:
   запись с `uncompSize32 = 0xFFFFFFFF` (сентинел) и ZIP64 extra, где поле uncompressed size
   равно `0xFFFFFFFFFFFFFFFF` (→ `(long)` = −1), либо `CompressedSize`/`LocalHeaderOffset`
   ≥ 2^63.
2. Тест 1: `ZipStreamReader.ReadCentralDirectory` → ожидать контролируемый
   `ZipReadResult.InvalidData` (не исключение).
3. Тест 2 (`META-02`): прогнать те же байты через `ZipStreamExtractor.ExtractToDirectory`
   (с валидным EOCD) → ожидать `ZipExtractResult.InvalidData` и **никаких**
   `ArgumentOutOfRangeException`/`OverflowException`; файл назначения не создан.
4. Запустить и зафиксировать: на текущем коде тесты падают именно исключением/не тем
   результатом (привести сообщение в отчёте).

**Fix (этап 2)**

5. В `TryApplyZip64Extra` после каждого присваивания добавить проверку `< 0` → `return false`
   (стиль существующего кода, без новых типов).
6. Проверить, что вызывающий код трактует `false` как `InvalidData` (уже так: `:117–121`).
7. Не менять порядок полей, не менять поддержку валидных ZIP64-архивов (тесты
   `ZipStreamReader.Tests.cs`, `ZipStreamWriterLarge*` обязаны остаться зелёными).

**Приёмка C1:** `META-01/02` красные до fix по нужной причине и зелёные после; все
ZIP-тесты зелёные; полный `Lzma.Core.Tests` зелёный; новых предупреждений нет.

---

## C2. Checked-помощник для size/offset и применение в ZIP-извлечении

- **Допуск исполнителя:** `WEAK_OK` (механический шаг по утверждённому списку мест).
- **Allowlist:**

```text
src/Lzma.Core/Zip/ZipStreamExtractor.cs
src/Lzma.Core/Zip/<новый файл helper, если design C1/B1 не запретил>   (не более одного)
tests/Lzma.Core.Tests/Zip/ZipStreamExtractor.Tests.cs
```

**Что сделать**

1. Ввести минимальный internal-помощник (без публичного API) для проверок вида
   «`offset ∈ [0, length]` и `size ≤ length − offset`» через вычитание, а не сложение
   (исключает переполнение), либо `checked`-блоки **локально**.
2. Применить в `ZipStreamExtractor.WriteEntry`:
   - `:73` `archive.Position = entry.LocalHeaderOffset` — только после проверки
     `0 ≤ LocalHeaderOffset ≤ archive.Length − LocalHeaderSize`;
   - `:88/:92` вычисление `dataStart` и сравнение с `archive.Length` — через остаток, а не сумму;
   - `:50` накопление `total` — с контролем переполнения (или через `checked` с контролируемым
     результатом `InvalidData`).
3. Каждый отказ — контролируемое значение `ZipExtractResult.InvalidData`, не исключение.

**Приёмка C2:** новые тесты на граничные значения (`long.MaxValue`, `int.MaxValue`,
отрицательные, «offset+size == length» ровно) зелёные; существующие ZIP-тесты зелёные;
helper не торчит в публичном API (`grep "public" <helper>` → пусто либо обосновано).

---

## C3. `RES-01`: admission счётчиков заголовка 7z против фактического входа

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`. **Один reader за шаг** (три подшага C3a/C3b/C3c).
- **Allowlist (по подшагам):**

```text
C3a: src/Lzma.Core/SevenZip/Reading/SevenZipSubStreamsInfoReader.cs + один test-файл
C3b: src/Lzma.Core/SevenZip/Reading/SevenZipUnpackInfoReader.cs     + один test-файл
C3c: src/Lzma.Core/SevenZip/Reading/SevenZipFilesInfoReader.cs,
     src/Lzma.Core/SevenZip/Reading/SevenZipPackInfoReader.cs       + один test-файл
```

**Что сделать (для каждого reader-а отдельно)**

1. RED: сконструировать минимальный валидный по структуре заголовок, в котором счётчик
   (`streams` / `outCount` / `fileCount` / `numPackStreams`) велик (например, 100_000_000),
   а фактическая длина доступного входа мала (десятки байт). Ожидание: контролируемый
   `NotSupported`/`InvalidData`/`NeedMoreInput` **без** попытки аллокации. До аллокации
   доказательство — отсутствие `OutOfMemoryException` и (по возможности) измерение через
   тестовый hook/лог: тест обязан проходить за доли секунды и без роста памяти.
2. Fix: перед `new T[count]` оценить требуемый объём (`count * sizeof(T)`) и сравнить с
   политикой: минимум из (а) верхнего предела политики и (б) оценки, выводимой из доступной
   длины входа (например, каждый элемент требует ≥1 байта encoded-значения → `count` не может
   превышать число оставшихся байт). Отказ — существующим значением результата reader-а.
3. Не менять семантику `NeedMoreInput` (streaming-маршрут legitimately может дожидаться данных).
4. Сохранить поведение на всех существующих fixture-архивах.

**Приёмка C3:** по одному RED→GREEN на каждый reader; все
`tests/Lzma.Core.Tests/SevenZip/Reading/*` и `SevenZipReal7z*` зелёные; полный suite зелёный.

---

## C4. `RES-02`: лимит аллокаций распаковки folder-а

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`.
- **Allowlist:** `src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs` + один test-файл.

**Что сделать**

1. RED: folder с заявленным `expectedUnpackSize` **выше политики, но ниже `int.MaxValue`**
   (например, 1 ГиБ при политике 256 МиБ) и крошечным packed-входом → ожидать
   `SevenZipFolderDecodeResult.NotSupported` **до** `new byte[…]`.
   Обязательно проверить, что RED красный ДО фикса: если взять значение выше `int.MaxValue`,
   тест будет зелёным и до фикса (существующие проверки уже отклоняют такие значения) —
   это ложно-RED и запрещено (03_TEST_QUALITY.md).
2. Fix: ввести одну internal-константу/политику максимального in-memory unpack-размера и
   проверять её в точках `:740`, `:762`, `:796`, `:1048`, `:1628`.
   Для `regionSize` (`:285`) проверка политики добавляется как **defense-in-depth**: аллокация
   уже ограничена `:278` и `:282` (длиной архива), поэтому RED для `:285` сценарием
   «крошечный архив» не строится — тест для `:285` должен брать regionSize выше политики,
   но в пределах фактической длины архива (иначе он невоспроизводим).
3. Значение политики выбрать так, чтобы все существующие тесты и fixture проходили; выбор
   обосновать в отчёте (не «из головы»: указать самый большой in-memory unpack в текущих
   тестах).
4. Streaming-маршрут (`StreamToStream`) не ограничивать этой константой — для него бюджет
   вводится в C8.

**Приёмка C4:** RED→GREEN; `SevenZipFolderDecoder*`, `SevenZipArchiveDecoder*`,
`SevenZipStreaming*` зелёные; полный suite зелёный; значение политики задокументировано
в XML-комментарии одной строкой (без пространных docs-правок).

---

## C5. `RES-003`: лимит PPMd `memSize` и размера словаря LZMA/LZMA2

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`.
- **Allowlist:** `src/Lzma.Core/Ppmd/Ppmd7Decoder.cs`, `src/Lzma.Core/Lzma1/LzmaDictionary.cs`
  (или точки вызова в `SevenZipFolderDecoder.cs` — выбрать один слой и обосновать) + один
  test-файл.

**Что сделать**

1. RED: свойства PPMd-кодера с `memSize` **выше политики, но в пределах wire-границ**
   (`MinMemSize = 1<<11` … `MaxMemSize = 0xFFFFFFFF - 36`, `Ppmd7Decoder.cs:30–31`; например
   1 ГиБ при политике 64 МиБ) → контролируемый отказ до аллокации.
   Свойства LZMA/LZMA1 с размером словаря **выше политики, но ниже `int.MaxValue`** → то же.
   Оба RED обязаны быть красными ДО фикса: значения выше wire-границ уже отклоняются
   существующим кодом (`Ppmd7Decoder.cs:44–45`; `SevenZipFolderDecoder.cs:968`, `:1043–1044`,
   `:1576`, `:1625–1626`) ⇒ такой тест был бы ложно-красным/ложно-зелёным.
2. Fix: проверить значение до `new byte[…]`; для PPMd — не отменять существующую wire-валидацию
   `[MinMemSize .. MaxMemSize]`, а добавить более строгий предел политики **в точке
   декодирования архива** (не в самом codec-е, чтобы не сломать энкодер и тесты кодека).
3. Не менять `Ppmd7Encoder`/`Ppmd7Model` и не трогать wire-format константы.

**Приёмка C5:** RED→GREEN; `Ppmd7Encoder*`, `Ppmd7Decoder*`, `SevenZipFolderDecoderPpmd*`,
`LzmaDictionary.Tests.cs` зелёные; полный suite зелёный.

---

## C6. Модель бюджета операции (pure-тип + тесты, без ФС)

- **Допуск исполнителя:** `WEAK_OK` (по утверждённой в C10 форме; до C10 — internal-тип).
- **Allowlist:** один новый файл в `src/Lzma.Core/SevenZip/` (или `src/Lzma.Core/`,
  по решению design) + один новый test-файл.

**Что сделать**

1. Ввести **internal** тип-счётчик бюджета операции: лимиты (output bytes на элемент,
   суммарные output bytes, packed/header bytes, число entries, число одновременно открытых
   файлов, память декодирования, временное хранилище) и методы «проверить/зарегистрировать
   расход → разрешено или отказ». Без ФС, без потоков, без публичного API.
2. Тесты: pure-инварианты (отказ ровно на превышении, отказ при превышении на один байт,
   идемпотентность отказа, аккумулирование нескольких статей расхода, отсутствие отрицательных
   остатков).
3. Не подключать к production-маршрутам в этом шаге (подключение — C7/C8).

**Приёмка C6:** тип internal; тесты зелёные и не требуют ФС; полный suite зелёный;
публичный API не изменился (`git diff` не содержит новых `public`-членов в Core).
Комментарии в коде — на русском, как в остальном проекте.

---

## C7. `RES-03/04`: фактический останов вывода в ZIP (Deflate/Store)

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`.
- **Allowlist:** `src/Lzma.Core/Zip/ZipStreamExtractor.cs` + один test-файл.

**Что сделать**

1. RED: Deflate-член, у которого заявленный `UncompressedSize` мал (например, 10 байт), а
   фактический распакованный вывод велик (собрать writer-ом/эталонным deflate-потоком либо
   использовать виртуальный поток-источник). Ожидание: запись прекращается **до** превышения
   предела, результат контролируемый, на диске нет файла больше лимита. Дополнительно:
   член, у которого вывод превышает лимит политики при корректных метаданных.
2. Fix: в `Crc32WriteStream` (и в ветке `CopyStore`) учитывать фактически выданные байты и
   прекращать декодирование при исчерпании бюджета (через счётчик C6), возвращая
   `InvalidData`/`NotSupported` — по решению design; не полагаться на постфактум сверку
   `written != entry.UncompressedSize`.
3. Не ломать прогресс-отчёты и CRC-семантику.

**Приёмка C7:** RED→GREEN; `ZipStreamExtractor.Tests.cs`, `ZipStreamEncryption.Tests.cs`,
`ZipAes7ZipInterop.Tests.cs`, `ZipStreamWriterLarge*` зелёные; полный suite зелёный.

---

## C8. `RES-04`: бюджет в 7z-извлечении

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`.
- **Allowlist:** `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs`,
  `src/Lzma.Core/SevenZip/Decoding/SubstreamRoutingWriter.cs` + один test-файл.

**Что сделать**

1. RED: архив с суммарным заявленным unpack-размером выше политики (виртуальный/малый
   packed-вход) → отказ до создания выходных файлов; и separately — сценарий с большим
   числом entries (лимит числа элементов).
2. Fix: проверять суммарный заявленный объём и число entries до фазы записи; фактический
   вывод учитывать через счётчик C6 в `SubstreamRoutingWriter`.
3. Не менять семантику частичного извлечения и прогресса.

**Приёмка C8:** RED→GREEN; все `SevenZipArchiveDecoder*` и `SevenZipReal7z*` зелёные;
полный suite зелёный.

---

## C9. `FD-01` (AUD-001): bounded число одновременно открытых выходных файлов

- **Допуск исполнителя:** design — `STRONG_ONLY`, реализация — `WEAK_UNDER_REVIEW`.
- **Allowlist:** `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs` + один test-файл.

**Что сделать**

1. Design (сильная модель, read-only): как ограничить пик дескрипторов, не сломав
   маршрутизацию подпотоков solid-folder-а (все подпотоки folder-а обязаны присутствовать в
   `segments` по порядку) и не потеряв CRC/`IsComplete`. Варианты: (а) admission-лимит с
   контролируемым отказом; (б) ленивое открытие/закрытие сегментов по мере последовательного
   routing; (в) буферизация «хвостовых» сегментов во временные файлы. Выбрать один, обосновать.
2. RED-тест: счётчик открытых выходных файлов (через test seam/обёртку) при малом N фиксирует
   текущий пик O(N); после изменения — ожидаемый ограниченный пик. Без wall-clock assert.
3. Fix по утверждённому варианту; при варианте (б) — отдельные тесты lifetime (нет утечки
   дескрипторов при отказе между сегментами, `FD-02`).

**Приёмка C9:** design-отчёт утверждён владельцем; RED→GREEN; нет регрессий в
`SevenZipFolderDecoder*`/`SubstreamRoutingWriter.Tests.cs`; полный suite зелёный.

---

## C10. Публичные опции лимитов (решение владельца принято 2026-10-12: вариант В1)

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW` (design не требуется — решение принято).
- **Allowlist:** `src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs`,
  при необходимости новый public-тип опций + один test-файл. **Публичный API меняется
  аддитивно — письменное решение владельца получено (Q11 = а).**

**Утверждённый вариант В1**

```text
additive-опции с безопасными значениями по умолчанию
   SevenZipDecodeOptions { MaxUnpackedBytesPerOperation, MaxOpenOutputFiles,
   MaxDecompressionMemoryBytes, … } (init-only, nullable = «использовать политику по умолчанию»).
   Совместимость: исходный код потребителей не ломается; поведение по умолчанию становится
   защищённым. Обязательное условие: все существующие fixture/interop-тесты проходят
   без изменения ожидаемых значений.
В2: ОТКЛОНЁН владельцем (только internal-политика без API) — не применять.
```

**Приёмка C10:** решение владельца (В1) уже зафиксировано в журнале отклонений
`02_ROADMAP.md`; реализация не ломает существующие тесты; значения по умолчанию обоснованы
(указан наибольший легитимный случай в текущих тестах); документация и XML-комментарии
описывают только фактическое поведение (без «любой размер»).
