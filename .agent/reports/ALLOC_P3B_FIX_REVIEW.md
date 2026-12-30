# Повторное кросс-модельное ревью ALLOC-P3B-FIX

**Дата:** 2026-12-31
**Пакет:** `.agent/reports/ALLOC_P3B_FIX_REVIEW_PACKET.md`
**Ветка:** `perf/7z-extract-alloc-churn`; ранее ревизовано `a6e80d9`, текущий HEAD `4710f12`,
база `a4d7ac1` (main)
**Предыдущее ревью:** `.agent/reports/ALLOC_P3B_CROSS_MODEL_REVIEW.md` (REJECT: 1 BLOCKING, 1 MAJOR,
MINOR)
**Режим:** повторное ревью исправления; чтение кода + разрешённые прогоны `dotnet build`/`dotnet test`
(машина свободна). Бенчмарки/замеры не запускались; числа P4 приняты как данные тимлида.

---

## 1. Вердикт

```text
VERDICT: APPROVE_WITH_FINDINGS
BLOCKING: нет — BLOCKING-1 предыдущего ревью (протечка словаря/состояния между folder'ами при
          первом чанке без reset-dict) ЗАКРЫТ: `_lzma?.Reset(clearDictionary: false)` в
          ResetForNewFolder логически обнуляет словарь/состояние; все варианты первого чанка
          перебраны, обходных путей не найдено; регресс-тест на 0xC0 написан и зелёный
MAJOR:    нет — MAJOR-1 (M1, остаточный memset ~512 МиБ) решён осознанно: обнуление оставлено,
          стоимость зафиксирована в плане/отчёте, время P4 проверено (−5…−7%), не блокирует
MINOR:    m-a — тест на copy 0x02 первым чанком не является регрессом на протечку (при distance=1
              после copy он прошёл бы и до правки; условный DoesNotContain('A') это не ловит);
              нужен match с distance > длины copy-префикса или явная пометка «smoke/parity»
          m-b — в тесте на 0xC0 стоит закрепить явное ожидание InvalidData (сейчас паритет с
              baseline: если обе ветки деградируют одинаково, тест пройдёт)
          m-c — комментарий в SevenZipFolderDecoder по-прежнему утверждает однозначность перегрузок
              без оговорки про позиционный `null` в 8-й позиции (m4 оставлен осознанно, но
              «documented trap» в коде не описан)
          m-d — в плане/отчёте остались исторические формулировки P3B «тесты охраняют протечку»
              без пометки, что на момент P3B это было неверно (блоки P3B-R/P4 это исправляют;
              ссылаться на старые блоки как на доказательство нельзя)
INFO:     production-правка минимальна и корректна; nullability-аннотации не меняют разрешение
          перегрузок; RES-003-тесты с holder осмысленны; прогоны подтверждают 2019/0/5
```

Merge допустим после явной команды владельца (см. §6). MINOR-замечания — рекомендации по усилению
тестов/комментариев, не блокируют.

---

## 2. Что проверено прогонами (фактические команды и вывод)

Все команды выполнены в `W:\Projects\Windows\LzmaSharp` на HEAD `4710f12`.

```text
$ dotnet --version
10.0.112

$ dotnet build tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --nologo
  ... (63 предупреждения в несвязанных файлах: SevenZipArchiveWriter.Streaming.cs, WinZipAes.cs,
       Ppmd7Model.cs и др.)
  Предупреждений: 63
  Ошибок: 0
  Прошло времени 00:00:03.00

$ dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --nologo \
    --filter "FullyQualifiedName~Lzma2DictionaryReuseTests|FullyQualifiedName~Lzma2DecoderHolderReuseTests|FullyQualifiedName~SevenZipFolderDecoderHolderPolicyTests"
  Пройден! : не пройдено 0, пройдено 16, пропущено 0, всего 16, длительность 62 ms.

$ dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --nologo
  Пройден! : не пройдено 0, пройдено 2019, пропущено 5, всего 2024, длительность 3 s.
```

Новых предупреждений в изменённых файлах не видно (0 ошибок; 63 предупреждения относятся к
существующим файлам вне диффа). Число тестов совпадает с заявленным тимлидом (2019/0/5 из 2024).

