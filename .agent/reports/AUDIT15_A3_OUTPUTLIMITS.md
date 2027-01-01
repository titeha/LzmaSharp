# AUDIT-15 A3 — отчёт: пределы фактического вывода ZIP / Deflate / BZip2

**Роль:** независимый аудитор (read-only: код, тесты, конфиги не изменялись; единственный созданный файл — этот отчёт).
**Репозиторий:** `W:\Projects\Windows\LzmaSharp`, ветка `main`, рабочее дерево `1b208a6` (поверх `c78f821` только доки A1–A5; аудит-диапазон `cbdd4f3..c78f821`).
**Пакет задания:** `.agent/reports/AUDIT15_A3_REVIEW_PACKET.md`.

---

```text
VERDICT: APPROVE_WITH_FINDINGS
```

BLOCKING: нет.

MAJOR:
1. **Публичный `BZip2Decoder.Decode` остаётся без предела вывода** (`src/Lzma.Core/BZip2/BZip2Decoder.cs:50` → `new Worker(input, long.MaxValue)`). Предел SEC-012b/c действует только на внутреннем 7z-маршруте (`DecodeBounded` из `SevenZipFolderDecoder.cs:797`). Прямой вызов публичного API на недоверенном BZip2 по-прежнему не ограничен по фактическому выводу: блок ≤ 900 000 байт после обратного BWT/RLE1 даёт до ~259× выхода, поток может содержать много блоков → рост `_out` до исчерпания памяти процесса. Поведение предсуществующее и оставлено осознанно по спеке (`SEC012B_SPEC_PACK.md` §4: «публичный Decode поведения не меняет»), но это не отражено как известное ограничение в `docs/SDL.md`/README, а в пакете прямо задан вопрос «не является ли это точкой отказа». Для релиза требуется либо честная запись ограничения в документацию, либо публичная перегрузка с пределом/отдельный код отказа.

