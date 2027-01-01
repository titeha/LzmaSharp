# AUDIT-15 A1 — память и недоверенный заголовок 7z

**Отчёт завершён.** (Инкрементальная запись велась: промежуточная версия с предварительными
находками сохранена в истории рабочей сессии; ниже — итоговый самодостаточный отчёт.)
**Дата:** 2026-12-31
**Пакет:** `.agent/reports/AUDIT15_A1_REVIEW_PACKET.md`
**Репозиторий:** `W:\Projects\Windows\LzmaSharp`, ветка `main`, HEAD `1b208a6`
(пакет указывает `c78f821`; поверх него только коммит пакета аудита `1b208a6`, код не менялся).
**Диапазон:** `cbdd4f3` (core/1.3.0) .. `c78f821`.
**Правки кода/тестов/конфигов не выполнялись; изменён только этот файл отчёта.**

---

## 0. Вердикт

```text
VERDICT: REJECT (до исправления BLOCKING; найденные BLOCKING — остатки старых дефектов, не внесены диапазоном)
BLOCKING:
  B1. RES-001 не закрыт полностью: fileCount из FilesInfo без привязки к входу → new string[fileCount]
      (8+ ГиБ) / new ExtractPlanEntry[fileCount] / new bool[fileCount] из архива в десятки байт.
      Сайты: SevenZipFilesInfoReader.cs:638; SevenZipArchiveDecoder.cs:222,288;
      SevenZipArchiveDecoder.ExtractionPlan.cs:126,182.
  B2. RES-001 не закрыт полностью: SevenZipSubStreamsInfoReader kCRC-ветвь выделяет
      new bool[streams] + new uint[streams] по NumUnpackStream (до int.MaxValue) ДО проверки входа
      (:318–319); kCRC принимается до kSize. Заголовок ~30 байт → ~5 ГиБ аллокаций.
  B3. SevenZipArchiveStreamReader.cs:73–79: nextHeaderPos + nextHeaderSize переполняется long,
      проверка containment пропускает, new byte[nextHeaderSize] до ~2 ГиБ из 32-байтного потока.
MAJOR:
  M1. SevenZipFolderDecoder.DecodeNonLzma2FolderFromStream (:325–333): new byte[(int)regionSize]
      (до int.MaxValue, ~2 ГиБ) не ограничен ни MaxInMemoryFolderUnpackBytes, ни
      MaxOperationUnpackBytes; ограничение только фактической длиной архива. Политика памяти
      потокового маршрута обходится для не-LZMA2 folder'ов (PPMd/BCJ2/Copy/цепочки).
  M2. Документация (для A5): docs/SDL.md:208–227 заявляет «RES-001 закрыт ... во всех четырёх
      reader'ах ... аллокации по недоверенным счётчикам больше не выполняются до проверки»;
      код на HEAD опровергает это (B1, B2). README.md:30 — та же формулировка «RES-001, все четыре».
MINOR / INFO:
  m1. int-переполнение (count + 7) / 8 в нескольких местах при count > int.MaxValue − 7:
      SubStreamsInfoReader.cs:382; FilesInfoReader.cs:350,434,526,597; PackInfoReader.cs:146.
      Для FilesInfo/PackInfo требует огромного (сотни МБ) payload; для SubStreamsInfo достижимо
      лишь после B2-аллокации. Приводит к неверному отказу/смещению, не к тихой порче данных.
  m2. Неконтролируемые ulong-суммы без насыщения/проверки: UnpackInfoReader.cs:171–172
      (totalIn/OutStreams), SubStreamsInfoReader.cs:235 (sum += size),
      SevenZipFolderDecoder.cs:296–322 (regionStart/regionSize), :1291–1309 (startU64),
      :427–445 (start/packStart), SevenZipArchiveDecoder.ExtractionPlan.cs:287.
      Wrap-around может исказить проверки вхождения/смещения (память при этом ограничена длиной
      архива, tiny-архив усиления не даёт); это дефект валидации формата, не OOM.
  m3. SevenZipFolderDecoder.ReadExactly (:344–354) бросает EndOfStreamException в публичный API,
      если поток короче своего Length/усечён конкурентно; результат-код вместо исключения не
      возвращается (обычные FileStream/MemoryStream проходят containment заранее).
  m4. C14b/C14c: формулировка «до аллокации» точна только для списка результатов/буферов
      декодирования (C14b) и до первой мутации ФС (C14c); разбор заголовка и построение
      плана/массивов entries (O(N) от fileCount) происходят ДО проверки. В SDL/XML это сказано
      точнее, в §2 пакета — обобщённо. Не дефект кода, но требует точности формулировок.
  m5. SevenZipArchiveStreamReader.cs:79: nextHeaderSize ограничен только int.MaxValue, но не
      политикой памяти; для реального большого заголовка допускается аллокация до ~2 ГиБ
      (в рамках «next-header малы» это не покрыто опцией). После исправления B3 — INFO.
  m6. SevenZipFolderDecoder.cs:325–333: для fallback-пути с regionSize == 0 возможен
      new byte[0] и ReadExactly без чтения — безопасно; отдельно не дефект, отмечено при разборе.
  m7. TryDecodeLzma2Coder/BCJ2-продюсер принимают поток LZMA2 без end-marker, если длина вывода
      совпала с expectedUnpackSize, а Lzma2DecodeResult == NeedMoreInput (:1066–1126, :1740–1766):
      pre-existing (то же было в базе), не memory-тема; передать A2/A4 при необходимости.
  info. RES-003 закрыт во всех 7 точках (в т.ч. EncodedHeader через DecodeFolderToArray);
        ALLOC-P3B: проверка RES-003 стоит до переиспользования; M9 закрыт (HashSet/поиск по
        диапазонам вместо int[totalIn/totalOut]); SEC-012 (LZMA2/BZip2 bounded) на месте;
        C9 lazy-open корректен; C10-опции прокинуты везде; C14-бюджет без переполнения long.
```