Не запускалось: бенчмарки `extract-e2e` (P4-числа — данные тимлида, §4 пакета); мутационная
проверка «убрать строку сброса → тест RED» (продакшн-код и тесты править запрещено; вывод основан на
чтении кода и приведённом в пакете RED-логе тимлида).

---

## 3. BLOCKING-1: закрыт

**Изменение:** `src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs:160` —
`_lzma?.Reset(clearDictionary: false);` в `ResetForNewFolder` (после сброса `_copyRemaining` до
`_lzmaPackRemaining`), плюс переписан XML-док/remarks (`:125–145`) и комментарий (`:152–159`).
Дифф production поведения — действительно одна строка (остальное — аннотации `?` и комментарии).

### 3.1. Что делает `LzmaDecoder.Reset(clearDictionary: false)` (`LzmaDecoder.cs:181–228`)

Проверено по коду: обнуляет/сбрасывает `_rangeInitialized = false`, `_range.Reset()`,
`_dictionary.Reset(clearBuffer: false)` (→ `_pos = 0`, `_totalWritten = 0`, буфер не трогается,
`LzmaDictionary.cs:73–80`), все вероятностные модели (`_isMatch`, `_isRep*`, `_literal`,
`_lenDecoder`, `_repLenDecoder`, `_distanceDecoder`), `_state`, `_previousByte = 0`,
`_rep0.._rep3 = 1`, `_step = Step.RangeInit`, literal-scratch (`_literalSubCoderOffset`,
`_literalSymbol`, `_literalMatchMode`, `_literalMatchByte`), pending match (`_matchPosState`,
`_decodedMatchLen`, `_pendingMatchLength`, `_pendingMatchDistance`), `_isTerminal = false`,
`_terminalResult = Ok`, `_totalInputBytes = 0`.

Не сбрасываются: `_properties` (обновляется `SetProperties` при появлении props-чанка до любого
декодирования LZMA — см. 3.2), `_numPosStates`/`_posStateMask` и размеры таблиц (согласованы с
`_properties`; при смене `Pb` `SetProperties` пересоздаёт массивы, а `Step.RangeInit` их
инициализирует), `_dictionary._buffer` (содержимое остаётся, но логически недостижимо до
перезаписи: чтение закрыто `_totalWritten`-гейтами `LzmaDictionary.cs:157–162, 227–243`).

### 3.2. Перебор всех вариантов первого чанка folder'а после `ResetForNewFolder`

Состояние на входе: `_hasLastLzmaProps = false`, `_lastLzmaProps = default`, `_lzmaPack/Unpack = 0`,
`_copyRemaining = 0`, `_state = ReadingHeader`, `_isTerminal = false`, `_lzma` (если есть) прошёл
`Reset(false)`: `_totalWritten = 0`, `_pos = 0`, `_previousByte = 0`, `_step = RangeInit`, модели
сброшены.

| Первый чанк | Ветка кода | Доступ к словарю/`_totalWritten` прошлого folder'а | Итог |
|---|---|---|---|
| `0x00` End | `:217–223` | нет чтения словаря; выход пустой | `Finished`, 0 байт; следующий folder снова проходит `ResetForNewFolder` |
| copy `0x01` | `:225–237` | `ResetDictionaryForCopyChunk()` → `Reset(clearBuffer:false)` (`_totalWritten=0, _pos=0, _previousByte=0`); только `AppendUncompressed` | выход = входные байты чанка; безопасно |
| copy `0x02` | `:225–237` | `ResetDictionary` false → `ResetDictionaryForCopyChunk` не вызывается, но словарь уже логически пуст после `Reset(false)`; `AppendUncompressed` пишет с `_pos=0`, `_totalWritten` растёт с 0 | байты прошлого folder'а недостижимы; поведение совпадает со свежим декодером (`_lzma ??=` → `TotalWritten=0`) |
| LZMA `0x80` | `:256–260` | `_hasLastLzmaProps == false` → `InvalidData` до обращения к `_lzma` | как раньше |
| LZMA `0xA0` | `:256–260` | то же: props отсутствуют при `_hasLastLzmaProps == false` → `InvalidData` | как раньше |
| LZMA `0xC0` | `:271–298` | props разобраны; `_lzma != null`, `ResetDictionary` false → `SetProperties(props)` (не трогает словарь) + `BeginNewChunk(resetState:true, resetDictionary:false)`; словарь уже логически пуст (`_totalWritten=0`), поэтому матч с `distance ≥ 1` получает `InvalidDistance` → `InvalidData`; `_previousByte` в `RangeInit` = 0 (гейт `TryGetByteBack(1)` → false) | паритет со свежим декодером |
| LZMA `0xE0..0xFF` | `:271–293` | `_lzma != null` и `ResetDictionary` true → `SetProperties(props)` + `Reset(clearDictionary: true)` (полный сброс + обнуление буфера); затем `BeginNewChunk(true,true)` | полный сброс, как раньше |

