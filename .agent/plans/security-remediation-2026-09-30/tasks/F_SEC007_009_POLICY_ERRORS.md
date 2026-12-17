# Фаза F — SEC-007 / SEC-008 / SEC-009 + WR-001: policy, секреты, граница ошибок

> **Ветка фазы:** `fix/policy-errors-naming` (можно выполнять отдельными ветками на каждый шаг:
> шаги F1…F7 независимы по файлам, кроме оговорённых).
> **Основание:** `01_AUDIT_SUMMARY.md` §2 (ERR-003, ERR-003a), §3 (SEC-007, SEC-008, SEC-009/ERR-002, WR-001).
> **Приёмка:** `acceptance/ACCEPTANCE_F.md`. **Ревью:** `review/REVIEWER_POLICY_ERRORS.md`.

## Обязательный doc-tail каждого шага

Решение владельца 2026-10-12: **после каждого шага** документация проекта
(`docs/**`, `README.md`, `src/Lzma.Core/README.md`, `<Description>` в
`src/Lzma.Core/Lzma.Core.csproj`, XML-комментарии затронутых членов API) приводится в
соответствие с фактическим состоянием. Норматив, карта документов и чек-лист —
`06_DOC_SYNC_RULE.md`. Doc-tail выполняется тем же исполнителем, проверяется тем же
ревьюером и коммитится **отдельно** от кода (Q7 = в). Шаг без doc-tail не принимается.

## Общий контекст (проверено на HEAD `042ffeb…`)

```text
SEC-007  GOST-coder выбирается по method ID из архива без opt-in:
         src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs:538
             if (SevenZipGostCoder.IsGostMethodId(coder.MethodId)) …
         src/Lzma.Core/SevenZip/Crypto/SevenZipGostCoder.cs (CurrentPropertiesVersion, приватные ID)
         README.md:30–39 честно описывает отсутствие тега аутентификации и экспериментальность
         → расхождение: документация честная, но в коде нет policy-границы/opt-in

SEC-008  src/Lzma.Core/SevenZip/Crypto/SevenZipPassword.cs — корректный владелец буфера
             (IDisposable + CryptographicOperations.ZeroMemory, ObjectDisposedException после Dispose)
         src/Lzma.Ui/ViewModels/MainViewModel.cs:48–49  byte[]? _archiveBytes; string? _archivePassword
             :1246–1249 StoreOpenedArchive(bytes, password) — хранение на всю сессию архива
             :1144–1145, :1191–1192, :1221–1222, :2319–2320 — обнуление при закрытии/смене
             :1315, :1423 — передача в сервис
         src/Lzma.Ui/Services/LzmaArchiveService.cs:402–403, :470–471 — Encoding.UTF8.GetBytes(password)
             и CryptographicOperations.ZeroMemory(passwordBytes) в finally
         Логирование пароля не обнаружено (grep по StatusMessage/Debug/Console/Trace — пусто)
         Остаточный риск: неизменяемый string в managed heap не стирается (копии, GC, dump)

SEC-009  src/Lzma.Core/Zip/ZipStreamWriter.cs:288–295 и :398–405
             catch (OperationCanceledException) { throw; } catch (Exception) { return InvalidData; }
             → отказ записи/диска вокруг источника и вывода сообщается как «некорректные данные»
         src/Lzma.Core/SevenZip/Writing/SevenZipArchiveWriter.Solid.cs:339–346
             catch (Exception) → InternalError (диагноз потери места/доступа не различим)
         src/Lzma.Ui/Services/LzmaArchiveService.cs:265–272 — только IOException/
             UnauthorizedAccessException маппятся; ArgumentException (SetVolumes),
             InvalidOperationException, FileNotFoundException, AggregateException (rollback-failure)
             покидают сервис как faulted Task
         src/Lzma.Ui/ViewModels/MainViewModel.cs:1826–1834 — try/finally без catch
         src/Lzma.Ui — нет AppDomain.UnhandledException / TaskScheduler.UnobservedTaskException
             (поведение зависит от внешнего AsyncRelayCommand из Ti-Soft.MvvmUtilites — не проверено)

WR-001   src/Lzma.Core/Zip/ZipStreamWriter.cs:87   e is null || IsNullOrEmpty(e.Name) || Name.Contains('\0')
         src/Lzma.Core/Zip/ZipWriter.cs:45          то же
         → НЕ отклоняются: '..'-сегменты, ведущий '/', абсолютные пути, Windows device-имена
         Сравнить: src/Lzma.Core/SevenZip/Writing/SevenZipArchiveWriter.cs:625 TryValidateWriterEntries,
             :773–806 (сегменты, IsSpecialEntryPathSegment "." / ".."), :1024–1040 (device-имена)
         Следствие: собственный экстрактор такой ZIP отклонит целиком
             (SevenZipArchiveDecoder.SafeExtraction.cs:52 TryBuildSafePath → false → InvalidData)
```

