# Дизайн-ревью: чтение EncodedHeader (сжатого заголовка) потоковым маршрутом 7z

Ты — независимый кросс-семейный ревьюер дизайна. Реализации ещё НЕТ. Репозиторий
`W:\Projects\Windows\LzmaSharp`, ветка `main`, HEAD `1b66d0d`. Релиз **1.4.0 опубликован**
(тег `core/1.4.0` → `6267692`), поэтому изменение публичной поверхности затрагивает опубликованный
контракт. Принцип владельца: **не ломать то, что работает**.

## 1. Дефект / пробел

`src/Lzma.Core/SevenZip/Reading/SevenZipArchiveStreamReader.cs` — публичный статический класс,
читающий СТРУКТУРУ архива из seekable `Stream` без загрузки packed-данных в память (это позволяет
открывать архивы больше 2 ГиБ).

Сигнатура (`:19-22`):
```csharp
public static SevenZipArchiveDecodeResult ReadHeader(
    Stream archive, out SevenZipHeader header, out long packedBaseOffset)
```

Отказ (`:73`):
```csharp
if (kind != SevenZipNextHeaderKind.Header)
  return SevenZipArchiveDecodeResult.NotSupported; // EncodedHeader (mhe) — потоково пока не читаем
```

**Отказ БЕЗУСЛОВНЫЙ, не по пределу.** У метода нет параметра `SevenZipDecodeOptions`. Следствие:
архив со сжатым заголовком нельзя ни проинспектировать, ни извлечь потоковым маршрутом —
**независимо от любых пределов и опций**. Это не дыра opt-in (как m6), а отсутствующая функциональность.

Важно: просто добавить `options` в сигнатуру НЕ закрывает пробел — отказ останется безусловным.
Нужна реализация чтения EncodedHeader.

### Вызывающие (проверено grep'ом)

| Место | Контекст | Есть ли options |
|---|---|---|
| `SevenZipArchiveDecoder.cs:1500` | `ExtractToDirectoryFromStream` | **ДА** — options валидирован на `:1494`, но до `ReadHeader` не доходит |
| `SevenZipArchiveDecoder.ExtractionPlan.cs:27` | `ListEntriesFromStream(Stream, out SevenZipListedEntry[])` | НЕТ параметра options |
| `SevenZipArchiveDecoder.ExtractionPlan.cs:60` | `TryDetectStreamEncryption(Stream, out bool)` | НЕТ параметра options |