Дополнительные проверенные нюансы:

- `0xC0` с props, совпадающими с `_properties` прошлого folder'а: `SetProperties` выходит раньше
  (`LzmaDecoder.cs:721–723`), но `BeginNewChunk(resetState: true, …)` всё равно ставит
  `_step = RangeInit` (`:776–777`), а модели уже сброшены `Reset(false)`; размеры таблиц
  соответствуют совпадающим props — корректно.
- `0xC0` со сменой `Pb`/`Lc`/`Lp`: `SetProperties` пересоздаёт таблицы/literal-декодер
  (`:725–742`), `BeginNewChunk(resetState: true)` → `RangeInit` инициализирует их — корректно.
- copy `0x01`/`0x02` первым, затем `0x80`/`0xA0` без props: `_hasLastLzmaProps` остаётся false →
  `InvalidData` (как у свежего декодера); затем `0xC0`/`0xE0` с props — `SetProperties` применяет
  props, словарь содержит только байты нового folder'а.
- copy-чанк и `_previousByte`: `AppendUncompressed` ставит `_previousByte` в последний скопированный
  байт (`LzmaDecoder.cs:785–796`) — одинаково в обоих маршрутах.
- `_properties` прошлого folder'а без props-чанка не используется: единственные чанки без props
  (`0x80`/`0xA0`) при `_hasLastLzmaProps == false` отклоняются; при pure-copy folder LZMA-декодер не
  декодирует.
- `ResetForNewFolder` вызывается в начале каждого folder'а, а при ошибке извлечение прерывается
  (`SevenZipArchiveDecoder.cs:1322–1327`) — повторного использования грязного состояния нет.

**Вывод:** путей, где байты или `_totalWritten` предыдущего folder'а остаются достижимыми, не
найдено. BLOCKING-1 закрыт полностью.

---

## 4. Ответы на вопросы §5.1–5.10

### 5.1. BLOCKING-1 закрыт полностью?

Да. Полный перебор вариантов первого чанка — в §3.2 таблицы. Обходных путей через `_hasLastLzmaProps
= false`, copy-ветку (`ResetDictionaryForCopyChunk` / `AppendUncompressed`) и совпадение/смену props
не найдено. `ResetForNewFolder` теперь сбрасывает и логическое состояние `_lzma` (`_totalWritten`,
`_pos`, `_previousByte`, модели, pending, `_isTerminal`, `_step`), поэтому старые байты буфера
недостижимы до перезаписи; гейты `LzmaDictionary.cs:157–162, 227–243` это подтверждают.

### 5.2. Корректность самого сброса

`LzmaDecoder.Reset(clearDictionary: false)` покрывает `_previousByte` (`= 0`), pending-match
(`_pendingMatchLength/Distance = 0`, `_matchPosState = 0`, `_decodedMatchLen = 0`), terminal latch
(`_isTerminal = false`, `_terminalResult = Ok`), `_step = RangeInit`, модели, reps, literal scratch,
`_rangeInitialized = false`, `_range.Reset()`, `_totalInputBytes = 0`, а также `_dictionary.Reset
(clearBuffer: false)` (см. §3.1). Единственные сохраняемые поля — `_properties`, `_numPosStates` и
буфер словаря; для них показано, что они либо обновляются `SetProperties` до декодирования
(`0xC0`/`0xE0`), либо не используются (`0x80`/`0xA0` отклоняются, pure-copy не декодирует LZMA),
либо логически недостижимы (буфер). Последующий `BeginNewChunk`/`RangeInit` дополнительно всё
равно сбрасывает модели/состояние. Непокрытого состояния нет.

