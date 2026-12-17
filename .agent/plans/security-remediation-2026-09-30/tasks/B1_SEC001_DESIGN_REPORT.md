# B1 — Design контракта SEC-001 (транзакционное извлечение)

> Read-only security design. Production-код и тесты не изменяются, commit не создаётся.
> Уровень гарантии утверждён владельцем (2026-10-12, Q10 = а) и здесь **не пересматривается**:
> per-file staging + публикация после проверки размера/CRC/HMAC + whole-operation rollback
> с восстановлением прежних байт.

## 0. СТАТУС

- **Статус:** ГОТОВ (read-only security design; production/тесты не изменены, commit не создан).
- **База:** ветка `fix/sec002-multivolume-transaction`, HEAD `009f2f5`
  (`009f2f5f2d68a9dcbcc515e284c6e189339569b9`), worktree clean на начало и на конец (кроме нового
  отчёта).
- **Сверка spec-pack:** все `file:line` из §3 перепроверены на фактическом коде и совпадают
  (итоговая карта — в разделе 1). Расхождений, требующих `BLOCKED`, нет.
- **Уровень гарантии не пересматривается:** per-file staging + публикация после проверки
  размера/CRC/HMAC + whole-operation rollback с восстановлением прежних байт (Q10 = а).
- **Заполненные разделы:** 0, 1, 2, 3, 4, 5, 6, 7, 8 — все восемь разделов задания.

## 1. Карта маршрутов извлечения (точки первой мутации конечного пути)

Сходимость overload-ов (сверено на HEAD `009f2f5`):

- Все `SevenZipArchiveDecoder.ExtractToDirectory(ReadOnlySpan<byte>, …)`
  (`SevenZipArchiveDecoder.cs:710`, `:723`, `:737`, `:751`) сходятся в полный overload `:751`,
  который читает header и вызывает общее ядро `ExtractHeaderToDirectory` (`:811`).
- `SevenZipArchiveDecoder.ExtractToDirectoryFromStream(Stream, …)` (`:1363`) читает header через
  `SevenZipArchiveStreamReader.ReadHeader` и вызывает то же ядро `ExtractHeaderToDirectory` (`:811`).
- `ZipExtractor.ExtractToDirectory(IReadOnlyList<ZipEntry>, …)` (`ZipExtractor.cs:26`)
  и `ZipStreamExtractor.ExtractToDirectory(Stream, …)` (`ZipStreamExtractor.cs:33`)
  оба идут через общее ядро `ZipExtractor.ExtractCore` (`ZipExtractor.cs:55`).

Таблица маршрутов (точка первой мутации **назначения** — конечного пути файла; отдельно
указана предшествующая мутация атрибутов существующего файла):

| Маршрут | Вход | Первая мутация содержимого конечного файла | Предшествующая мутация атрибутов |
|---|---|---|---|
| ZIP in-memory | `ZipExtractor.ExtractToDirectory(entries, …)` | `ZipExtractor.cs:42` (`File.WriteAllBytes(fullPath, entries[i].Bytes)`, вызывается через делегат `writeAt` на `:175`) | `ZipExtractor.cs:163` → `SevenZipArchiveDecoder.SafeExtraction.cs:33` (`File.SetAttributes(…, Normal)`) |
| ZIP stream (Store/Deflate/AES) | `ZipStreamExtractor.ExtractToDirectory(archive, …)` | `ZipStreamExtractor.cs:97` (`new FileStream(fullPath, FileMode.Create, FileAccess.Write)`) | `ZipExtractor.cs:163` (общее ядро) |
| 7z span (все overload-ы) | `SevenZipArchiveDecoder.ExtractToDirectory(span, …)` | `SevenZipArchiveDecoder.cs:1098` (пустые файлы), `:1146` (data-файлы) | `SevenZipArchiveDecoder.cs:1091` |
| 7z stream | `SevenZipArchiveDecoder.ExtractToDirectoryFromStream(Stream, …)` | те же `:1098` / `:1146` (общее ядро) | `:1091` |
| Частичное извлечение (`shouldExtract`) | те же 7z-входы с `shouldExtract != null` | для выбранных — те же `:1098` / `:1146`; для невыбранных подпотоков — `Stream.Null` (`:1153`), дисковой мутации нет | `:1091` (только для выбранных) |

Уточнения:

- `SevenZipArchiveDecoder.cs:1098` — `File.WriteAllBytes(fullPath, [])` для `ExtractEntryKind.EmptyFile`
  (пустые файлы создаются сразу, ДО потоковой записи data-файлов).
- `SevenZipArchiveDecoder.cs:1146–1148` — `new FileStream(fullPaths[i], FileMode.Create, FileAccess.Write)`
  + `openStreams.Add(fs)` + `createdFiles.Add(fullPaths[i])`: data-файлы folder-а открываются на запись
  ДО декодирования/проверки folder-а.
- `ZipExtractor.cs:172` (`createdFiles.Add(fullPath)`) и `:188` (откат `File.Delete`) — журнал
  «созданного» и откат удалением; прежние байты при этом НЕ восстанавливаются.
- `SevenZipArchiveDecoder.cs:1199–1211` — тот же откат удалением для 7z.
- Невыбранный подпоток (частичное извлечение) маршрутизируется в `Stream.Null`
  (`SevenZipArchiveDecoder.cs:1153`); соответствующий конечный файл на диске не создаётся.

