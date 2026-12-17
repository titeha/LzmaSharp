# Review packet — шаг B5b (pre-flight места и длины пути для 7z, SEC-001)

Дата: 2026-10-18. Тимлид: qwen3.8-max. Исполнитель: worker + qwen3.7-plus (+ доводка тимлида).
Режим ревью: READ-ONLY (без сборки/тестов/создания файлов/shell-редиректов).

## 1. Требования к шагу

- Закрыть MAJOR-1/MAJOR-2 кросс-семейного ревью B5a: для 7z-маршрута нет pre-flight длины пути
  (имя стадии +21 символ ⇒ компонент 235–255 давал InternalError вместо отказа до мутаций)
  и нет pre-flight места (пик ~2× при перезаписи).
- Два аддитивных значения СТРОГО В КОНЕЦ `SevenZipArchiveDecodeResult` (значения неявные):
  `InsufficientSpace` (5), `PathTooLong` (6). Изменение публичного API утверждено владельцем
  (D2 = а; PathTooLong подтверждён). Контракт:
  `.agent/plans/security-remediation-2026-09-30/tasks/B1_AMENDMENT_DECISIONS.md` §2.2, §2.3, §3.3.
- Образец — реализация ZIP: `src/Lzma.Core/Zip/ZipExtractor.cs:104–143` (место: skip size ≤ 0,
  насыщение суммы; длина: `IsPathTooLong(root, 0)` + per-entry extra = `StagedSuffixLength`
  для файлов, 0 для каталогов) и `HasInsufficientSpace` `:347–348`.
- Allowlist: `SevenZipArchiveDecodeResult.cs`, `SevenZipArchiveDecoder.cs` (production),
  новый `tests/Lzma.Core.Tests/SevenZip/SevenZipExtractPreflight.Tests.cs`.
  ЗАПРЕЩЕНО: `src/Lzma.Ui`, ZIP-маршрут, `StagedExtractionJournal.cs`, `SafeExtraction.cs`,
  чужие тесты, docs, перестановка enum, новый публичный API сверх двух значений.

## 2. Факты верификации (тимлид, 2026-10-18; не доверять — перепроверять по коду)

- Ветка `fix/sec002-multivolume-transaction`, базовый HEAD `fb32437`, изменения НЕ закоммичены.
- `git diff --numstat`: 31/0 `SevenZipArchiveDecodeResult.cs`, 64/0 `SevenZipArchiveDecoder.cs`;
  новый тестовый файл (10 тестов). Других изменений в worktree нет.
- RED-доказательство исполнителя (до pre-flight блока): end-to-end тест длинного имени падал
  с фактическим `InternalError` при ожидаемом `PathTooLong` — правильная причина
  (`.agent/reports/B5B_EXECUTION_REPORT.md` §3).
- После фикса и доводки (прогон тимлида): Build — 0 ошибок; предупреждений из изменённых файлов
  нет (baseline 67 не затронут); `Lzma.Core.Tests` 1750/0/0; `Lzma.Ui.Tests` 226/0/0;
  точечно Preflight + Transactional — 12 passed.