### 5.3. Двойной сброс

Для валидного `0xE0` порядок: `Reset(false)` (в `ResetForNewFolder`) → `SetProperties` →
`Reset(true)` (ветка reset-dict) → `BeginNewChunk(true,true)` → `Step.RangeInit` (ещё раз модели).
Все три сброса идемпотентны и выполняются до декодирования первого байта нового folder'а, поэтому
ничего полезного не теряется; семантика `0xE0` (сброс словаря+состояния+props) сохранена и усилена
(буфер обнуляется). Цена — дополнительные сбросы моделей (маленькие массивы: `_isMatch`,
`_isRep*`, literal/len/distance) и `_dictionary.Reset(false)` (только указатели), т.е. на порядки
меньше `Array.Clear` 4 МиБ. Противоречия/потери состояния нет; байтовая идентичность подтверждена
P4 (0 расхождений SHA-256) и тестами.

### 5.4. Паритет с маршрутом без holder и assertions новых тестов

Тест `Holder_SecondFolderFirstChunkNoDictReset_DoesNotLeakPreviousFolder`
(`Lzma2DictionaryReuseTests.cs`, после правки): сравнивает `baseline2 = DecodeFolder(folder2, null)`
(свежий декодер) с `withHolder2` по `Result` и `Output` и дополнительно требует
`Assert.NotEqual(Finished, withHolder2.Result)`. Для `0xC0` + match-only (distance 1, pos 0) baseline
даёт `InvalidData` (match distance 1 при `TotalWritten == 0`), поэтому набор assertions корректен и
достаточен, чтобы поймать именно fail-open. Замечание m-b: тест не фиксирует литерал
`Lzma2DecodeResult.InvalidData` — если обе ветки (holder и baseline) деградируют одинаково (например,
обе начнут принимать поток), паритет пройдёт; стоит добавить явное `Assert.Equal(InvalidData, …)`.

Тест `Holder_SecondFolderFirstChunkCopyNoDictReset_DoesNotLeakPreviousFolder`: folder 2 = copy `0x02`
с `'B','B','B'`, затем `0xC0` с match distance=1 len=5. Здесь **до правки** (протечной) вывод тоже
совпадает с baseline: после copy `'B'×3` матч с distance=1 читает последний записанный байт `'B'`
(в протечном случае `TotalWritten` был 64+3=67, но `buffer[66]` — всё равно `'B'`), `_previousByte`
в обоих случаях `'B'`, модели сброшены, posState совпадает (64 ≡ 0 mod 4, 67 & 3 == 3 & 3).
`if (Finished) Assert.DoesNotContain('A', output)` при distance=1 не срабатывает: матч читает
свежий `'B'`, а не старый `'A'`. Значит, тест **не является регрессом на протечку** и прошёл бы на
коде до правки; это smoke/parity-тест для пути «copy без reset-dict первым чанком». Чтобы он ловил
протечку, нужен `0xC0`-чанк с матчем на расстояние больше длины copy-префикса (например, copy 3
байта + match distance ≥ 4): baseline (`TotalWritten=3`) даст `InvalidDistance` → `InvalidData`, а
протечный декодер прочитал бы `'A'` из словаря folder 1; текущий `LzmaTestSimpleMatchEncoder`
поддерживает только distance=1 (`tests/.../LzmaTestSimpleMatchEncoder.cs:218–263`), поэтому
потребуется расширить helper или пометить тест как smoke. Классификация — MINOR (m-a): сам
BLOCKING-1 закрыт и охраняется первым тестом и кодом; второй тест полезен, но не доказывает
закрытие.

### 5.5. Тесты RES-003 + holder (m6)

`tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderHolderPolicyTests.cs` (новый, 2 теста,
оба прошли в моём прогоне):

