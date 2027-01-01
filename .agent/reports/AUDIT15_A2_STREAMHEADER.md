# AUDIT-15 A2 — потоковое чтение заголовка 7z и NextHeader

**Отчёт завершён.** (Инкрементальная запись: итоговый самодостаточный отчёт ниже.)
**Дата:** 2026-12-31
**Пакет:** `.agent/reports/AUDIT15_A2_REVIEW_PACKET.md`
**Репозиторий:** `W:\Projects\Windows\LzmaSharp`, ветка `main`, HEAD `1b208a6`
(пакет указывает `c78f821`; поверх него только коммит пакета аудита `1b208a6`, код не менялся).
**Диапазон:** `cbdd4f3` (core/1.3.0) .. `c78f821`.
**Файлы:** `SevenZipEncodedHeaderDecoder.cs`, `SevenZipNextHeaderReader.cs`,
`SevenZipArchiveStreamReader.cs`, `SevenZipArchiveDecoder.cs` (аспекты `ReadHeader` /
`ListEntriesFromStream`).
**Правки кода/тестов/конфигов не выполнялись; изменён только этот файл отчёта.**

---

## 0. Вердикт

```text
VERDICT: REJECT (из-за BLOCKING-1/2; оба — унаследованные/вне границ RH, но опровергают «до аллокации»)

BLOCKING:
  B-A2-1 (наследие A1, разделяемый reader; опровергает RH1 «отказы по размерам до аллокации»):
      SevenZipArchiveStreamReader.ReadEncodedHeader → SevenZipEncodedHeaderDecoder.TryParseLayout →
      SevenZipStreamsInfoReader.TryRead → SevenZipSubStreamsInfoReader kCRC-ветвь
      (SevenZipSubStreamsInfoReader.cs:318–319) выделяет new bool[streams] + new uint[streams]
      по недоверенному NumUnpackStream (до int.MaxValue) ДО containment/проверки политики RH1.
      Из next-header ~30 байт (EncodedHeader с SubStreamsInfo(NumUnpackStream=10^9, kCRC))
      следует ~5 ГиБ аллокаций; в потоковом маршруте — до аллокации packedRegion, в in-memory —
      в TryDecode до containment. Это остаток RES-001 (см. .agent/reports/AUDIT15_A1_MEMORY.md B2).
  B-A2-2 (переполнение в файле A2; продублировано как A1 B3):
      SevenZipArchiveStreamReader.cs:73–79 — `nextHeaderPos + nextHeaderSize > archive.Length`
      переполняется long при NextHeaderOffset вблизи long.MaxValue. 32-байтный поток с валидным
      StartHeader (CRC32 считается) и NextHeaderSize=int.MaxValue проходит проверку и пытается
      выделить byte[int.MaxValue] (~2 ГиБ) до чтения/до любой политики. Пре-существовало в базе
      cbdd4f3 (не внесено диапазоном), но входит в A2-файл ReadHeader.

MAJOR:
  M-A2-1 (НОВЫЙ дефект диапазона, SEC-013 `eb42523`):
      SevenZipNextHeaderReader.EnsureCapacity (:321–335): `int doubled = buffer.Length * 2;`
      переполняется int при buffer.Length ≥ 1 ГиБ (становится отрицательным), из-за чего выше
      1 ГиБ буфер растёт линейно на каждый чанк (`newSize = required`) → Array.Resize + копия
      всего буфера на каждый чанк: O(n²) копий/аллокаций (для цели 2 ГиБ и чанков 64 КиБ —
      ~24 ТиБ копий). Требует >1 ГиБ фактически поданных данных, поэтому не tiny-архив, но
      публичный инкрементальный API и «геометрический рост» из доккомментария нарушаются.
  M-A2-2 (документация, для A5):
      .agent/reports/RELEASE_NOTES_core-1.5.0.md:19–21: «Потоковый маршрут извлечения и листинга
      больше не требует полного накопления заголовка в памяти». Фактически потоковый маршрут
      материализует в памяти next-header (byte[NextHeaderSize]), packed-регион заголовка
      (byte[packSize]) и распакованный заголовок (decodedHeaderBytes); не загружаются только
      packed-данные файлов. docs/SDL.md:370–394 описывает это точно, релизные ноты — нет.

MINOR / INFO:
  m1. Нет CancellationToken в ReadHeader/ListEntriesFromStream/TryDescribeMethods; token
      ExtractToDirectoryFromStream не прокидывается в чтение заголовка — отмена во время
      чтения next-header/packed-региона невозможна (TryReadFully без проверки). Существующая
      граница API, но при B-A2-2/больших заголовках заметна.
  m2. ReadHeader (:79) ограничивает nextHeaderSize только int.MaxValue; при корректном
      containment реальный заголовок до ~2 ГиБ аллоцируется без политики памяти (m5 из A1).
  m3. XML-док SevenZipArchiveInspector.TryDescribeMethods упоминает для поднятия лимита только
      MaxCodecBufferBytes; предел RES-002 на распакованный заголовок
      (MaxInMemoryFolderUnpackBytes) и текст диагностики «превышен предел буфера кодека» не
      называют эту вторую возможную причину. Неточность полноты (m6 follow-up закрыл только
      три причины для reader.Read).
  m4. TryParseLayout игнорирует bytesConsumed от SevenZipStreamsInfoReader; ReadHeader для
      обычного Header игнорирует bytesConsumed от HeaderReader — хвостовые байты после
      StreamsInfo/Header принимаются (поведение одинаково у обоих маршрутов, пре-существовало).
      Строгость валидации, не память.
  m5. I/O-исключения потока (archive.Position/Read) в ReadHeader не маппятся в результат-код;
      контракт возвращает только ArgumentNullException; для неисправного/усечённого
      пользовательского Stream исключение уходит наружу. Пре-существующее.
  m6. NextHeaderReader: EnsureCapacity при подаче целиком выделяет ровно target; при подаче
      частями ниже 1 ГиБ растёт геометрически (пол 64 КиБ), это соответствует комментарию;
      неинициализированный хвост не раскрывается (см. §3.2).
  info. RH1/RH2/RH3 работают: containment вычитанием, int-guard, политика, форма folder'а —
        до аллокации packedRegion (для штатного пути без B-A2-1); opts доходят до
        извлечения/листинга/инспекции; TryDecode без настроек удалена, вызывающих нет;
        SEC-013b возвращает фактические байты без утечки хвоста, поведение после Ok не
        изменилось, изменение до Ok задокументировано и покрыто тестом.
```

