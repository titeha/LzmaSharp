# AUDIT-15 A4 — декодер LZMA2 и переиспользование словаря между folder'ами

**Дата:** 2026-12-31
**Репозиторий:** `W:\Projects\Windows\LzmaSharp`, ветка `main`
**HEAD на момент аудита:** `1b208a6` (поверх `c78f821`; отличие только в добавленных файлах
пакетов аудита в `.agent/reports/`, код `src/` и `tests/` идентичен `c78f821`)
**Диапазон:** `cbdd4f3` (core/1.3.0) .. `c78f821`, часть A4
**Режим:** только чтение кода + прогоны `dotnet build` / `dotnet test`. Правки кода, тестов,
конфигов не вносились; коммиты не создавались.

Аудируемые файлы:
- `src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs`
- `src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs`
- `src/Lzma.Core/Lzma1/Alone/LzmaAloneIncrementalDecoder.cs`

Смежные (читались для понимания, не аудируются здесь): `Lzma1/Decoder/LzmaDecoder.cs`,
`Lzma1/LzmaDictionary.cs`, `Lzma1/Decoder/LzmaRangeDecoder.cs`,
`Lzma2/Decoder/Lzma2ChunkHeader.cs`, `Lzma2/Lzma2Properties.cs`,
`SevenZip/Decoding/SevenZipFolderDecoder.cs`,
`SevenZip/Decoding/SevenZipArchiveDecoder.cs` (точка создания holder'а).

---

## VERDICT: APPROVE_WITH_FINDINGS

BLOCKING: нет.
MAJOR: нет.
MINOR: 2.
INFO: 4.

---

## BLOCKING

Нет.

## MAJOR

Нет.

## MINOR

### MINOR-1. Публичный XML-док нового конструктора `LzmaAloneIncrementalDecoder(long?)` завышает
достижимый диапазон словаря и не предупреждает об `OutOfMemoryException`

Файл: `src/Lzma.Core/Lzma1/Alone/LzmaAloneIncrementalDecoder.cs:66-86` (remarks конструктора),
`LzmaAloneIncrementalDecoder.cs:80-86` (валидация `int.MaxValue`),
`tests/Lzma.Core.Tests/Lzma1/Alone/LzmaAloneIncrementalDecoder.Tests.cs:230-275`
(`C10_Alone_RaisedLimitCrossesTheGate`).

Факт:
- `maxDictionaryBytes` валидируется как `> 0` и `<= int.MaxValue`
  (`LzmaAloneIncrementalDecoder.cs:82-84`), то есть `int.MaxValue` (`2 ГиБ - 1`) принимается.
- `LzmaAloneHeader.TryRead` отклоняет только `dict == 0 || dict > int.MaxValue`
  (`LzmaAloneHeader.cs:94-95`). Значение `0x7FFFFFFF` (`int.MaxValue`) проходит guard.
- `LzmaDictionary` eagerly выделяет `new byte[dictionarySize]`
  (`LzmaDictionary.cs:61`), что для `int.MaxValue` превышает предел длины массива .NET и
  приводит к `OutOfMemoryException` наружу из публичного `LzmaAloneIncrementalDecoder.Decode`.
  Это зафиксировано собственным тестом `C10_Alone_RaisedLimitCrossesTheGate`:
  `Assert.Throws<OutOfMemoryException>(() => raised.Decode(...))`.
- При этом XML-remark утверждает: «Восстанавливаются словари в диапазоне (1 ГиБ, 2 ГиБ):
  словарь 2 ГиБ и больше отклоняется независимо от этой опции guard'ом представимости в
  заголовке, потому что массивы индексируются int». Для значений в интервале
  `(maxArrayLength, int.MaxValue]` (например, `int.MaxValue`) это неверно: guard их не
  отклоняет, а падение происходит исключением при аллокации. Риск для клиента, который
  передал явный лимит `int.MaxValue`, не описан.

Почему MINOR, а не BLOCKING/MAJOR: путь opt-in, значение передаёт сам вызывающий, дефолтная
политика (1 ГиБ) отсекает словарь до аллокации, тесты фиксируют фактическое поведение. Но
формулировку публичного XML-дока желательно исправить до релиза (либо ограничить верхнюю
границу `maxDictionaryBytes` фактически максимальной длиной массива, либо явно описать, что
значения выше представимой длины массива дадут исключение аллокации). В синтезе A6 находку
можно осознанно принять как MINOR.

### MINOR-2. Пик памяти при смене размера словаря: holder держит старый декодер во время
выделения нового

Файлы: `src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs:276-310` (ветка `DecodeStreamToStream` с
holder, `:299-308`), `Lzma2Decoder.cs:12-20` (`Lzma2DecoderHolder`).

Факт: при несовпадении `DictionarySize` новый `Lzma2IncrementalDecoder` (вместе с
`new byte[dictionarySize]`, до 1 ГиБ по политике) создаётся в `:304` до того, как
`holder.SetDecoder(decoder)` в `:305` отпустит старый экземпляр. В момент аллокации старый
декодер ещё достижим через `holder`, поэтому пик памяти достигает суммы двух словарей
(до ~2×1 ГиБ при разных размерах). Раньше декодер предыдущего folder'а не удерживался
явной ссылкой между вызовами (хотя момент сборки GC не гарантирован и раньше).

Почему MINOR: корректность не страдает, число аллокаций ограничено (на каждую смену размера
— один новый декодер, кеша размеров нет), но это новое поведение по памяти для архивов с
чередующимися крупными словарями. Достаточно осознанного принятия или простого освобождения
ссылки перед созданием нового декодера.

## INFO

### INFO-1. Внутренние перегрузки с `Lzma2DecoderHolder` и позиционный `null`

`Lzma2Decoder.cs:270-282` и `SevenZipFolderDecoder.cs:200-225` содержат задокументированную
ловушку: позиционный литерал `null` на месте 6-го/8-го аргумента неоднозначен между
`IProgress<LzmaProgress>?` и `Lzma2DecoderHolder?`. Обе перегрузки `internal`, публичный API
не затронут, сборка репозитория зелёная (все внутренние вызовы используют cast или именованный
аргумент). Для внешних потребителей неоднозначности нет.

### INFO-2. Публичные LZMA2/LZMA декодеры не применяют политику 1 ГиБ к явно переданному размеру словаря

`Lzma2Decoder`/`Lzma2IncrementalDecoder` ограничивают размер словаря только представимостью в
`int` (`Lzma2Properties.TryGetDictionarySizeInt32`, `Lzma2Properties.cs:59-68`). Например,
байт свойств 37 даёт словарь 1.5 ГиБ (< `int.MaxValue`) и будет выделен по явному запросу
вызывающего. Это осознанная позиция (комментарий в `LzmaAloneIncrementalDecoder.cs:175-182`:
«Размер, который явно передаёт вызывающий ... этим пределом НЕ ограничивается»); 7z-маршруты
применяют RES-003 до входа в кодек (`SevenZipFolderDecoder.cs:88-96`, `:243-247`, `:1066-1071`,
`:1742-1746`). Проверено, что в потоковом маршруте с holder RES-003 выполняется ДО решения о
переиспользовании (`SevenZipFolderDecoder.cs:241-256`), отказ не меняет holder (тесты
`SevenZipFolderDecoderHolderPolicyTests`).

### INFO-3. Тестовое покрытие: copy 0x02 первым чанком — smoke/parity, не регресс на протечку

Подтверждаю известное ограничение: `Holder_SecondFolderFirstChunkCopyNoDictReset_ParityWithFreshDecoder`
(`Lzma2DictionaryReuseTests.cs:607-640`) не является load-bearing регрессом на протечку, т.к.
матч `distance=1` после copy-префикса `'B','B','B'` читает байт этого же folder'а. Протечка
закрыта общим `_lzma?.Reset(clearDictionary: false)` в `ResetForNewFolder`
(`Lzma2IncrementalDecoder.cs:160`), и это покрыто load-bearing тестом
`Holder_SecondFolderFirstChunkNoDictReset_DoesNotLeakPreviousFolder`
(`Lzma2DictionaryReuseTests.cs:577-605`): без сброса поток `0xC0` с match distance=1 давал бы
`Finished` с чужими байтами, с исправлением — `InvalidData`, `Empty`. Дополнительно до релиза
не обязательно, но полезно: (а) тест copy `0x02` + matч `distance > длины copy-префикса`;
(б) тест `0xC0` со сменой props между folder'ами при переиспользовании; (в) тест
исключения/отмены в середине folder'а с последующим переиспользованием holder'а.

### INFO-4. Осознанный остаток `Array.Clear` (memset) — решение владельца приемлемо и не маскирует неполноту сброса

`Lzma2IncrementalDecoder.cs:290-298` (`Reset(clearDictionary: true)` на reset-dict чанках).
Логический сброс не зависит от обнуления буфера: `LzmaDictionary.Reset(false)`
(`LzmaDictionary.cs:73-80`) обнуляет `_pos` и `_totalWritten`, а все чтения из словаря
проверяют `_totalWritten < distance` (`LzmaDictionary.cs:161`, `:234`), поэтому старые байты
недостижимы и без `Array.Clear`. Стоимость memset на reset-dict чанк равна прежней стоимости
выделения нового обнулённого `byte[dictionarySize]` на каждый такой чанк (асимптотика не
ухудшилась), но аллокации и Gen2-давление устранены. Оставить обнуление как defense-in-depth
приемлемо; маскировки дефекта сброса нет, т.к. корректность обеспечивается логическим сбросом
и проверками дистанции, а регресс-тест на `0xC0` доказывает это отдельно.

---

## Ответы на §3.1–3.7

### §3.1 Полнота закрытия протечки для всех вариантов первого чанка folder'а после `ResetForNewFolder`

После `ResetForNewFolder` (`Lzma2IncrementalDecoder.cs:146-177`):
`_headerFilled=0`, `_headerExpected=-1`, `_copyRemaining=0`, `_lzma?.Reset(clearDictionary: false)`
(`:160`), `_lzmaPackRemaining=0`, `_lzmaUnpackRemaining=0`, `_lastLzmaProps=default`,
`_hasLastLzmaProps=false`, `_state=ReadingHeader`, `_isTerminal=false`, `_terminalResult=default`,
`_totalRead=0`, `_totalWritten=0`, `_lastProgress=default`, `_progress=progress`. Сохраняются
намеренно `_lzma` и `_dictionarySize`.

Что делает `_lzma.Reset(clearDictionary: false)` (`LzmaDecoder.cs:181-235`):
`_rangeInitialized=false`; `_range.Reset()`; `_dictionary.Reset(clearBuffer:false)`
(`_pos=0`, `_totalWritten=0`); сброс всех вероятностных моделей (`_isMatch`, `_isRep*`,
len/repLen/distance/literal); `_state.Reset()`; `_previousByte=0`; `_rep0.._rep3=1`;
`_step=RangeInit`; литерал-scratch (offset/symbol/matchMode/matchByte); match-scratch
(`_matchPosState`, `_decodedMatchLen`, `_pendingMatchLength`, `_pendingMatchDistance`);
`_isTerminal=false`; `_terminalResult=Ok`; `_totalInputBytes=0`. `_properties`, `_numPosStates`,
`_posStateMask`, таблицы `_isMatch/_isRep0Long` и `_literal` не сбрасываются, но они согласованы
с `_properties` и пересоздаются/обнуляются через `SetProperties`/`Reset` при первом же чанке
с props (см. ниже).

Перебор вариантов первого чанка (разбор в `Decode`, `Lzma2IncrementalDecoder.cs:228-309`):

| Первый чанк | Поведение | Доступ к прошлому folder'у |
|---|---|---|
| `0x00` (End) | `:228-234` → `Finished` | Нет: output пуст, `_totalWritten=0` |
| copy `0x01` | `:236-248`: `_lzma` не null; `header.ResetDictionary=true` → `_lzma.ResetDictionaryForCopyChunk()` (`LzmaDecoder.cs:799-803`): `_dictionary.Reset(clearBuffer:false)`, `_previousByte=0` | Нет: `_pos=0`, `_totalWritten=0`, `_previousByte=0` |
| copy `0x02` | `:236-248`: `ResetDictionary=false`, но словарь уже логически пуст после `ResetForNewFolder` (`:160`); `AppendUncompressed` пишет с `_pos=0` | Нет: `ResetForNewFolder` обнулил указатели/счётчики; проверки `_totalWritten < distance` (`LzmaDictionary.cs:161,234`) не дают прочитать старые байты |
| LZMA `0x80..0x9F` (без props, без reset state) | `:264-272`: `_hasLastLzmaProps=false` (сброшен в `:166`) → `InvalidData` | Нет: fail-closed до создания/использования состояния |
| LZMA `0xA0..0xBF` (без props, reset state) | `:264-272`: `_hasLastLzmaProps=false` → `InvalidData` | Нет: fail-closed |
| LZMA `0xC0..0xDF` (props + reset state, без reset dict) | `:250-309`: props парсятся, `_lastLzmaProps`/`_hasLastLzmaProps` выставляются; `_lzma` не null и `ResetDictionary=false` → `_lzma.SetProperties(props)` (`:306`); `BeginNewChunk(resetState:true, resetDictionary:false)` (`:309`) → `RangeInit` в `Decode` (`LzmaDecoder.cs:297-313`) сбрасывает модели/state и берёт `_previousByte = TryGetByteBack(1)` — при `_totalWritten=0` это 0 | Нет: словарь пуст логически; смена props применяется; при совпадении props `SetProperties` — no-op, но состояние уже сброшено `ResetForNewFolder` |
| LZMA `0xE0..0xFF` (props + reset state + reset dict) | `:280-300`: `_lzma` не null и `ResetDictionary=true` → `SetProperties(props)` (`:297`) + `Reset(clearDictionary:true)` (`:298`); затем `BeginNewChunk(resetState:true, resetDictionary:true)` (`:309`); `RangeInit` | Нет: буфер очищен (`Array.Clear`), счётчики 0, все модели сброшены |

Pure-copy folder: `_lzma` создаётся при первом copy-чанке (`:242`) или переиспользуется после
`Reset(false)`; после `End` состояние не содержит доступных старых байт; следующий folder
снова проходит `ResetForNewFolder`.

Смена/совпадение props: без props (`0x80`/`0xA0`) первый чанк отклоняется из-за
`_hasLastLzmaProps=false`; с props (`0xC0`/`0xE0`) всегда вызывается `SetProperties(props)`
(`:297`/`:306`), а `SetProperties` (`LzmaDecoder.cs:721-748`) пересобирает pos-state таблицы при
смене `Pb` и literal decoder при смене `Lc/Lp` и выставляет `_step=RangeInit`. Протечки
состояния/словаря не найдено.

**Вывод:** путь, на котором байты или `_totalWritten` предыдущего folder'а остаются достижимы,
не найден; исправление BLOCKING-1 полное.

### §3.2 Полнота `ResetForNewFolder` относительно `Reset()`

Построчное сравнение `Reset()` (`Lzma2IncrementalDecoder.cs:95-118`) и `ResetForNewFolder`
(`:146-177`): сбрасываются одни и те же поля — `_headerFilled`, `_headerExpected`,
`_copyRemaining`, `_lzmaPackRemaining`, `_lzmaUnpackRemaining`, `_lastLzmaProps`,
`_hasLastLzmaProps`, `_state`, `_isTerminal`, `_terminalResult`, `_totalRead`, `_totalWritten`,
`_lastProgress`. Отличия: `Reset()` обнуляет `_lzma` (освобождает словарь), `ResetForNewFolder`
вызывает `_lzma?.Reset(clearDictionary: false)` и переназначает `_progress`.
`_headerBuffer` (6 байт) не очищается в обоих методах, но при `_headerFilled=0` используется
только после перезаписи; `_dictionarySize` readonly.

`LzmaDecoder.Reset(clearDictionary: false)` покрывает: `_previousByte` (`=0`),
pending-match (`_pendingMatchLength/_pendingMatchDistance/_decodedMatchLen`), terminal latch
(`_isTerminal=false`, `_terminalResult=Ok`), `_step=RangeInit`, все вероятностные модели,
reps (`_rep0.._rep3=1`), literal scratch (`_literalSubCoderOffset/_literalSymbol/_literalMatchMode/
_literalMatchByte`), `_rangeInitialized=false`, `_totalInputBytes=0` (`LzmaDecoder.cs:181-235`).
`LzmaLiteralDecoder/LzmaLenDecoder/LzmaDistanceDecoder/LzmaState` сбрасывают всё своё состояние
в `Reset()`. `LzmaRangeDecoder.Reset()` обнуляет `_range`, `_code`, `_initBytesRemaining`
(`LzmaRangeDecoder.cs:73-78`).

Что не сбрасывается и почему безопасно:
- `_properties`, `_numPosStates`, `_posStateMask`, `_isMatch`, `_isRep0Long`, `_literal` —
  согласованы с последними props; в новом folder'е до любого LZMA-декодирования обязательно
  возникает чанк с props (`0xC0..0xFF`), который вызывает `SetProperties` и/или `Reset`, а
  чанки без props (`0x80`/`0xA0`) отклоняются из-за `_hasLastLzmaProps=false`.
- `_dictionary` buffer — не обнуляется намеренно; недостижим из-за `_pos=0`, `_totalWritten=0`
  и проверок `_totalWritten < distance` (`LzmaDictionary.cs:161,234`).
- `_progress` в `Reset()` не сбрасывается (конструктор), в `ResetForNewFolder` обновляется
  переданным `progress`.

**Вывод:** `ResetForNewFolder` полон относительно `Reset()`; остаток не сбрасываемого безопасен.

### §3.3 Условия переиспользования

- Переиспользование только при совпадении `DictionarySize`:
  `Lzma2Decoder.cs:297-301` — `holder is { Decoder: { } reused } && reused.DictionarySize == dictionarySize`
  (`DictionarySize` — `_dictionarySize`, `Lzma2IncrementalDecoder.cs:123`; `_lzma` всегда
  создаётся с `_dictionarySize`: `:242`, `:284`).
- RES-003 до переиспользования: потоковый маршрут проверяет
  `properties.DictionarySize > ResolveMaxCodecBufferBytes(options)` в
  `SevenZipFolderDecoder.cs:241-247` ДО вызова `DecodeStreamToStream` (`:253`). Тесты
  `SevenZipFolderDecoderHolderPolicyTests` подтверждают отказ до изменения holder'а.
- Держатель локален для одного вызова: создаётся в
  `SevenZipArchiveDecoder.cs:1563` внутри `ExtractToDirectoryFromStream`, захватывается в
  замыкание только этого вызова; декодирование folder'ов в `ExtractHeaderToDirectory` —
  последовательный цикл (`SevenZipArchiveDecoder.cs:1311`), без `Parallel`/`Task.Run`.
  Между вызовами/потоками не разделяется. (Сам `Lzma2DecoderHolder` не потокобезопасен, но
  это не требуется текущими вызовами.)
- Чередование A,B,A,B: при каждой смене размера создаётся новый декодер, старый заменяется в
  holder'е (`Lzma2Decoder.cs:299-308`); кеша размеров нет, число аллокаций ограничено числом
  смен размера (тест `Holder_RemembersNewDecoder_ForFollowingSameSizeFolder`,
  `Lzma2DictionaryReuseTests.cs:345-389`). Транзиентный пик памяти — см. MINOR-2.
- Исключение/отмена в середине архива: `DecodeStreamToStreamCore` возвращает буферы в `finally`
  (`Lzma2Decoder.cs:421-426`); декодер может остаться в грязном/терминальном состоянии, но
  следующий вызов с holder'ом сначала выполняет `ResetForNewFolder` (`Lzma2Decoder.cs:300`),
  который сбрасывает все поля и `_lzma`, так что грязное состояние не переносится в следующий
  folder. Если извлечение прервано, holder локален и собирается GC. Исключений в
  `ResetForNewFolder` нет.

### §3.4 Прогресс и отмена

- `_progress` обновляется в `ResetForNewFolder(progress)` (`Lzma2IncrementalDecoder.cs:176`) на
  `folderProgress` своего folder'а; счётчики `_totalRead/_totalWritten/_lastProgress`
  сбрасываются (`:171-174`). Это эквивалентно прежнему свежему декодеру с progress данного
  folder'а; тест `Holder_ProgressPerFolder_ReportsToOwnProgress`
  (`Lzma2DictionaryReuseTests.cs:458-506`) подтверждает, что первый рекордер не получает
  отчётов второго folder'а и наоборот.
- Семантика `LzmaProgress` (кумулятивно внутри folder'а) сохранена: `ReturnWithProgress` считает
  от `_totalRead/_totalWritten` (`Lzma2IncrementalDecoder.cs:433-442`). Внешняя агрегация
  `processedBefore + lp.BytesWritten` (`SevenZipArchiveDecoder.cs:1305-1306`) не изменилась.
- Отмена: `token.ThrowIfCancellationRequested()` в `DecodeStreamToStreamCore` на каждой итерации
  (`Lzma2Decoder.cs:333`) — код перенесён без изменений; поведение (OperationCanceledException,
  освобождение pooled-буферов в finally) совпадает с публичной перегрузкой. Изменений
  поведения отмены не обнаружено.

### §3.5 Двойной сброс и цена

Для первого чанка `0xE0..0xFF` при переиспользовании: `ResetForNewFolder` → `Reset(false)`
(`:160`), затем ветка `:297-298`: `SetProperties(props)` → `Reset(clearDictionary:true)`, затем
`BeginNewChunk(resetState:true, resetDictionary:true)` (`:309`) → в `LzmaDecoder.BeginNewChunk`
(`LzmaDecoder.cs:752-780`) `_dictionary.Reset(clearBuffer:false)`, `_range.Reset()`,
`_rangeInitialized=false`, сброс latch/pending/scratch, `_step=RangeInit` при `resetState`;
далее `RangeInit` в `Decode` (`LzmaDecoder.cs:297-313`) ещё раз сбрасывает модели/state.
Идемпотентно: все операции — присваивание начальных значений/обнуление массивов; потери
состояния нет (порядок `SetProperties` → `Reset` корректен, `Reset` не трогает `_properties`,
поэтому новые props сохраняются). Двойной/тройной сброс малых таблиц (несколько КБ) —
пренебрежимо на фоне декодирования и единственного `Array.Clear` словаря в `Reset(true)`.
Повторного `Array.Clear` нет: `BeginNewChunk` вызывает `_dictionary.Reset(clearBuffer:false)`.

Осознанный остаток memset (`~512 МиБ` на фикстуру: 128 folder'ов × 4 МиБ словарь) —
см. INFO-4: решение владельца оставить обнуление приемлемо, неполноту сброса не маскирует,
асимптотическая стоимость та же, что у прежнего выделения нового обнулённого массива.

### §3.6 Новые дефекты диапазона (помимо переиспользования)

Что внесено по diff `cbdd4f3..c78f821`:
- `Lzma2Decoder.cs`: `Lzma2DecoderHolder` (`:12-20`), `DecodeToArrayBounded` (`:102-130`),
  внутренняя перегрузка `DecodeStreamToStream` с holder (`:276-310`), выделение
  `DecodeStreamToStreamCore` (`:312-426`) без изменения логики тела, ограничение вывода в
  `DecodeToArray` (`:446-509`).
- `Lzma2IncrementalDecoder.cs`: `DictionarySize` (`:123`), `ResetForNewFolder` (`:146-177`),
  ветка переиспользования в `Decode` (`:280-300`), `_progress` перестал быть `readonly`.
- `LzmaAloneIncrementalDecoder.cs`: `_maxDictionaryBytes` (`:32`), явный публичный
  parameterless ctor (`:61`) и ctor `(long?)` (`:80-86`), SEC-016 предел словаря из данных
  (`:172-186`).

Проверено:
- **SEC-012a (in-memory предел).** `DecodeToArray` с `maxOutputBytes`:
  `remaining = maxOutputBytes - writer.WrittenCount`; `chunk = min(64КБ, max(remaining,0))`;
  `writer.GetSpan(chunk).Slice(0, chunk)` — span обрезан, переполнить лимит записью нельзя
  (`Lzma2Decoder.cs:462-478`). При исчерпании лимита и флаге `decoderAskedForMoreOutput` возврат
  `NeedMoreOutput` с `output = []` и без материализации (`:465-472`). Латч ставится только на
  `NeedMoreOutput` (`:491`). Проверил граничные случаи: предел 0 на End-marker → `Finished`,
  пустой выход; предел == фактическому выходу → `Finished` и полный выход; фактический выход
  больше предела → `NeedMoreOutput` и пустой выход (`output = []`). Ложных срабатываний на
  валидном потоке с точным размером нет: `NeedMoreOutput` от декодера возникает только при
  реальной необходимости писать ещё вывод (`CopyingPayload`: `_copyRemaining==0` обрабатывается
  до проверки `output.IsEmpty`, `:360-367`; `DecodingLzmaPayload`: `_lzmaUnpackRemaining==0`
  обрабатывается до проверки `output.IsEmpty`, `:378-397`). Бесконечного цикла при `chunk==0`
  нет: либо возврат по латчу, либо `NeedMoreInput`/`Finished`. Классификация `NeedMoreOutput →
  InvalidData` в вызывающих (`SevenZipFolderDecoder.cs:1088-1089`, `:1760-1761`) сохраняет
  fail-closed. Тесты §5.3 (`SevenZipFolderDecoder.Tests.cs:2223-2277`) и
  `SEC012A_DeclaredZero_...` проходят.
- **SEC-016 / пределы словаря LZMA-Alone.** Проверка `header.DictionarySize > (_maxDictionaryBytes
  ?? MaxCodecBufferBytes)` (`:183-189`) выполняется до `new LzmaDecoder` (`:206`), дефолтная
  политика 1 ГиБ (`SevenZipMemoryPolicy.cs:30`), отказ `NotSupported` без аллокации словаря
  (тесты `SEC016_*` с замером `GC.GetAllocatedBytesForCurrentThread()`). `Reset()` не сбрасывает
  `_maxDictionaryBytes` (тест `C10_Alone_ResetPreservesLimit`). Валидация конструктора
  (`:82-84`) отклоняет `<=0` и `> int.MaxValue`; `null` допустим.
- **Публичный API/совместимость.** `Lzma2Decoder.DecodeToStream/DecodeToArray/DecodeStreamToStream`
  публичные сигнатуры не изменены; новые члены — internal. `Lzma2IncrementalDecoder` — новые
  члены internal. `LzmaAloneIncrementalDecoder`: явный parameterless ctor сохраняет прежний
  публичный `.ctor()`, новый `(long?)` — аддитивный. Публичная перегрузка `DecodeStreamToStream`
  делегирует в Core с null-holder и ведёт себя как раньше (`Lzma2Decoder.cs:258-262`).
- **Классификация отказов.** Публичный путь `DecodeStreamToStream` при невалидном/непредставимом
  словаре возвращает `NotSupported` до создания декодера (`:255-256`); в holder-перегрузке —
  также без изменения holder'а (`:288-289`). В `LzmaAlone` порядок проверок сохранён
  (invalid header → InvalidData; unknown size → NotSupported; dict==0 → InvalidData;
  dict>int.MaxValue → NotSupported; SEC-016 превышение → NotSupported; кодек → NotSupported).
- **Новые точки отказа на враждебных потоках:** новых путей чтения/аллокации по недоверенным
  длинам в аудируемых файлах, кроме уже разобранных SEC-012a/SEC-016, не найдено. Замечание:
  в `LzmaAloneIncrementalDecoder.cs:168` проверка `header.DictionarySize > int.MaxValue`
  недостижима (`DictionarySize` — `int`, а `LzmaAloneHeader.TryRead` уже отклоняет `> int.MaxValue`
  как `InvalidData`); это прежний код, не дефект диапазона.
- **Неоднозначность перегрузок:** см. INFO-1 (только internal).

### §3.7 Достаточность тестов

Проверено фактическое число тестов в затронутых файлах (grep `[Fact]/[Theory]`):
`Lzma2DictionaryReuseTests.cs` — 14 (совпадает с «12 тестов области + 2 smoke/parity»,
включая load-bearing регресс на BLOCKING-1), `SevenZipFolderDecoderHolderPolicyTests.cs` — 2
(порядок RES-003 с holder), `LzmaAloneIncrementalDecoder.Tests.cs` — 14 (включая SEC-016 и
C10), плюс SEC-012A/012B тесты в `SevenZipFolderDecoder.Tests.cs`.

Покрыты: переиспользование при совпадении размера, новый декодер при несовпадении, запоминание
нового размера, отсутствие holder'а, матчи между folder'ами, прогресс по folder'ам,
отсутствие протечки на `0xC0` (load-bearing), parity на copy `0x02`, порядок RES-003,
SEC-012a (3 граничных случая + декларированный 0), SEC-016 (отказ без аллокации, граница
1 ГиБ+1, малый словарь), C10 (понижение/поднятие предела, валидация, `Reset`, наличие
parameterless ctor).

Непокрытые сценарии (не блокируют релиз, см. INFO-3): copy `0x02` + match с дистанцией больше
copy-префикса; `0xC0` со сменой props между folder'ами при переиспользовании; исключение или
отмена в середине folder'а с последующим переиспользованием того же holder'а; явный тест
чередования A,B,A,B (частично покрыт A,B,B,A). Риск этих проб низкий: общий путь сброса покрыт
load-bearing тестом, а `ResetForNewFolder` сбрасывает все поля.

---

## Что проверено чтением

- Полные тексты трёх аудируемых файлов; diff `cbdd4f3..c78f821` по ним и по тестам.
- `LzmaDecoder` (Reset, BeginNewChunk, SetProperties, AppendUncompressed,
  ResetDictionaryForCopyChunk, ветка RangeInit), `LzmaDictionary`,
  `LzmaRangeDecoder.Reset`, `LzmaLiteralDecoder/LzmaLenDecoder/LzmaDistanceDecoder/LzmaState.Reset`,
  `Lzma2ChunkHeader.TryRead`, `Lzma2Properties`.
- Точки вызова и жизненный цикл holder'а: `SevenZipFolderDecoder.cs:88-96, 197-260, 1050-1100,
  1730-1775`, `SevenZipArchiveDecoder.cs:1300-1320, 1528-1572` (создание holder'а, цикл folder'ов).
- Тесты области: `Lzma2DictionaryReuseTests.cs` (полностью), `SevenZipFolderDecoderHolderPolicyTests.cs`
  (полностью), `LzmaAloneIncrementalDecoder.Tests.cs` (SEC-016/C10 секции),
  `SevenZipFolderDecoder.Tests.cs` (SEC-012A/012B секции).

## Что проверено прогонами (команды и вывод)

1. Состояние репозитория:
```text
git status --short
?? .agent/reports/AUDIT15_A1_MEMORY.md
?? .agent/reports/AUDIT15_A2_STREAMHEADER.md
?? .agent/reports/AUDIT15_A3_OUTPUTLIMITS.md
?? .agent/reports/AUDIT15_A4_LZMA2.md
git branch --show-current
main
git log --oneline -3
1b208a6 Док: пакеты аудита A1-A5 вынесены в отдельные файлы для раздачи; CI на c78f821 проверен - все три ОС success
c78f821 Док: план полного аудита перед core/1.5.0 (5 частей + синтез) и черновик релизных нот
3f9b8e8 Док: P6 закрыт - итог задачи 7z-extract-alloc-churn, раздел end-to-end в BASELINE, статус в MANUAL_TASKS
```
Правок кода/тестов нет (изменены только отчёты других аудиторов и этот отчёт).

2. Сборка:
```text
dotnet build tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release
Lzma.Core -> ...\artifacts\bin\Lzma.Core\release\Lzma.Core.dll
Lzma.Core.Tests -> ...\artifacts\bin\Lzma.Core.Tests\release\Lzma.Core.Tests.dll
Сборка успешно завершена.
    Предупреждений: 0
    Ошибок: 0
```

3. Целевые тесты A4 (reuse, holder, RES-003 order, LZMA-Alone SEC-016/C10, SEC-012A/012B):
```text
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Lzma2DictionaryReuseTests|FullyQualifiedName~Lzma2DecoderHolderReuseTests|FullyQualifiedName~SevenZipFolderDecoderHolderPolicyTests|FullyQualifiedName~LzmaAloneIncrementalDecoder|FullyQualifiedName~SEC012A|FullyQualifiedName~SEC012B_Bcj2Lzma2Producer"
Пройден! : не пройдено 0, пройдено 36, пропущено 0, всего 36, длительность 123 ms.
```

4. Полный набор тестов `Lzma.Core.Tests`:
```text
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
Пройден! : не пройдено 0, пройдено 2019, пропущено 5, всего 2024, длительность 5 s.
```
(пропуски — платформенные пробы и symlink-тесты, к A4 отношения не имеют; совпадает с
заявленным в пакете 2019/0/5).

## ЧТО НЕ ПРОВЕРЕНО и почему

- Бенчмарки и повторное измерение 516.61 → 6.03 МиБ / Gen2 / пауз GC не запускались: по
  условиям пакета бенчмарки не требуются; замеры из `EXTRACT_ALLOC_RESULT.md` не пересчитывались.
- Фаззинг/мутационное тестирование LZMA2 на враждебных потоках не проводилось: вне рамок
  пакета (только чтение кода + существующие тесты).
- Пакетная совместимость и публичная документация (README, release notes) — зона A5; здесь
  проверялось только, что публичные сигнатуры трёх файлов не сломаны.
- macOS/CI: не перепроверялось (по плану проверяет владелец; в пакете зафиксирован зелёный CI
  на `c78f821`).
- Части A1–A3, A5 не аудировались.

## Условия допустимости релиза с точки зрения этой части

1. BLOCKING и MAJOR в области A4 нет — релиз по этой части допустим.
2. MINOR-1 (неточная формулировка XML-дока конструктора `LzmaAloneIncrementalDecoder(long?)`)
   рекомендуется исправить до релиза либо осознанно принять на синтезе A6; это единственная
   находка, затрагивающая публичный контракт/документацию.
3. MINOR-2 (транзиентный пик памяти при смене размера словаря) допустим к принятию владельцем
   без блокировки релиза.
4. Замечания INFO-1..INFO-4 не требуют изменений для релиза; INFO-3 — опциональные
   дополнительные тесты на будущее.
5. Если в ходе синтеза A6 будут внесены правки кода в этой области, требуется повторный
   прогон сборки и полного набора тестов на финальном коммите.
