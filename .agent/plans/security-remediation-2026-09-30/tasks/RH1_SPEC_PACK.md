# Контракт: RH1 — потоковое чтение EncodedHeader (шаг 1 из 5)

Статус: **в работе**. Дизайн-ревью: `.agent/reports/READHEADER_DESIGN_REVIEW_deepseek-flash.md`,
вердикт **SOUND_WITH_CHANGES**, 8 обязательных правок (§9). Пакет:
`.agent/reports/READHEADER_DESIGN_REVIEW_PACKET.md`. Ревьюер `deepseek/deepseek-flash`, измерения
воспроизводимы, scratch вне репозитория.

## Пробел

`SevenZipArchiveStreamReader.ReadHeader:73` безусловно возвращает `NotSupported` для `EncodedHeader`.
Параметра `SevenZipDecodeOptions` нет. Архив со сжатым заголовком нельзя ни проинспектировать, ни
извлечь потоково **независимо от пределов**. Просто добавить `options` недостаточно — нужна реализация.

## Allowlist (2 production + 1 новый тестовый)

- `src/Lzma.Core/SevenZip/Reading/SevenZipArchiveStreamReader.cs`
- `src/Lzma.Core/SevenZip/Decoding/SevenZipEncodedHeaderDecoder.cs`
- `tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipArchiveStreamReaderEncodedHeader.Tests.cs` (новый)

XML-доки существующих членов и `docs/SDL.md` в этом шаге **НЕ менять** (AGENTS §5: не смешивать
XML-комментарии и изменение поведения). Doc-шаг следующий.

## Ключевые решения ревью (обязательны)

1. **НЕ копировать `packPos > int.MaxValue`** из `TryDecode:67`. Потоковый маршрут читает регион по
   `long`-смещению `32 + packPos`; ограничивать только `packSize <= int.MaxValue`. Измерено: во всех
   19 реальных EncodedHeader-фикстурах packed-регион заголовка лежит В КОНЦЕ packed-области
   (`packPos + packSize == packedLen`), поэтому у архива > 2 ГиБ `packPos` почти наверняка > int.MaxValue
   — копирование guard'а оставило бы дефект для тех самых больших архивов, ради которых маршрут существует.
2. **Containment против `packedLength = nextHeaderPos - 32`** (эквивалент in-memory `PackedStreams.Length`),
   вычитанием, НЕ против `archive.Length` — иначе нарушается паритет результатов двух маршрутов.
3. **Порядок до аллокации:** `TryParseLayout` → containment → `packSize <= int.MaxValue` →
   `ResolveMaxUnpackBytes((long)packSize, options)` → форма folder'а → `new byte[(int)packSize]` →
   чтение по `32 + packPos` → `TryDecodePackedRegion`. Guard `NextHeaderSize > int.MaxValue` (`:43-44`)
   сохраняется.
4. **Предел — действующая политика RES-002**, не новая константа: эффективный потолок по умолчанию
   1 ГиБ (`CapBytes`, утверждено владельцем 2026-10-27), opt-in `MaxInMemoryFolderUnpackBytes`.
   Измеренный максимум легитимного `packSize` = **192 байта** (145 у `*_mhc*.7z`) — запас > 5.5 млн раз.
   `MaxCodecBufferBytes` отклонён как семантически чужой (буфер кодека, не входной packed-буфер).
5. **Рефакторинг декодера** (аддитивный, поведение in-memory `TryDecode` сохраняется байт-в-байт):
   `TryParseLayout`, `ValidateFolderShape`, `FinishDecode`, `TryDecodePackedRegion`. Синтетический
   `SevenZipPackInfo(0, packSizes)` — прецедент `DecodeNonLzma2FolderFromStream:304`.
6. 4-арная перегрузка `ReadHeader(Stream, SevenZipDecodeOptions, out SevenZipHeader, out long)`;
   CS0121 не грозит (измерено ревьюером). 3-арная делегирует с `Default`, метаданные не меняются.

## DoD (независимая приёмка)

1. `ReadHeader_EncodedHeader_RealFixture_MatchesInMemory` — предварительно проверить, что fixture
   действительно даёт `NextHeaderKind == EncodedHeader` (не доверять имени).
2. `ExtractToDirectoryFromStream_EncodedHeader_RealFixture_BytesEqualInMemory`.
3. `ReadHeader_EncodedHeader_HighPackPosBeyondIntMax_Ok` — синтетический seekable Stream,
   `packPos = int.MaxValue + 100`, Copy-coder; при копировании in-memory guard'а тест красный.
4. `ReadHeader_EncodedHeader_PackedRegionOverLimit_RefusedBeforeAllocation` — `packSize = 4 МиБ`,
   `MaxInMemoryFolderUnpackBytes = 1 << 20`; `NotSupported`, дельта GC < 1 МиБ, чтения в регион не было.
   **Не HeavyAlloc даже в RED** (4 МиБ).
5. `ReadHeader_OptionsOverload_NullOptions_Throws`, `ReadHeader_ExistingThreeArgCallForms_StillCompile`.
6. Существующие StreamReader / FolderDecoderStreamToStream / ListEntriesFromStream /
   ArchiveDecoderExtractFromStream тесты зелёные **без правок**.

Baseline: rebuild 0 ошибок / **67** предупреждений; Core 1974/5/1979 + новые; UI 239/0/0.
CRLF, посторонних письменностей 0, `CheckForOverflowUnderflow` не включать.

## Языковое правило (§0.8 C_MICROSTEP_PLAN.md)

Имена и комментарии НОВЫХ тестов — на английском; комментарии СУЩЕСТВУЮЩИХ тестов не переводить и не
править; production-комментарии и XML-доки — на русском; сообщение коммита — на русском; общение в чате
— на русском.

## Последующие шаги (по §6 ревью)

RH2 — проброс `options` в `ExtractToDirectoryFromStream:1500`. RH3 — аддитивная перегрузка
`ListEntriesFromStream(Stream, SevenZipDecodeOptions, out ...)`; `TryDetectStreamEncryption` остаётся на
`Default` с честной документацией ограничения. RH4 — XML-доки. RH5 — `docs/SDL.md`.