## 2. Точки отказа на каждом маршруте

### 2.1 ZIP in-memory (`ZipExtractor.ExtractToDirectory`)

Данные уже распакованы (`ZipEntry.Bytes`), поэтому на этапе извлечения нет проверок
пароля/HMAC/CRC/размера — они были пройдены при чтении архива. Точки отказа здесь — только I/O
и отмена:

- `File.WriteAllBytes` (через делегат `writeAt`, `ZipExtractor.cs:42`): `IOException` (диск полон,
  нет доступа, устройство), `UnauthorizedAccessException`, `NotSupportedException`, `ArgumentException`
  (битый путь — практически исключён предварительной валидацией путей `:92–99`).
- `OperationCanceledException` — кооперативная проверка между элементами (`ZipExtractor.cs:133`).
- Отказ `Directory.CreateDirectory` в `CreateDirsTracked` (`ZipExtractor.cs:112–127`).
- Отказ `TryPrepareExistingFileForOverwrite` (`:163` → `SafeExtraction.cs:29–47`) — текущая
  преждевременная мутация атрибутов; в целевом контракте устраняется.

Отказ ловится на границе `ExtractCore` (`:206–213`) и возвращается как `ZipExtractResult.IOError`;
`OperationCanceledException` пробрасывается как есть (`:202–204`).

### 2.2 ZIP stream (`ZipStreamExtractor.ExtractToDirectory`)

Все точки — на пути `WriteEntry` → `WriteEncryptedEntry` / `CopyStore` / `InflateToFile`:

- Неверный пароль: `WriteEncryptedEntry` — `password is null` → `WrongPassword`
  (`ZipStreamExtractor.cs:122–123`); `WinZipAesMember.TryDecrypt` → `WrongPassword` (`:139–140`).
- Повреждённый шифрованный член (HMAC/tag/структура): `TryDecrypt` → `!= Ok` → `InvalidData`
  (`:141–142`).
- Размер шифрованного члена > `int.MaxValue`: `InvalidData` (`:125–126`).
- Store: `CompressedSize != UncompressedSize` → `InvalidData` (`:104–105`); CRC несовпадение →
  `InvalidData` (`:197`).
- Deflate: `DeflateDecoder.Decode` `!= Ok` или `written != entry.UncompressedSize` → `InvalidData`
  (`:220–221`); CRC несовпадение → `InvalidData` (`:223`).
- AES-Deflate: `written != UncompressedSize` → `InvalidData` (`:160–161`).
- `EndOfStreamException` при чтении локального заголовка (`:80–82`) и тела члена (`:133`, `:215`).
- Отказ `Write`/`Flush`/`Dispose` выходного `FileStream` (`:97`) — `IOException` (в т.ч. от
  `Crc32WriteStream.Write`).
- `OperationCanceledException` в цикле Store-копирования (`:182`).
- Неподдерживаемый метод (прочие значения `entry.Method`) → `InvalidData` (`:113`).

Граница ошибок — общее ядро `ExtractCore` (те же `ZipExtractor.cs:201–211`).

### 2.3 7z span и stream (общее ядро `ExtractHeaderToDirectory`)

- Неверный пароль / неверный тег AES: всплывает из `SevenZipFolderDecoder.DecodeFolderToStream` /
  `DecodeFolderStreamToStream` как `SevenZipFolderDecodeResult != Ok`; ядро маппит в
  `InvalidData`/`NotSupported`/`InternalError` (`SevenZipArchiveDecoder.cs:1170–1175`).
- CRC folder-а/подпотока: `routing.CrcMismatch` (`:1178`).
- Несовпадение раскладки/размеров: `routing.SizeOverflow` или `!routing.IsComplete` (`:1178`).
- `written` (число распакованных байт folder-а) — используется для прогресса, но
  корректность раскладки гарантируется `SubstreamRoutingWriter`; сам `written` не сверяется с
  суммой размеров напрямую (это делает `IsComplete`).
- Отказ `Write` в `SubstreamRoutingWriter` (`SubstreamRoutingWriter.cs:80`) — `IOException`, прозрачно пробрасывается из `FileStream` временного файла.
- Отказ `Dispose` `FileStream` в `finally` (`SevenZipArchiveDecoder.cs:1185–1188`).
- `OperationCanceledException` — между folder-ами (`:1123`).
- Битые FILETIME в метаданных — до записи, `InvalidData` (`:895–901`);
  `DateTime.FromFileTimeUtc` → `ArgumentOutOfRangeException` → `InvalidData` (`:1235`, `:1237–1239` и анал.).
- Отказ применения метаданных (`SetCreationTimeUtc`/`SetLastAccessTimeUtc`/`SetLastWriteTimeUtc`/
  `SetAttributes`) — **best-effort**, НЕ валит извлечение (`:1244–1248`, `:1273–1277`, `:1305–1309`,
  `:1324–1328`); отказ здесь не является точкой отката в текущем коде.
- Граница ошибок `ExtractHeaderToDirectory`: `IOException`/`UnauthorizedAccessException` →
  `InternalError` (`:1336–1342`); `ArgumentException`/`NotSupportedException` → `InvalidData`
  (`:1344–1350`).