---

## 1. Ответы на §3.1–3.6

### 3.1. Ограничение региона до аллокации (все пути чтения EncodedHeader)

Пути и проверки:

1. **Потоковое извлечение** `ExtractToDirectoryFromStream` (`SevenZipArchiveDecoder.cs:1546–1578`)
   → `SevenZipArchiveStreamReader.ReadHeader(archive, options, …)` (`SevenZipArchiveStreamReader.cs:43`)
   → при EncodedHeader `ReadEncodedHeader` (`:114–169`):
   - `TryParseLayout` (`SevenZipEncodedHeaderDecoder.cs:54–104`) — разбор без чтения packed;
   - containment вычитанием: `packedLength = nextHeaderPos - 32`, `packPos > packedLen`,
     `packSize > packedLen - packPos` (`:133–138`) — без переполнения;
   - `packSize > int.MaxValue` → NotSupported (`:145–146`);
   - политика `ResolveMaxUnpackBytes((long)packSize, options)` → NotSupported (`:150–151`);
   - `ValidateFolderShape` (`:154–156`, `SevenZipEncodedHeaderDecoder.cs:109–121`) — O(1) до
     аллокации;
   - только затем `new byte[(int)packSize]` (`:160`) и чтение региона, затем
     `TryDecodePackedRegion` → `FinishDecode` (RES-002/RES-003/C10 внутри `DecodeFolderToArray`).
   **Но:** (а) до `ReadEncodedHeader` уже выполняется `new byte[nextHeaderSize]` (`:79`) с
   переполнением проверки containment (B-A2-2); (б) внутри `TryParseLayout` вызывается
   `SevenZipStreamsInfoReader.TryRead`, чья kCRC-ветвь аллоцирует по недоверенному
   `NumUnpackStream` (B-A2-1) — то есть утверждение «все отказы по недоверенным размерам до
   аллокации» для EncodedHeader неверно; (в) для обычного Header после `new byte[nextHeaderSize]`
   парсинг `HeaderReader`/`StreamsInfoReader` также может попасть в B-A2-1.