MINOR:
1. **Рассинхрон определения каталога между предпроходом и основным циклом** `ZipReader` (`ZipReader.cs:207` против `:118` + `:276`). `SumDeclaredSizes` считает запись каталогом по сырому последнему байту `'/'`, а основной цикл — по `name.EndsWith('/')` после `DecodeName`, который заменяет `'\\'` на `'/'`. Запись с сырым именем, оканчивающимся на `'\\'`, предпроход считает файлом (и включает её размеры в `packedTotal`/`declaredTotal`), а основной цикл пропускает как каталог. Обхода нет (только завышение, fail-closed), но легитимный архив с таким каталогом и крупными заявленными размерами может получить `NotSupported` вместо `Ok`. Плюс дублирование разбора записи центрального каталога в двух местах (`:96-116` и `:196-216`) — уже давшее расхождение.
2. **Целочисленное переполнение `int pos` в разборе центрального каталога** (`ZipReader.cs:192,202,216` — новые строки; аналогично предсуществующие `:93,112,116`). При длине архива, близкой к `int.MaxValue`, `pos + 46`, `pos + 46 + nameLen` или `pos += 46 + nameLen + extraLen + commentLen` могут уйти в отрицательное значение; тогда проверка `pos + 46 > archive.Length` ложна и `archive.Slice(pos, 4)` бросает `ArgumentOutOfRangeException` наружу из публичного `ZipReader.Read` вместо `InvalidData`. Воспроизведение требует ~2 ГиБ входа; вывод сделан чтением, не прогоном.
3. **`BZip2Decoder.Emit`: сужение `long → int` без проверки** (`BZip2Decoder.cs:197-207`). Комментарий утверждает, что арифметика в `long` спасает от переполнения `_out.Length * 2`, но финальный каст `(int)next` не защищён: при `_maxOutputBytes > int.MaxValue` (публичный `Decode` с `long.MaxValue`, а также тестовый вызов `DecodeBounded(..., long.MaxValue, ...)`) на длине буфера 2^30 `next = 2^31`, клампа нет, `(int)next` отрицателен → `Array.Resize` бросает `ArgumentOutOfRangeException`, не перехваченное ни `Decode`, ни `DecodeBounded`. Продовый 7z-путь не затронут (`expectedUnpackSize` — `int`, предел ≤ `int.MaxValue`). Класс дефекта предсуществующий (раньше переполнялось `int`-умножение), но новая формулировка «исправлено» неточна.
4. **`SevenZipArchiveDecoder`: ошибка закрытия теряется на ветке overflow** (`SevenZipArchiveDecoder.cs:1313-1318` против `:1348-1349`). `return InvalidData` внутри `catch (SubstreamRoutingOverflowException)` исполняется после `finally` с `routing?.Dispose()`, но минует последующую проверку `routing.CloseError is not null → InternalError`. Если закрытие владеемого staged-потока на этой ветке бросит, ошибка попадёт только в `CloseError` и будет проигнорирована; результат остаётся `InvalidData`, публикации нет, откат выполняет журнал. Несоответствие комментарию/политике R5 («ошибка закрытия → InternalError»).
5. **Формулировка SEC-017b в коде точнее, чем «не поднимает планку»** (`ZipReader.cs:76-83`). Кламп `packedTotal = min(sum compSize, archive.Length)` действительно закрывает сценарий спеки (архив ~200 байт с поддельным `compSize = 2 МиБ`: планка возвращается к 256 МиБ, отказ `NotSupported` до аллокаций; регрессия `Read_ForgedCompSize_DoesNotRaiseTotalLimit` зелёная). Но для архива физической длины от ~248 КиБ до ~1 МиБ поддельный `compSize` (в пределах длины архива) всё ещё поднимает планку от нижней 256 МиБ до `min(1 ГиБ, 1032 × archive.Length)` — например, архив 1 МиБ даёт 1 ГиБ. Это не превышает того, что мог бы дать легитимный архив той же физической длины по принятой политике 1032×/Cap, то есть обходом политики не является, но описание «суммарная планка больше не поднимается поддельным compSize» неточно: планка привязана к длине архива, а не к проверенным packed-данным.
6. **Документация не синхронизирована с SEC-017b и публичным BZip2.** `docs/SDL.md:444-451` фиксирует SEC-014/014b/017 (`d77061e`, `6215abc`, `a070f5c`), но не кламп SEC-017b (`1d7953d`). Ограничение публичного `BZip2Decoder.Decode` нигде не описано (SDL говорит только про in-memory маршрут 7z, что формально верно, но граница для публичного API кодека не зафиксирована).
7. **`Crc32WriteStream.Write(byte[], int, int)`** (`ZipStreamExtractor.cs:302-312`) проверяет бюджет до валидации `offset/count` и не делегирует Span-перегрузке: отрицательный `count` даёт `TryWrite(negative) == false` → `OutputLimitExceededException` → `InvalidData` вместо `ArgumentOutOfRangeException`. Внутренний тип, текущие вызовы передают корректные диапазоны — практически не наблюдаемо (INFO/MINOR).

INFO:
- `SubstreamRoutingWriter` default-структура `Segment` (оба `Target`/`Open` = null) даёт NRE в `Write` через `_current!.Write`; фабрика, вернувшая `null`, оставляет `_currentOwned = true` при `_current == null` (для нулевого последнего сегмента `Dispose` поймает NRE в `CloseError`). Оба случая — нарушение внутреннего контракта, из текущих вызовов недостижимы.
- `SumDeclaredSizes` не пропускает записи с `FlagEncrypted`/ZIP64-сентинелами и учитывает их размеры (включая `0xFFFFFFFF` как 4 ГиБ); основной цикл для них возвращает `NotSupported` независимо, классификация результата не меняется.
- Потоковое извлечение ZIP по-прежнему без абсолютного потолка операции (только поэлементный бюджет «фактическое ≤ заявленного» и best-effort pre-flight места) — это задокументировано в `docs/SDL.md:413-419`, не дефект диапазона.
- `C8` даёт ранний останов только для инкрементальных LZMA2-путей; для не-LZMA2 folder'ов потоковый путь сначала декодирует packed-регион в память — честно задокументировано в `docs/SDL.md:329-340`.