> Важно: в целевом контракте точка первой мутации сдвигается — сначала запись во временный файл
> (staging), затем проверка, затем публикация. Перечисленные выше точки отказа происходят на этапе
> staging, поэтому конечный путь остаётся нетронутым до публикации (см. §3).

## 3. Решения по пяти вопросам (ядро design)

Уровень гарантии (утверждён): **per-file staging + публикация после проверки +
whole-operation rollback с восстановлением прежних байт**. Ниже — как это реализуется на каждом
маршруте и ответы на пять вопросов §5.3.

### 3.1 Общая модель (единая для ZIP и 7z)

Каждый вызов извлечения — одна операция с одним операционным журналом (lifetime = вызов,
one-shot, как `StagedVolumeSet`). Журнал различает:

- `CreatedNew` — конечного файла не было; публикация создаёт его;
- `Replaced` — конечный файл был; перед публикацией он переносится в backup
  `{fullPath}.{guid:N}.bak` (сохраняя байты и атрибуты);
- `CreatedDir` — каталог создан операцией;
- `AttributesChanged` — резервный вид (см. §3.3): исходное значение атрибутов для случая,
  когда без снятия атрибута не обойтись.

Фазы операции (терминология согласована с `StagedVolumeSet`/`StagedDestination`):

1. **Plan/validate** (без мутации конечных путей) — вся существующая предварительная валидация
   путей/дубликатов/иерархии/конфликтов ФС остаётся как есть.
2. **Stage** — каждый выходной файл пишется во временный путь
   `{fullPath}.{guid:N}.extract.tmp` в том же каталоге; каталоги-родители создаются (журнал
   `CreatedDir`); проверка размера/CRC/HMAC происходит здесь, до публикации.
3. **Publish** — после успешной проверки и закрытия выходного потока: при наличии прежнего файла
   выполняется backup (`File.Move(final → bak)`), затем `File.Move(tmp → final)`; журнал
   `CreatedNew`/`Replaced`.
4. **Commit point** — после успешной публикации всех файлов.
5. **Cleanup** — best-effort удаление оставшихся tmp/bak; отказ cleanup не отменяет успех
   (семантика `StagedVolumeSet` M4B).

**Откат при контролируемом отказе** (`IOException`/`UnauthorizedAccessException`/
`OperationCanceledException`/отрицательный результат):

- удалить опубликованные `CreatedNew` файлы (в обратном порядке);
- восстановить `Replaced`: удалить опубликованный новый файл, затем `File.Move(bak → final)`
  (байты и атрибуты переносятся вместе с файлом);
- удалить неопубликованные tmp;
- удалить `CreatedDir` в обратном порядке;
- восстановить `AttributesChanged` (если применялся fallback §3.3).

Каждый элемент отката — per-item catch; ошибки агрегируются (образец — `RestoreBackups` и
`RollbackPublish` в `StagedVolumeSet.cs`); первичное исключение/результат сохраняется первым.
Файл, существовавший до операции и не имеющий backup, не удаляется ни в одном сценарии.

### 3.2 Вопрос 1 — реализация уровня на каждом маршруте + отказ N-го после публикации N−1

- **ZIP in-memory:** делегат `writeAt` меняет смысл — пишет в tmp (а не в `fullPath`). После
  возврата `Ok` ядро публикует tmp→final (backup-first при `overwrite=true`). Проверок размера/CRC
  на этапе извлечения нет (данные уже в памяти), поэтому «проверка перед публикацией» здесь
  тривиальна — успешная запись tmp. Точка `ZipExtractor.cs:42` больше не пишет в конечный путь.
- **ZIP stream:** `ZipStreamExtractor.WriteEntry` открывает `FileStream` на **tmp** (устраняется
  `ZipStreamExtractor.cs:97` как обрезание конечного файла). `WriteEncryptedEntry`/`CopyStore`/
  `InflateToFile` пишут и проверяют пароль/HMAC/CRC/размер в tmp; публикация — только после
  успешного возврата и `Dispose` потока tmp.
- **7z span/stream:** data-файлы folder-а открываются на **tmp** (устраняется
  `SevenZipArchiveDecoder.cs:1146`). Публикация folder-а — только после
  `decodeFolder == Ok` и `routing.IsComplete && !routing.SizeOverflow && !routing.CrcMismatch`
  и `Dispose` всех tmp-потоков folder-а. См. §3.4 (вопрос 2).
- **Частичное извлечение (`shouldExtract`):** невыбранные подпотоки остаются `Stream.Null`
  (`:1153`), их конечные пути не создаются и не публикуются; выбранные проходят staging/publish,
  как выше.

**Отказ N-го члена после успешной публикации N−1:** это whole-operation rollback. Первые N−1
опубликованных файла уже занесены в журнал как `CreatedNew`/`Replaced`; при отказе N-го они
откатываются по журналу (новые удаляются, заменённые восстанавливаются из `.bak`). Итог: прежние
байты всех N файлов восстановлены, операция возвращает первичный отрицательный результат
(`WrongPassword`/`InvalidData`/`IOError`/`InternalError`) и **не сообщает успех** при частичном
восстановлении. Это не per-file-фиксация: опубликованные файлы не остаются «как есть».