2. **Листинг** `ListEntriesFromStream(Stream, options, out)` (`ExtractionPlan.cs:29–43`) — тот же
   `ReadHeader(archive, options, …)`, те же проверки и те же B-A2-1/B-A2-2.
3. **Инспекция** `SevenZipArchiveInspector.TryDescribeMethods(archive, password, options, …)`
   (`SevenZipArchiveInspector.cs:49–100`) → `SevenZipArchiveReader.Read(archive, effective, …)`
   (in-memory span) → `SevenZipNextHeaderReader` (SEC-013: ленивый рост буфера `PackedStreams`/
   `NextHeader`) → `SevenZipEncodedHeaderDecoder.TryDecode(nextHeaderBytes, packedStreams, options,
   …)` (`SevenZipEncodedHeaderDecoder.cs:15–46`): containment по `packedStreams.Length` (`:32–36`),
   int-guard (`:38–39`), `ValidateFolderShape` (`:41–43`), затем `FinishDecode` с `DecodeFolderToArray`,
   где RES-002 (`ResolveMaxUnpackBytes`) и RES-003 (`MaxCodecBufferBytes`) применяются до аллокации
   выходного буфера. Отдельной аллокации packed-региона здесь нет (это span архива), но
   B-A2-1 срабатывает в `TryParseLayout` до containment.
4. **Span-извлечение/`DecodeToArray`/`DecodeSingleFileToArray`** — тот же in-memory
   `SevenZipArchiveReader.Read` → `TryDecode`; ограничения те же.

Итог §3.1: **штатный** потоковый путь RH1 ограничивает packed-регион политикой до аллокации
(подтверждено тестами `ReadHeader_EncodedHeader_PackedRegionOverLimit_RefusedBeforeAllocation`,
`...RegionBeyondPackedArea_InvalidDataNotNotSupported`, `...HighPackPosBeyondIntMax_Ok`), но
безусловное утверждение ослаблено B-A2-2 (аллокация next-header до всех проверок и переполнение)
и B-A2-1 (аллокации внутри общего парсера заголовка до проверок региона).

### 3.2. `NextHeader` (SEC-013b)

- Свойство: `SevenZipNextHeaderReader.cs:130` — `_nextHeader.AsMemory(0, _nextHeaderFilled)`.
  Инвариант `_nextHeaderFilled ≤ _nextHeader.Length` поддерживается: `EnsureCapacity` до копии
  (`:294`) увеличивает буфер не меньше `required = filled + take`, `take > 0`; при `target == 0`
  ветка `need == 0` не доходит до свойства с ненулевым filled. Срез строго по фактически
  заполненным байтам → неинициализированный/нулевой хвост буфера наружу **не отдаётся**
  (тайна алгоритма не раскрывается; `Array.Resize` к тому же обнуляет новый хвост).
- Частичное чтение: тест `NextHeader_BeforeOk_ReturnsFilledBytes_InsteadOfThrowing`
  (`SevenZipNextHeaderReaderLimitsAndReset.Tests.cs:239–275`) подаёт 10 байт из 64 → `Length == 10`
  и точное содержимое; до чтения (только сигнатура, `NextHeaderSize=0x7FFFFFFF`) → пусто, без
  исключения.
- Обрыв потока: `Read` возвращает `NeedMoreInput`, `NextHeader` отдаёт фактически полученные байты
  (тест выше и `Read_ВозвращаетNeedMoreInput_ЕслиNextHeaderНеДочитан` в
  `SevenZipNextHeaderReader.Tests.cs`); CRC не проверяется, пока не набрана заявленная длина
  (`:275–283`), поэтому неполные данные `Ok` не дают.