---

## 1. Ответы на §3.1–3.6

### 3.1. Пределы из формата, не из констант

| Reader / счётчик | Где | Предел выведен из входа? | Вывод |
|---|---|---|---|
| `PackInfo`: `numPackStreams`, `sizes` | `SevenZipPackInfoReader.cs:53–55,87–90` | Да: `(ulong)numPackStreams > (ulong)(input.Length - cursor)` до `new ulong[]`; каждый размер ≥ 1 байта | ОК |
| `PackInfo`: `crcDefined/crc` массивы | `:127–132,160–165` | Частично: минимум `1 + ceil(n/8)` или `1+4n`; при `allAreDefined=0` и нулевых битах amplification ~40× payload (bool+uint по `n`), но не tiny-архив | MINOR (см. SDL-остаток) |
| `UnpackInfo`: `folders/coders/bindPairs/packedStreamIndices` | `SevenZipUnpackInfoReader.cs:65–71,89–91,186–188,266–267` | Да: `Math.Min(счётчик, остаток/N)` (N = 3/2/2/1 байт на элемент); запись в массив возможна только после потребления ≥N байт | ОК (инвариант по коду подтверждён) |
| `UnpackInfo`: `folderUnpackSizes` (внешний `ulong[numFolders][]`), `sizes = new ulong[outCount]`, `isBoundIn` | `:302,305–310,225–230,343,383` | Косвенно: до этих строк цикл разобрал все папки (≥3 байт/папка) и все bind pairs (≥2 байт/пара), поэтому `numFolders ≤ input/3`, `totalOut ≤ input/2+1`, `totalIn = totalOut` при `numPackedStreams==1`. Явной admission-проверки нет, но tiny-вход не проходит | ОК по достижимости; хрупко (зависит от порядка цикла) — INFO |
| `UnpackInfo`: unchecked `totalInStreams +=`/`totalOutStreams +=` | `:171–172` | Нет (ulong wrap). Wrap может дать малые значения; проверить, что это не даёт большой аллокации: потребители дополнительно проверяют `coder.NumIn/Out` (>intMax → NotSupported) или `folder.NumOut != coderCount` → InvalidData/NotSupported | MINOR (m2), не OOM |
| `SubStreamsInfo`: `NumUnpackStream` | `SevenZipSubStreamsInfoReader.cs:121–153` | Нет! Только `n > int.MaxValue`, связи с входом/`folder.NumOutStreams` нет | Корень B2 |
| `SubStreamsInfo`: Size-ветвь `new ulong[streams]` | `:198–211` | Да: `(ulong)(streams - 1) > (ulong)(src.Length - offset)` до аллокации (RES-001 C3c) | ОК |
| `SubStreamsInfo`: kCRC-ветвь `new bool[streams]`/`new uint[streams]` (`:304–332`) | `:318–319` | **Нет**: ни Size-проверки, ни проверки доступных байт; kCRC может идти до kSize | **BLOCKING B2** |
| `SubStreamsInfo`: `specified` numUnknownStreams и `definedBytes` | `:335–360,382` | `numUnknownStreams > int.MaxValue` reject; но `(numUnknownStreams + 7) / 8` — int-overflow | MINOR m1 |
| `FilesInfo`: `kName` | `SevenZipFilesInfoReader.cs:249–282` | Да: `2*fileCount > nameBytes.Length` → InvalidData до `new string[fileCount]` | ОК |
| `FilesInfo`: CRC/Time/WinAttrib | `:318–340,398–424,491–516` | Да для аллокации `bool[]` (minRequired в `long`); но после этого `int definedBytes = (fileCount + 7)/8` | MINOR m1 (может дать неверный отказ при огромном payload; исключения нет) |
| `FilesInfo`: `kEmptyStream` vector | `:581–601` | `payload.Length != (fileCount+7)/8` (int-overflow при >intMax гарантирует несовпадение → InvalidData до `new bool[fileCount]`) | ОК |
| `FilesInfo`: `kEmptyFile`/`kAnti` subvector | `:616–663` | **Нет** при `emptyStreams == null`: `numEmptyStreams=0`, `bytesRequired=0`, пустой payload проходит, затем `new bool[fileCount]` | **BLOCKING B1** |
| `FilesInfo`: собственно `fileCount` | `:39–48` | Только `> int.MaxValue`; при отсутствии per-file свойств вход ничего не ограничивает | Корень B1 |
| `FilesInfo`-потребители: `names = new string[fileCount]`, `ExtractPlanEntry[fileCount]`, `SevenZipDecodedFile[fileCount]`, `fullPaths[fileCount]` | `SevenZipArchiveDecoder.cs:222,288,1012`; `ExtractionPlan.cs:126,182` | **Нет** при `!HasNames` | **BLOCKING B1** |
| `NextHeaderReader` (in-memory) | `SevenZipNextHeaderReader.cs:207–230` | SEC-013: буферы растут по фактическим байтам; смещение/размер > int.Max → NotSupported | ОК (A2) |
| `ArchiveStreamReader.ReadHeader` next-header | `SevenZipArchiveStreamReader.cs:69–79` | `NextHeaderSize ≤ int.MaxValue`, но containment-проверка имеет переполнение `long` | **BLOCKING B3** |
| `ArchiveStreamReader.ReadEncodedHeader` packed-region | `:125–168` | containment вычитанием (`packSize > packedLen - packPos`), `packSize ≤ int.MaxValue`, политика RES-002 до аллокации | ОК (RH1) |
| `SevenZipArchiveInspector`/`ListEntriesFromStream` | `SevenZipArchiveInspector.cs:49–100`; `ExtractionPlan.cs:21–59` | Inspector сам аллокаций по счётчикам не делает (SortedSet по числу методов); листинг наследует B1/B2 через общие reader'ы и план | см. B1/B2 |

