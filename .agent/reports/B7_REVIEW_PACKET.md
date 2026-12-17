# Review packet — шаг B7 (много-членная семантика TX-EX-05, отмена, hardening отката)

Дата: 2026-10-19. Тимлид: qwen3.8-max. Исполнитель: worker + qwen3.7-plus.
Режим ревью: READ-ONLY (без сборки/тестов/создания файлов/shell-редиректов).

## 1. Требования к шагу

- Контракт владельца Q10 = а: whole-operation rollback — при отказе после публикации части
  членов ВСЕ затронутые файлы возвращаются (байты и, с B6, атрибуты), частичной публикации
  не остаётся. Новая диагностика/публичный API НЕ добавляются (решение владельца);
  задание: `.agent/plans/security-remediation-2026-09-30/tasks/B_SEC001_TRANSACTIONAL_EXTRACTION.md` §B7.
- Закрыть наблюдением ветвь, подтверждённую до сих пор только чтением (ревью B5a/B6):
  «отказ второго folder'а после успешной публикации первого → опубликованный Replaced
  восстанавливается из .bak».
- Hardening по MINOR-4/MINOR-5 ревью B5a: exception-safe Dispose-цикл потоков folder'а;
  удаление недостижимых внешних catch вокруг `CleanupAfterCommit`.
- Долги ревью B6: тест заблокированного назначения (FileShare.None), частичное извлечение +
  атрибуты, отмена при перезаписи.
- Allowlist: `SevenZipArchiveDecoder.cs` (только hardening) +
  `tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs` (4 новых теста).
  ЗАПРЕЩЕНО: журнал, routing-writer, ZIP, SafeExtraction, enum'ы, UI, docs, seam-инъекции.

## 2. Факты верификации (тимлид, 2026-10-19; не доверять — перепроверять по коду)

- Ветка `fix/sec002-multivolume-transaction`, базовый HEAD `eea2789`, изменения НЕ закоммичены.
- `git diff --numstat`: 23/4 `SevenZipArchiveDecoder.cs` + 324/0 тестовый файл. Другого нет.
- RED-GREEN матрица (исполнитель, `.agent/reports/B7_EXECUTION_REPORT.md`): все 4 теста —
  ЧЕСТНЫЕ ХАРАКТЕРИЗАЦИИ, зелёные ДО hardening (механизм отката реализован в B3/B5a/B6;
  дефектов не обнаружено — шаг добавляет наблюдение и робастность, а не чинит отказ).
  Фактические коды: отказ folder'а по CRC → `InvalidData`; отменённый token →
  `OperationCanceledException` ПРОБРАСЫВАЕТСЯ (внешние catch его не перехватывают);
  заблокированное назначение → `InternalError` (IOException из Publish).
- Multi-folder фикстура подтверждена по коду writer'а: `SevenZipWriterCompressionMethod.Copy`
  даёт отдельный folder на каждый непустой файл (`TryWriteCopyFoldersUnpackInfo`; структурный
  тест `Writing/SevenZipArchiveWriterMultiCopyStructure.Tests.cs`). Порча одного байта сырых данных
  второго члена (поиск паттерна в байтах архива) → CRC-mismatch только folder'а 2.
- Прогон тимлида после фикса: Rebuild — 0 ошибок, 47 уникальных предупреждений (моей
  методикой; baseline не вырос), 0 предупреждений из изменённых файлов (в т.ч. нет CA-предупреждения
  на `throw firstDisposeError`); `Lzma.Core.Tests` 1759/0/0; `Lzma.Ui.Tests` 226/0/0; точечно
  Transactional + Journal + Preflight — 24 passed.

## 3. Дифф (production)

diff --git a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
index 050aa14..4b2a562 100644
--- a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
+++ b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
@@ -1226,8 +1226,26 @@ public static partial class SevenZipArchiveDecoder
           }
           finally
           {
+            // MINOR-4 (ревью B5a): exception-safe disposal — если Dispose одного потока
+            // откажет, остальные всё равно закрываются, иначе Rollback не сможет удалить
+            // .tmp (Windows блокирует удаление открытого файла). Первое исключение
+            // запоминается и бросается ПОСЛЕ disposal всех потоков.
+            Exception? firstDisposeError = null;
             foreach (FileStream fs in openStreams)
-              fs.Dispose();
+            {
+              try
+              {
+                fs.Dispose();
+              }
+              catch (Exception ex)
+              {
+                // Запоминаем первое; остальные глушим — все потоки обязаны быть закрыты,
+                // иначе Rollback не сможет удалить .tmp на Windows.
+                firstDisposeError ??= ex;
+              }
+            }
+            if (firstDisposeError is not null)
+              throw firstDisposeError;
           }
 
           // Публикация folder-а: все временные потоки закрыты (R1 — Windows не позволяет
@@ -1251,9 +1269,10 @@ public static partial class SevenZipArchiveDecoder
         committed = true;
 
         // Best-effort удаление backup-файлов; отказ очистки не отменяет успех операции.