- Повторный вызов после терминального результата: `Read` возвращает `_terminalResult` и 0
  consumed, буферы/свойства не меняются (`Read_AfterOk_ReturnsSameResult_AndConsumesNothing`);
  `Reset()` обнуляет `_nextHeader`, `_nextHeaderFilled`, `_nextHeaderTarget` → пустое свойство
  до нового чтения (`:144–155`).
- Семантика для вызывающего: до SEC-013b в 1.4.0 чтение свойства до заполнения бросало
  `ArgumentOutOfRangeException` (следствие ленивого роста SEC-013); в 1.3.0 (жадный буфер)
  бросало только при цели > фактического? В 1.3.0 буфер был ровно target, свойство возвращало
  zero-filled массив даже до `Ok`. Сейчас — частичные фактические байты, без исключения.
  Изменение поведения **намеренное** (релизные ноты `:31,:44–45`, README `:45`, XML-док `:117–129`);
  документированная предпосылка «читать после Ok» сохранена, и после `Ok` `filled == target`
  (буфер `Length` доведён до `target`, см. `EnsureCapacity`: `Math.Min(target, …)`), поэтому
  нормальный путь (`Length` и содержимое) не изменился. Тест SEC-013b фиксирует оба поведения.
  Риск только для кода, который ловил `ArgumentOutOfRangeException` как контракт — отмечено как
  намеренное изменение (INFO).

### 3.3. Аддитивные перегрузки

- `ListEntriesFromStream`: `ExtractionPlan.cs:21–22` → `:29–43`. Двухпараметрическая форма
  делегирует в `Default`; поведение для обычного Header совпадает с прежним (тот же
  `ReadHeader` + `TryBuildExtractionPlan`). Для `EncodedHeader` меняется **намеренно**: прежде
  `ReadHeader` возвращал `NotSupported`, теперь заголовок читается (RH1/RH3) — это расширение
  существующей перегрузки через фичу, а не регрессия. Неоднозначности нет: арности 2 и 3
  (`out` не может быть позиционным `null`), `null!` для options компилируется и даёт
  `ArgumentNullException` (`ListEntriesFromStream_NullOptions_Throws`).
- `ReadHeader`: 3-параметр (`Stream, out header, out offset`) и 4-параметр
  (`Stream, options, out header, out offset`). Арности разные, неоднозначности нет. Для обычного
  Header 3-параметр ведёт себя как прежде (делегирует `Default`, тот же парсер). Для EncodedHeader
  поведение меняется намеренно (RH1). `null` options в 4-параметре бросает
  `ArgumentNullException` (`:49–50`).
- `TryDescribeMethods`: 3-параметр (`ReadOnlySpan<byte>, string?, out string`) и 4-параметр
  (`..., string?, SevenZipDecodeOptions, out string`); одинаковой арности нет — позиционные
  `null`/`default` компилируются в старую перегрузку (тест
  `TryDescribeMethods_PositionalNullLiteral_StillCompiles`, зелёный). Старая форма использует
  `Default`; для EncodedHeader поведение уже было поддерживаемым через `SevenZipArchiveReader`
  (ср. базу), опции лишь позволяют поднять предел (`TryDescribeMethods_OptionsOverload_RaisesCodecBufferLimit…`).
  `password` + `options.Password` → `ArgumentException`, `null` options → `ArgumentNullException`
  (тесты `:102–125`).
- Все call sites проверены: `LzmaArchiveService.cs:334` (старый `ListEntriesFromStream`),
  `LzmaArchiveService.cs:547` (`TryDescribeMethods` 3-арг), `ExtractToDirectoryFromStream`
  (`SevenZipArchiveDecoder.cs:1551–1552`) — новый 4-арг ReadHeader с options;
  `TryDetectStreamEncryption` (`ExtractionPlan.cs:72`) — старый 3-арг Default (осознанно);
  `ExtractToDirectoryFromStream` теперь пробрасывает options (RH2) — соответствует цели.

### 3.4. Память потокового маршрута

