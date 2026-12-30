# Кросс-модельное ревью ALLOC-P3B

**Дата:** 2026-12-31
**Пакет:** `.agent/reports/ALLOC_P3B_REVIEW_PACKET.md`
**Ветка:** `perf/7z-extract-alloc-churn`, база `a4d7ac1` (main), HEAD `a6e80d9`
**Режим:** статическое ревью по коду; прогоны (`dotnet build` / `dotnet test` / бенчмарки) не
выполнялись по прямому запрету пакета. Измеренные факты §4 пакета приняты как данные тимлида и
не перепроверялись.

---

## 1. Вердикт

```text
VERDICT: REJECT (как есть; архитектурный дизайн принимается, требуется одна правка + регресс-тест)
BLOCKING: 1 — протечка словаря/состояния предыдущего folder'а на потоке, первый чанк которого
              не сбрасывает словарь (control 0xC0 или copy 0x02)
MAJOR:    1 — обнуление словаря (Reset(clearDictionary: true)) на каждом folder'е сохраняет
              ~512 МиБ memset на извлечение и маскирует неполноту сброса _lzma в ResetForNewFolder
MINOR:    доккомментарий о «Reset внутри SetProperties»; неточности в отчёте исполнителя;
          nullability holder-параметров; потенциальная неоднозначность перегрузок при null;
          слабее нужного проверка изоляции прогресса; нет теста RES-003 с holder;
          устаревшие формулировки в плане (target в P5.1, статус «ПРИНЯТО» до ревью/P4)
INFO:     public API не изменён; текущие call sites неоднозначности не создают; RES-003 стоит до
          переиспользования; holder локален для вызова; пул буферов в Core не затронут
```

Ветка **не мержится в текущем виде**. Правка BLOCKING-1 локальна (несколько строк в
`Lzma2IncrementalDecoder.cs` + один регресс-тест в `Lzma2DictionaryReuseTests.cs`), после неё и
решения по MAJOR-1 дизайн приемлем. Merge — только после исправления, полного прогона тестов и P4
(решение владельца).

---

## 2. BLOCKING

### B1. Протечка словаря и состояния между folder'ами, если первый чанк folder'а не сбрасывает словарь

**Где:** `src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs:142–166` (`ResetForNewFolder`),
`:271–298` (ветка LZMA-чанка), `src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs:292–302` (решение о
переиспользовании). Поведение словаря: `src/Lzma.Core/Lzma1/LzmaDictionary.cs:157–162, 227–243`;
сброс в `LzmaDecoder.cs:752–783` (`BeginNewChunk`), `LzmaDecoder.cs:292–311` (`RangeInit`).

**Механизм (подтверждено чтением кода):**

1. `ResetForNewFolder` намеренно сохраняет `_lzma` — вместе с его `LzmaDictionary`, у которого
   `_totalWritten` равен размеру распакованного предыдущего folder'а, а `_buffer` содержит его
   байты. Логического сброса словаря в начале folder'а нет.
2. Корректность держится на предположении: «первый чанк нового folder'а обязан иметь
   reset-dict». Это предположение **нигде не проверяется**. `Lzma2ChunkHeader.TryRead`
   (`Lzma2ChunkHeader.cs:94–192`) принимает любой валидный control; `Lzma2IncrementalDecoder.Decode`
   (`:271–295`) обрабатывает `_lzma != null` одинаково для всех control; `DecodeStreamToStreamCore`
   (`Lzma2Decoder.cs:308–393`) и `SevenZipFolderDecoder` (`:206–270`) структуру первого чанка не
   валидируют.