---

## F1. SEC-007: policy-граница экспериментального GOST

> **Решение владельца 2026-10-12 (Q12):** экспериментальный GOST имел проблему с
> производительностью, и проект планировал разделить сжатие и криптографию на два независимых
> модуля (`docs/plans/02_COMPRESSION_CRYPTO_SEPARATION.md`). Поэтому:
> **default сохраняется** (чтение/запись как сейчас) + добавляется флаг запрета для
> restricted-профиля; **развитие GOST v1 замораживается** до разделения модулей —
> новый authenticated-формат (v2), оптимизация производительности GOST и миграция
> в этой фазе **не делаются**; E2/E3 применяются к GOST-ветке только в объёме устранения
> неконтролируемого исключения и аллокации (KDF-002), без изменения формулы ключа.

- **Допуск исполнителя:** design — `STRONG_ONLY`; реализация — `WEAK_UNDER_REVIEW`.
- **Allowlist (design):** ничего (read-only). **(реализация):**
  `src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs` и одна точка dispatch
  (`SevenZipFolderDecoder.cs`) **или** writer-опции; один test-файл. Публичный API — только
  по решению владельца.

**Что сделать**

1. Design (read-only): определить, что значит «opt-in» для экспериментального GOST:
   - чтение: должен ли архив с GOST-coder отклоняться в профильном/ограниченном режиме и
     приниматься при явном флаге; как это выразить без публичного API-дрейфа
     (например, `SevenZipDecodeOptions.AllowExperimentalGost`, default — текущее поведение,
     чтобы не сломать существующие архивы потребителей; либо default=запрет с явной миграцией);
   - запись: должен ли writer требовать явный флаг/предупреждение;
   - какие сообщения возвращаются (не «неверный пароль», а «экспериментальный формат не
     разрешён политикой»);
   - как не сломать 22+ существующих GOST-тестов (`tests/Lzma.Core.Tests/SevenZip/Crypto/
     SevenZipArchiveDecoderGost*`, `SevenZipArchiveReaderGostEncryptedHeader.Tests.cs`,
     `Crypto/Gost/**`).
2. Реализация (после утверждения): один флаг + одна точка проверки + тесты
   `GOST-01/02/03` (профиль по умолчанию отклоняет/принимает; явный opt-in работает;
   неизвестные/запрещённые experimental ID отклоняются).
3. Синхронизировать формулировки README/`docs/STAGE16_GOST_STATUS.md` **отдельным docs-only
   коммитом** (не смешивать с кодом).

**Запреты:** не изобретать authenticated GOST v2 в этой фазе; не менять стандартный AES ради
GOST; не менять приватные method ID.

**Приёмка F1:** design-отчёт утверждён владельцем; реализация не ломает существующие
GOST-тесты; поведение по умолчанию явно задокументировано; нет заявлений об аутентификации
формата.

---

## F2. SEC-008: карта владения секретами (read-only)

- **Допуск исполнителя:** `WEAK_OK` (сбор фактов). **Production/тесты не менять.**

**Что сделать**

1. Построить карту жизненного цикла пароля: UI-ввод (`AvaloniaPasswordPrompt`,
   `AvaloniaCreatePasswordPrompt`, `PasswordWindow.axaml.cs`, `CreatePasswordWindow.axaml.cs`)
   → `MainViewModel._archivePassword` (`:48–49`, `:1246–1249`) → `LzmaArchiveService`
   (`:402–403`, `:470–471`, `WithOptions` `:602`) → `SevenZipPassword`/`byte[]` → KDF
   (`SevenZipAesKeyDerivation`, `SevenZipGostKeyDerivation`, `WinZipAes.DeriveKeys`) → очистка.
2. Для каждой точки указать: тип носителя (`string` / `byte[]` / `SevenZipPassword`),
   время жизни, кто очищает, есть ли путь, где очистка не выполняется (исключение, ранний
   return, отмена), попадает ли значение в сообщения/логи/исключения.
3. Проверить сценарии: отмена операции, отказ открытия, смена архива, закрытие окна,
   повторный запрос пароля после `previousAttemptFailed`, путь создания архива с паролем.
4. Сформулировать **минимальные** изменения (не «переписать всё на SecureString»):
   где достаточно обнуления в `finally`, где — передачи `ReadOnlySpan<char>`/`char[]`,
   где ничего менять не нужно.