- `ReadHeader` не читает packed-данные файлов: только сигнатуру (32 байта stackalloc),
  next-header (`byte[NextHeaderSize]`), а для EncodedHeader — packed-регион заголовка
  (`byte[packSize]`) и распакованный заголовок (внутри `DecodeFolderToArray`). Весь архив/весь
  заголовок в смысле файловых данных не накапливается; **но** next-header и packed-регион
  заголовка материализуются в памяти (см. M-A2-2: релизные ноты говорят об этом неточно).
- Не-seekable или нечитаемый поток → `NotSupported` до чтения (`:55–56`), тест
  `НеseekableStream_NotSupported`.
- Обрыв потока: `TryReadFully` возвращает false → `NeedMoreData` (`:61–62,81–82`);
  если поток короче `archive.Length` из-за конкурентного усечения/лживого Length — `NeedMoreData`
  при чтении; `archive.Position` за пределами — `TryReadFully` вернёт false/0 или исключение
  потока (m5). Переполнение containment-проверки — B-A2-2.
- Отмена (`CancellationToken`): в `ReadHeader`/`ListEntriesFromStream`/`TryDescribeMethods`
  параметра нет; `ExtractToDirectoryFromStream` принимает `token`, но в `ReadHeader` его не
  передаёт (и не может — сигнатуры без токена). Отмена возможна только после чтения заголовка,
  на цикле folder'ов. `ReadHeader` может долго читать/аллоцировать большой next-header без
  возможности отмены (m1).
- Доверие к длинам: next-header — см. B-A2-2/m2; packed-регион EncodedHeader — containment
  вычитанием + int-guard + политика до аллокации, `packPos` не ограничен int (поддержка >2 ГиБ),
  смещение читается как long; `TryDecodePackedRegion` синтезирует `PackPos=0` и использует
  фактическую длину прочитанного региона (равную `packSize`), `PackSizes` содержит ровно один
  элемент (проверено `TryParseLayout:97–98`). Внутри `DecodeFolderToArray` — RES-002/RES-003/C10.
- In-memory `SevenZipArchiveReader` (не входит в потоковый маршрут): накапливает packed-область
  и next-header целиком (SEC-013 делает это лениво по факту поступления, без жадной аллокации);
  это соответствует span-API.

### 3.5. Удаление мёртвой перегрузки `TryDecode` без настроек

- Дифф `SevenZipEncodedHeaderDecoder.cs:5–8` удаляет `TryDecode(nextHeaderBytes, packedStreams,
  out decodedHeaderBytes, out decodedHeader)`; комментарий объясняет причину (M11: молчаливый
  Default мешал opt-in).
- Поиск по `src`/`tests`: остались только определения/вызовы с `options`
  (`SevenZipArchiveReader.cs:147–152` — с `options`; `TryDecodePackedRegion` — internal с
  `options`). Висячих вызовов нет (сборка зелёная).
- Поведение оставшегося `TryDecode` после выделения `TryParseLayout`/`ValidateFolderShape`/
  `FinishDecode` сохранено: порядок проверок прежний (layout → containment → int-guard → форма →
  decode), байт-в-байт; новых аллокаций/обходов нет, кроме унаследованного B-A2-1 в общем парсере.

### 3.6. Новые дефекты диапазона и честность XML

- **M-A2-1 (новый, SEC-013 `eb42523`)** — переполнение `buffer.Length * 2` в
  `SevenZipNextHeaderReader.EnsureCapacity` (`:327`): выше 1 ГиБ рост становится линейным по
  чанкам, O(n²) копирование/аллокации; см. §0. Это единственный новый дефект диапазона,
  найденный в A2-файлах.
- **B-A2-2** — пре-существовал в базе (`git show cbdd4f3:...StreamReader.cs` содержит ту же
  формулу `nextHeaderPos + nextHeaderSize > archive.Length` и `new byte[nextHeaderSize]`),
  не внесён диапазоном; фиксируется как BLOCKING, т.к. «отказ до аллокации» — тема RH1/A2.
- **B-A2-1** — пре-существовал (SubStreamsInfoReader не менялся в диапазоне); но RH1 добавил
  новый вход в этот парсер (next-header EncodedHeader может содержать StreamsInfo), поэтому
  в A2 это прямое опровержение заявленного порядка «отказ по размерам до аллокации».
