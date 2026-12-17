# Фаза B — SEC-001: транзакционное извлечение (задания по шагам)

> **Ветка фазы:** `fix/sec001-transactional-extraction` (создаётся владельцем после merge фазы A).
> **Основание:** `01_AUDIT_SUMMARY.md` §3 SEC-001 (High), подтверждено на HEAD `042ffeb…`.
> **Приёмка:** `acceptance/ACCEPTANCE_B.md`. **Ревью:** `review/REVIEWER_SEC001.md`.
>
> Каждый шаг ниже — отдельная задача со своим allowlist. Выполнять строго по порядку,
> по одному шагу за сессию, с независимым review и отдельным commit (по команде владельца).

## Обязательный doc-tail каждого шага

Решение владельца 2026-10-12: **после каждого шага** документация проекта
(`docs/**`, `README.md`, `src/Lzma.Core/README.md`, `<Description>` в
`src/Lzma.Core/Lzma.Core.csproj`, XML-комментарии затронутых членов API) приводится в
соответствие с фактическим состоянием. Норматив, карта документов и чек-лист —
`06_DOC_SYNC_RULE.md`. Doc-tail выполняется тем же исполнителем, проверяется тем же
ревьюером и коммитится **отдельно** от кода (Q7 = в). Шаг без doc-tail не принимается.

## Общий контекст для всех шагов фазы

Что происходит сейчас (проверено чтением кода):

```text
src/Lzma.Core/Zip/ZipStreamExtractor.cs:97
    using var file = new FileStream(fullPath, FileMode.Create, FileAccess.Write);
    → файл назначения ОБРЕЗАЕТСЯ до проверки пароля/HMAC/CRC/метода

src/Lzma.Core/Zip/ZipExtractor.cs:42
    File.WriteAllBytes(fullPath, entries[i].Bytes);
src/Lzma.Core/Zip/ZipExtractor.cs:172–176
    createdFiles.Add(fullPath);            // в журнал отката — ДО записи
    ZipExtractResult written = writeAt(i, fullPath);
src/Lzma.Core/Zip/ZipExtractor.cs:186–192
    откат = File.Delete(createdFiles[i])   // прежние байты не восстанавливаются

src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1098
    File.WriteAllBytes(fullPath, []);      // пустой файл поверх существующего
src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1146–1148
    new FileStream(fullPaths[i], FileMode.Create, ...) + createdFiles.Add(...)
src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1199–1211
    тот же откат удалением

SevenZipArchiveDecoder.SafeExtraction.cs:29–47
    TryPrepareExistingFileForOverwrite → File.SetAttributes(fullPath, Normal)
    → атрибуты прежнего файла мутируются до успеха операции
```

Что уже хорошо и **не должно быть сломано**:

```text
- лексическая валидация путей (TryBuildSafePath) и проверки конфликтов ФС;
- предварительная валидация всех путей/дубликатов/иерархии до записи;
- журнал createdDirs/createdFiles и откат созданного;
- CRC на лету (Crc32WriteStream, SubstreamRoutingWriter);
- все вызовы в src/Lzma.Ui передают overwrite:false (поведение UI не менять).
```

Целевой контракт (утверждён владельцем 2026-10-12, Q10 = а; B1 проектирует **в этих
рамках**, уровень гарантии больше не выбирается):

```text
1. Никогда не открывать конечный путь на запись до проверки результата.
2. Каждый выходной файл пишется во временный путь в том же каталоге:
   {fullPath}.{guid:N}.extract.tmp
3. Публикация выполняется только после успешной проверки размера/CRC (и HMAC/tag для
   зашифрованных членов) и закрытия выходного потока.
4. Журнал различает: CreatedNew (прежнего файла не было), Replaced (был — создан backup
   {fullPath}.{guid:N}.bak), CreatedDir, AttributesChanged (с исходным значением).
5. При любом контролируемом отказе (IOException / UnauthorizedAccessException /
   OperationCanceledException / отрицательный результат) — временные файлы удаляются,
   backup восстанавливаются best-effort по каждому элементу с агрегацией ошибок и
   сохранением первичного исключения, каталоги, созданные операцией, удаляются в обратном
   порядке; файл, существовавший до операции и не имеющий backup, не удаляется никогда.
6. После успешной публикации — commit point, затем best-effort удаление backup/tmp;
   отказ cleanup не отменяет успех (та же семантика, что в StagedVolumeSet M4B).
7. Атрибуты прежнего файла восстанавливаются при откате; при успехе применяются
   метаданные архива.
8. Гарантии crash/power-loss не заявляются.
```