Вывод по §3.1: заявленный принцип «предел из формата» реализован в PackInfo/UnpackInfo/Size-ветви
SubStreamsInfo/именах и свойствах FilesInfo, но **не покрывает** (а) `fileCount` без per-file
свойств и `kEmptyFile`/`kAnti` при отсутствии `kEmptyStream` (B1), (б) kCRC-ветвь SubStreamsInfo с
`NumUnpackStream` (B2). Это прямые остатки RES-001.

### 3.2. Отказ ДО аллокации

- `PackInfoReader.cs:87–90`: проверка до `new ulong[numPackStreams]` — да.
- `UnpackInfoReader.cs`: ёмкости массивов ограничены `Math.Min(...)` до цикла — да; внешние
  `ulong[numFolders][]`/`definedCount`-массивы выделяются после разбора всех папок — да (косвенно).
- `SubStreamsInfoReader.cs:198–211` (Size) — проверка до `new ulong[streams]`, да;
  **kCRC-ветвь `:304–332` — нет (B2)**.
- `FilesInfoReader.cs`: Name/CRC/Time/WinAttrib — проверка payload до `bool[]`; **subvector
  `:638` — нет (B1)**; **потребители fileCount `DecodeToArray.cs:222`, `ExtractionPlan.cs:126,182`,
  `:288` — нет (B1)**.