- `Holder_LoweredCodecLimit_NotSupported_AndHolderUnchanged`: архив с dict 8 МиБ; первый проход с
  `Default` → `Ok`, `holder.Decoder != null`; затем тот же folder (новый `MemoryStream`) с
  `MaxCodecBufferBytes = 1 MiB` и тем же holder → `NotSupported`, `Assert.Same` держателя и
  `outLimited.Length == 0`. Это ровно случай «holder уже держит декодер с большим словарём, options
  понижены»: проверка `SevenZipFolderDecoder.cs:242` стоит до `:249`, поэтому переиспользование не
  происходит и держатель не подменяется. Тест осмыслен и корректен.
- `Holder_DefaultLimit_StillOk_AfterLoweredRefusal`: отказ на пустом holder → `holder.Decoder == null`;
  затем `Default` с тем же holder → `Ok`, держатель заполнен, вывод непустой. Проверяет, что отказ не
  портит состояние держателя.
- Пробел не найден; поведение для «разные folder'ы в одном архиве с понижением options» в
  продакшне невозможно (options неизменны в вызове), а unit-тест напрямую проверяет порядок
  «guard → reuse» на переиспользуемом holder'е. m6 закрыт.

### 5.6. Цена правки (`Reset(false)` на каждый folder)

Дополнительная работа на folder: сброс моделей (небольшие массивы: `NumStates * posStates`,
literal-таблицы) + `_dictionary.Reset(false)` (только `_pos`/`_totalWritten`, без очистки памяти).
Для валидного `0xE0` модели затем сбрасываются ещё раз в `Reset(true)` и `RangeInit`, но это
идемпотентные операции над маленькими массивами; доминирующая стоимость (`Array.Clear` 4 МиБ)
не изменилась. Замер тимлида после правки (3 повтора): 1129.6 мс в прогретом режиме против B2/B3
~1127.8–1135.3 мс — в пределах шума; P4 до/после дал −6.6% медианы и −5.0% минимума, ZIP-контроль
идентичен. Я бенчмарки не запускал; приведённые данные согласуются с ожидаемой пренебрежимой ценой
правки, регресса не видно. Подтверждаю: ожидаемая цена измеримо не проявляется.

### 5.7. Nullability (m3) и ловушка m4

Аннотация `Lzma2DecoderHolder?` в internal-перегрузках (`Lzma2Decoder.cs:275`,
`SevenZipFolderDecoder.cs:214`) не меняет ни сигнатуру CLR, ни разрешение перегрузок (nullable-
аннотации не участвуют в overload resolution), ни поведение public-делегатов: они по-прежнему
передают `(Lzma2DecoderHolder)null`, каст выбирает internal-перегрузку, else-ветка создаёт свежий
декодер. Ловушка m4 (позиционный литерал `null` 8-м аргументом → неоднозначность между
`IProgress<LzmaProgress>?` и `Lzma2DecoderHolder?`) **остаётся** — обе перегрузки принимают null.
Текущих call sites с таким вызовом нет (проверено в первом ревью и повторно по диффу: новые тесты
используют `holder:`/типизированную переменную/`holder: null`). Оставить как есть приемлемо —
изменение ради гипотетического будущего вызова расширило бы дифф; но «documented trap» в коде
фактически не описан: комментарий `SevenZipFolderDecoder.cs:181–184, 200–205` утверждает
однозначность без оговорки про `null` (m-c, MINOR). Достаточно одной фразы в комментарии или
переименования internal-перегрузки при следующем касании файла.

### 5.8. Решение по MAJOR-1 (обнуление словаря)

Приемлемо оставить осознанно и **не блокирует merge**:

- это не регресс относительно базы: до P3B обнуление (`Array.Clear` 4 МиБ в конструкторе
  `LzmaDictionary`) выполнялось на каждый folder точно так же; P3B не ухудшил и не улучшил эту
  составляющую, а устранил аллокации/GC-давление;
- стоимость зафиксирована честно в плане (P3B-R, P4) и в отчёте (§8 п. 6): ~512 МиБ `Array.Clear` на
  извлечение этой фикстуры, в метриках аллокаций/GC не видна;