---

## Ответы на §3

### 3.1 Остановка на заявленном размере — оба пути

**Обычный deflate (потоковое извлечение).** `ZipStreamExtractor.InflateToFile` (`ZipStreamExtractor.cs:249-279`): на каждый элемент создаётся `ExtractionBudget(entry.UncompressedSize, 1)` (`:257`), файл обёрнут в `Crc32WriteStream` (`:258`). В обеих перегрузках `Write` проверка `budget.TryWrite(count)` идёт **до** `Crc32.Update` и `inner.Write` (`:302-312`, `:314-323`). `TryWrite` — «всё или ничего»: при `count < 0 || count > RemainingBytes` состояние не меняется (`ExtractionBudget.cs:66-73`). Отказ бросает приватный `OutputLimitExceededException` из write-колбэка, прерывая `DeflateDecoder.Decode` (декодер перехватывает только `InvalidDeflateException`, `DeflateDecoder.cs:112,150,188`), и переводится в `InvalidData` (`ZipStreamExtractor.cs:269-272`). Пост-проверки сохранены: `written != entry.UncompressedSize` (`:275-276`) и CRC (`:278`).

**Шифрованный deflate (WinZip-AES).** `ZipStreamExtractor.WriteEncryptedEntry` (`:190-214`): тот же `ExtractionBudget(entry.UncompressedSize, 1)` (`:197`), тот же `Crc32WriteStream` (`:198`), тот же перехват (`:205-207`), проверка `written != entry.UncompressedSize` (`:210-211`). CRC для шифрованных членов по-прежнему не сверяется (`:177-178`), это не изменено диапазоном. Ручной `processed[0] += written` и отчёт после декодирования удалены — прогресс идёт через обёртку (`:195-196`).

**All-or-nothing.** На уровне бюджета — да: отклонённый чанк не меняет счётчик и не пишется в поток. Уже принятые до отказа чанки могут лежать в staged-`.tmp`, но публикации нет, а `StagedExtractionJournal.Rollback` удаляет неопубликованные staged-файлы (проверка `FileExists` перед удалением, `StagedExtractionJournal.cs:263-270`). Для in-memory `ZipReader` состояние вызывающего чистое: `entries = []` в начале (`ZipReader.cs:49`) и присваивается только при успехе (`:169`).

**Store / encrypted Store / streaming — может ли вывод превысить заявленное:**
- обычный Store: `WriteEntry` требует `CompressedSize == UncompressedSize` (`:137-138`) и `CompressedSize ≤ archiveLength - dataStart` (`:125-126`); `CopyStore` пишет ровно `remaining = CompressedSize` (`:225-243`);
- шифрованный Store: сравнение `compressed.Length != entry.UncompressedSize` до `file.Write` (`:181-184`);
- in-memory `ZipReader`: deflate пишет в `new byte[uncompSize]` (`:153`) — буфер ровно заявленного размера, плюс `written != uncompSize` → `InvalidData` (`:154-156`); Store требует `compSize == uncompSize` (`:132-133`).
- Потоковый маршрут не держит весь архив/член в памяти, но поэлементный предел теперь на обоих deflate-путях. Пути, где фактический вывод превышает заявленный, не найдено.

**Дефекты по §3.1:** классификация отказа и границы соблюдены; см. MINOR-7 (порядок проверки аргументов во внутренней обёртке).

### 3.2 Поддельный `compSize` (SEC-017b)