- Folder decoder: RES-002 (`SevenZipFolderDecoder.cs:450–467,1495–1513`) — до `new byte[expected…]`
  в кодеках (`:834,856,890,1166,1806`); RES-003 — до `new LzmaDecoder`/`DecodeToArrayBounded`
  (`:657–676,1063–1070,1156–1166,1740–1806`); SEC-012 `DecodeToArrayBounded` не даёт выйти за
  `maxOutputBytes` (проверено по `Lzma2Decoder.cs:450–515` и `BZip2Decoder.cs:78–200`); да.
- `ArrayPool<byte>.Shared.Rent` — только фиксированные размеры `_defaultOutputChunkSize`/`1<<17`
  (`Lzma2Decoder.cs:187,321–322`), из недоверенных счётчиков не арендуется — ОК.
- `SevenZipFolderDecoder.cs:332` `new byte[(int)regionSize]` — проверка `regionSize > int.MaxValue`
  и containment есть (`:325–331`), но нет проверки политики (M1); tiny-архив усиления не даёт,
  так как `regionSize` ограничен `archive.Length`.
- `SevenZipArchiveStreamReader.cs:76–79` — проверка есть, но переполнение её обходит (B3).
- C14b (`SevenZipArchiveDecoder.cs:452–467`) — до `new List<SevenZipDecodedFile>` (`:470`) и
  декодирования, но **после** разбора заголовка и построения `unpackSizesPerFolder`; C14c
  (`:897–908`) — до создания root/мутаций ФС, но после `TryBuildExtractionPlan`/`entries`
  (O(N) от fileCount). Соответствует критериям C14b/C14c в тестах; формулировку «до аллокации»
  см. m4.

### 3.3. Обход через новые пути

- **ALLOC-P3B (переиспользование LZMA2-декодера):** проверка RES-003 в
  `SevenZipFolderDecoder.cs:242` (`properties.DictionarySize > ResolveMaxCodecBufferBytes(options)`)
  стоит до `Lzma2Decoder.DecodeStreamToStream(..., holder, ...)` (`:249`); при отказе holder не
  трогается. Держатель хранит только декодеры, прошедшие ту же политику в том же вызове (options
  неизменны). Байт-потоковый fast path `:88–100` (не-stream) тоже проверяет словарь до кодека.
  BLOCKING-1 предыдущего ревью (протечка словаря при первом чанке без reset-dict) закрыт:
  `Lzma2IncrementalDecoder.cs:160` `_lzma?.Reset(clearDictionary: false)`; повторный разбор
  `ResetForNewFolder` и всех control-байтов подтверждает отсутствие обхода. См. `info`.
