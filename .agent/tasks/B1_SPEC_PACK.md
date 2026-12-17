# SPEC-PACK B1 — design контракта SEC-001 (транзакционное извлечение), read-only

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **сеньор-дизайнер** (`deepseek/deepseek-v4-pro`).
> Допуск: `STRONG_ONLY` (security design). **Production-код и тесты не менять, commit не создавать.**
> Все `file:line` ниже заново сверены тимлидом на HEAD `009f2f5` (2026-10-15).

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      009f2f5 «Док: отразить видимые пропуски Assert.Skip и факты прогонов на трёх ОС»
Worktree:  CLEAN
Baseline:  ЗЕЛЁНЫЙ. Windows: Lzma.Core.Tests 1699/0/0, Lzma.Ui.Tests 226/0/0 (итого 1925);
           полный Rebuild — 0 ошибок, 67 уникальных предупреждений.
           CI run 38813708548 (HEAD 7a2d792) и 38815045085 (HEAD 009f2f5) — все job'ы success
           на ubuntu-latest / windows-latest / macos-latest.
Фреймворк: xunit.v3 3.2.2 (доступен динамический Assert.Skip), runner.visualstudio 3.1.4,
           Microsoft.NET.Test.Sdk 17.14.1, OutputType Exe.
7-Zip:     interop-тесты требуют настоящий 7-Zip через SevenZipInterop.RequireExecutable()
           (SEVENZIP_PATH → 7zz → 7z → стандартный путь Windows); в CI установлен на трёх ОС.
```

## 2. Задача

Спроектировать реализацию **SEC-001** (транзакционное извлечение) и выдать отчёт.
Уровень гарантии **уже утверждён владельцем (2026-10-12, Q10 = а) и не пересматривается**:

> per-file staging (запись во временный файл рядом с назначением) + публикация после проверки
> + whole-operation rollback с восстановлением прежних байт.

## 3. Факты о текущем коде (сверены тимлидом на HEAD 009f2f5)

Размеры файлов: `ZipExtractor.cs` 215 строк, `ZipStreamExtractor.cs` 265,
`SevenZipArchiveDecoder.cs` 1445, `SevenZipArchiveDecoder.SafeExtraction.cs` 276,
`SubstreamRoutingWriter.cs` 124.

Что происходит сейчас (первая мутация назначения до проверки результата):

```text
src/Lzma.Core/Zip/ZipStreamExtractor.cs:97
    using var file = new FileStream(fullPath, FileMode.Create, FileAccess.Write);
    → файл назначения ОБРЕЗАЕТСЯ до проверки пароля/HMAC/CRC/метода

src/Lzma.Core/Zip/ZipExtractor.cs:42
    File.WriteAllBytes(fullPath, entries[i].Bytes);
src/Lzma.Core/Zip/ZipExtractor.cs:172–176
    createdFiles.Add(fullPath);                 // в журнал отката — ДО записи
    ZipExtractResult written = writeAt(i, fullPath);
    if (written != ZipExtractResult.Ok) return written;
src/Lzma.Core/Zip/ZipExtractor.cs:186–192
    откат = File.Delete(createdFiles[i]) в обратном порядке  // прежние байты не восстанавливаются

src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1098
    File.WriteAllBytes(fullPath, []);           // пустой файл поверх существующего
src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1146–1148
    new FileStream(fullPaths[i], FileMode.Create, FileAccess.Write) + openStreams.Add(fs)
    + createdFiles.Add(fullPaths[i])
src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1199–1211
    тот же откат удалением (createdFiles, затем createdDirs)

src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs:29–47
    TryPrepareExistingFileForOverwrite → File.SetAttributes(fullPath, FileAttributes.Normal)
    → атрибуты прежнего файла мутируются ДО успеха операции