5. Явно указать, что гарантированно недостижимо (копии immutable `string` в managed heap,
   crash dump, swap) — это должно попасть в документацию как ограничение, а не замалчиваться.

**Deliverable:** `F2_SECRET_LIFECYCLE_MAP.md` в `tasks/` (таблица «точка → носитель → время
жизни → очистка → риск → минимальное действие»).

**Приёмка F2:** каждая точка имеет file:line; ни одна не помечена «безопасно» без указания,
кто и где очищает; production/тесты не изменены; отчёт не обещает гарантированного стирания
всех копий.

---

## F3. SEC-008: узкие фиксы по карте F2

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`. **Зависит от:** F2.
- **Allowlist:** файлы, названные в утверждённой карте F2 (не более двух production-файлов за
  шаг) + один test-файл.

**Что сделать**

1. Выполнить только те пункты карты, которые не меняют публичный API: обнуление owned-буферов
   в `finally`, отпускание ссылок при закрытии/отмене, запрет попадания пароля в сообщения
   об ошибках и в `ToString()`/исключения.
2. Добавить тест(ы) `SECRET-01/02`: пароль не появляется в статусных сообщениях/результатах;
   ViewModel отпускает ссылку при close/cancel (проверяется наблюдаемым поведением, а не
   через reflection в приватные поля, если это возможно; иначе — обосновать).
3. Не менять `SevenZipPassword` (он уже корректен) и не вводить `SecureString`
   (в .NET не рекомендуется).

**Приёмка F3:** тесты зелёные; `MainViewModelPasswordTests.cs`,
`MainViewModelZipEncryptionTests.cs`, `MainViewModelStreamingExtractAesTests.cs` зелёные;
полный suite зелёный; diff ограничен картой F2.

---

## F4. SEC-009: decision table границы ошибок (read-only)

- **Допуск исполнителя:** `STRONG_ONLY` (design) + `WEAK_OK` (сбор таблицы).
- **Allowlist:** ничего (read-only).

**Что сделать**

1. Составить таблицу для существующего API (без изменения сигнатур):
   «фаза/отказ → текущий результат или исключение → что теряет вызывающий → целевая
   семантика». Покрыть: чтение архива, парсинг заголовка, KDF, декодирование folder/члена,
   проверку CRC/HMAC, запись на диск, публикацию, cleanup после commit, отмену, конфликт
   назначения, нехватку места, отсутствие доступа.
2. Отдельно разобрать подтверждённые дефекты:
   - ERR-002 (`ZipStreamWriter.cs:288–295`, `:398–405`): отказ вывода/диска → `InvalidData`;
   - `SevenZipArchiveWriter.Solid.cs:339–346`: отказ → `InternalError` без различения причины;
   - ERR-003 (`LzmaArchiveService.cs:265–272`): немарппированные исключения транзакции томов;
   - ERR-003a: `StagedVolumeConflictException` → `InternalError` (диагноз конфликта теряется).
3. Решить, что можно исправить **без** изменения публичного API (например, более точный
   существующий enum-значение, сохранение исключения внутри результата, сообщение в UI),
   а что требует нового API (отложить и передать владельцу).
4. Определить порядок шагов F5/F6 и критерий «информация не потеряна».

**Deliverable:** `F4_ERROR_MODEL_DECISION_TABLE.md` в `tasks/`.

**Приёмка F4:** таблица покрывает все перечисленные фазы; каждый дефект имеет целевую
семантику и способ проверки тестом; нет предложений глобального `catch`; production не изменён.

---

## F5. RED+Fix `ERR-01` (ERR-002): отказ диска отличим от «некорректные данные»

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`. **Зависит от:** F4.
- **Allowlist:** `src/Lzma.Core/Zip/ZipStreamWriter.cs` + один test-файл
  (`tests/Lzma.Core.Tests/Zip/ZipStreamWriter.Tests.cs`).

**Что сделать**

1. RED: запись ZIP в выходной поток, который бросает `IOException` (например,
   `ThrowBeforeCrossingWriteStream`-подобный helper или тестовый поток-заглушка) → ожидать
   результат, отличный от `ZipWriteResult.InvalidData` (целевое значение — по F4; если
   подходящего значения в существующем enum нет, шаг блокируется и решение передаётся
   владельцу: **не** добавлять публичное enum-значение без утверждения).
2. Fix: сузить `catch` до фактических ошибок чтения источника (`IOException`,
   `UnauthorizedAccessException`, `ArgumentException` от hostile-источника — по F4),
   сохранив `catch (OperationCanceledException) { throw; }` первым; отказ **вывода**
   не маскировать под ошибку данных.