- **Потоковый маршрут чтения заголовка:** `ReadHeader` имеет B3 (переполнение до аллокации);
  `ReadEncodedHeader` (RH1) containment и политика корректны, но наследует B1/B2 через
  `SevenZipHeaderReader`/`SevenZipEncodedUInt64` после декодирования заголовка.
- **Инспектор:** `SevenZipArchiveInspector.TryDescribeMethods` читает заголовок тем же
  `SevenZipArchiveReader.Read` → B1/B2 применимы к разбору заголовка; собственных аллокаций по
  счётчикам нет.
- **План извлечения:** `TryBuildExtractionPlan` (`ExtractionPlan.cs:108–378`) сам проверяет
  `FileCount > int.MaxValue`, длины массивов, `sizeU64 > long.MaxValue` (`:320–321`), но
  `names = new string[fileCount]` и `new ExtractPlanEntry[fileCount]` — B1; C14c-проверка после
  плана (m4). `ListEntriesFromStream` делегирует в тот же план.
- **C14:** потолок операции не обходит per-folder/per-codec пределы: C14b/C14c дополнительны,
  тесты `DecodeToArray_OperationCeiling_DoesNotRelaxPerFolderLimit` и др. это фиксируют.

### 3.4. `MaxOperationUnpackBytes` (C14)

- Валидация: `SevenZipDecodeOptions.cs:165–176` — `value is <= 0` → `ArgumentOutOfRangeException`
  (ноль и отрицательные отклоняются, `null` допустим); верхней границы нет (осознанно, см. XML);
  `long.MaxValue` допустим и отключает потолок. `WithPassword(options, password)` копирует все три
  новых свойства (`:70–76`), отраженческий тест на полноту копирования есть.
- Opt-in семантика: по умолчанию `null` → проверки не выполняются; поведение по умолчанию не
  менялось (тест `...Ceiling_DefaultIsNoOp` в `SevenZipArchiveDecoderMultiFolder.Tests.cs`).
- Проверка до аллокации/мутации: C14b — `SevenZipArchiveDecoder.cs:452–467` (до `List` и цикла
  декодирования); C14c — `:897–908` (до `Directory.CreateDirectory(root)` / staged-файлов);
  тесты `...RefusesBeforeAllocation` (порог 4 МиБ) и `...RefusesBeforeAnyFilesystemMutation`
  (каталог не создаётся) подтверждают.
- Суммирование: `ExtractionBudget.TryWrite` (`ExtractionBudget.cs:66–73`) проверяет
  `count < 0 || count > RemainingBytes` и только затем увеличивает `_writtenBytes`; `RemainingBytes
  = _maxBytes - _writtenBytes` не переполняется (инвариант `_writtenBytes ≤ _maxBytes`,
  `_maxBytes ≥ 0`). Значение > `long.MaxValue` в C14b отсекается до приведения (`:464`),
  C14c получает уже `long` из плана (`sizeU64 > long.MaxValue` → NotSupported в плане). Переполнения
  `long` при сумме нет.
- Частичное извлечение: считаются только декодируемые folder'ы; у выбранного folder'а учитываются
  все его substream-записи (включая невыбранные) — `:899–905`, совпадает с знаменателем прогресса
  (`:1219–1237`) и тестом `...PartialCountsOnlyDecodedFolders`.
- Границы (честно): потолок ограничивает ЗАЯВЛЕННЫЙ объём финальных substream-размеров
  (`unpackSizesPerFolder` в C14b, `plan[i].Size` в C14c), но **не** промежуточные распакованные
  потоки цепочек кодеров, не буферы кодеков и не `localPacked` fallback (M1), не число элементов
  (`ExtractionBudget.TryBeginEntry` в вызовах не используется, передаётся `long.MaxValue`).
  По умолчанию потолок `null`. Это согласуется с дизайном C14 (карточка/ревью), но в §2 пакета
  названо короче; см. m4.

### 3.5. Классификация отказов