---

## B1. Design контракта SEC-001 (read-only)

- **Допуск исполнителя:** `STRONG_ONLY` (design). Слабая модель может выполнять только сбор
  фактов по пунктам 1–4 и обязана вернуть `BLOCKED` на пункте 5.
- **Тип задачи:** security design. **Production/тесты не менять, commit не создавать.**

**Что сделать**

1. Прочитать целиком: `src/Lzma.Core/Zip/ZipExtractor.cs`, `ZipStreamExtractor.cs`,
   `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs` (методы
   `ExtractToDirectory*`, `ExtractHeaderToDirectory`), `SevenZipArchiveDecoder.SafeExtraction.cs`,
   `SubstreamRoutingWriter.cs`.
2. Прочитать `src/Lzma.Ui/Services/StagedVolumeSet.cs` и `StagedDestination.cs` как
   **уже принятый в проекте образец транзакционной семантики** (backup → publish → commit
   point → cleanup; controlled exception boundary; one-shot).
3. Составить карту всех маршрутов извлечения и для каждого указать file:line точки первой
   мутации назначения:
   - `ZipExtractor.ExtractToDirectory(entries, …)` (in-memory);
   - `ZipStreamExtractor.ExtractToDirectory(archive, entries, …)` (stream, Store/Deflate/AES);
   - `SevenZipArchiveDecoder.ExtractToDirectory(byte[]|Stream|span, …)` (все overload-ы);
   - `ExtractToDirectoryFromStream`;
   - маршруты частичного извлечения (`shouldExtract`) и `Stream.Null` для невыбранных подпотоков.
4. Перечислить все точки отказа на каждом маршруте: неверный пароль, HMAC/tag, CRC,
   `written != UncompressedSize`, `SizeOverflow`, `IsComplete == false`, отказ Write/Flush/
   Dispose, `OperationCanceledException`, отказ metadata-применения (SetCreationTimeUtc и т.п.).
5. **Решить и обосновать** (это ядро design; уровень гарантии уже утверждён владельцем —
   per-file staging + whole-operation rollback с восстановлением прежних байтов):
   - как именно утверждённый уровень гарантии реализуется на каждом маршруте (ZIP in-memory,
     ZIP stream, 7z span/stream, частичное извлечение) и что происходит при отказе
     N-го члена после успешной публикации первых N−1;
   - где именно выполняется staging для 7z: folder декодируется сразу в несколько файлов
     (`openStreams`), поэтому публикация возможна только после `routing.IsComplete` &&
     `!CrcMismatch` && `!SizeOverflow` для всего folder-а;
   - как обрабатывать ReadOnly/атрибуты прежнего файла на Windows (`File.Move` для
     read-only источника) — проверить платформенное поведение и зафиксировать решение;
   - что делать с пустыми файлами и каталогами (сейчас пишутся сразу, `:1098`);
   - нужен ли общий internal-тип для журнала/staging (например, один helper, разделяемый
     ZIP и 7z) или минимальные правки в каждом месте; **новая абстракция допускается только
     если она убирает дублирование двух маршрутов и не меняет публичный API**;
   - влияние на производительность (двойная запись? нет: временный файл в том же каталоге →
     `File.Move` без копирования) и на свободное место (backup удваивает размер заменяемых
     файлов — зафиксировать как ограничение);
   - изменения публичного API: **не требуются** (поведение уточняется, сигнатуры те же);
     если design показывает необходимость API-изменения — вынести отдельным решением владельца.
6. Сформулировать спецификации RED-тестов `TX-EX-01…TX-EX-06` (что именно создаётся, где
   инжектируется отказ, какой инвариант проверяется) так, чтобы слабая модель могла
   реализовать их без собственных решений. Для инъекции отказа записи использовать
   существующий `tests/Lzma.Core.Tests/Helpers/ThrowBeforeCrossingWriteStream.cs`;
   при недостаточности — описать минимальное расширение helper-а отдельным шагом.
7. Указать порядок шагов B2…B9 и риски каждого.

**Ограничения**

- Не предлагать «лечить» потерю байт дополнительным `catch`.
- Не обещать атомарность нескольких имён на уровне ОС и crash/power-loss recovery.
- Не смешивать с SEC-003 (symlink/TOCTOU), SEC-004 (бюджеты), AUD-001 (число дескрипторов).
- Не менять `overwrite:false` поведение UI и не менять публичный API.