- Честность XML-доков:
  - `SevenZipArchiveStreamReader.cs:28–40` — в основном точный; не упоминает переполнение
    (B-A2-2) и отсутствие отмены (m1); «до 1 ГиБ» — для `packSize` действующая политика
    `ResolveMaxUnpackBytes(packSize)` действительно отсекает >1 ГиБ по умолчанию;
  - `SevenZipEncodedHeaderDecoder.cs:10–14,48–53,106–108,123–129,146–149` — соответствуют коду
    (обязанности вызывающего, синтетический PackPos=0, RES-002/RES-003 внутри);
  - `SevenZipNextHeaderReader.cs:40–48,117–129,315–320` — соответствуют коду с оговоркой
    M-A2-1 (комментарий «рост геометрический» нарушается выше 1 ГиБ);
  - `SevenZipArchiveInspector.cs:30–35` — неполный перечень опций для EncodedHeader (m3);
  - релизные ноты — M-A2-2.
- Регрессий классификации отказов в новом коде не найдено: `TryParseLayout` маппит
  NeedMoreInput/NotSupported/InvalidData как прежде; `ReadEncodedHeader` маппит
  `SevenZipArchiveReadResult` в `SevenZipArchiveDecodeResult` через `MapHeaderReadResult`
  (`:171–177`); `ReadHeader` для обычного Header сохраняет прежнюю классификацию.

---

## 2. Что проверено чтением и прогонами

**Чтением кода:**
- `SevenZipEncodedHeaderDecoder.cs` целиком (TryDecode, TryParseLayout, ValidateFolderShape,
  TryDecodePackedRegion, FinishDecode), сравнение с версией cbdd4f3 (diff);
- `SevenZipNextHeaderReader.cs` целиком (состояния, EnsureCapacity, свойства NextHeader/
  PackedStreams, Reset, терминальные состояния), diff cbdd4f3..c78f821;
- `SevenZipArchiveStreamReader.cs` целиком (ReadHeader, ReadEncodedHeader, TryReadFully), diff;
- `SevenZipArchiveDecoder.cs` аспекты: `ExtractToDirectoryFromStream`, `ReadHeader`-вызовы;
  `ExtractionPlan.cs`: `ListEntriesFromStream`, `TryDetectStreamEncryption`;
  `SevenZipArchiveInspector.cs`: `TryDescribeMethods`;
- `SevenZipArchiveReader.cs` (in-memory EncodedHeader путь и вызов TryDecode с options);
- все call sites `ReadHeader`, `ListEntriesFromStream`, `TryDescribeMethods`, `TryDecode*`;
- тесты A2: `SevenZipNextHeaderReaderLimitsAndReset.Tests.cs`, `SevenZipNextHeaderReader.Tests.cs`,
  `SevenZipArchiveStreamReader.Tests.cs`, `SevenZipArchiveStreamReaderEncodedHeader.Tests.cs`,
  `SevenZipStreamingEncodedHeaderOptions.Tests.cs`, `SevenZipArchiveInspector.Tests.cs`,
  `SevenZipListEntriesFromStream.Tests.cs`;
- документация: `.agent/reports/READHEADER_DESIGN_REVIEW_deepseek-flash.md`,
  `docs/SDL.md:370–394`, `README.md:44–46`, `.agent/reports/RELEASE_NOTES_core-1.5.0.md`.

**Прогонами (HEAD `1b208a6` = код `c78f821`):**

```text
$ dotnet --version
10.0.112

$ dotnet build LzmaSharp.sln -c Release --nologo
  ... 67 предупреждений (в т.ч. xUnit1031 в UI-тестах)
  Предупреждений: 67
  Ошибок: 0

$ dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --nologo \
    --filter "FullyQualifiedName~SevenZipNextHeaderReader|FullyQualifiedName~SevenZipArchiveStreamReader|FullyQualifiedName~SevenZipArchiveReaderEncodedHeader|FullyQualifiedName~SevenZipStreamingEncodedHeaderOptions|FullyQualifiedName~SevenZipArchiveInspector|FullyQualifiedName~SevenZipListEntriesFromStream"
  Пройден! : не пройдено 0, пройдено 51, пропущено 0, всего 51, длительность 63 ms.

$ dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --nologo
  Пройден! : не пройдено 0, пройдено 2019, пропущено 5, всего 2024, длительность 2 s.
```