- `NotSupported`/`InvalidData`/`NeedMoreInput` не маскируют OOM: OOM нигде не перехватывается и
  не преобразуется в `InvalidData`. Проблема в обратном: из-за B1/B2/B3 (и m2/m3) наружу могут
  выйти неконтролируемые исключения (`OutOfMemoryException`, `IndexOutOfRangeException` при
  переполнении offset, `EndOfStreamException`) вместо кода результата — это и есть дефекты.
- `DecodeToArray`/`DecodeToEntries`/`ExtractToDirectory` маппят `SevenZipArchiveReadResult` в
  `InvalidData`/`NotSupported`/`NeedMoreData`/`InternalError` (`SevenZipArchiveDecoder.cs:189–195`
  и аналоги). `SevenZipFolderDecodeResult` маппится в `DecodeToArray` (`:523–529`) и извлечении
  (`:1322–1327`); `InternalError` остаётся для неожиданных значений/ошибок закрытия потоков.
- `SevenZipArchiveInspector.TryDescribeMethods` (`SevenZipArchiveInspector.cs:68–75`) честно
  перечисляет три возможные причины одного `NotSupported` (многотомность/обрезка, пароль, предел
  буфера кодека), не обещая различения; при поднятии опции предел снимается.
- Перегруженность `NotSupported` (метод/пароль/предел/многотомность) — осознанная граница
  (C14 card §2); отдельного кода результата для «предел исчерпан» нет; в UI отдельного различения
  нет (в A1 UI не аудировался).
- `SevenZipFolderDecoder.ReadExactly` бросает `EndOfStreamException` (m3) — исключение вместо
  контролируемого `InvalidData`.

### 3.6. Новые дефекты диапазона

Проверены изменения диапазона в 7 файлах A1 (C14a/b/c, C10-опции/прокидка, SEC-012 обвязка,
SEC-010 насыщение прогресса, C8/C9 правки извлечения, RH1 потокового EncodedHeader, ALLOC-P3B
в `SevenZipArchiveDecoder.cs`/`SevenZipFolderDecoder.cs`):

- **Новых BLOCKING/MAJOR, внесённых именно диапазоном, не найдено.** Найденные BLOCKING B1/B2/B3
  воспроизводятся и в базе `cbdd4f3` (проверено `git show cbdd4f3:...`: те же строки
  `new string[fileCount]`, `new bool[streams]`/`new uint[streams]`, та же containment-формула
  `nextHeaderPos + nextHeaderSize > archive.Length`). Это остатки RES-001 и старого overflow-дефекта,
  не закрытые в диапазоне, а не регрессии.
- Новые проверки диапазона корректны по чтению кода:
  - C14a/b/c: валидация опций, `ExtractionBudget` «всё или ничего», проверки до списка
    результатов/до мутации ФС, насыщение прогресса SEC-010 (`SevenZipArchiveDecoder.cs:480–493,
    1225–1237`), `ComputeRequiredSpace` насыщается (`:1628–1655`).
  - SEC-012a/b: `DecodeToArrayBounded` и `DecodeBounded` ограничивают фактический вывод;
    `NeedMoreOutput` обработан в обоих LZMA2-путях и BCJ2-продюсере, `expectedUnpackSize == 0`
    больше не принимает лишний вывод.
  - RES-003/RES-002: проверки до аллокаций; в публичной перегрузке BCJ2 прокинуты `options`;
    в `DecodeFolderToStream` словарь LZMA2 проверяется до кодека.
  - ALLOC-P3B: RES-003 до переиспользования; переиспользование не обходит политику пределов.
  - C8/C9: `abortOnOverflow` и ленивые фабрики — в зоне A3/поведения извлечения; по памяти
    O(N) plan/segments остаётся (задокументированная граница C14 card §2).
  - RH1: containment вычитанием и порядок «проверки → аллокация» корректны (кроме унаследованного
    B3 в `ReadHeader` до входа в `ReadEncodedHeader`).