Все места, где `compSize`/`CompressedSize` участвует в вычислении пределов в in-memory `ZipReader`:
1. `SumDeclaredSizes` (`ZipReader.cs:184-218`) суммирует `compSize` в `packedTotal` и `uncompSize` в `declaredTotal` с насыщением (`:212-213`).
2. `packedTotal` клампится длиной архива на месте вызова (`:84-85`).
3. Суммарная планка: `declaredTotal > (options.MaxUnpackBytes ?? GetMaxUnpackBytes(packedTotal, 1032))` (`:88-89`), `GetMaxUnpackBytes = min(Cap 1 ГиБ, max(256 МиБ, amplification × packedLength))` (`SevenZipMemoryPolicy.cs:45-60`, `DeflateMaxAmplification = 1032`, `ZipReader.cs:36`).
4. Поэлементная планка: `uncompSize > int.MaxValue` → `NotSupported` (`:147-148`); `uncompSize > (options.MaxUnpackBytes ?? GetMaxUnpackBytes(compSize, 1032))` (`:150-151`); только после этого `new byte[uncompSize]` (`:153`).

Проверено:
- **Сценарий SEC-017b закрыт.** Архив ~200 байт с поддельными `compSize` теперь даёт `packedTotal ≤ 200` → планка 256 МиБ → суммарный заявленный объём (например, 4 × 256 МиБ) отклоняется `NotSupported` до аллокаций. Регрессия `Read_ForgedCompSize_DoesNotRaiseTotalLimit` проходит (см. прогоны).
- **Перекрывающиеся записи, указывающие на одни локальные данные:** сумма `compSize` > длины архива → клампится до `archive.Length`; завышение устранено тем же клампом.
- **Локальный заголовок vs центральный каталог:** `ZipReader` берёт `compSize`/`uncompSize` только из центрального каталога (`:99-100`) и не сверяет их с размерами локального заголовка. `TryReadLocalData` (`:223-240`) проверяет `dataStart + compSize ≤ archive.Length`, поэтому `compSize` не может превысить длину архива; локальные nameLen/extraLen только сдвигают `dataStart`. Обхода нет. (Несверка размеров локального заголовка с CD — предсуществующее свойство, не предел.)
- **ZIP64:** `ZipReader` отклоняет сентинелы `totalEntries/cdOffset` (`:58-59`) и `compSize/uncompSize/localOffset == 0xFFFFFFFF` (`:109-110`) как `NotSupported`. Предпроход сентинелы не пропускает и суммирует их как 4 ГиБ, но итоговый код тот же (`NotSupported`), только сработает раньше на суммарной планке. Обхода нет.
- **Многотомность:** поля номера диска EOCD в `ZipReader` не проверяются (предсуществующее); это не поднимает пределы — `compSize` всё равно ограничен длиной физического образа. Зафиксировано как INFO.
- **Граница формулировки:** см. MINOR-5 — планка привязана к `archive.Length`, а не к валидированным packed-данным; поддельный `compSize` не может превысить уровень, доступный легитимному архиву той же физической длины по принятой политике, но формулировка в комментарии неточна.

### 3.3 Двойной учёт байтов