### 3.3 Вопрос 3 — ReadOnly/атрибуты прежнего файла на Windows

Текущая проблема: `TryPrepareExistingFileForOverwrite` (`SafeExtraction.cs:29–47`) снимает
атрибуты (`File.SetAttributes(…, Normal)`) ДО успеха операции; при отказе исходные атрибуты теряются.

Решение — **backup-first через rename**, который не требует снятия атрибутов в общем случае:

1. Публикация заменяемого файла идёт в два переноса: сначала `File.Move(final → bak)`
   (переименование, атрибуты, включая ReadOnly, переносятся вместе с файлом), затем
   `File.Move(tmp → final)` (конечный путь уже свободен — перенос на несуществующее имя).
   Мы **никогда не перезаписываем read-only файл на месте** и не мутируем его атрибуты до успеха.
2. При откате `Replaced`: `File.Delete(final)` (новый опубликованный файл) →
   `File.Move(bak → final)` — восстанавливает и байты, и исходные атрибуты.
3. При успехе атрибуты/метаданные архива применяются существующей логикой
   (`SevenZipArchiveDecoder.cs:1216–1332`), в т.ч. `File.SetAttributes(fullPath, attrs)` (`:1327`).

Платформенная оговорка (честно, без заявления кроссплатформенности):

- Поведение `File.Move` для read-only источника на Windows/Linux/macOS должно быть подтверждено
  capability-probe в B6/B9 (см. §6, риск B6). Существующий тест
  `SevenZipReal7zExtractOverwriteReadOnly.Tests.cs` фиксирует, что ReadOnly блокирует перезапись
  только на Windows, а на POSIX успех rename определяется правами каталога.
- **Fallback:** если на какой-то платформе `File.Move(final → bak)` отказывается работать с
  read-only источником, то перед переносом снять атрибут, записав исходное значение в журнал
  `AttributesChanged`, и восстановить его при откате. `AttributesChanged` оставлен в журнале именно
  для этого fallback-а; в основном пути (rename без снятия атрибутов) он не порождается.
- `TryPrepareExistingFileForOverwrite` становится не нужен для staged-пути. Его удаление/перевод в
  неиспользуемое — правка internal-кода, выполняется в B6 в пределах allowlist (публичная
  сигнатура не меняется; метод уже `internal`).

### 3.4 Вопрос 2 — где именно staging для 7z (folder → несколько файлов)

Folder декодируется сразу в несколько подпотоков через `openStreams` + `SubstreamRoutingWriter`
(`SevenZipArchiveDecoder.cs:1121–1190`). Поэтому публикация **не** может быть per-file внутри folder-а:
пока folder не дораскодирован и его `routing` не проверен, ни один его файл не гарантирован корректен.

Решение:

1. Для каждого выбранного data-файла folder-а создаётся `FileStream` на **tmp-пути** (не на
   `fullPaths[i]`); tmp-пути заносятся в per-folder список и в операционный журнал как
   «staged, не опубликовано».
2. `SubstreamRoutingWriter` строится над этими tmp-потоками (невыбранные — `Stream.Null`).
3. После `decodeFolder` проверяется `fr == Ok` и
   `routing.IsComplete && !routing.SizeOverflow && !routing.CrcMismatch` (`:1170–1178`).
4. Потоки `Dispose` в `finally` (`:1185–1188`) — **до** публикации (на Windows нельзя
   переносить открытый файл).
5. Только после шагов 3–4 все tmp-файлы folder-а публикуются (backup-first → move). Если проверка
   не прошла — `return` отрицательного результата, общий откат удаляет tmp (и уже опубликованные
   файлы предыдущих folder-ов откатываются по журналу).

Итог: для folder-а из нескольких файлов публикация откладывается до валидности всего folder-а.

### 3.5 Вопрос 4 — пустые файлы и каталоги

- **Каталоги:** создаются на этапе stage (они нужны как родители для tmp-файлов), журналируются
  `CreatedDir`, откатываются удалением в обратном порядке. Здесь «прежних байт» нет — существующий
  каталог операция не трогает (конфликт «каталог на месте файла» отсекается заранее).
- **Пустые файлы (`ExtractEntryKind.EmptyFile`, `:1098`):** больше не создаются сразу в конечный
  путь. У пустого файла нет данных для проверки — его empty-stream CRC уже проверен на этапе
  построения плана (`SevenZipArchiveDecoder.ExtractionPlan.cs:163–170`). Поэтому пустой файл
  публикуется в фазе publish: при `overwrite=true` — backup-first, затем создание пустого конечного
  файла (`File.WriteAllBytes(final, [])` или `File.Create`); при новом — просто создание. Журнал
  `CreatedNew`/`Replaced` одинаков с data-файлами. Отдельный tmp для нулевого файла не нужен.

### 3.6 Вопрос 5 — общий internal-helper или минимальные правки в каждом месте

**Решение: один internal-тип** (условное имя — `StagedExtractionJournal`, файл в `Lzma.Core`),
который владеет механикой staging/журнала/publish/rollback/cleanup и НЕ знает про декодирование/CRC.

Обоснование:

- Семантика staging/backup/publish/rollback идентична для ZIP (оба маршрута через `ExtractCore`)
  и 7z (через `ExtractHeaderToDirectory`) — ровно два потребителя. Без общего helper-а та же
  логика дублируется в двух ядрах и будет расходиться.