3. Сценарий: folder 1 — валидный, проходит Ok (в словаре остаются его распакованные байты). Folder 2
   начинается с control `0xC0` (`HasProperties=true`, `ResetState=true`, `ResetDictionary=false`,
   `Lzma2ChunkHeader.cs:158–160`):
   - `_lzma is null || header.ResetDictionary` → `false`;
   - выполняется `else if (header.HasProperties) _lzma.SetProperties(props)` (`:294–295`) —
     `SetProperties` не сбрасывает словарь и при равных props вообще выходит раньше (`LzmaDecoder.cs:721–723`);
   - `_lzma.BeginNewChunk(resetState: true, resetDictionary: false)` (`:298`) — словарь **не**
     трогается: `_totalWritten` остаётся размером folder 1, `_pos` — его позицией;
   - в `RangeInit` (`LzmaDecoder.cs:311`) `_previousByte = _dictionary.TryGetByteBack(1, ...)` →
     читает последний байт словаря **folder 1**;
   - матчи с `distance <= _totalWritten` читают байты **folder 1**: `TryCopyMatch` проверяет
     только `distance > _buffer.Length` и `_totalWritten < distance` (`LzmaDictionary.cs:157–162`),
     поэтому вся прежняя история folder 1 доступна как источник матчей.
4. **До правки** на этом же потоке было иначе: новый `Lzma2IncrementalDecoder` имел `_lzma == null`,
   поэтому для первого чанка `0xC0` создавался свежий `LzmaDecoder` с `TotalWritten == 0`; матч на
   расстояние `> 0` давал `InvalidDistance` → `InvalidData`. То есть ранее такой поток
   **отклонялся**, теперь может быть принят и выдать в выводе folder 2 данные folder 1.
5. Второй путь без reset-dict — copy-чанк `0x02` первым чанком folder 2: `_lzma` уже есть,
   `ResetDictionaryForCopyChunk` не вызывается (`:231–232`), словарь и `_totalWritten` сохраняются;
   последующий LZMA-чанк может ссылаться на folder 1.
   (Control `0x80`/`0xA0` без props после `ResetForNewFolder` дают `InvalidData`, потому что
   `_hasLastLzmaProps = false` — это корректно.)