Прочитаны все пути записи и подсчёта прогресса:
- **Обычный deflate (streaming):** единственный учёт — `Crc32WriteStream.Report` (`ZipStreamExtractor.cs:325-329`), ручного `processed[0] += written` не было и нет. Подсчёт один раз на чанк.
- **Шифрованный deflate:** ручной `processed[0] += written` и `progress?.Report(...)` после декодирования удалены (`:195-196`), учёт перенесён в `Crc32WriteStream` (`:198`, `:325-329`). Байты считаются один раз на чанк, не дважды; при этом число репортов выросло (по чанкам вместо одного в конце) — это закреплено тестом `C7B`/`C7_EncryptedDeflate_ProgressNotDoubleCounted`.
- **Store (обычный):** `CopyStore` — ручной `processed[0] += read` и `progress?.Report` (`:241-242`), обёртки нет → один раз.
- **Store (шифрованный):** ручной `processed[0] += compressed.Length` и один `Report` (`:185-186`), обёртки нет → один раз.
- **Недоучёта не найдено:** на deflate-путях каждый записанный в `file` байт проходит через `Report`; при отказе бюджета недоучтённые байты не пишутся. На путях Store объём равен заявленному и учитывается полностью.
- **Знаменатель прогресса** `total` считается один раз с SEC-010 guard (`:52-63`): отрицательный размер или переполнение `long` → `InvalidData` до извлечения; сложение заменено на вычитание `total > long.MaxValue - size`, переполнение невозможно.
- **7z:** дифф диапазона в `SevenZipArchiveDecoder.cs` не содержит изменений учёта байтов/прогресса (grep по диффу пуст); `SubstreamRoutingWriter` сам байты не считает (только CRC сегмента). `processedUnpackedBytes += written` после folder'а и `folderProgress` с `processedBefore + lp.BytesWritten` — раздельные фазы (внутри folder'а / после folder'а), двойного счёта нет (предсуществующая схема).

### 3.4 `SubstreamRoutingWriter`

**Что добавляют +220 строк:**
1. C8: флаг `_abortOnOverflow` (`:104,124-129`), внутренний `SubstreamRoutingOverflowException` (`:7-13`), бросок при переполнении раскладки (`:162-174`).
2. C9a: владение сегментами — два конструктора `Segment` (`:65-76` фиксированный `Target` без владения; `:88-97` фабрика `Open` с владением), кэш единственного текущего потока `_current`/`_currentOwned` (`:106-110`), единая точка открытия `EnsureCurrentOpen` (`:243-259`) и закрытия `CloseCurrent` (`:264-279`), ленивое открытие/закрытие в `AdvanceCompletedSegments` (`:210-239`), `Dispose(bool)`-override с идемпотентностью и `CloseError` (`:291-327`), проверка `_disposed` в `Write` (`:154-158`).

**Корректность маршрутизации.**
- `Write` режет буфер по `take = min(buffer.Length, _remaining)` (`:176`), пишет только в `_current`, обновляет CRC и `_remaining`, затем `AdvanceCompletedSegments`. Запись за пределы своего подпотока невозможна: каждый сегмент получает ровно `Length` байт, лишние байты после последнего сегмента не пишутся.
- `AdvanceCompletedSegments` проходит нулевые сегменты итеративно: валидирует CRC завершённого сегмента (`:224-225`), закрывает владеемый поток (`:229`), сдвигает индекс, открывает следующий (`:231-237`). В любой момент открыт максимум один целевой поток; фабрика вызывается ровно один раз на сегмент; нулевой сегмент открывается и закрывается (файл создаётся один раз), его CRC проверяется как CRC пустого (`:201-209`).
- Владение: фиксированный поток (включая общий `Stream.Null` из `SevenZipArchiveDecoder.cs:1292`) не закрывается никогда; закрываются только потоки из фабрики (`CloseCurrent`, `Dispose`). Правило соблюдено.
- Захват замыканий R3 проверен в месте вызова (`SevenZipArchiveDecoder.cs:1284-1289`): `openedPath`, `size`, `hasCrc`, `expectedCrc` — локальные переменные тела цикла, ссылок на `i`/`plan[i]`/`fullPaths[i]` нет. Ошибочного «все фабрики открывают последний путь» нет.
- Журнал: `TrackUnpublishedStaged(stagedPath)` вызывается до фабрики (`:1291`), поэтому откат знает о путях, которые могли не успеть создаться; `Rollback` проверяет существование файла перед удалением.

**Поведение при overflow:** `SizeOverflow = true` выставляется до броска (`:164-171`), декодер прерывается из write-колбэка, вызывающий `SevenZipArchiveDecoder.cs:1300` создаёт писатель с `abortOnOverflow: true` и ловит исключение в `:1313-1318` → `InvalidData`; `finally` (`:1343`) закрывает владеемый staged-поток, публикации нет, откат выполняет журнал. Режим по умолчанию (`abortOnOverflow: false`) сохраняет прежнее молчаливое поведение. Порчи данных нет: сверх сегментов ничего не пишется.