- Из мелких новых мест: `ExtractionBudget.TryBeginEntry`/`MaxEntries` — мёртвый для продакшна
  API (вызовы передают `long.MaxValue`); не дефект, INFO. Формулировка «до аллокации» для C14b/c
  требует уточнения (m4).

---

## 2. Подтверждение старых исправлений (кратко)

| Тема | Статус на HEAD | Подтверждение |
|---|---|---|
| RES-001 | **НЕ закрыт полностью** (B1, B2; см. выше) | PackInfo/Size-ветвь SubStreamsInfo/Name/CRC-свойства — да; `fileCount` без свойств и kCRC-ветвь — нет |
| RES-002 | Закрыт в двух точках входа | `SevenZipFolderDecoder.cs:450–467,1495–1513`; `MaxInMemoryFolderUnpackBytes` заменяет политику; тесты C10 зелёные |
| RES-003 | Закрыт во всех 7 точках | `SevenZipFolderDecoder.cs:88–100,242,657,665,676,1063–1070,1156–1166,1740–1806`; EncodedHeader идёт через `DecodeFolderToArray(options)`; дефолт 1 ГиБ, opt-in `MaxCodecBufferBytes` с валидацией `(0, int.MaxValue]` |
| M9 | Закрыт | `SevenZipFolderDecoder.cs:500–534` (HashSet), `:1540–1600` (поиск по диапазонам вместо `int[totalIn/Out]`); массивов по `totalIn/Out` больше нет |
| C9 | Закрыт по чтению | `SubstreamRoutingWriter` открывает не более одного владеемого потока (lazy `Segment(Func<Stream>)`), Dispose идемпотентен, `CloseError` проверяется; фабрики захватывают снимки |
| C10 | Закрыт по чтению | `SevenZipDecodeOptions` три опции с валидацией; `ResolveMaxUnpackBytes/CodecBufferBytes` во всех точках; опции доходят до инспектора/листинга/потокового извлечения; `WithPassword(options, …)` копирует все свойства (тест отражением) |
| SEC-012a-d | В объёме вызовов — закрыт | LZMA2 `DecodeToArrayBounded` (`Lzma2Decoder.cs:102–127,450–515`), BZip2 `DecodeBounded` (`BZip2Decoder.cs:78–200`), проверки `NeedMoreOutput` и длины в `SevenZipFolderDecoder.cs`; внутренние кодеки целиком — вне A1 |
| C14 | Реализован по дизайну | Опции/бюджет/порядок проверок подтверждены; тесты C14 в `SevenZipArchiveDecoderMultiFolder.Tests.cs`; границы см. m4/M1 |

---

## 3. Прогоны (команды и фактический вывод)

Выполнено в `W:\Projects\Windows\LzmaSharp` на HEAD `1b208a6` (код = `c78f821`):

```text
$ dotnet --version
10.0.112

$ dotnet build LzmaSharp.sln -c Release --nologo
  ... (67 предупреждений, в т.ч. xUnit1031 в тестах UI)
  Предупреждений: 67
  Ошибок: 0
  Прошло времени 00:00:18.96

$ dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --nologo
  Пройден! : не пройдено 0, пройдено 2019, пропущено 5, всего 2024, длительность 6 s.
```

Совпадает с заявленным в пакете (2019/0/5, 0 ошибок, 67 предупреждений). UI-тесты не запускались
(вне объёма A1). Бенчмарки не запускались (не требуются). `git status --short` до записи отчёта:
чисто (только этот отчёт как untracked после записи); `git diff --check` по диапазону показывает
только trailing whitespace в старых `.agent/plans/**` (не в коде).

---

## 4. ЧТО НЕ ПРОВЕРЕНО и почему

- **Динамическое воспроизведение B1/B2/B3** (PoC-архивы и замер аллокаций): пакет запрещает правки
  кода/тестов/конфигов, а существующих тестов на эти пути нет. Доказательство — статическое, по
  коду с точными строками; для B1/B2/B3 достаточно сконструировать минимальный заголовок, но
  создание такого теста потребовало бы правки тестового проекта.