- Доводка тимлида поверх диффа исполнителя (всё в рамках allowlist):
  1. восстановлена строка существующего комментария (исполнитель случайно латинизировал «остаётся»);
  2. переименован helper `ComputeRequiredSpaceForTests` → `ComputeRequiredSpace`
     (production-вычисление не должно называться «ForTests»);
  3. XML-док `PathTooLong`: исправлен текст префикса (`\\?\`) и лимиты приведены в соответствие
     с `StagedExtractionJournal.FullPathLimit`/`IsPathTooLong` (Windows 32759 = 32767 − 8 запас,
     macOS 1024, POSIX 4096, компонент 255, на POSIX — байты UTF-8);
  4. цикл длины пути пропускает НЕВЫБРАННЫЕ записи (`if (!selected[i]) continue;`) — частичное
     извлечение не должно отклоняться из-за неизвлекаемого длинного имени; добавлен тест
     `ExtractToDirectory_Частичное_ДлинноеИмяНеВыбрано_ОперацияНеОтклоняется`.

## 3. Дифф (production, после доводки)
diff --git a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecodeResult.cs b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecodeResult.cs
index c11483a..9cff268 100644
--- a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecodeResult.cs
+++ b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecodeResult.cs
@@ -14,4 +14,35 @@ public enum SevenZipArchiveDecodeResult
   /// Внутренняя ошибка (неожиданное состояние).
   /// </summary>
   InternalError,
+
+  /// <summary>
+  /// На томе назначения недостаточно свободного места для распаковываемых данных.
+  /// Возвращается до первой записи на диск (кроме root-каталога, который создаётся ранее
+  /// и удаляется откатом через <c>StagedExtractionJournal.Rollback</c>);
+  /// существующие файлы не изменяются.
+  /// Оценка требуемого объёма приближённая: сумма распакованных размеров выбранных
+  /// не-каталогов без запаса и без учёта накладных расходов файловой системы
+  /// (блоки, записи каталогов). Значения ≤ 0 из недоверенного заголовка пропускаются,
+  /// сумма насыщается до <see cref="long.MaxValue"/>.
+  /// Измерение свободного места — best-effort: если том не определён или не готов,
+  /// проверка пропускается и операция выполняется.
+  /// Потребитель, не распознающий это значение, обязан трактовать любой результат,
+  /// отличный от <see cref="Ok"/>, как отказ.
+  /// </summary>
+  InsufficientSpace,
+
+  /// <summary>
+  /// Путь назначения, каталога или имени файла-стадии превышает лимит, принятый
+  /// в реализации: Windows — 32759 (документированный предел расширенного пути 32767
+  /// минус запас на префикс <c>\\?\</c>; файловые вызовы маршрута переводятся
+  /// в расширенную форму), macOS — <c>MAXPATHLEN</c> (1024), прочие POSIX —
+  /// <c>PATH_MAX</c> (4096); отдельный компонент имени — 255 (на POSIX измеряется
+  /// в байтах UTF-8; имя стадии добавляет 21 символ к последнему компоненту).
+  /// Возвращается до первой записи на диск (кроме root-каталога, который создаётся ранее
+  /// и удаляется откатом через <c>StagedExtractionJournal.Rollback</c>);
+  /// существующие файлы не изменяются.
+  /// Потребитель, не распознающий это значение, обязан трактовать любой результат,
+  /// отличный от <see cref="Ok"/>, как отказ.
+  /// </summary>
+  PathTooLong,
 }
diff --git a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
index 6573f45..f229888 100644
--- a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
+++ b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
@@ -1028,6 +1028,8 @@ public static partial class SevenZipArchiveDecoder
       // Создаём каталоги/пустые файлы и пишем данные потоково с ОТКАТОМ при сбое: если декод
       // какого-либо folder-а не удался (неверный пароль / неподдерживаемый метод / битый CRC),
       // удаляем всё созданное — на диске «ничего не остаётся» (как при декоде-в-память до записи).
+      // Флаг committed объявлен здесь (до pre-flight проверок), чтобы при раннем return из
+      // pre-flight finally вызвал journal.Rollback() и удалил root-каталог.
       bool committed = false;
 
       // Создаёт недостающие уровни каталога, запоминая каждый созданный (для отката).
@@ -1050,6 +1052,37 @@ public static partial class SevenZipArchiveDecoder
 
       try
       {
+        // Pre-flight: достаточно ли свободного места на томе назначения. Проверка выполняется
+        // до первой мутации (кроме root-каталога, созданного ранее и отслеживаемого журналом)
+        // и носит best-effort характер (квоты, резерв ФС, параллельные процессы), поэтому откат
+        // при IOException в середине записи остаётся обязательным.
+        {
+          long required = ComputeRequiredSpace(plan, selected);
+          if (Lzma.Core.Zip.ZipExtractor.HasInsufficientSpace(root, required))
+            return SevenZipArchiveDecodeResult.InsufficientSpace;
+        }
+
+        // Pre-flight: длина пути. Проверка выполняется до первой мутации, чтобы не начинать
+        // операцию, которая откажет на уровне ОС уже после публикации предыдущих элементов
+        // (и вернула бы общий InternalError вместо отличимого состояния).
+        // Каталоги проверяются без суффикса стадии (он добавляется только к именам файлов),
+        // потому что Directory.CreateDirectory на длинном пути тоже отказывает.
+        if (StagedExtractionJournal.IsPathTooLong(root, 0))
+          return SevenZipArchiveDecodeResult.PathTooLong;
+
+        // Невыбранные записи не стадируются и их каталоги не создаются, поэтому в проверке
+        // длины они не участвуют: частичное извлечение не должно отклоняться из-за длинного
+        // имени, которое не извлекается.
+        for (int i = 0; i < entries.Length; i++)
+        {
+          if (!selected[i])
+            continue;
+
+          int extra = entries[i].IsDirectory ? 0 : StagedExtractionJournal.StagedSuffixLength;
+          if (StagedExtractionJournal.IsPathTooLong(fullPaths[i], extra))
+            return SevenZipArchiveDecodeResult.PathTooLong;
+        }
+
         // Пустые файлы: данных для проверки нет (empty-stream CRC проверен на этапе плана),
         // поэтому отдельная проверка не нужна, но публикация выполняется вместе с остальными —
         // после успешного декодирования всех folder-ов.
@@ -1459,4 +1492,35 @@ public static partial class SevenZipArchiveDecoder
     finalSize = folderUnpackSizes[finalOutIndex];
     return SevenZipArchiveDecodeResult.Ok;
   }
+
+  /// <summary>
+  /// Вычисляет требуемое свободное место на томе назначения: сумма <c>Size</c> выбранных
+  /// не-каталогов из плана. Значения ≤ 0 (недоверенный заголовок) пропускаются;
+  /// сумма насыщается до <see cref="long.MaxValue"/>, чтобы переполнение не сделало
+  /// проверку молча неэффективной.
+  /// </summary>
+  /// <remarks>
+  /// Выделен в internal static: используется pre-flight-проверкой и напрямую покрывается
+  /// unit-тестами (насыщение, фильтр каталогов, пропуск ≤ 0, фильтр selected).
+  /// End-to-end-триггер <c>InsufficientSpace</c> для 7z отсутствует: нет шва инъекции
+  /// размеров в публичный API, а заполнение диска запрещено.
+  /// </remarks>
+  internal static long ComputeRequiredSpace(ExtractPlanEntry[] plan, bool[] selected)
+  {
+    long required = 0;
+    for (int i = 0; i < plan.Length; i++)
+    {
+      if (!selected[i])
+        continue;
+      if (plan[i].Kind == ExtractEntryKind.Directory)
+        continue;
+
+      long size = plan[i].Size;
+      if (size <= 0)
+        continue;
+
+      required = size > long.MaxValue - required ? long.MaxValue : required + size;
+    }
+    return required;
+  }
 }

## 4. Тесты шага

`tests/Lzma.Core.Tests/SevenZip/SevenZipExtractPreflight.Tests.cs` (новый, 10 тестов) — читать
с диска: end-to-end `PathTooLong` (имя 300 символов, фикстура штатным `SevenZipArchiveWriter`);
guard enum (значения 0..6, новые строго в конце); частичное извлечение с невыбранным длинным
именем → `Ok`; 7 unit-тестов `ComputeRequiredSpace` (сумма, каталоги, невыбранные, ≤ 0,
насыщение до `long.MaxValue`, пустой план, EmptyFile). Честная граница (в шапке файла):
end-to-end-триггер `InsufficientSpace` для 7z отсутствует — нет шва инъекции размеров
в публичный API, заполнение диска запрещено; аналог «честной границы» ZIP-тестов
(`ZipExtractPreFlightSpaceTests`).

## 5. На что обратить особое внимание

1. **Аддитивность enum**: значения строго в конце (значения неявные — вставка сдвинула бы
   числовые коды), XML-док не обещает больше, чем реализация; семантика зеркалит
   `ZipExtractResult.InsufficientSpace`/`PathTooLong`.
2. **Размещение pre-flight**: блок вставлен первым действием внутри внутреннего `try`
   (~:1052) с `finally { if (!committed) journal.Rollback(); }` (~:1277) — покрыты ли ВСЕ новые
   `return` откатом; root-каталог создаётся РАНЬШЕ (~:932–936) и отслеживается журналом —
   порядок создания намеренно не менялся (долг G4). Не осталось ли пути, где pre-flight
   выполняется после первой записи данных/создания подкаталогов.
3. **Соответствие индексов**: `plan[i] ↔ entries[i] ↔ selected[i]` (построение selected ~:836–846);
   случай `shouldExtract == null` → все selected == true; не выходит ли цикл длины
   (`i < entries.Length`) за границы `selected`.
4. **Пропуск невыбранных в цикле длины** (доводка 4): нет ли недопокрытия — родительские
   каталоги выбранных файлов создаются `CreateDirsTracked` и транзитивно покрыты проверкой
   компонентов файла? Корректно ли проверяются выбранные записи-каталоги (extra = 0)?
5. **Сумма места**: насыщение, пропуск ≤ 0 (недоверенный заголовок), только выбранные
   не-каталоги; best-effort семантика `HasInsufficientSpace` (tom не определён → false →
   операция не блокируется) честно отражена в XML-доке?
6. **Кросс-вызов `ZipExtractor.HasInsufficientSpace`** (internal, та же сборка, FullyQualified):
   решение тимлида — НЕ переносить helper в общий тип в этом шаге (минимальный дифф,
   один шаг = одна причина; перенос — отложенный долг архитектурного разделения).
   Критикуй прямо, если считаешь решение неверным.
7. **Тесты**: достаточность покрытия и отсутствие ложного покрытия; guard enum; корректность
   фикстуры (`SevenZipArchiveWriter.BuildArchive`, LZMA2); утверждение «dest отсутствует после
   отката» в end-to-end тесте — корректно ли для 7z (root создаётся до pre-flight).
8. **Регрессии**: нет изменений вне allowlist; возвращаемые коды и граница ошибок
   (`IOException`/`UnauthorizedAccessException` → `InternalError` и т.д.) не изменены;
   TX-EX-04 (B5a) зелёные; поведение `overwrite: false` не затронуто.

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
(Windows-хост; Linux/macOS не измерены); запрещённые формулировки («атомарно», «полностью
безопасно», «SEC-001 закрыт») не использовать.