-        try { journal.CleanupAfterCommit(); }
-        catch (IOException) { }
-        catch (UnauthorizedAccessException) { }
+        // MINOR-5 (ревью B5a): внешние catch IOException/UnauthorizedAccessException удалены —
+        // CleanupAfterCommit сам глушит эти исключения внутри (плюс NotSupportedException,
+        // ArgumentException, SecurityException), поэтому внешние catch были недостижимы.
+        journal.CleanupAfterCommit();
       }
       finally
       {

## 4. Тесты шага

`tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs` (+324, четыре новых
теста, существующие не изменены) — читать с диска:
1. TX-EX-05 multi-folder: Copy-фикстура из двух членов, порча байта второго члена, sentinels
   (на Windows с ReadOnly|Hidden), `overwrite: true` → `InvalidData`; первый член
   (ОПУБЛИКОВАННЫЙ до отказа) восстановлен из `.bak` (байты + атрибуты на Windows), второй
   не тронут, остатков `.tmp`/`.bak` нет;
2. отмена: заранее отменённый token + `overwrite: true` → `OperationCanceledException`
   пробрасывается, sentinel цел, остатков нет; отмена срабатывает до первой мутации назначения (dest создан тестом, журнал его не отслеживает — удаление root в этом сценарии не ожидается);
3. заблокированное назначение (Windows; на POSIX видимый `Assert.Skip` с причиной):
   `FileStream(FileShare.None)` на конечном файле + `overwrite: true` → `InternalError`,
   байты целы после закрытия handle, остатков нет;
4. частичное извлечение + атрибуты: `shouldExtract` на один член реальной AES-фикстуры,
   неверный пароль → выбранный sentinel восстановлен (байты + атрибуты Windows),
   невыбранные не созданы.

## 5. На что обратить особое внимание

1. **MINOR-4 фикс (Dispose-цикл)**: все потоки закрываются даже при отказе одного; первое
   исключение запоминается (`??=`) и бросается ПОСЛЕ цикла. Оцени: (а) `throw` из `finally`
   маскирует первичное исключение, если try уже бросил — это НОВЫЙ класс или pre-existing
   (раньше `fs.Dispose()` в finally маскировал так же)?; (б) `throw firstDisposeError`
   сбрасывает stack trace исключения (CA2200-класс) — критично ли; (в) `catch (Exception)`
   шире прежнего — не проглотит ли `OperationCanceledException` на пути успеха (сценарий:
   Dispose бросает OCE?).
2. **MINOR-5 фикс**: подтверди по `StagedExtractionJournal.CleanupAfterCommit`, что внешние
   catch были недостижимы (внутренние глушат IOException/UACE/NotSupported/Argument/Security);
   нет ли иного исключения, способного теперь вылететь после commit и отменить успех
   (принцип SEC-002: post-commit cleanup не отменяет успех).
3. **TX-EX-05 тест**: действительно ли порча байта попадает ТОЛЬКО в pack-поток второго
   folder'а (риск ложного попадания в заголовок/CRC-таблицу — как тест это контролирует);
   действительно ли первый folder публикуется до отказа второго (порядок folder-ов в архиве);
   сила утверждений (восстановление из `.bak` именно опубликованного Replaced, атрибуты,
   остатки, каталоги).
4. **Отмена**: контракт «OCE пробрасывается» — согласован ли с остальным API (другие маршруты);
   удаление root откатом; нет ли пути, где отмена оставляет стадии.
5. **Заблокированное назначение**: корректность Windows-guard и видимого skip на POSIX;
   закрыт ли handle до финальных утверждений/очистки; InternalError + откат — полный ли
   (второй член не опубликован?).
6. **Частичное + атрибуты**: семантика shouldExtract (невыбранные не создаются), guard
   атрибутов, очистка.
7. **Границы**: только 2 файла allowlist; журнал/routing/enum/UI не тронуты; новых публичных
   API/исключений нет; seam не вводился.
8. **Соответствие Q10=а**: отсутствие диагностики «какие файлы опубликованы» корректно при
   whole-operation rollback (частичной публикации не остаётся) — согласен ли; не требует ли
   контракт большего (например, различения «отказ» и «частично восстановлено» в DoD SEC-001).

ФОРМАТ ОТВЕТА (текстом, на русском; код/пути/идентификаторы — в оригинале):
```
VERDICT: APPROVE | APPROVE_WITH_COMMENTS | REQUEST_CHANGES
BLOCKING: <нумерованный список с file:line и сценарием отказа, либо «нет»>
MAJOR: <...>
MINOR: <...>
ПРОВЕРКИ 1–8: <по одному-два предложения на пункт, с file:line>
ЧТО НЕ ПОКРЫТО ТЕСТАМИ: <список с рекомендацией, в какой шаг отнести>
СОМНЕНИЯ/НЕЯСНОСТИ: <что не смог проверить и почему>
```
Качество: каждое утверждение с file:line из фактического кода; предположения не выдавать за факты
(хост Windows; Linux/macOS не измерены); запрещённые формулировки («атомарно», «полностью
безопасно», «SEC-001 закрыт») не использовать.