```

Что уже хорошо и **не должно быть сломано**:

```text
- лексическая валидация путей (TryBuildSafePath) и проверки конфликтов ФС;
- предварительная валидация всех путей/дубликатов/иерархии до записи;
- журнал createdDirs/createdFiles и откат созданного;
- CRC на лету (Crc32WriteStream, SubstreamRoutingWriter);
- все вызовы в src/Lzma.Ui передают overwrite:false (поведение UI не менять).
```

Целевой контракт (8 пунктов, утверждён владельцем):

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

## 4. Обязательное чтение (целиком)

1. `src/Lzma.Core/Zip/ZipExtractor.cs` (215 строк)
2. `src/Lzma.Core/Zip/ZipStreamExtractor.cs` (265)
3. `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs` (1445) — методы
   `ExtractToDirectory*`, `ExtractHeaderToDirectory`, `ExtractToDirectoryFromStream`
4. `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs` (276)
5. `src/Lzma.Core/SevenZip/Decoding/SubstreamRoutingWriter.cs` (124)
6. `src/Lzma.Ui/Services/StagedVolumeSet.cs` и `src/Lzma.Ui/Services/StagedDestination.cs` —
   **уже принятый в проекте образец транзакционной семантики** (backup → publish → commit point →
   staged cleanup; controlled exception boundary; one-shot; `RestoreBackups` возвращает
   `List<Exception>`). Дизайн SEC-001 должен быть согласован с этим образцом по терминологии
   и семантике, но **не обязан** переиспользовать его код (другой слой: Core vs Ui).
7. `tests/Lzma.Core.Tests/Helpers/ThrowBeforeCrossingWriteStream.cs` — существующий helper
   инъекции отказа записи (используется в RED-тестах SEC-002); оценить достаточность для SEC-001.
8. `.agent/plans/security-remediation-2026-09-30/tasks/B_SEC001_TRANSACTIONAL_EXTRACTION.md` —
   шаги B2…B9 (порядок и формулировки) и `.agent/plans/security-remediation-2026-09-30/acceptance/ACCEPTANCE_B.md`.

## 5. Что сделать (7 пунктов — все обязательны)

1. **Карта маршрутов извлечения** с `file:line` точки первой мутации назначения для каждого:
   `ZipExtractor.ExtractToDirectory(entries, …)` (in-memory); `ZipStreamExtractor.ExtractToDirectory(archive, entries, …)`
   (stream, Store/Deflate/AES); все overload-ы `SevenZipArchiveDecoder.ExtractToDirectory(byte[]|Stream|span, …)`;
   `ExtractToDirectoryFromStream`; маршруты частичного извлечения (`shouldExtract`) и `Stream.Null`
   для невыбранных подпотоков.
2. **Все точки отказа на каждом маршруте:** неверный пароль, HMAC/tag, CRC,
   `written != UncompressedSize`, `SizeOverflow`, `IsComplete == false`, отказ Write/Flush/Dispose,
   `OperationCanceledException`, отказ применения метаданных (`SetCreationTimeUtc` и т.п.).
3. **Решения по пяти вопросам (ядро design, с обоснованием):**
   - как утверждённый уровень гарантии реализуется на каждом маршруте (ZIP in-memory, ZIP stream,
     7z span/stream, частичное извлечение) и что происходит при отказе N-го члена после успешной
     публикации первых N−1;
   - где именно выполняется staging для 7z: folder декодируется сразу в несколько файлов
     (`openStreams`), поэтому публикация возможна только после `routing.IsComplete && !CrcMismatch
     && !SizeOverflow` для всего folder-а;
   - как обрабатывать ReadOnly/атрибуты прежнего файла на Windows (`File.Move` для read-only
     источника) — зафиксировать платформенное поведение и решение;
   - что делать с пустыми файлами и каталогами (сейчас пишутся сразу, `:1098`);
   - нужен ли общий internal-тип для журнала/staging (один helper для ZIP и 7z) или минимальные
     правки в каждом месте; **новая абстракция допускается только если убирает дублирование двух
     маршрутов и не меняет публичный API**.
4. **Влияние:** производительность (двойная запись? ожидается `File.Move` в том же каталоге без
   копирования) и свободное место (backup удваивает размер заменяемых файлов — зафиксировать как
   ограничение). Изменения публичного API **не требуются**; если design показывает необходимость
   изменения API — вынести отдельным решением владельца, не реализовывать.
5. **Спецификации RED-тестов `TX-EX-01…TX-EX-06`:** что создаётся, где инжектируется отказ,
   какой инвариант проверяется — так, чтобы слабая модель могла реализовать их без собственных
   решений. Для инъекции отказа записи использовать существующий
   `tests/Lzma.Core.Tests/Helpers/ThrowBeforeCrossingWriteStream.cs`; при недостаточности —
   описать минимальное расширение helper-а отдельным шагом.
6. **Порядок шагов B2…B9 и риски каждого** (согласовать с существующим планом фазы; при
   расхождении — явно указать и обосновать).
7. **Явные остаточные ограничения** (что НЕ гарантируется: crash/power-loss, атомарность набора
   имён на уровне ОС, symlink/TOCTOU = SEC-003, бюджеты = SEC-004, число дескрипторов = AUD-001).

## 6. Ограничения

- Не предлагать «лечить» потерю байт дополнительным `catch`.
- Не обещать атомарность нескольких имён на уровне ОС и crash/power-loss recovery.
- Не смешивать с SEC-003 (symlink/TOCTOU), SEC-004 (бюджеты), AUD-001 (число дескрипторов).
- Не менять `overwrite:false` поведение UI и не менять публичный API.
- Не создавать commit, не менять production-код и тесты; `git status --short` должен остаться
  пустым, кроме нового файла отчёта.
- Запрещённые формулировки в отчёте: «атомарно», «полностью безопасно», «любого размера»,
  «работает везде», «SEC-001 закрыт».

## 7. Deliverable

Отчёт: `W:\Projects\Windows\LzmaSharp\.agent\plans\security-remediation-2026-09-30\tasks\B1_SEC001_DESIGN_REPORT.md`

**ПИСАТЬ ИНКРЕМЕНТАЛЬНО**: сначала раздел «0. СТАТУС» (первым), затем наполнять разделы по мере
готовности и сохранять файл после каждого раздела. В этой сессии несколько шагов были убиты по
таймауту, и отложенная запись привела к потере результата — частичный сохранённый отчёт ценнее
полного, но не записанного.

Разделы: 0 СТАТУС (черновик/готов, что сделано, что осталось); 1 карта маршрутов с `file:line`;
2 точки отказа; 3 решения по пяти вопросам пункта 5.3 с обоснованием; 4 влияние
(производительность/место/API); 5 спецификации RED-тестов `TX-EX-01…TX-EX-06`;
6 порядок шагов B2…B9 и риски; 7 остаточные ограничения; 8 вопросы к владельцу/тимлиду
(если есть) и явные неясности.

## 8. Приёмка B1 (проверяет тимлид)

- отчёт покрывает все 7 пунктов задания (§5);
- каждое утверждение о коде имеет `file:line`, и строки соответствуют HEAD `009f2f5`;
- уровень гарантии не пересматривается, но подробно описано поведение при отказе после частичной
  публикации;
- спецификации RED-тестов реализуемы слабой моделью без собственных решений;
- `git status --short` пуст, кроме нового `.md`; production/тесты не изменены; commit не создан.

**После сдачи отчёта — остановиться и ждать утверждения владельца** (B2 не начинать).

## 9. Финальный ответ (текстом, на русском)

```text
1. STATUS: DONE | BLOCKED
2. TASK: B1 — design контракта SEC-001 (read-only)
3. DELIVERABLE: путь к отчёту + список разделов, которые фактически заполнены
4. EVIDENCE: git status --short (пусто, кроме отчёта); ключевые file:line, которые ты сверил сам
5. SELF REVIEW: что покрыто полностью, что частично, какие остались неясности
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид после утверждения дизайна
7. NEXT ACTION: утверждение дизайна владельцем/тимлидом → B2 (RED-тесты ZIP stream)
```

Язык отчёта — русский; код, пути, идентификаторы, сигнатуры — в оригинале.
Если `file:line` из этого spec-pack не совпадает с фактическим кодом — вернуть `BLOCKED`
с фактическими строками, не продолжать на предположениях.