**Последствия:**
- нарушен явный инвариант плана («словарь не должен протекать между folder'ами/элементами») и
  контракт «выходные байты не меняются»: потоковый маршрут с holder расходится с ин-мемори
  маршрутом (`DecodeFolderToArray`, не использующим holder) и с прежним поведением на одном и том же
  (некорректном) входе — fail-open вместо fail-closed для недоверенного архива;
- вывод folder'а N может зависеть от содержимого folder'а N-1 (в т.ч. при выборочном извлечении
  через `shouldExtract`, где все folder'ы с выбранными файлами декодируются в одном вызове);
- существующие тесты это не ловят: реальный энкодер всегда начинает поток с reset-dict чанка
  (`0xE0..0xFF`), поэтому `Holder_ReusedAcrossFolders_WithMatches_OutputExact` проходит.

**Минимальная правка (на выбор, обе локальны):**
- **Вариант A (совместим с текущим поведением):** в `ResetForNewFolder` логически обнулить словарь
  без освобождения буфера — `_lzma?.Reset(clearDictionary: false)` (после этого `_totalWritten == 0`,
  `_pos == 0`, и до записи новых байт ни `TryCopyMatch`, ни `TryGetByteBack` не отдадут старые
  данные; для валидного потока с `0xE0` ветка `:286–287` всё равно сделает полный сброс). Плюс
  тесты ниже.
- **Вариант B (fail-closed, как в эталонном LZMA2):** ввести в `Lzma2IncrementalDecoder` признак
  «первого чанка» (сбрасывается в `ResetForNewFolder`/`Reset`) и при первом чанке folder'а
  с `ResetDictionary == false` возвращать `Lzma2DecodeResult.InvalidData`. Плюс тесты ниже.

**Обязательные регресс-тесты (в `Lzma2DictionaryReuseTests.cs`):**
- holder, folder 1 — валидный повторяющийся поток (наполняет словарь);
- folder 2 — сконструированный поток, первый чанк `0xC0` (props + reset state, без reset dict),
  payload которого кодирует матч в словарь folder 1 → ожидается `InvalidData` (или, по крайней
  мере, результат и статус совпадают с декодированием без holder / через `Decode` со свежим
  декодером; «вывод содержит байты folder 1 и `Finished`» недопустимы);
- аналогично для copy-чанка `0x02` первым чанком folder 2;
- тест на паритет holder-маршрута и публичного маршрута на этих входах.

---

## 3. MAJOR

### M1. «Избыточный» `Reset(clearDictionary: true)` в ветке P3: подтверждаю находку тимлида; вклад — обнуление 4 МиБ на folder; маскирует неполноту сброса

**Где:** `Lzma2IncrementalDecoder.cs:274–288`; `LzmaDecoder.cs:292–311, 752–783`;
`LzmaDictionary.cs:73–80`.

- Сброс состояния (вероятностные модели, len/distance/literal декодеры, автомат, reps, pending
  match, range) уже выполняется `BeginNewChunk` + `Step.RangeInit`: для всех control с
  `ResetDictionary == true` (`>= 0xE0`) `ResetState == true` (`Lzma2ChunkHeader.cs:158–159`), а
  `BeginNewChunk` выставляет `_step = RangeInit` (`LzmaDecoder.cs:776–777`), и `RangeInit` сбрасывает
  модели и состояние (`:292–311`). Copy-чанк `0x01` в эту ветку не попадает вообще.
- Единственный самостоятельный вклад `Reset(clearDictionary: true)` — `Array.Clear(_buffer)` на
  4 МиБ (`_totalInputBytes = 0` из `Reset` не влияет: `Lzma2IncrementalDecoder` отбрасывает прогресс
  внутреннего декодера, `Lzma2IncrementalDecoder.cs:365–370`). Для фикстуры 128 folder'ов это
  **128 × 4 МиБ = 512 МиБ memset на извлечение** — та самая составляющая churn, что найдена в P1 и
  измерена в P2 (`M = 16.41 мс` медиана на нагруженной машине, §4 пакета). В метриках аллокаций и GC
  она не видна, поэтому «alloc 6.1 МиБ / Gen2 0» её не отменяют; на P4 время может не улучшиться
  именно из-за неё.
- Обнуление **не является обязательным для корректности**: чтение словаря закрыто проверками
  `_totalWritten < distance` (`LzmaDictionary.cs:161–162, 234–235`), а `Reset(clearBuffer: false)`
  обнуляет `_totalWritten` и `_pos`. Это defense-in-depth/гигиена, как и написано в
  `LzmaDictionary.cs:68–72`. При этом план прямо запрещает `clearDictionary: false` без отдельного
  ревью — поэтому это не требование к данной правке, а решение владельца.
- **Маскирующий эффект:** на валидных потоках с `0xE0` глубокое состояние `_lzma` полностью
  затирается этим `Reset`, поэтому юнит-тесты (и мутационная проверка тимлида) не обнаруживают, что
  сам `ResetForNewFolder` не сбрасывает `_lzma` — ровно это и вылезает в B1 на потоке без reset-dict.

**Оценка:** MAJOR по цели/ожиданиям P4, не регресс корректности. До merge нужно одно из:
(a) осознанно оставить обнуление, зафиксировать в плане/отчёте остаточную стоимость ~512 МиБ memset
на извлечение и проверить время на P4; либо (b) отдельным ревью-шагом перейти на
`clearDictionary: false` (с Logical-reset из B1-варианта A, чтобы не появился B1). Менять это
в рамках текущего ревью не требуется.

---

## 4. MINOR / INFO

- **m1. Неверный доккомментарий.** `Lzma2IncrementalDecoder.cs:139–140`: «Словарь очищается сам при
  первом control-байте reset-dict (0xE0) текущей folder'а через `Reset(clearDictionary: true)`
  внутри `SetProperties`». `SetProperties` (`LzmaDecoder.cs:721–750`) `Reset` не вызывает; очистка —
  отдельный вызов в ветке `:286–287`, и срабатывает она для `ResetDictionary`-чанков (`0xE0..0xFF` и
  copy `0x01`), а не «сама» и не только для `0xE0`. Формулировка также скрывает зависимость от
  первого чанка (B1). Также XML-док `ResetForNewFolder` утверждает «Сбрасывает всё состояние
  декодера», что неверно для внутреннего состояния `_lzma` (см. B1).
- **m2. Неточности в отчёте исполнителя** `.agent/reports/EXTRACT_ALLOC_P3B_REPORT.md` (поправки
  тимлида внесены в план/пакет, но сам файл отчёта не обновлён): target назван «< 256 MiB» (в плане
  ≤ 20 МиБ); пик «~62 MiB on both» (измерено 45.0); «2013 passed» (после тестов тимлида 2015);
  «Folders of varying sizes still allocate (one per distinct size)» — на самом деле новый декодер
  выделяется при **каждой** смене размера (A,B,A,B → аллокация на каждый переход), держатель хранит
  только последний размер. Отчёт стоит привести в соответствие, иначе он остаётся неточным
  артефактом.
- **m3. Nullability holder-параметров.** `Lzma2Decoder.cs:272–280` и
  `SevenZipFolderDecoder.cs:206–215` объявляют `Lzma2DecoderHolder holder` не-nullable, но
  public-делегаты передают `(Lzma2DecoderHolder)null`, а тело использует `holder?.SetDecoder(...)`.
  Корректнее объявить `Lzma2DecoderHolder?` (или вынести приватный helper), чтобы контракт «null =
  без переиспользования» был явным. На поведение не влияет.
- **m4. Потенциальная неоднозначность перегрузок.** Вызов с 8-м позиционным литералом `null`
  (`DecodeFolderStreamToStream(..., out w, null)` или `DecodeStreamToStream(..., out bw, null)`)
  не скомпилируется: `null` подходит и к `IProgress<LzmaProgress>?` (public), и к
  `Lzma2DecoderHolder` (internal). Сейчас таких call sites нет — проверены все: продовый маршрут
  `SevenZipArchiveDecoder.cs:1568–1570` (holder на 8-м месте, тип известен), тесты — 7 аргументов
  (public) либо `holder:`/позиционный holder (internal). Риск только для будущего кода/тестов;
  можно снять переименованием internal-перегрузки (например, `...WithHolder`) или порядком
  параметров.
- **m5. Тест прогресса слабее, чем нужно.** `Lzma2DictionaryReuseTests.cs:453–481` проверяет
  `NotEmpty(recB)` и границы `BytesWritten`, но не проверяет, что `recA` не получил **новых**
  отчётов во время второго folder'а. Достаточно запомнить `recA.Items.Count` после folder A и
  сравнить после folder B (сейчас утечка в recA была бы видна только косвенно через `NotEmpty(recB)`).
- **m6. Нет теста на порядок RES-003 + holder.** По коду проверка корректна (см. §5.4), но
  регресс-теста нет: существующий `C10_StreamFromArchiveSite_HonoursLoweredCodecLimit`
  (`SevenZipFolderDecoderOptions.Tests.cs:320–338`) идёт через public-перегрузку без holder. Нужен
  тест: folder 1 проходит, folder 2 — словарь выше понижённого `MaxCodecBufferBytes` → `NotSupported`,
  holder не подменён/не изменён.
- **m7. Неточности/устаревшие места в плане.** В критерии P5.1 (`7z-extract-alloc-churn.md`, раздел
  P5) осталось «предварительно: ≤ ~70 МиБ», хотя target зафиксирован в P1 как ≤ 20 МиБ; шапка плана
  помечает P3B «ПРИНЯТО с поправками тимлида» до завершения обязательного внешнего ревью и P4, что
  расходится с собственным процессом (P5: merge после ревью и P4).
- **INFO-1. Публичный API** не изменился: обе публичные сигнатуры (`Lzma2Decoder.cs:240–258`,
  `SevenZipFolderDecoder.cs:185–198`) сохранили состав/порядок/опциональность параметров;
  `Lzma2DecoderHolder` — internal-тип, его `Decoder`/`SetDecoder` public-членами публичной
  поверхности не являются; `DictionarySize`, `ResetForNewFolder` — internal. `Reset()` не изменён.
- **INFO-2. Публичный путь идентичен прежнему:** `DecodeStreamToStreamCore` — извлечённое без
  изменений тело; public `DecodeStreamToStream` создаёт свежий декодер и вызывает Core; public
  `DecodeFolderStreamToStream` делегирует с `null`-держателем → else-ветка создаёт свежий декодер
  (`holder?.SetDecoder` — no-op). Порядок проверок аргументов, `TryGetDictionarySizeInt32`, аренды
  буферов и `finally`-возврат в пул сохранены.
- **INFO-3. Внутренняя holder-перегрузка `Lzma2Decoder.DecodeStreamToStream` сама не проверяет
  политику размера словаря** (только `TryGetDictionarySizeInt32`), как и public-перегрузка; она
  полагается на `SevenZipFolderDecoder` (комментарий `:292–293`). Для единственного продового
  вызывающего это верно; для будущих внутренних вызовов — держать в уме.

---

## 5. Ответы на вопросы §5.1–5.10

### 5.1 Протечка состояния между folder'ами (полнота `ResetForNewFolder`)

Построчное сравнение `Reset()` (`Lzma2IncrementalDecoder.cs:95–116`) и `ResetForNewFolder`
(`:142–166`) по полям класса:

| Поле | `Reset()` | `ResetForNewFolder` | Комментарий |
|---|---|---|---|
| `_headerBuffer` | не трогает | не трогает | содержимое перезаписывается по `_headerFilled=0` |
| `_headerFilled` | 0 | 0 | ок |
| `_headerExpected` | -1 | -1 | ок |
| `_copyRemaining` | 0 | 0 | ок |
| `_lzma` | `null` | **сохраняется** | намеренно, но внутреннее состояние не сбрасывается → **B1** |
| `_lzmaPackRemaining` / `_lzmaUnpackRemaining` | 0 | 0 | ок |
| `_lastLzmaProps` / `_hasLastLzmaProps` | default / false | default / false | ок; чанк без props в начале folder'а → `InvalidData` |
| `_state` | `ReadingHeader` | `ReadingHeader` | ок |
| `_isTerminal` / `_terminalResult` | false / default | false / default | ок (мутация тимлида подтверждает важность) |
| `_totalRead` / `_totalWritten` | 0 | 0 | ок |
| `_lastProgress` | default | default | ок |
| `_progress` | не меняется | **обновляется** | корректно: у каждого folder'а свой `folderProgress` |
| `_dictionarySize` | неизменен (readonly) | сохраняется | намеренно |

Вывод: по **собственным полям** `Lzma2IncrementalDecoder` `ResetForNewFolder` полон (отличия только
намеренные + обновление `_progress`). Но утверждение XML-дока «Сбрасывает всё состояние декодера»
неверно: не сбрасывается внутреннее состояние `_lzma` (словарь, `_totalWritten`, `_pos`,
`_previousByte`, модели/состояние до прихода первого чанка) — см. B1.

### 5.2 Обнуление словаря и недоверенные данные

- `clearDictionary: true` сохраняется только **для чанков с `ResetDictionary == true`** (ветка
  `:274–288` при `0xE0..0xFF`), а не «на границе folder'а». Если первый чанк folder'а имеет
  `ResetDictionary == false` (`0xC0`, `0x02`), словарь не сбрасывается вообще → **да, переиспользованный
  буфер может отдать байты предыдущего folder'а в вывод** (B1).
- Для **валидного** потока, начинающегося с reset-dict чанка, `BeginNewChunk(resetDictionary: true)`
  с `clearBuffer: false` достаточно для корректности: `_dictionary.Reset(clearBuffer: false)`
  обнуляет `_totalWritten`/`_pos`, а чтение старше `_totalWritten` запрещено
  (`LzmaDictionary.cs:157–162, 227–243`), поэтому старые байты буфера недостижимы до перезаписи;
  `RangeInit` тогда даёт `_previousByte = 0` (`TryGetByteBack(1)` → false), как у свежего декодера.
- Является ли сохранение обнуления обязательным? **Нет** — это гигиена/defense-in-depth, не условие
  корректности. Но план прямо запрещает `clearDictionary: false` без отдельного ревью, поэтому в
  рамках этой правки обнуление можно оставить (см. M1 о его стоимости и маскирующем эффекте).

### 5.3 Overload binding и публичный API

- Публичные сигнатуры не изменились (сверено по diff: `Lzma2Decoder.cs:240–258`,
  `SevenZipFolderDecoder.cs:185–198`; все новые члены — `internal`, `Lzma2DecoderHolder` — internal
  класс).
- Обязательный `holder` стоит перед optional `progress`/`token`: вызовы с 7–9 аргументами без
  holder (архивный маршрут до правки, существующие тесты) связываются с public-перегрузкой;
  вызовы с holder (8-й позиционный типа `Lzma2DecoderHolder` или `holder:`) — с internal.
  Проверены все call sites: `SevenZipArchiveDecoder.cs:1568–1570`, `SevenZipFolderDecoder.cs:196,
  249`, тесты `SevenZipFolderDecoderStreamToStream.Tests.cs:45,82`,
  `SevenZipFolderDecoderOptions.Tests.cs:325,333`, `SevenZipFolderDecoder.Tests.cs:2059`,
  `Lzma2DecoderStreamToStream.Tests.cs:28,84`, `Lzma2DictionaryReuseTests.cs:299–471` — неоднозначных
  нет. Остаётся ловушка с позиционным `null` (m4).
- `(Lzma2DecoderHolder)null` в public-делегате даёт ровно прежнее поведение: else-ветка
  `Lzma2Decoder.cs:299–303` создаёт свежий декодер, `holder?.SetDecoder` — no-op. `DecodeStreamToStreamCore`
  — прежнее тело без изменений. Отличие поведения public-пути не найдено.

### 5.4 RES-003 / SEC-012 / бюджет

- Проверка `properties.DictionarySize > SevenZipMemoryPolicy.ResolveMaxCodecBufferBytes(options)`
  стоит в `SevenZipFolderDecoder.cs:242` **до** передачи holder в `Lzma2Decoder.DecodeStreamToStream`
  (`:249`) и до любых изменений holder. Для folder'а с превышением политики возвращается
  `NotSupported`, holder не трогается.
- Обойти предел через holder нельзя: в одном вызове `ExtractToDirectoryFromStream` `options`
  неизменны, поэтому любой декодер в holder получен от folder'а, прошедшего ту же проверку
  (размер ≤ лимита); при несовпадении размера создаётся новый декодер, тоже после проверки.
- Пределы вывода и бюджет операции не ослаблены: `SubstreamRoutingWriter` с `abortOnOverflow`
  (`SevenZipArchiveDecoder.cs:1300`), C14c-бюджет вычисляется по объёмам folder'ов до мутаций ФС;
  `DecodeStreamToStreamCore` не менялся. Ин-мемори маршрут не затронут.
- Замечание m6: регресс-теста на «RES-003 после успешного folder'а с holder» нет (код корректен).

### 5.5 Разные размеры словаря

- Решение: `holder is { Decoder: { } reused } && reused.DictionarySize == dictionarySize`
  (`Lzma2Decoder.cs:294–297`); `DictionarySize` — `_dictionarySize`, разобранный из properties
  (`Lzma2IncrementalDecoder.cs:123`). Несовпадение → новый декодер и `holder.SetDecoder`
  (`:299–303`).
- Неограниченного роста нет: держатель хранит **один** декодер; прежний становится доступен GC;
  число аллокаций ограничено числом folder'ов. При чередовании A,B,A,B аллокация происходит на
  каждой смене размера (в худшем случае — на каждый folder, не хуже прежнего поведения); тесты
  покрывают A,B,B,A (`Lzma2DictionaryReuseTests.cs:346–385`), но не проверяют счётчик аллокаций при
  чередовании и не покрыт e2e-случай разных размеров (это признанная граница).
- Отчёт исполнителя формулирует это неточно («one per distinct size») — см. m2.

### 5.6 Прогресс и отмена

- `_progress` обновляется в `ResetForNewFolder` (`:165`), счётчики `_totalRead/_totalWritten` и
  `_lastProgress` сбрасываются: каждый folder отчитывается в свой `folderProgress` с нуля, семантика
  `LzmaProgress` (кумулятивно внутри folder'а) совпадает с прежней (свежий декодер на folder).
  Тест `Holder_ProgressPerFolder_ReportsToOwnProgress` это подтверждает (но см. m5 об усилении).
- Для нового декодера (смена размера) прогресс передаётся в конструктор (`:300`) — корректно.
- Отмена не изменилась: `token.ThrowIfCancellationRequested()` в `DecodeStreamToStreamCore` и на
  границе folder'а в архиве; при отмене/исключении извлечение прерывается, holder не используется
  повторно. Изменений поведения отмены не найдено.

### 5.7 Время жизни и concurrency

- `var lzma2Holder = new Lzma2DecoderHolder();` создаётся в `ExtractToDirectoryFromStream`
  (`SevenZipArchiveDecoder.cs:1563`) локально для одного вызова, захватывается лямбдой и умирает с
  вызовом. Статики/разделяемого состояния нет; два параллельных извлечения имеют независимые holder'ы.
- Сам `Lzma2DecoderHolder` не потокобезопасен; конкурентное использование одного holder'а возможно
  только через internal-перегрузку и не достижимо из публичного API — для внутреннего контракта
  стоит явно указать «not thread-safe» (INFO).
- При исключении/отмене в середине архива: маршрут немедленно возвращает
  `InvalidData`/`NotSupported`/`InternalError` (`SevenZipArchiveDecoder.cs:1322–1327`) либо пробрасывает
  OCE; повторного декодирования следующим folder'ом с тем же holder'ом не происходит. Арендованные
  буферы возвращаются в `finally` (`Lzma2Decoder.cs:389–393`). Если бы продолжение после ошибки
  появилось, грязное состояние `_lzma` — та же проблема B1.

### 5.8 Избыточность `Reset(clearDictionary: true)`

Находка тимлида **подтверждается** чтением кода: сброс состояния полностью покрыт `BeginNewChunk`
(`LzmaDecoder.cs:752–783`) + `Step.RangeInit` (`:292–311`); для всех reset-dict LZMA-чанков
(`>= 0xE0`) `ResetState == true`; copy-чанк `0x01` в эту ветку не входит; `_totalInputBytes = 0` из
`Reset` не используется. Самостоятельный вклад — `Array.Clear(_buffer)` (обнуление словаря) на
каждый reset-dict чанк, т.е. 4 МиБ на folder. Классификация: **MAJOR** для цели/P4 (возврат ~512 МиБ
memset на извлечение, невидимый в метриках аллокаций; та же стоимость, что в P1/P2), не регресс
корректности. Да, избыточность **маскирует** неполноту `ResetForNewFolder`: на валидных потоках
`Reset` затирает состояние `_lzma`, поэтому тесты и мутационная проверка не видят, что сам
`ResetForNewFolder` не сбрасывает словарь/`_lzma` (B1). Решение — см. M1.

### 5.9 Достаточность тестов

12 новых тестов: 6 в `Lzma2DictionaryReuseTests` (P3: смена props/pb/lc/lp, reset-dict, copy+LZMA,
`Reset()` между потоками) + 6 в `Lzma2DecoderHolderReuseTests` (4 исполнителя + 2 тимлида: одинаковый
размер → Same, разный → NotSame, запоминание нового размера, null holder, матчи → точный вывод,
прогресс на folder).

Покрыто: штатные валидные потоки (энкодер всегда начинает с `0xE0`), протечка состояния между
последовательными reset-dict чанками ловится (мутация `_isTerminal`), смена props, copy-чанк,
идентичность экземпляра, изоляция прогресса, матчевый вывод (повторяющиеся данные реально дают
матчи, `packed < half` — проверка осмысленна).

Непокрыто (по убыванию значимости):
1. **B1:** folder с первым чанком без reset-dict (`0xC0`, `0x02`) при переиспользовании holder'а —
   обязательный регресс до merge; матчевый тест с реальным энкодером его не заменяет, нужен явно
   сконструированный чанк через границу folder'а (и паритет с маршрутом без holder).
2. RES-003 с holder на втором folder'е (m6).
3. Чередование размеров A,B,A,B (число аллокаций) — сейчас только A,B,B,A.
4. Усиление проверки прогресса: recA не получает отчётов во время folder B (m5).
5. Ошибка/отмена в середине folder'а и последующее состояние holder'а (для архива недостижимо, но
   как контракт internal-API полезно).
6. E2E с разными размерами словаря — признанная граница, не блокер.

### 5.10 Честность границ

- Пакет §4 корректен: поправки тимлида (target ≤ 20 МиБ, пик 45.0, 2015 тестов, дефекты
  комментариев) зафиксированы; вывод по времени отложен, «ускорено» нигде не заявлено — честно.
- Отчёт исполнителя **не обновлён** после поправок и содержит неточные числа/формулировки (m2);
  план содержит устаревший критерий P5.1 (~70 МиБ) и преждевременную пометку «ПРИНЯТО» до ревью/P4
  (m7).
- Утверждения «семантика сброса (0xE0 …) сохраняется» / «словарь не протекает между folder'ами» /
  «поведение по умолчанию и выходные байты не меняются» **не верны для потоков без reset-dict
  первым чанком** (B1); для валидных потоков — верны.
- Границы фикстуры (один размер словаря на все folder'ы), незатронутый ин-мемори маршрут и
  отложенный временной вывод заявлены честно. Остаточная стоимость memset (M1) в отчёте не
  упомянута — стоит отразить до P4, чтобы вывод по времени не оказался неожиданным.

---

## 6. Что проверено чтением кода и что осталось непроверенным

**Проверено чтением кода (статически):**
- diff `a4d7ac1..a6e80d9` по 4 production-файлам и новому тестовому файлу;
- `Lzma2IncrementalDecoder.cs` целиком (поля, `Reset`, `ResetForNewFolder`, цикл `Decode`, все ветки
  control-байтов, копи-чанк, прогресс/терминальность);
- `Lzma2Decoder.cs` (holder, public/internal перегрузки, Core, чтение чанков, `ChunkHeaderSizeFromControl`,
  возврат буферов);
- `SevenZipFolderDecoder.cs` (public/internal перегрузки, порядок RES-003, вызов декодера);
- `SevenZipArchiveDecoder.cs` (создание holder, лямбда, обработка ошибок/отмены/бюджета в
  `ExtractHeaderToDirectory`, `shouldExtract`);
- `LzmaDecoder.cs` (конструктор, `Reset`, `SetProperties`, `BeginNewChunk`, `RangeInit`,
  `ResetDictionaryForCopyChunk`, `AppendUncompressed`, проверки дистанций);
- `LzmaDictionary.cs` (Reset, TotalWritten-гейты, TryCopyMatch/TryGetByteBack);
- `Lzma2ChunkHeader.cs` (флаги control);
- все call sites `DecodeFolderStreamToStream` и `DecodeStreamToStream` в `src/` и `tests/`;
- тесты `Lzma2DictionaryReuseTests.cs` целиком; фрагменты существующих тестов-вызовов;
- план `7z-extract-alloc-churn.md`, отчёт `EXTRACT_ALLOC_P3B_REPORT.md`, пакет ревью.

**Осталось непроверенным (и почему):**
- Любые результаты сборки/тестов/бенчмарков, включая 2015/0/5, alloc 6.1 МиБ, Gen2 0, пик 45.0,
  время — прогоны запрещены пакетом; это данные тимлида (§4), не мои.
- Фактическое время P4 и влияние остаточного memset (M1) — отдельный шаг владельца.
- Поведение сторонних/реальных энкодеров: действительно ли они всегда начинают LZMA2-поток folder'а
  с reset-dict (по формату — да; но декодер этого не требует, и B1 воспроизводится на
  сконструированном входе).
- Точный текст предупреждений компилятора при nullable-передачах (m3) — сборка не запускалась.

---

## 7. Условия, при которых merge допустим

1. Исправлен **B1** (вариант A или B выше) и добавлены обязательные регресс-тесты: holder + folder 2
   с первым чанком `0xC0` (и `0x02`) → не `Finished`/не вывод из folder 1; паритет с маршрутом без
   holder. После правки — полный `dotnet test` зелёный (прогон выполняет владелец/тимлид, не
   ревьюер).
2. Принято и зафиксировано решение по **M1**: либо обнуление оставляется осознанно (с записью
   остаточной стоимости ~512 МиБ memset на извлечение в план/отчёт и проверкой времени на P4), либо
   `clearDictionary: false` выносится в отдельный ревью-шаг (не смешивать с этой правкой без
   согласования плана).
3. Закрыты/учтены MINOR по усмотрению владельца; желательно до merge: m1 (доккомментарий), m2
   (отчёт), m6 (тест RES-003), m5 (усиление теста прогресса).
4. Выполнен P4 на свободной машине: alloc ≤ target, время min/median не хуже шума (с учётом M1),
   пик WorkingSet не вырос, 0 расхождений SHA-256.
5. Merge — только явной командой владельца; ревьюер не мержит и не коммитит.