Тесты, вызывающие `ReadHeader`: `SevenZipFolderDecoderStreamToStream.Tests.cs:37,:80`,
`SevenZipArchiveStreamReader.Tests.cs:40,:64,:73`. **Теста, фиксирующего отказ на EncodedHeader,
нет** (проверено grep'ом по `EncodedHeader|mhe` в `SevenZipArchiveStreamReader.Tests.cs` — пусто).

## 2. In-memory прецедент (уже реализован, переиспользовать)

`src/Lzma.Core/SevenZip/Decoding/SevenZipEncodedHeaderDecoder.cs` — internal, единственная
перегрузка (мёртвая 4-арная удалена коммитом `7d36f62`):
```csharp
public static SevenZipArchiveReadResult TryDecode(
    ReadOnlySpan<byte> nextHeaderBytes, ReadOnlySpan<byte> packedStreams,
    SevenZipDecodeOptions options, out byte[] decodedHeaderBytes, out SevenZipHeader decodedHeader)
```
Что делает (прочитано):
- требует `nextHeaderBytes[0] == SevenZipNid.EncodedHeader`;
- `SevenZipStreamsInfoReader.TryRead(nextHeaderBytes[1..], out streamsInfo, out _)`;
- требует `PackInfo` и `UnpackInfo` не null, `PackSizes.Length == 1` (иначе `NotSupported`);
- сверяет `packPos`/`packSize` с `packedStreams.Length` (`InvalidData`), затем
  `packPos > int.MaxValue || packSize > int.MaxValue || packPos + packSize > int.MaxValue` → `NotSupported`;
- требует ровно 1 folder и 1 набор `FolderUnpackSizes`;
- `SevenZipFolderDecoder.DecodeFolderToArray(streamsInfo, packedStreams, folderIndex: 0, options, out decodedHeaderBytes)`
  — то есть пределы RES-002/RES-003 и opt-in C10 применяются здесь;
- `SevenZipHeaderReader.TryRead(decodedHeaderBytes, …)`, требует полного потребления.

Вызывающий in-memory: `SevenZipArchiveReader.cs:147` передаёт `options:` явно.

**Ключевое отличие потокового маршрута:** у in-memory `packedStreams` — это уже лежащий в памяти
архив, дополнительной аллокации нет. Потоковый маршрут должен САМ прочитать packed-регион заголовка
из потока, то есть **выделить память по недоверенному размеру из заголовка**. Это новый вектор
аллокации, которого сейчас нет.

## 3. Вопросы, на которые ответь по фактам

1. **Форма публичной поверхности.** Предложение: 4-арная перегрузка
   `ReadHeader(Stream, SevenZipDecodeOptions, out SevenZipHeader, out long)`, существующая 3-арная
   делегирует с `Default`. Проверь: CS0121 не грозит (арность отличается)? Учти измеренный прецедент
   m6: 3-арная перегрузка с заменой `string?` на options дала бы CS0121 для позиционного `null`/`default`
   (`.agent/reports/M6_DESIGN_REVIEW_deepseek-flash.md`). Здесь иной случай — подтверди или опровергни
   scratch-probe ВНЕ репозитория. Нужны ли ALSO перегрузки `ListEntriesFromStream` и
   `TryDetectStreamEncryption` с options, или они остаются на Default? Обоснуй минимальность.
2. **Где и как ограничить чтение packed-региона заголовка ДО аллокации.** Это главный вопрос.
   `packSize` приходит из недоверенного заголовка. Какие проверки обязательны и в каком порядке?
   Рассмотри: (а) `packPos + packSize` против длины потока минус `packedBaseOffset`; (б) представимость
   `int`; (в) нужен ли ОТДЕЛЬНЫЙ предел на размер packed-региона заголовка, и если да — какое число
   обосновано (не произвольное): переиспользовать `MaxCodecBufferBytes` (1 ГиБ), или политику
   `GetMaxUnpackBytes`, или иной? Учти: заголовок — метаданные, легитимно мал; fixture проекта
   содержат сжатые заголовки (77 реальных `*_mhc*.7z`). Измерь фактические размеры packed-региона
   заголовка на нескольких fixture и назови наибольший легитимный.
   (г) Что делать с `NextHeaderSize > int.MaxValue` — отказ уже есть на `:44`, сохраняется?
3. **Переиспользование `SevenZipEncodedHeaderDecoder.TryDecode`.** Он принимает `packedStreams` как
   span и сам сверяет `packPos`/`packSize` с его длиной. Для потокового маршрута: прочитать регион в
   массив и передать как span — корректно? Не будет ли двойной проверки/двойного ограничения?
   Нужна ли правка самого декодера (это второй production-файл)? Оцени, можно ли обойтись без неё.
4. **Честность формулировок.** Класс документируется как «НЕ загружая packed-данные в память».
   Чтение packed-региона заголовка это утверждение нарушает частично. Предложи точную формулировку
   XML-дока и SDL: что именно материализуется (packed-регион заголовка + распакованный заголовок),
   что по-прежнему не материализуется (packed-данные файлов). Без «полностью», «гарантированно».
5. **Изменение поведения и версия.** Архивы со сжатым заголовком, прежде получавшие `NotSupported`,
   теперь будут читаться. Это minor по правилу владельца (minor при изменении поведения по умолчанию)?
   Есть ли риск для легитимных потребителей, которые ПОЛАГАЛИСЬ на отказ? Оцени.
6. **Разбиение на микро-шаги.** Правило проекта: ≤2 production-файла на шаг, одна причина.
   Задействованы потенциально: `SevenZipArchiveStreamReader.cs`, `SevenZipArchiveDecoder.cs`,
   `SevenZipArchiveDecoder.ExtractionPlan.cs`, возможно `SevenZipEncodedHeaderDecoder.cs`.
   Предложи разбиение с независимой приёмкой каждого шага и порядком. Первый шаг должен быть
   проверяемым сам по себе.
7. **Тесты.** Какие регрессии обязательны? Учти: fixture `*_mhc*.7z` есть (77), writer проекта
   EncodedHeader НЕ пишет (проверено в m6: `SevenZipNid.EncodedHeader` отсутствует в Writing/**),
   поэтому для управляемых случаев нужна ручная сборка (прецедент:
   `SevenZipArchiveReaderEncodedHeader.Tests.cs:293` `Build7zArchive_SingleFile_EncodedHeader_Lzma2Lzma`,
   `:457` `BuildOuterNextHeader_EncodedHeader_Lzma2`). Предложи минимальный набор:
   (а) потоковый маршрут читает реальный mhe-fixture и даёт те же записи, что in-memory;
   (б) `ExtractToDirectoryFromStream` извлекает mhe-архив байт-в-байт;
   (в) отказ по пределу наступает ДО аллокации (наблюдение через
   `GC.GetAllocatedBytesForCurrentThread`, прецедент SEC-017 теста);
   (г) opt-in поднимает предел на этом маршруте;
   (д) default-путь для обычных Header-архивов не изменился.
   Оцени, не упрётся ли (в)/(г) в HeavyAlloc (~1 ГиБ) и как обойтись (прецедент m6: packed-поток
   только из маркера конца LZMA2, словарь не аллоцируется).
8. **Смежные риски.** Multi-volume (`VolumeSpanningReadStream`), non-seekable поток (отказ `:29`),
   AES-заголовок (`SevenZipStreamingExtractAes.Tests.cs`), `TryDetectStreamEncryption` — не сломает
   ли изменение эти маршруты? Проверь по коду, назови файлы/строки. Что обязательно прогнать.
9. **Вердикт**: SOUND / SOUND_WITH_CHANGES / UNSOUND, с перечнем обязательных правок и точной
   формой первого микро-шага (allowlist, целевое поведение, DoD, команды проверки).

## 4. Ограничения

- НЕ меняй файлы репозитория. Scratch-копии и probe — ВНЕ репозитория. НЕ создавай `git worktree`.
- НЕ коммить, НЕ пушь, НЕ ставь пакеты/тулзы/расширения, НЕ удаляй.
- Собирать и прогонять тесты в репозитории можно (исходники не меняются).
- Единственный разрешённый файл в репозитории: `.agent/reports/READHEADER_DESIGN_REVIEW_deepseek-flash.md`.
- Отчёт на русском; код, идентификаторы, пути, точные сообщения компилятора/тестов — в оригинале.
- Не выдумывай измерения: непрогнанное помечай «прочитано, не измерено».
- Baseline: rebuild 0 ошибок / **67** предупреждений (полная пересборка решения; project-only даёт
  другое число — не путай). Core **1974 passed / 5 skipped / 1979**; UI **239/0/0**.
  `CheckForOverflowUnderflow` включать НЕЛЬЗЯ. CRLF. Посторонние письменности (CJK/кана/хангыль)
  запрещены. HeavyAlloc-тесты исключены из CI фильтром `Category!=HeavyAlloc`.
- Правила проекта: `AGENTS.md` §5 (микро-шаг), §6 (allowlist), §7 (запреты), §9 (формулировки).
- Языковое правило (§0.8 `C_MICROSTEP_PLAN.md`): отчёт-файл на английском у исполнителя, но ТВОЙ
  отчёт ревьюера — на русском (как все предыдущие ревью); имена/комментарии НОВЫХ тестов на
  английском; production-комментарии на русском; существующие тесты не переводить.

## 5. Полезные точки входа

- `.agent/reports/M6_DESIGN_REVIEW_deepseek-flash.md` — прецедент CS0121, форма перегрузки,
  reflection-guard, ловушка HeavyAlloc-fixture (§6.2 описывает именно этот пробел ReadHeader).
- `.agent/reports/OPUS55_AUDIT_RECOVERED.md` — восстановленные находки аудита (все закрыты).
- `.agent/plans/security-remediation-2026-09-30/tasks/C_MICROSTEP_PLAN.md` §0 — принцип работы, §0.8 язык.
- `.agent/plans/security-remediation-2026-09-30/02_ROADMAP.md` — журнал.
- `docs/SDL.md` — признанные ограничения; раздел про потоковый путь и материализацию.