**Deliverable:** `B1_SEC001_DESIGN_REPORT.md` в каталоге `tasks/` (рядом с этим файлом).
Разделы: (1) карта маршрутов с file:line; (2) точки отказа; (3) решения по пяти вопросам
пункта 5 с обоснованием; (4) спецификации RED-тестов; (5) порядок шагов и риски;
(6) явные остаточные ограничения.

**Приёмка B1:** отчёт покрывает все 7 пунктов; каждое утверждение о коде имеет file:line;
уровень гарантии **не пересматривается** (утверждён владельцем: per-file staging +
whole-operation rollback), но подробно описано поведение при отказе после частичной
публикации; `git status --short` пуст (кроме нового `.md`); production/тесты не изменены.
После отчёта — **остановиться и ждать утверждения владельца**.

---

## B2. RED: ZIP stream, `overwrite=true`, отказ → прежние байты (`TX-EX-01`, `TX-EX-02`)

- **Допуск исполнителя:** `WEAK_OK` (тест по готовой спецификации из B1).
- **Тип задачи:** routine/test. **Production не менять.**

**Allowlist**

```text
tests/Lzma.Core.Tests/Zip/ZipStreamExtractor.Tests.cs      (добавить тесты)
tests/Lzma.Core.Tests/TestData/…                           (только если B1 требует новый fixture)
```

**Что сделать**

1. Создать ZIP реальным writer-ом проекта (или взять fixture из B1) с одним зашифрованным
   WinZip-AES членом и одним Deflate-членом.
2. В каталоге назначения заранее создать файл с тем же именем и известными байтами-sentinel
   (`MakeFilled(seed, 0x55)`-стиль, как в `SevenZipReal7zExtractOverwrite.Tests.cs`).
3. Сценарий `TX-EX-01`: вызвать `ZipStreamExtractor.ExtractToDirectory(..., overwrite: true,
   password: <неверный>)` → ожидать `WrongPassword`; проверить, что файл назначения содержит
   **исходные sentinel-байты**, и что в каталоге не появилось `*.tmp`/`*.bak`.
4. Сценарий `TX-EX-02`: тот же архив, верный пароль, но отказ записи — через injectable
   output (по спецификации B1) либо член с повреждённым CRC/Deflate-потоком; проверить
   сохранность sentinel-байтов и отсутствие остатков.
5. Имена тестов — по спецификации B1 (стиль проекта: описательные, допускается русский).

**Приёмка B2:** тесты компилируются и **падают** на текущем production-коде именно из-за
потери прежних байтов (в отчёте привести текст assert-ошибки: expected sentinel, actual —
пусто/удалён); остальные тесты файла зелёные; cleanup в `finally`; production-файлы не
изменены; красные тесты не коммитятся отдельно от B3 (остаются в ветке).

---

## B3. Fix: staged-запись одного члена в ZIP stream-маршруте

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW` (security-зона, по утверждённому B1).
- **Тип задачи:** security fix.

**Allowlist**

```text
src/Lzma.Core/Zip/ZipStreamExtractor.cs
src/Lzma.Core/Zip/ZipExtractor.cs        (только если ядро ExtractCore меняется по B1)
tests/Lzma.Core.Tests/Zip/ZipStreamExtractor.Tests.cs   (только если нужна правка helper-а теста)
```

**Что сделать**

1. Реализовать утверждённый в B1 контракт для stream-маршрута: запись во временный файл в
   том же каталоге, проверка результата члена (пароль/HMAC/CRC/размер) до публикации,
   публикация переносом, backup прежнего файла при `overwrite=true`, восстановление при
   отказе, удаление временных файлов и backup по исходу операции.
2. Не открывать `fullPath` с `FileMode.Create` до завершения проверок (устранить
   `ZipStreamExtractor.cs:97`).
3. Сохранить существующую границу ошибок: возвращать те же значения `ZipExtractResult`,
   не добавлять новых публичных членов.
4. Не менять поведение при `overwrite=false` (отказ до записи) и не менять UI.

**Приёмка B3:** `TX-EX-01/02` зелёные; все существующие тесты `ZipStreamExtractor.Tests.cs`,
`ZipExtractor.Tests.cs`, `ZipStreamEncryption.Tests.cs`, `ZipAes7ZipInterop.Tests.cs`
зелёные; `Lzma.Core.Tests` полностью зелёный (1699 + новые); build без новых предупреждений;
diff не содержит попутных правок.

---

## B4. RED+Fix: ZIP in-memory маршрут (`TX-EX-03`)

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`.
- **Allowlist:** `src/Lzma.Core/Zip/ZipExtractor.cs`, `tests/Lzma.Core.Tests/Zip/ZipExtractor.Tests.cs`.