**Новые риски (найдены):**
- ошибка закрытия на ветке overflow теряется (MINOR-4);
- исключения фабрики (например, `IOException` при открытии файла) или `CloseCurrent` распространяются наружу из `Write` → ловятся внешним `catch (IOException)`/`UnauthorizedAccessException` в `ExtractHeaderToDirectory` (`:1505+`) → `InternalError` с откатом; это приемлемая классификация, но отличается от `InvalidData` и не покрыта отдельным тестом в рамках чтения;
- default-`Segment`/фабрика, вернувшая `null` (INFO) — только внутренний контракт.

### 3.5 BZip2 (SEC-012b/c)

- Предел фактического вывода реализован в `Worker` через `_maxOutputBytes` (`BZip2Decoder.cs:178,183-187`): `Emit` при заполнении буфера сначала проверяет `_outLen >= _maxOutputBytes` → `OutputLimitExceededException` (`:191-195`), затем ограниченное удвоение (`:197-207`).
- `DecodeBounded` (`:78-107`) перехватывает `OutputLimitExceededException` → `output = []`, `BZip2DecodeResult.InvalidData`; публичный enum не расширен; пост-проверка `output.Length != expectedUnpackSize` в `SevenZipFolderDecoder.cs:799-800` сохранена.
- **Маршрут, где предел активен:** единственный производственный вызов — `SevenZipFolderDecoder.cs:797` (`TryDecodeBZip2Coder`), т.е. 7z in-memory конвейер (включая `DecodeNonLzma2FolderFromStream` → `DecodeFolderToArray`, инспекцию заголовка с BZip2-coder'ом). `expectedUnpackSize` — `int`, заявленный размер уже проверен политикой RES-002 выше по потоку (`SevenZipFolderDecoder.cs:467,1513`), поэтому предел представим.
- **Регрессия SEC-012c исправлена:** `ComputeStartCapacity` (`:128-149`) считает в `long`, при `> int.MaxValue` возвращает `maxBlock` (а не отрицательное/нулевое значение); `new byte[0]` больше не возникает на больших входах публичного `Decode`; нулевой предел (`maxOutputBytes = 0`) даёт `Emit`-отказ на первом байте (`:194`). Внутренний тестовый вызов `DecodeBounded(..., long.MaxValue, ...)` (`SevenZipFolderDecoderBzip2.Tests.cs:213`) проходит.
- **Публичный `Decode`:** `Worker(input, long.MaxValue)` (`:50`) — предел осознанно не активен (`SEC012B_SPEC_PACK.md` §4; комментарий `:177`). Это остаётся точкой отказа для прямого потребителя публичного API: недоверенный поток может раздуть `_out` до исчерпания памяти, а на границе ~1 ГиБ дополнительно возможен неперехваченный `ArgumentOutOfRangeException` из-за сужения `(int)next` (MINOR-3). В документации это ограничение не зафиксировано (MINOR-6).

### 3.6 НОВЫЕ дефекты диапазона (переполнения, знак, враждебные входы, классификация, порядок проверок)

- **Переполнения при суммировании размеров:** `ZipStreamExtractor` SEC-010 — корректно (проверка `size < 0` и вычитание из `long.MaxValue`, `:52-63`). `ZipReader.SumDeclaredSizes` — насыщение `compSize > long.MaxValue - packedTotal` (`:212-213`), `compSize`/`uncompSize` — `uint`, продвижение в `long` безопасно. `SevenZipArchiveDecoder` `totalUnpackedBytes` — насыщение (`:1223-1226`), в диапазоне не менялось.
- **Знаковые сравнения:** `uncompSize > int.MaxValue` (`ZipReader.cs:147`) — `uint` против `int` сравниваются как `long`, корректно; `uncompSize > (long) limit` (`:150`) — корректно; `packedTotal > archive.Length` (`:84`) — `long` против `int`, корректно; `dataStart + compSize > archive.Length` (`:235`) — `long`, корректно. `ExtractionBudget.TryWrite` отсекает `count < 0` (`:68`).
- **Враждебные ZIP:** `new byte[uncompSize]` только после guard'ов `int.MaxValue` и политики (`:147-153`); суммарный pre-pass до аллокаций (`:74-89`); `List<ZipEntry>(totalEntries)` ≤ 65535. Найдены MINOR-1 (рассинхрон каталога), MINOR-2 (`int pos` overflow на ~2 ГиБ), MINOR-5 (неточность формулировки SEC-017b).
- **Враждебный BZip2:** границы таблиц формата соблюдены (block ≤ 900k, проверки `nblock + runLength > maxBlock`, `origPtr`, `nInUse`, `numGroups`, `numSelectors` — предсуществующие); `_out` ограничен на 7z-пути; на публичном пути без предела (MAJOR-1), сужение `(int)next` (MINOR-3). `ComputeStartCapacity`: при `inputLength * 4 > int.MaxValue` и ограниченном пределе возвращает `maxBlock`, стартовая аллокация ≤ 900k — регрессия SEC-012c закрыта.
- **Враждебный 7z / SubstreamRoutingWriter:** запись ограничена сегментами; overflow прерывает декодер; новые риски — MINOR-4 и INFO. `Dispose` идемпотентен и не бросает; вызов через `Stream`-ссылку закрывает владеемый файл (override `Dispose(bool)`, а не новый `Dispose()`), что подтверждено существующей регрессией `C9A_DisposeThroughStreamReference_ClosesOwnedTarget`.
- **Классификация отказов:** сохранена (`InvalidData` для превышения вывода/размера, `NotSupported` для политики/неподдержанных ZIP64/шифрования). Единственный нюанс — при слишком большом валидном префиксе с последующей структурно битой записью CD предпроход даёт `NotSupported` раньше, чем основной цикл дал бы `InvalidData`; это fail-closed и не ухудшает защиту (INFO).
- **Применение предела после аллокации/записи:** в ZIP in-memory — до `new byte[uncompSize]`; в ZIP streaming — до `inner.Write` каждого чанка (staged-файл создаётся до проверки метода/размеров, но это существующий порядок, публикации нет); в BZip2 7z — до роста/записи `_out`; в SubstreamRoutingWriter — на границе сегмента до записи лишнего байта.

---

## Что проверено чтением; что прогонами

**Чтением:** весь перечисленный в §1 код и дифф `cbdd4f3..c78f821` по шести файлам scope, `ExtractionBudget`, `SevenZipMemoryPolicy`, места вызова `DecodeBounded` и `SubstreamRoutingWriter`, `StagedExtractionJournal.Rollback`, спеки C7/C8/SEC-012B/SEC-017B, `docs/SDL.md` (разделы ZIP/7z/SEC-012/014/017), тесты `ZipReader.Tests.cs`, `ZipStreamExtractor.Tests.cs`, `SubstreamRoutingWriter.Tests.cs`, `SevenZipFolderDecoderBzip2.Tests.cs`, `SevenZipArchiveDecoderExtractFromStream.Tests.cs`.

**Прогонами (Windows, .NET SDK 10.0.112, конфигурация Release):**

```text
$ dotnet build src/Lzma.Core/Lzma.Core.csproj -c Release
Сборка успешно завершена. Предупреждений: 0, Ошибок: 0.

$ dotnet build tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release
Сборка успешно завершена. Предупреждений: 0, Ошибок: 0.

$ dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
    --filter "FullyQualifiedName~ZipReader|FullyQualifiedName~ZipStreamExtractor|FullyQualifiedName~BZip2|FullyQualifiedName~SubstreamRoutingWriter|FullyQualifiedName~SevenZipFolderDecoderBzip2|FullyQualifiedName~ZipStreamEncryption|FullyQualifiedName~ZipReadOptions"
Пройден!: не пройдено 0, пройдено 121, пропущено 0, всего 121.

$ dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
    --filter "FullyQualifiedName~ZipExtract|FullyQualifiedName~SevenZipArchiveDecoderExtractFromStream|FullyQualifiedName~SevenZipFolderDecoder|FullyQualifiedName~SevenZipArchiveDecoderExtractionPlan|FullyQualifiedName~ZipStreamReader|FullyQualifiedName~WinZipAes"
Пройден!: не пройдено 0, пройдено 369, пропущено 0, всего 369.
(Фильтры пересекаются по SevenZipFolderDecoderBzip2, суммы не складываются.)

$ dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
Пройден!: не пройдено 0, пройдено 2019, пропущено 5, всего 2024.
```

Полный прогон совпадает с заявленным в пакете baseline (2019/0/5). Код/тесты/конфиги не изменялись; создан только этот отчёт.

## ЧТО НЕ ПРОВЕРЕНО и почему

- **Публичный BZip2 bomb измерением.** Не конструировал поток-бомбу и не измерял фактические аллокации/поведение на >1 ГиБ выхода: MAJOR-1 и MINOR-3 подтверждены чтением кода (предел передан как `long.MaxValue`, `(int)next` без проверки), не прогоном; большие аллокации в аудите не воспроизводились.
- **ZipReader overflow на ~2 ГиБ архиве.** MINOR-2 выведен из арифметики `int pos`; воспроизведение требует ~2 ГиБ входа, не выполнялось.
- **Рассинхрон каталога (`\\` в конце имени).** MINOR-1 подтверждён чтением кода (`DecodeName` заменяет `'\\'` на `'/'`, предпроход смотрит сырой байт); фикстуру не собирал.
- **Многотомные ZIP и ZIP64-враждебные фикстуры** — только чтение кода; отдельных прогонов нет.
- **Другие ОС (Linux/macOS)** — прогоны только на Windows; CI на `c78f821` по данным пакета зелёный на трёх ОС, самостоятельно не проверялся.
- **Fuzzing, бенчмарки, измерение пика памяти** — не проводились (не требовались пакетом).
- **`Lzma.Ui.Tests`** — не запускались (вне scope A3; пакет требует только релевантные проверки, полный Core-прогон выполнен).

## Условия допустимости релиза с точки зрения этой части

1. BLOCKING-дефектов в пределах фактического вывода ZIP/Deflate/BZip2 и в `SubstreamRoutingWriter` не выявлено; существующие регрессии C7/C8/C9A/SEC-012b/c/SEC-014/017/017b зелёные (полный прогон 2019/0/5).
2. **До релиза (или одновременно с релизными нотами):** зафиксировать в `docs/SDL.md`/README остаточные ограничения: (а) публичный `BZip2Decoder.Decode` не ограничен по фактическому выводу (MAJOR-1); (б) SEC-017b — планка in-memory ZIP выводится из длины архива, а не из валидированных packed-данных (MINOR-5/6). Без этой записи формулировки о «закрытом SEC-012» для публичного API будут неполными.
3. **Желательно отдельными шагами (не блокируют A3):** MINOR-2 (переполнение `int pos` в разборе CD — заменить сложение на вычитание/проверку границы, как в SEC-010), MINOR-1 (единый разбор записи CD или единое правило каталога), MINOR-3 (проверка `next > int.MaxValue` в `Emit`), MINOR-4 (`CloseError` на ветке overflow), MINOR-7 (валидация аргументов в `Crc32WriteStream`).
4. Заявления «атомарно / без риска / SEC-012 закрыт для всех API» без учёта пунктов 2–3 запрещены (AGENTS.md §9).