- Helper низкоуровневый: генерирует `{fullPath}.{guid:N}.extract.tmp` и `{fullPath}.{guid:N}.bak`,
  ведёт журнал `CreatedNew`/`Replaced`/`CreatedDir`/`AttributesChanged`, выполняет backup→publish→
  commit→cleanup и `RestoreBackups` (возвращает `List<Exception>`). Валидация остаётся у вызывающего
  (ZIP/7z сами решают, когда публиковать).
- Это **internal**-тип: публичный API `Lzma.Core` не меняется; `ZipExtractResult` и
  `SevenZipArchiveDecodeResult` не расширяются. Новая абстракция допустима правилом B1 именно
  потому, что убирает дублирование двух маршрутов и не трогает публичный API.
- Lifetime = одна операция извлечения (one-shot), не thread-safe — та же дисциплина, что
  `StagedVolumeSet` (слой другой, но терминология/семантика согласованы).

Косвенное следствие: вводить helper логичнее всего в **B3** (первая продуктивная правка ZIP
stream), т.к. `ExtractCore` и так меняется; B4/B5 затем его переиспользуют (см. §6).

## 4. Влияние (производительность / свободное место / API)

### 4.1 Производительность

- **Двойной записи данных нет.** Данные пишутся один раз — в tmp-файл; публикация и backup — это
  переименования (`File.Move`) в том же каталоге, т.е. перенос без копирования содержимого (та же
  файловая система). Это тот же аргумент, что в `StagedDestination`/`StagedVolumeSet`
  (`StagedDestination.cs:64–65`, `StagedVolumeSet.cs:301–310`).
- Накладные расходы на операцию: один дополнительный rename на публикацию каждого файла + один
  rename на backup каждого заменяемого файла. Данные по-прежнему декодируются потоково в tmp.
- Копирование данных возможно только если tmp/backup окажутся на другом томе — исключено тем, что
  tmp/backup строятся **в том же каталоге**, что и конечный путь.

### 4.2 Свободное место (ограничение)

> **ПОПРАВКА АРХИТЕКТОРА (2026-10-15), заменяет исходный текст автора в этой секции.**
> Исходная формулировка («место под backup удваивает объём заменяемых данных») была неточной:
> backup создаётся переименованием, а rename дополнительного места не занимает.
> Evidence: `.agent/evidence/PLATFORM_PROBES_2026-10-15.md` §5.

Пусть `O` — объём существующих заменяемых файлов, `N` — объём распаковываемых данных,
`F` — свободно на томе назначения до операции:

```text
старт:              занято O,        свободно F
stage (пишем tmp):   занято O + N,    свободно F − N    ← требуется N свободного места
publish (rename ×2): занято O + N,    свободно F − N    ← rename места не требует
cleanup (удал .bak): занято N,        свободно F − N + O
```

- **Требуется примерно `N` свободного места** — столько же, сколько нужно любому извлечению,
  а не `O + N`. Пиковое *занятое* пространство действительно `O + N`, но `O` было занято и до
  операции, поэтому дополнительного расхода нет.
- Для новых файлов (`CreatedNew`) backup не создаётся вовсе.
- Предварительная проверка свободного места утверждена владельцем (2026-10-15) и выполняется
  **до первой мутации**; она best-effort (квоты, резерв ext4, параллельные процессы), поэтому
  откат при `IOException` в середине записи остаётся обязательным.
- Оговорка: при аварии (убитый процесс) leftover-файлы `.bak`/`.tmp` остаются на диске и место
  не возвращают — это часть уже зафиксированного ограничения (crash/power-loss recovery
  не заявляется).
- Это не бюджет (SEC-004): ограничение фиксируется, лимиты не вводятся.

### 4.2.1 НОВЫЙ РИСК (добавлен архитектором): длина staged-пути vs MAX_PATH

Измерено: суффикс стадии `.{guid:N}.extract.tmp` добавляет к полному пути **45 символов**,
backup `.{guid:N}.bak` — **37**; короткий вариант `.{16 hex}.tmp` — **21**.

Проба rename при `target_len = 256` → `staged_len = 301` прошла **SUCCESS только потому**, что
на хосте разработки `LongPathsEnabled = 1`. На типовой машине (`LongPathsEnabled = 0`,
лимит `MAX_PATH = 260`) конечный путь длиной уже ~216 символов станет непроходимым на стадии
staging, хотя сегодня (запись сразу в конечный путь) он работает.