3. Не менять поведение при действительно коротком/битом источнике
   (`crcSource.BytesRead != uncompSize` → `InvalidData`, `:284–285`).

**Приёмка F5:** RED→GREEN; `ZipStreamWriter*.Tests.cs`, `LzmaArchiveServiceCreateZipToFileTests.cs`,
`MainViewModelZip*` зелёные; полный suite зелёный; публичный API не изменён (или изменение
утверждено владельцем и зафиксировано в журнале отклонений `02_ROADMAP.md`).

---

## F6. ERR-003: маппинг исключений транзакции томов в сервисе

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`. **Зависит от:** A10 (SEC-002 gate), F4.
- **Allowlist:** `src/Lzma.Ui/Services/LzmaArchiveService.cs`,
  `src/Lzma.Ui/ViewModels/MainViewModel.cs` (не более одного из них за шаг) + один test-файл.

**Что сделать**

1. RED (тест уровня сервиса): смоделировать ситуацию, в которой `Commit()` бросает
   `AggregateException`/`FileNotFoundException`, и `StagedVolumeSet.SetVolumes` —
   `ArgumentException`; ожидать, что сервис возвращает контролируемый результат
   (`SevenZipArchiveWriteResult.InternalError` или более точное значение по F4), а не
   faulted Task.
2. Fix: расширить маппинг в `CreateArchiveToFileAsync` на типы, которые реально могут прийти
   из `StagedVolumeSet` (перечислены в общем контексте), **не** превращая это в
   `catch (Exception)`: перечислить типы явно и сохранить `OperationCanceledException`
   проброшенным.
3. Если F4 утвердил улучшение диагностики — передать в UI сообщение, не содержащее пароля
   и не содержащее полного пути к backup (согласовать с F2/F3).
4. Не менять контракт `StagedVolumeSet` (M6/M7) и не менять публичный API Core.

**Приёмка F6:** RED→GREEN; `Lzma.Ui.Tests` полностью зелёный; отмена по-прежнему
пробрасывается как `OperationCanceledException` (проверить существующими
`MainViewModelCancelTests.cs`); нет `catch (Exception)` без перечисления причин.

---

## F7. RED+Fix `WR-01` (WR-001): валидация имён записей в ZIP-writer

- **Breaking change подтверждён владельцем 2026-10-12 (Q13 = а):** имена с `..`-сегментами,
  абсолютные, с ведущим `/`, Windows device-имена и NUL начинают отклоняться.
- **Допуск исполнителя:** RED — `WEAK_OK`; fix — `WEAK_UNDER_REVIEW`.
- **Allowlist:** `src/Lzma.Core/Zip/ZipStreamWriter.cs`, `src/Lzma.Core/Zip/ZipWriter.cs`
  + один test-файл.

**Что сделать**

1. RED: `ZipStreamWriter.Write` и `ZipWriter.Write` с именами `../evil.txt`, `/abs/x`,
   `C:\\x`, `dir/../../x`, `CON`, `NUL.txt`, `a\0b`, пустое имя → ожидать контролируемый
   отказ (существующее значение `ZipWriteResult.InvalidData`); одновременно characterization-тест:
   валидные имена (`docs/a.txt`, `a b.txt`, `dir/`, кириллица, длинные пути) продолжают
   работать **без изменения байт результата**.
2. Fix: выделить/переиспользовать проверку имён, эквивалентную 7z-writer
   (`SevenZipArchiveWriter.cs:773–806`, `:1024–1040`). **Предпочтительно** переиспользовать
   существующую логику, а не дублировать: если она приватная в 7z-writer — вынести в
   internal-помощник (один новый файл допускается, но это должно быть обосновано в отчёте).
3. Не менять формат записи имён (UTF-8, замена `\\` на `/`, хвостовой `/` для каталогов).
4. Зафиксировать в отчёте, что это **изменение поведения публичного API** (ранее
   принимаемые имена теперь отклоняются). Решение владельца получено (Q13 = а) —
   дополнительно подтверждать не требуется; факт решения указать в отчёте.

**Приёмка F7:** RED→GREEN; все ZIP-writer тесты и round-trip тесты
(`ZipReader.Tests.cs`, `ZipStreamExtractor.Tests.cs`, `LzmaArchiveServiceZipStreamingTests.cs`,
`MainViewModelZip*`) зелёные; архив, созданный writer-ом, извлекается собственным
экстрактором (round-trip) — асимметрия устранена; полный suite зелёный.