**Что сделать**

1. RED: существующий файл-sentinel + `ZipExtractor.ExtractToDirectory(entries, root,
   overwrite: true, …)` с записью, завершающейся отказом (по спецификации B1: например,
   вторая запись набора возвращает ошибку/бросает `IOException`) → прежние байты первой и
   второй цели сохранены, partial не опубликован.
2. Fix: перевести in-memory маршрут на то же ядро публикации, что и B3 (устранить
   `File.WriteAllBytes(fullPath, …)` в `:42` как точку первой мутации).
3. Не дублировать логику staging в двух местах, если B1 утвердил общий internal-помощник.

**Приёмка B4:** `TX-EX-03` красный до fix по нужной причине и зелёный после;
`ZipExtractor.Tests.cs` и все ZIP-тесты зелёные; полный `Lzma.Core.Tests` зелёный.

---

## B5. RED+Fix: 7z — публикация folder-а после проверки (`TX-EX-04`)

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW` (шаг крупнее остальных: строго один маршрут).
- **Allowlist:**

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/… (один новый или существующий файл по B1)
```

**Что сделать**

1. RED: реальный fixture-архив (`tests/Lzma.Core.Tests/SevenZip/TestData/Real/*.7z`) или
   архив, собранный writer-ом проекта, с шифрованием/несколькими файлами в одном folder;
   в назначении — существующие файлы-sentinel; отказ — неверный пароль либо повреждённые
   данные (по спецификации B1); `overwrite: true` → ожидать отрицательный результат и
   **прежние байты всех файлов folder-а**.
2. Fix: писать файлы folder-а во временные имена, публиковать только после
   `routing.IsComplete && !routing.SizeOverflow && !routing.CrcMismatch` и успешного
   `decodeFolder`; устранить `new FileStream(fullPaths[i], FileMode.Create, …)` в `:1146`
   как точку преждевременной мутации; пустые файлы (`:1098`) публиковать по тому же журналу.
3. Сохранить семантику частичного извлечения (`shouldExtract`, `Stream.Null` для невыбранных
   подпотоков) и прогресс-отчёты.

**Приёмка B5:** `TX-EX-04` красный до fix по нужной причине и зелёный после; тесты
`SevenZipArchiveDecoder*`, `SevenZipReal7z*`, `SubstreamRoutingWriter.Tests.cs` зелёные;
полный solution зелёный; производительность извлечения не деградировала заметно
(качественная оценка в отчёте, без wall-clock assert).

---

## B6. Fix: атрибуты прежнего файла (`TX-EX-06`)

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`.
- **Allowlist:** `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs`,
  `src/Lzma.Core/Zip/ZipExtractor.cs` (или общий helper из B1), один test-файл.

**Что сделать**

1. RED: существующий ReadOnly-файл + отказ операции при `overwrite=true` → атрибуты и байты
   прежнего файла восстановлены.
2. Fix: не мутировать атрибуты назначения до публикации; при необходимости снять атрибут для
   переноса — записать исходное значение в журнал и восстановить при откате; при успехе
   применить метаданные архива (существующая логика `SetCreationTimeUtc`/`SetLastWriteTimeUtc`).
3. Не менять публичную сигнатуру `TryPrepareExistingFileForOverwrite` без решения владельца
   (метод `internal`; при изменении — обновить все call sites в пределах allowlist).

**Приёмка B6:** `TX-EX-06` зелёный; `SevenZipReal7zExtractOverwriteReadOnly.Tests.cs` и
`…OverwriteMetadata.Tests.cs` остаются зелёными (контракт успешной перезаписи не сломан).

> **Аддендум 2026-10-19 (по факту исполнения B6).** Фактический allowlist:
> `SevenZipArchiveDecoder.cs` (удаление вызова — в исходном задании отсутствовал, хотя физически
> вызов живёт только там; матрица конфликтов `02_ROADMAP.md` §5 относит decoder к B6),
> `SevenZipArchiveDecoder.SafeExtraction.cs`, `SevenZipExtractTransactional.Tests.cs`.
> Решение тимлида (внутренний API, не публичный; зафиксировано вместо подписи владельца):
> internal-helper `TryPrepareExistingFileForOverwrite` УДАЛЁН целиком как осиротевший
> (выравнивание с ZIP, где вызов удалён в B3), а согласованное в B1 требование «B6 обязан
> начать с capability-probe `File.Move` для read-only источника» ОТМЕНЕНО как избыточное:
> backup-first rename ZIP измерен в CI на трёх ОС с B3 (тест «успешная перезапись
> `ReadOnly`-файла без остатков backup»). Ревью B6 (`deepseek/deepseek-flash`,
> APPROVE_WITH_COMMENTS, 0 BLOCKING) решение подтвердило; фикс MAJOR-3 — этот аддендум
> и отметка в `docs/plans/CURRENT_WORK_STATE.md`.

---

## B7. Fix: много-членная семантика и диагностика (`TX-EX-05`)

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`.
- **Allowlist:** файлы B3–B5 (в зависимости от утверждённого в B1 уровня гарантии) + один
  test-файл.