- **Внутренности кодеков** (LZMA1/LZMA2/PPMd/BZip2/Deflate/BCJ2/AES/GOST): проверялись только
  точки входа и ограничители в `SevenZipFolderDecoder`/`Lzma2Decoder`/`BZip2Decoder`; исчерпывающий
  аудит памяти кодеков — зона A4, не A1.
- **A2**: потоковое чтение заголовка (`ReadHeader`/`ListEntriesFromStream`/`EncodedHeader`) —
  зафиксирована только memory-находка B3 (файл `SevenZipArchiveStreamReader.cs` вне списка файлов
  A1, но входит в §3.1–3.2); полный разбор потокового чтения не дублировался.
- **A3–A5**: ФС-откат/журнал, UI-сообщения, документация (кроме зафиксированного противоречия M2),
  ZIP-маршруты — не аудировались.
- **Поведение на реальных больших архивах** (сотни МБ заголовки/упакованные регионы) не
  измерялось; оценки размеров аллокаций даны арифметически по коду.
- **Новые дефекты диапазона** проверены чтением диффа `cbdd4f3..c78f821` по 7 файлам A1 и
  связанным вызовам; полный дифф (330 файлов, 67k строк, включая тесты/UI/писатели) не
  вычитывался построчно — вне объёма A1.

---

## 5. Условия, при которых релиз допустим с точки зрения A1

1. Исправить **B1**: ввести проверку `fileCount` против входного объёма до любых аллокаций по
   `fileCount` (как минимум в `FilesInfoReader` — минимальный payload на файл, либо отказ/перенос
   генерации имён и плана после валидации структуры; отдельно закрыть
   `TryParseEmptyStreamsSubVector` при `emptyStreams == null` и `new string[fileCount]`/`new
   ExtractPlanEntry[fileCount]` в `DecodeToArray`/`TryBuildExtractionPlan`). Добавить блокирующие
   регресс-тесты с замером `GC.GetAllocatedBytesForCurrentThread` (по образцу существующих
   RES-001-тестов): архив в десятки байт с `FilesInfo(fileCount=10^8..10^9)` без имён/свойств и с
   `kEmptyFile` без `kEmptyStream`.
2. Исправить **B2**: в `SevenZipSubStreamsInfoReader` kCRC-ветвь — проверять доступный вход
   (битовая карта + CRC) до `new bool[streams]`/`new uint[streams]`, либо откладывать аллокацию до
   проверки; тест: `SubStreamsInfo(NumUnpackStream=int.MaxValue, kCRC, kEnd)` → `NeedMoreInput`/
   `InvalidData` с дельтой аллокаций < 1 МиБ (по аналогии с существующим Size-тестом).
3. Исправить **B3**: containment в `SevenZipArchiveStreamReader.ReadHeader` вычитанием
   (`nextHeaderPos > archive.Length - nextHeaderSize` с предварительной проверкой
   `nextHeaderPos <= archive.Length`), тест: 32-байтный поток с `NextHeaderOffset` вблизи
   `long.MaxValue`, `NextHeaderSize = int.MaxValue` → `InvalidData`, без большой аллокации.
4. Решить **M1**: ограничить `localPacked` fallback политикой (`MaxInMemoryFolderUnpackBytes` или
   отдельно задокументированный предел) либо честно зафиксировать границу в SDL/XML.
5. Исправить **M2** (или передать A5): убрать/уточнить в `docs/SDL.md`/`README.md` утверждение
   «RES-001 закрыт ... во всех четырёх reader'ах», пока B1/B2 открыты; после исправления —
   обновить формулировку с точным перечнем исключений.
6. Рекомендуется попутно закрыть m1/m2/m3 (переполнения `(n+7)/8` на `long`, насыщение ulong-сумм,
   `InvalidData` вместо `EndOfStreamException`) и уточнить m4 в документации.
7. Прогнать полный набор тестов и добавить перечисленные регрессии; после этого A1 можно считать
   закрытой (при условии закрытия/передачи находок A2–A5).