**Следствие:** стагинг может сузить диапазон допустимых длин путей относительно текущего
поведения — это регресс по совместимости, а не только новая проверка. Требуется решение
владельца (варианты: короткий суффикс; предварительная проверка длины с внятным статусом;
внутренний префикс `\\?\` на Windows), после чего пункт становится обязательным в плане шага B3.

### 4.3 Публичный API

- **Изменений публичного API не требуется.** Сигнатуры `ZipExtractor.ExtractToDirectory`,
  `ZipStreamExtractor.ExtractToDirectory`, `SevenZipArchiveDecoder.ExtractToDirectory*` и
  `ExtractToDirectoryFromStream` остаются прежними; значения `ZipExtractResult` и
  `SevenZipArchiveDecodeResult` не расширяются.
- Поведение при `overwrite=false` не меняется (отказ до любой мутации); все вызовы в `src/Lzma.Ui`
  остаются `overwrite: false` (проверено: `LzmaArchiveService.cs:45,59,73,93,131,303,488`).
- Новый тип — только `internal` (см. §3.6); необходимости в публичном API-изменении design не
  выявил, поэтому отдельного решения владельца не требуется.

## 5. Спецификации RED-тестов TX-EX-01…TX-EX-06

Общие правила для всех тестов (реализуемы слабой моделью без собственных решений):

- Fixture — реальный архив (writer проекта или `tests/Lzma.Core.Tests/SevenZip/TestData/Real/*.7z`),
  не hand-made байты без обоснования.
- Cleanup в `finally`, assertions ДО cleanup.
- Sentinel-файлы создаются `MakeFilled(seed, 0x55)`-стилем (как
  `SevenZipReal7zExtractOverwrite.Tests.cs`); seed/значение у разных целей разные, чтобы отличать
  их байты.
- После отказа проверяются: байты каждого конечного файла == sentinel; в каталоге назначения нет
  остатков `*.extract.tmp` и `*.bak` (для заменяемых файлов).
- RED-тесты должны падать на текущем коде именно из-за потери прежних байт (файл обрезан/удалён),
  а не из-за setup; в отчёте шага B2/B4/B5/B6/B7 приводится текст assert-ошибки.

### 5.1 Достаточность `ThrowBeforeCrossingWriteStream`

`tests/Lzma.Core.Tests/Helpers/ThrowBeforeCrossingWriteStream.cs` — Stream-обёртка, бросающая
`IOException` на `Write` после `ByteLimit`. Она требует, чтобы тест сам подсунул inner-Stream
компоненту, принимающему `Stream`. В SEC-001 production **сам открывает** `FileStream` внутри
(`ZipStreamExtractor.cs:97`, `SevenZipArchiveDecoder.cs:1146`), поэтому обернуть его существующим
helper-ом без production-seam нельзя.

Вывод: для `TX-EX-01…06` этот helper **не используется напрямую** — инъекция отказа выполняется
детерминированными способами без production-seam:

- неверный пароль (`TX-EX-01`);
- повреждённый CRC/Deflate/7z-поток (`TX-EX-02`, `TX-EX-04`, `TX-EX-05`);
- внутренний seam `ExtractCore` + бросающий `writeAt` (`TX-EX-03`);
- ReadOnly-атрибут + отказ (`TX-EX-06`).

Покрытие «настоящего» `IOException` на середине записи (диск полон) НЕ входит в `TX-EX-01…06` и
требовало бы отдельного production-seam (например, internal-фабрики выходного потока) — это
отдельное решение, вне B2–B7 (см. §8).

### 5.2 TX-EX-01 — ZIP stream, неверный пароль (B2)

- **Создаётся:** ZIP с одним WinZip-AES членом (и, по желанию, вторым Deflate-членом), имя файла
  `aes.bin`; в назначении заранее существует `aes.bin` с sentinel-байтами `S1`.
- **Инъекция:** `ZipStreamExtractor.ExtractToDirectory(archive, entries, root, overwrite: true,
  password: <неверный>)`.
- **Ожидание:** результат `ZipExtractResult.WrongPassword`.
- **Инвариант:** `File.ReadAllBytes(aes.bin) == S1`; в `root` нет `*.extract.tmp`/`*.bak`.
- **Причина RED на текущем коде:** `ZipStreamExtractor.cs:97` обрезает `aes.bin` ДО проверки пароля,
  затем rollback удаляет его — прежние байты потеряны.

### 5.3 TX-EX-02 — ZIP stream, верный пароль + повреждение (B2)

- **Создаётся:** тот же ZIP; `aes.bin` с sentinel `S1`.
- **Инъекция (на выбор, одна из):**
  - повреждённый CRC Deflate-члена (битовая порча данных без изменения длины), или
  - обрезанный/битый Deflate-поток (декомпрессор вернёт `!= Ok` или `written != UncompressedSize`).
- **Ожидание:** результат `ZipExtractResult.InvalidData` (или, для AES-члена с битым тегом, `InvalidData`).
- **Инвариант:** `aes.bin == S1`; нет `*.extract.tmp`/`*.bak`.
- **Причина RED:** `:97` обрезает файл до проверки CRC/размера; rollback удаляет его.

### 5.4 TX-EX-03 — ZIP in-memory, отказ на N-м элементе (B4)

- **Создаётся:** `ZipEntry[]` из 2 непустых элементов `file0.bin` (байты `D0`), `file1.bin` (`D1`);
  в назначении существуют `file0.bin` == sentinel `S0` и `file1.bin` == sentinel `S1`.
- **Инъекция:** вызов **internal** `ZipExtractor.ExtractCore(...)` (доступен через
  `InternalsVisibleTo` в `Lzma.Core.csproj:36`) с делегатом `writeAt`, который для `i == 0` пишет
  данные и возвращает `Ok`, а для `i == 1` бросает `IOException` (или возвращает не-`Ok`).
  Это единственный маршрут без CRC/пароля — отказ должен быть I/O.
- **Ожидание:** `ZipExtractResult.IOError` (текущая граница `ExtractCore` ловит `IOException`).
- **Инвариант:** `file0.bin == S0` **и** `file1.bin == S1`; нет остатков.
- **Причина RED:** на текущем коде `writeAt` пишет в `fullPath` (`ZipExtractor.cs:42`), откат
  удаляет оба файла — оба sentinel потеряны.
- **Примечание для B4-fix:** после введения staging контракт `writeAt` получит tmp-путь вместо
  `fullPath`; B4 вправе адаптировать тестовый делегат к новому контракту в пределах allowlist
  тестового файла.

### 5.5 TX-EX-04 — 7z, публикация folder-а после проверки (B5)

- **Создаётся:** реальный 7z с **одним folder-ом, содержащим несколько data-файлов** (solid),
  по возможности с шифрованием AES; в назначении — sentinel для каждого члена folder-а
  (`f0.bin==S0`, `f1.bin==S1`, ...).
- **Инъекция (на выбор, одна из):**
  - неверный пароль для зашифрованного folder-а, или
  - повреждённые packed-данные folder-а (CRC folder-а/подпотока не сойдётся).
- **Ожидание:** отрицательный `SevenZipArchiveDecodeResult` (`InvalidData` / `WrongPassword`-эквивалент
  через `SevenZipFolderDecodeResult`).
- **Инвариант:** **все** файлы folder-а сохраняют свои sentinel-байты; нет `*.extract.tmp`/`*.bak`.
- **Причина RED:** `SevenZipArchiveDecoder.cs:1146` открывает конечные файлы folder-а до проверки
  `routing.IsComplete`/`CrcMismatch` (`:1178`); откат удаляет их.

### 5.6 TX-EX-05 — много-членная семантика whole-operation rollback (B7)

- **Создаётся:** набор из ≥2 членов, где первый публикуется успешно, второй падает.
  - ZIP: два Deflate-члена `a.bin` (валидный) и `b.bin` (повреждённый CRC); оба существуют в
    назначении с sentinel `S0`/`S1`.
  - 7z: два folder-а, первый валидный, второй повреждён (или второй — с неверным паролем).
- **Инъекция:** отказ второго члена (CRC/пароль).
- **Ожидание:** отрицательный результат; **ни один сценарий не возвращает успех**.
- **Инвариант:** `a.bin == S0` **и** `b.bin == S1` (прежние байты ВСЕХ затронутых восстановлены —
  это whole-operation rollback, а не per-file фиксация); нет остатков; при частичном сбое
  восстановления операция всё равно НЕ сообщает успех.

### 5.7 TX-EX-06 — атрибуты прежнего файла при отказе (B6)

- **Создаётся:** существующий файл с sentinel-байтами и `FileAttributes.ReadOnly` (Windows);
  архив с тем же именем; `overwrite: true`.
- **Инъекция:** отказ операции (неверный пароль/повреждённые данные), происходящий ПОСЛЕ того, как
  файл был бы обработан (в staged-дизайне — до публикации, но тест фиксирует итоговое состояние).
- **Ожидание:** отрицательный результат.
- **Инвариант:** байты == sentinel **и** `File.GetAttributes(...) & ReadOnly != 0` (исходные
  атрибуты восстановлены); нет остатков.
- **Capability-probe:** `Assert.Skip` с явной причиной на не-Windows (ReadOnly-семантика
  платформенно-зависима, см. §3.3); тихий `return` из `[Fact]` запрещён.

## 6. Порядок шагов B2…B9 и риски

Порядок существующего плана (`B_SEC001_TRANSACTIONAL_EXTRACTION.md`) **сохраняется без изменения**;
расхождений, требующих пересмотра, нет. Ниже — риски каждого шага и одно уточнение по месту введения
общего internal-helper.

- **B2 (RED ZIP stream, `TX-EX-01/02`)**
  - Риск: тест падает по причине setup/fixture, а не из-за потери байт. Митигируется тем, что
    `:97` гарантированно обрезает файл до проверки — RED-причина детерминированная.
  - Риск: fixture нереальный/ручной. Митигируется использованием writer проекта или `TestData/Real`.

- **B3 (fix ZIP stream)** — **здесь вводится общий internal-helper** (см. §3.6), т.к. `ExtractCore`
  меняется в любом случае; B4/B5 переиспользуют helper.
  - Риск: расширение diff на `ZipExtractor.cs` (файл B4) — оправдано: общее ядро `ExtractCore`
    принадлежит ZIP-маршруту и без него helper не подключить.
  - Риск: потерять точное маппинг ошибок (`WrongPassword`/`InvalidData`/`IOError`) при переносе
    проверок в staged-поток. Митигируется: значения `ZipExtractResult` не расширяются.
  - Риск: платформенная семантика `File.Move`/rename. Митигируется capability-probe в B6/B9.

- **B4 (RED+fix ZIP in-memory, `TX-EX-03`)**
  - Риск: in-memory маршрут без CRC/пароля — отказ только I/O; детерминированная инъекция через
    internal `ExtractCore` + бросающий `writeAt` (см. §5.4).
  - Риск: дублирование staging. Митигируется: переиспользует helper из B3.

- **B5 (RED+fix 7z, `TX-EX-04`)**
  - Риск: публикация folder-а должна идти после `Dispose` tmp-потоков (Windows не даёт переносить
    открытый файл) и после `routing.IsComplete && !SizeOverflow && !CrcMismatch`.
  - Риск: сломать частичное извлечение (`shouldExtract`, `Stream.Null`) и прогресс. Митигируется:
    `SevenZipArchiveDecoderProgress.Tests.cs` и существующие `SevenZipArchiveDecoder*` тесты.
  - Риск: solid-folder с несколькими файлами — публикация только всего folder-а (см. §3.4).

- **B6 (fix атрибуты, `TX-EX-06`)**
  - Риск: платформенное поведение `File.Move` для read-only источника не подтверждено тестом;
    нужен capability-probe (см. §3.3).
  - Риск: сломать успешную перезапись (`SevenZipReal7zExtractOverwriteReadOnly.Tests.cs`,
    `…OverwriteMetadata.Tests.cs`). Митигируется: на успехе применяется существующая логика
    метаданных (`:1216–1330`).
  - Риск: `TryPrepareExistingFileForOverwrite` становится неиспользуемым — удаление/перевод решается
    в этом шаге (internal, публичная сигнатура не меняется).

- **B7 (fix много-членная семантика, `TX-EX-05`)**
  - Риск: неверный порядок отката (публикации/backup/каталоги). Митигируется: обратный порядок
    журнала + per-item catch + агрегация ошибок (`RollbackPublish`/`RestoreBackups` как образец).
  - Риск: сообщить успех при частичном восстановлении — запрещено; первичный результат сохраняется.

- **B8 (интеграция)**
  - Риск: пропустить обходной маршрут в сервисе. Митигируется: таблица call graph всех
    extract-методов (`LzmaArchiveService.cs:38,50,63,77,107,286,467`) → соответствующие core-маршруты.
  - Риск: UI-поведение. Митигируется: все вызовы остаются `overwrite: false` (проверено сейчас,
    повторно проверяется в B8).

- **B9 (платформенная матрица + docs)**
  - Риск: запрещённые формулировки в docs. Митигируется: grep по списку `04_DOCUMENTATION_AUDIT.md` §7;
    термины из DOC-001 не используются.
  - Риск: тихий skip платформенных тестов. Митигируется: capability-probe + явная причина.

## 7. Остаточные ограничения (что НЕ гарантируется)

- **Crash/power-loss recovery не заявляется.** Если процесс убит между переносами, на диске может
  остаться набор в промежуточном состоянии (например, часть файлов в `.bak`, часть в `.extract.tmp`,
  часть опубликована). Это известное ограничение; восстановление после аварии не входит в контракт.
- **Атомарность нескольких имён на уровне ОС не обещается.** Публикация — последовательность
  отдельных переносов; между ними другой процесс может наблюдать частично опубликованный набор.
- **Symlink/TOCTOU — вне scope (SEC-003).** Проверка и защита от подмены путей символьными ссылками/
  гонками между проверкой и использованием не проектируется здесь.
- **Бюджеты ресурсов — вне scope (SEC-004).** Ограничений на размер, число файлов или расход памяти
  контракт не добавляет.
- **Число открытых дескрипторов — вне scope (AUD-001).** Staging открывает те же потоки, что и
  сейчас (плюс кратковременно tmp), специального лимита дескрипторов нет.
- **Место под backup** — заменяемые файлы временно удваиваются на диске (см. §4.2).
- **Кроссплатформенность без оговорок не заявляется.** Семантика `File.Move`/ReadOnly подтверждается
  capability-probe в B6/B9.
- **SEC-001 не закрыт** этим design-отчётом: статус «закрыт» возможен только после зелёных
  блокирующих production-тестов на фактическом SHA (B2–B9).

## 8. Вопросы к тимлиду/владельцу и явные неясности

Вопросы, по которым исполнителю B2–B9 полезна фиксация при утверждении дизайна (не блокируют B1,
но влияют на формулировки шагов):

1. **Место введения общего internal-helper** — предлагается ввести его в B3 (правка
   `ZipExtractor.cs` уже неизбежна через `ExtractCore`). Подтвердить, что B3 вправе трогать
   `ZipExtractor.cs` (allowlist B3 уже допускает это «только если ядро ExtractCore меняется по B1»).
2. **`AttributesChanged` в журнале** — при backup-first rename этот вид в основном пути не
   порождается (атрибуты переносятся вместе с `.bak`); он нужен только как fallback для
   платформенного случая (read-only источник, если rename не пройдёт). Подтвердить, что контракт
   «журнал различает … AttributesChanged» считается выполненным при наличии этого fallback-а, а не
   обязательного снятия атрибутов в каждом сценарии.
3. **Пустые файлы без tmp** — предлагается публиковать их напрямую в фазе publish (backup-first),
   без отдельного `.extract.tmp`, т.к. пустой файл не имеет данных для проверки (empty-stream CRC
   уже проверен на этапе плана). Подтвердить допустимость.
4. **Покрытие «настоящего» `IOException` на середине записи** (диск полон) не входит в
   `TX-EX-01…06` и требует отдельного internal production-seam. Решение: выносить ли такой seam
   отдельной задачей — за владельцем (вне B2–B7).

Явных блокирующих неясностей нет: все `file:line` сверены, уровень гарантии не требует
дополнительных выборов.