**Что сделать**

1. RED: набор из ≥2 членов; первый публикуется успешно, второй падает (отказ записи/CRC/
   пароль) → проверить утверждённый в B1 исход: либо прежние байты **всех** затронутых
   файлов восстановлены, либо (если design выбрал per-file) явно зафиксировано, какие файлы
   опубликованы, и диагностика сообщает об этом.
2. Fix: реализовать журнал `CreatedNew`/`Replaced`/`CreatedDir`/`AttributesChanged` и
   восстановление по нему; ошибки восстановления агрегировать best-effort, первичное
   исключение/результат сохранять (образец — `RollbackPublish` в `StagedVolumeSet.cs:352`).
3. Не вводить новых публичных типов исключений без решения владельца.

**Приёмка B7:** `TX-EX-05` зелёный; ни один сценарий не сообщает успех при частичном
восстановлении; уцелевшие backup не удаляются; существующие preservation-тесты зелёные.

---

## B8. Интеграция: сервис и отсутствие обходных маршрутов

- **Допуск исполнителя:** `WEAK_OK` (проверка + тесты), `WEAK_UNDER_REVIEW` (если нужна правка).
- **Allowlist:** `src/Lzma.Ui/Services/LzmaArchiveService.cs` (только при необходимости),
  `tests/Lzma.Ui.Tests/…` (один файл).

**Что сделать**

1. Проследить реальный call graph всех extract-методов сервиса
   (`ExtractZipAsync`, `ExtractAllAsync`, `ExtractSelectedAsync`,
   `ExtractSelectedArchiveFileAsync`, `ExtractSelectedZipFileAsync`, `ExtractArchiveFileAsync`,
   `ExtractZipFileAsync`) и доказать, что ни один не открывает конечный путь в обход
   нового staged-ядра; результат — таблица в отчёте (метод → file:line → маршрут).
2. Добавить интеграционный тест через `LzmaArchiveService`: отказ при извлечении из файла →
   прежние байты сохранены, временных файлов нет.
3. Подтвердить, что все UI-вызовы по-прежнему `overwrite:false` и поведение UI не изменилось.

**Приёмка B8:** таблица call graph без пробелов; интеграционный тест зелёный;
`Lzma.Ui.Tests` полностью зелёный (220 + новые).

---

## B9. Платформенная матрица и документация

- **Допуск исполнителя:** `WEAK_OK` для docs; platform-тесты — `WEAK_UNDER_REVIEW`.
- **Allowlist:** один test-файл (platform-тесты), `docs/SDL.md`, `docs/STAGE4_UI_STATUS.md`
  (или файлы, указанные в G9 — не дублировать правки, согласовать с оркестратором).

**Что сделать**

1. Прогнать целевые SEC-001 тесты на Windows и Linux (macOS — при наличии runner-а),
   зафиксировать результаты в отчёте (OS, SDK, числа).
2. Добавить capability-probe для платформенно-зависимых сценариев (ReadOnly-атрибуты,
   семантика `File.Move`): при отсутствии capability — явная причина, не тихий `return`
   (правило 7 в `03_TEST_QUALITY.md`).
3. Обновить формулировки: убрать «атомарно» (DOC-001), описать доказанный scope
   (контролируемые in-process отказы), отдельно указать отсутствие crash/power-loss recovery.

**Приёмка B9:** в docs нет запрещённых формулировок (проверка grep по списку
`docs/plans/04_DOCUMENTATION_AUDIT.md` §7); платформенные результаты приложены;
docs-only diff не смешан с кодом.