Цифры совпадают с заявленными в пакете (2019/0/5, 0 ошибок). `git status --short` до записи
отчёта: только untracked `.agent/reports/AUDIT15_A1_MEMORY.md`; код не изменялся.

---

## 3. ЧТО НЕ ПРОВЕРЕНО и почему

- **Динамическое воспроизведение B-A2-1/B-A2-2 и M-A2-1**: правки тестового кода/тестов
  запрещены пакетом; для M-A2-1 потребовалась бы подача >1 ГиБ данных (тяжёлый тест), для
  B-A2-2 — 2 ГиБ аллокация. Доказательство статическое; существующих тестов на эти пути нет
  (в тестах NextHeaderReader проверяются только `NotSupported` > int.MaxValue и ленивый рост
  до <1 ГиБ).
- **A1-аспекты** (RES-001/002/003, план, C14, память декодеров) — в
  `.agent/reports/AUDIT15_A1_MEMORY.md`; здесь только пересечения (B-A2-1, m2).
- **A3–A5**: ФС/откат, UI, документация целиком (кроме M-A2-2/m3) — не аудировались.
- **Реальные архивы > 2 ГиБ и EncodedHeader с большими регионами** — только чтение кода и
  существующие тесты со `SparseArchiveStream`; бенчмарки не запускались (не требуются).
- **Шифрованный EncodedHeader (AES/GOST)**: проверены только точки передачи options/пароля и
  тест инспектора; крипто-часть — вне A2.

---

## 4. Условия допустимости релиза с точки зрения A2

1. Исправить **B-A2-2**: containment в `SevenZipArchiveStreamReader.ReadHeader` вычитанием
   (`nextHeaderPos > archive.Length` или `nextHeaderSize > archive.Length - nextHeaderPos`),
   до `new byte[nextHeaderSize]`. Регресс-тест: 32-байтный MemoryStream с валидным
   StartHeader (`NextHeaderOffset` вблизи `long.MaxValue`, `NextHeaderSize = int.MaxValue`) →
   `InvalidData`, дельта аллокаций < 1 МиБ.
2. Исправить **B-A2-1** (или принять как B2 A1 с тем же условием): в
   `SevenZipSubStreamsInfoReader` kCRC-ветви проверять доступный вход до
   `new bool[streams]`/`new uint[streams]`; тест с `NumUnpackStream = int.MaxValue` + `kCRC` +
   `kEnd` (в т.ч. внутри EncodedHeader next-header) → контролируемый отказ, дельта < 1 МиБ.
3. Исправить **M-A2-1**: в `EnsureCapacity` считать удвоение в `long` или клампить
   (`long doubled = Math.Min((long)target, (long)buffer.Length * 2);`) — рост остаётся
   геометрическим на всём диапазоне до int.MaxValue. Тест с уменьшенным порогом/юнит-тест
   арифметики роста (или рефакторинг роста в internal-чистую функцию, как сделано для
   `ComputeStartCapacity` в BZip2).
4. Исправить **M-A2-2** (или передать A5): переформулировать релизные ноты — «потоковый
   маршрут читает сжатый заголовок из потока, материализуя в памяти next-header, packed-регион
   заголовка и распакованный заголовок в пределах политики; packed-данные файлов не
   загружаются».
5. Желательно: m1 (документировать отсутствие отмены в чтении заголовка либо добавить
   перегрузку с CancellationToken), m2 (политика/документирование предела next-header),
   m3 (полнота диагностики инспектора), m4/m5 (уточнить границы).
6. После исправлений — полный прогон тестов и регрессии; SEC-013b, RH1–RH3, удаление мёртвой
   перегрузки и разрешение перегрузок возражений не вызывают.