- время P4 проверено: −6.6% медианы / −5.0% минимума, ZIP-контроль идентичен — остаточный memset не
  съел выигрыш;
- переход на `clearDictionary: false` планом запрещён без отдельного ревью и вынесен в отдельное
  решение владельца — правильно, что не смешано с исправлением BLOCKING-1.

Рекомендация на будущее (не условие merge): если P4-выигрыш по времени окажется недостаточным или
появится желание убрать ~512 МиБ memset, отдельным ревью-шагом можно рассмотреть
`Reset(clearDictionary: false)` в ветке reset-dict — теперь, после B1-фикса, логическая
недостижимость старых байт обеспечена и со стороны `ResetForNewFolder`, и со стороны
`BeginNewChunk`. Это отдельное изменение с отдельным ревью.

### 5.9. Документы (m2/m7)

- `.agent/reports/EXTRACT_ALLOC_P3B_REPORT.md`: добавлен §8 «Поправки тимлида» — target ≤ 20 МиБ,
  пик 44.1/45.0, 2019/0/5, «один декодер на последний размер», BLOCKING-1 с оговоркой, что прежние
  утверждения «Correctness unchanged»/«словарь не протекает» верны только для валидных потоков с
  reset-dict, остаточный memset, P4-время. Оригинал не переписан — это приемлемый способ ведения
  отчёта (видна история); m2 закрыт. Замечание: в §5 отчёта по-прежнему есть неточные числа, но §8
  явно их перекрывает — читатель предупреждён.
- `.agent/plans/7z-extract-alloc-churn.md`: P3B-R и P4 добавлены с фактами, P5.1 обновлён на
  ≤ 20 МиБ / ≥ 25× / минимум ≥ 10×, статус P3B-R явно описывает «приёмка тимлида → REJECT внешнего
  ревью → закрытие BLOCKING» — m7 закрыт. Остаточное (m-d, MINOR): в историческом блоке вердикта
  P3B (строка ~381) осталась фраза «мутационная проверка … тесты действительно охраняют протечку
  состояния между folder'ами» без пометки, что на тот момент это относилось только к утечке
  `_isTerminal`/incremental-полей и не покрывало BLOCKING-1 (блоки P3B-R это исправляют, но старый
  текст при цитировании может ввести в заблуждение). Достаточно одной оговорки в старом блоке или
  не цитировать его как доказательство.
- Утверждение «словарь не протекает» теперь сопровождается оговоркой про логический сброс и
  валидные потоки; запрещённых формулировок («атомарно», «без риска» и т.п.) в изменённых
  документах не найдено. Заявленное не превышает доказанного с учётом того, что P4-числа — данные
  тимлида, а не ревьюера.

### 5.10. Итог: есть ли что-то ещё, блокирующее merge?

Блокирующего нет:
- production-дифф минимален (одна поведенческая строка + аннотации + комментарии), корректен и
  закрывает BLOCKING-1 без обходных путей;
- регресс-тесты на 0xC0 и RES-003+holder присутствуют и зелёные; полный набор 2019/0/5
  подтверждён моим прогоном;
- MAJOR-1 решён осознанно и зафиксирован, P4-критерии выполнены по данным тимлида;
- MINOR-замечания m-a/m-b/m-c/m-d не влияют на корректность продакшн-кода и не требуют правок
  до merge (желательны при следующем касании файлов).

Условия допустимости merge:
1. Merge выполняет владелец явной командой (ревьюер не мержит/не коммитит).
2. Production-код и тесты после `4710f12` не менялись иначе как по согласованному процессу; при
   новых правках — повторная проверка тестов.
3. Рекомендуемые (не блокирующие) улучшения тестов: усилить `Holder_SecondFolderFirstChunkCopyNo
   DictReset…` (match с distance > длины copy-префикса либо явная пометка smoke) и закрепить
   явные ожидания результата/вывода (`InvalidData`, `Finished` + ожидаемые байты) в тестах на
   0xC0 и copy; добавить оговорку про
   позиционный `null` в комментарий к перегрузкам (m-c) и в старый блок P3B (m-d).
