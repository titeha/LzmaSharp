# Review packet — шаг B5a (стадинг и публикация folder-а в 7z-маршруте, SEC-001)

> Пакет собран тимлидом (`qwen3.8-max`) для кросс-семейного ревью. Исполнитель — мидл `qwen3.7-plus`.
> HEAD базы: `9340902` (RED-тесты B5, локальный, не запушен). Spec-pack: `.agent/tasks/B5A_SPEC_PACK.md`.
> Дизайн: `.agent/plans/security-remediation-2026-09-30/tasks/B1_SEC001_DESIGN_REPORT.md` §3.1, §3.4, §3.5;
> вердикт архитектора `REVIEWER_B1_DESIGN.md` (требования R1–R8); решения владельца `B1_AMENDMENT_DECISIONS.md`.

## 1. Требования к диффу

- Единственный production-файл: `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs`
  (ядро `ExtractHeaderToDirectory`, используется обоими входами — span и stream).
- Механика берётся из уже принятого в проекте образца (ZIP-маршрут после B3) через общий
  internal-тип `StagedExtractionJournal`; журнал НЕ изменяется в этом шаге.
- Инварианты: (1) конечный путь не открывается на запись до проверки результата; (2) публикация
  folder-а выполняется только после `decodeFolder == Ok` и `routing.IsComplete && !SizeOverflow
  && !CrcMismatch`, и строго ПОСЛЕ `Dispose` всех временных потоков (R1: Windows не позволяет
  переносить открытый файл); (3) откат всей операции с восстановлением прежних байт
  (backup-first rename), файл без backup не удаляется никогда; (4) пустые файлы больше не пишутся
  сразу в конечный путь, а публикуются в общей фазе; (5) согласованная форма путей — внешние
  FS-вызовы ядра обязаны использовать тот же `ToFileSystemPath`, что и журнал, иначе возникает
  асимметрия, обходящая охрану `overwrite: false` на длинных путях.
- НЕ должны измениться: `TryPrepareExistingFileForOverwrite` (шаг B6), `HasFileOnPath`/
  `HasFileOnDirectoryPath` в `SafeExtraction.cs` (общие с ZIP, шаг B5c), `SubstreamRoutingWriter.cs`,
  `StagedExtractionJournal.cs`, ZIP-маршрут, enum'ы, публичный API, `src/Lzma.Ui/**`, тесты
  (включая RED-тесты B5), предварительная валидация путей и проверки конфликтов, поведение при
  `overwrite: false`, частичное извлечение (`filterActive`, `selected`, `Stream.Null` и ПОРЯДОК
  сегментов), прогресс и `currentFile?.Report`, применение метаданных (остаётся ПОСЛЕ commit),
  граница ошибок и все возвращаемые коды, `decodeFolder`.
- Порядок `Commit()` не должен меняться относительно применения метаданных: семантика при битом
  FILETIME (return InvalidData после commit, без отката) сохраняется — её пересмотр относится к B7.

## 2. Факты верификации тимлида

```text
Rebuild: 0 ошибок, 67 уникальных предупреждений (baseline сохранён)
Lzma.Core.Tests: 1740 passed / 0 failed / 0 skipped  (до шага: 1738 passed + 2 failed — RED-тесты B5)
Lzma.Ui.Tests:   226 passed / 0 failed / 0 skipped
точечно SevenZipExtractTransactional: 2 passed  (RED-тесты TX-EX-04 зеленеют)
точечно FullyQualifiedName~SevenZip: 1222 passed / 0 failed  (все 7z-тесты, включая частичное
  извлечение, прогресс, отмену, тома и реальные фикстуры AES/LZMA2/PPMd/BCJ2/ГОСТ)
git diff --numstat: 51/34 в одном файле; git diff --name-only: только SevenZipArchiveDecoder.cs
git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |enum )" → ПУСТО (публичный API не изменён)
git diff --check → пусто; git status --short → один изменённый production-файл
Структура подтверждена чтением кода (строки 1186–1225): проверка routing → finally { Dispose } →
  публикация folder-а → (после цикла folder-ов) публикация пустых файлов → journal.Commit() →
  committed = true → best-effort CleanupAfterCommit → внешний finally { if (!committed) Rollback() }
```

## 3. Дифф (полностью)

```diff
diff --git a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
index 980e50e..5074984 100644
--- a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
+++ b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
@@ -925,15 +925,14 @@ public static partial class SevenZipArchiveDecoder
       if (!rootWithSep.EndsWith(Path.DirectorySeparatorChar))
         rootWithSep += Path.DirectorySeparatorChar;
 
-      // Отслеживаем всё созданное на диске — для отката при сбое декода (см. try/finally ниже),
-      // чтобы при неудаче на диске «ничего не осталось», включая саму целевую папку.
-      var createdDirs = new List<string>();
-      var createdFiles = new List<string>();
+      // Журнал staged-извлечения: временные файлы рядом с назначением, публикация только после
+      // успешной проверки folder-а и Dispose потоков, откат с восстановлением прежних байт при сбое.
+      var journal = new StagedExtractionJournal();
 
-      if (!Directory.Exists(root))
+      if (!Directory.Exists(StagedExtractionJournal.ToFileSystemPath(root)))
       {
-        Directory.CreateDirectory(root);
-        createdDirs.Add(root);
+        Directory.CreateDirectory(StagedExtractionJournal.ToFileSystemPath(root));
+        journal.TrackCreatedDirectory(root);
       }
 
       StringComparer pathComparer = OperatingSystem.IsWindows()
@@ -1034,23 +1033,28 @@ public static partial class SevenZipArchiveDecoder
       // Создаёт недостающие уровни каталога, запоминая каждый созданный (для отката).
       void CreateDirsTracked(string directory)
       {
-        if (string.IsNullOrEmpty(directory) || Directory.Exists(directory))
+        if (string.IsNullOrEmpty(directory) || Directory.Exists(StagedExtractionJournal.ToFileSystemPath(directory)))
           return;
 
         var missing = new Stack<string>();
-        for (string? cur = directory; cur is not null && !Directory.Exists(cur); cur = Path.GetDirectoryName(cur))
+        for (string? cur = directory; cur is not null && !Directory.Exists(StagedExtractionJournal.ToFileSystemPath(cur)); cur = Path.GetDirectoryName(cur))
           missing.Push(cur);
 
         while (missing.Count > 0)
         {
           string d = missing.Pop();
-          Directory.CreateDirectory(d);
-          createdDirs.Add(d);
+          Directory.CreateDirectory(StagedExtractionJournal.ToFileSystemPath(d));
+          journal.TrackCreatedDirectory(d);
         }
       }
 
       try
       {
+        // Пустые файлы: данных для проверки нет (empty-stream CRC проверен на этапе плана),
+        // поэтому отдельная проверка не нужна, но публикация выполняется вместе с остальными —
+        // после успешного декодирования всех folder-ов.
+        var emptyStaged = new List<(string Staged, string Final)>();
+
         // Каталоги и пустые файлы; для файлов с данными проверяем конфликты/overwrite здесь,
         // а сами данные пишем потоково ниже.
         for (int i = 0; i < entries.Length; i++)
@@ -1080,10 +1084,10 @@ public static partial class SevenZipArchiveDecoder
 
           CreateDirsTracked(dir);
 
-          if (Directory.Exists(fullPath))
+          if (Directory.Exists(StagedExtractionJournal.ToFileSystemPath(fullPath)))
             return SevenZipArchiveDecodeResult.InvalidData;
 
-          if (File.Exists(fullPath))
+          if (File.Exists(StagedExtractionJournal.ToFileSystemPath(fullPath)))
           {
             if (!overwrite)
               return SevenZipArchiveDecodeResult.InvalidData;
@@ -1092,11 +1096,13 @@ public static partial class SevenZipArchiveDecoder
               return SevenZipArchiveDecodeResult.InvalidData;
           }
 
-          // Пустой файл создаём сразу; файл с данными будет записан потоком ниже.
+          // Пустой файл: создаём staged рядом с назначением, публикация — после commit.
           if (plan[i].Kind == ExtractEntryKind.EmptyFile)
           {
-            File.WriteAllBytes(fullPath, []);
-            createdFiles.Add(fullPath);
+            string stagedEmpty = journal.CreateStagedPath(fullPath);
+            journal.TrackUnpublishedStaged(stagedEmpty);
+            File.WriteAllBytes(StagedExtractionJournal.ToFileSystemPath(stagedEmpty), []);
+            emptyStaged.Add((stagedEmpty, fullPath));
           }
         }
 
@@ -1128,6 +1134,7 @@ public static partial class SevenZipArchiveDecoder
 
           var openStreams = new List<FileStream>();
           var segments = new List<SubstreamRoutingWriter.Segment>();
+          var folderStaged = new List<(string Staged, string Final)>();
 
           try
           {
@@ -1143,9 +1150,11 @@ public static partial class SevenZipArchiveDecoder
               if (!filterActive || selected[i])
               {
                 folderFirstName ??= plan[i].Name;
-                var fs = new FileStream(fullPaths[i], FileMode.Create, FileAccess.Write);
+                string stagedPath = journal.CreateStagedPath(fullPaths[i]);
+                journal.TrackUnpublishedStaged(stagedPath);
+                var fs = new FileStream(StagedExtractionJournal.ToFileSystemPath(stagedPath), FileMode.Create, FileAccess.Write);
                 openStreams.Add(fs);
-                createdFiles.Add(fullPaths[i]);
+                folderStaged.Add((stagedPath, fullPaths[i]));
                 segments.Add(new SubstreamRoutingWriter.Segment(fs, plan[i].Size, plan[i].HasCrc, plan[i].ExpectedCrc));
               }
               else
@@ -1187,29 +1196,37 @@ public static partial class SevenZipArchiveDecoder
             foreach (FileStream fs in openStreams)
               fs.Dispose();
           }
+
+          // Публикация folder-а: все временные потоки закрыты (R1 — Windows не позволяет
+          // переносить открытый файл), раскладка и CRC проверены.
+          // При return внутри try этот код не выполняется — откат делает журнал.
+          foreach ((string stagedPath, string finalPath) in folderStaged)
+          {
+            journal.Publish(stagedPath, finalPath);
+            journal.RemoveUnpublishedStaged(stagedPath);
+          }
         }
 
+        // Публикация пустых файлов: данных для проверки нет, публикация вместе с остальными.
+        foreach ((string stagedEmpty, string finalEmpty) in emptyStaged)
+        {
+          journal.Publish(stagedEmpty, finalEmpty);
+          journal.RemoveUnpublishedStaged(stagedEmpty);
+        }
+
+        journal.Commit();
         committed = true;
+
+        // Best-effort удаление backup-файлов; отказ очистки не отменяет успех операции.
+        try { journal.CleanupAfterCommit(); }
+        catch (IOException) { }
+        catch (UnauthorizedAccessException) { }
       }
       finally
       {
-        // При любом сбое до commit — удаляем всё созданное (файлы, затем каталоги в обратном порядке).
+        // При любом сбое до commit — откат всей операции с восстановлением прежних байт.
         if (!committed)
-        {
-          for (int i = createdFiles.Count - 1; i >= 0; i--)
-          {
-            try { if (File.Exists(createdFiles[i])) File.Delete(createdFiles[i]); }
-            catch (IOException) { }
-            catch (UnauthorizedAccessException) { }
-          }
-
-          for (int i = createdDirs.Count - 1; i >= 0; i--)
-          {
-            try { if (Directory.Exists(createdDirs[i])) Directory.Delete(createdDirs[i], recursive: false); }
-            catch (IOException) { }
-            catch (UnauthorizedAccessException) { }
-          }
-        }
+          journal.Rollback();
       }
 
       for (int i = 0; i < fileCount; i++)
```

## 4. RED-тесты, которые закрывает шаг (добавлены в шаге B5, коммит 9340902)

Файл `tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs` (204 строки),
фикстура `TestData/Real/aes_lzma2_solid_multifile_pwd_mhe_off.7z` (реальный 7-Zip: AES-256 + LZMA2,
один solid folder, члены `alpha.txt`, `nested/beta.txt`, `empty.bin`), пароль архива
`LzmaSharp-AES-Stage15`, извлечение с НЕВЕРНЫМ паролем и `overwrite: true`:

1. `Извлечь_Перезапись_НеверныйПароль_SolidFolder_ПрежниеБайтыВсехЧленовСохранены` — sentinel-файлы
   созданы заранее для всех трёх членов (для `empty.bin` sentinel намеренно НЕ пустой); утверждения:
   результат не `Ok`, все три sentinel-файла существуют и совпадают байт-в-байт, остатков
   `*.tmp`/`*.bak` нет, посторонних файлов нет.
2. `Извлечь_Частичное_НеверныйПароль_ПрежниеБайтыВыбранногоЧленаСохранены` — то же с
   `shouldExtract: name => name == "alpha.txt"` (невыбранные подпотоки идут в `Stream.Null`).

До шага оба падали с текстом «прежний файл удалён — потеря данных (SEC-001): alpha.txt».

## 5. На что тимлид просит обратить особое внимание

1. **Порядок публикаций и R1.** Действительно ли публикация folder-а находится ПОСЛЕ блока
   `finally` с `Dispose` всех `openStreams`, и что при `return` внутри `try` (ветви маппинга
   результата и проверка `routing`) публикация не выполняется. Проверить, что Dispose происходит
   до `Publish` и в случае исключения (разворачивание стека), а не только при нормальном выходе.
2. **Частичное извлечение.** Порядок сегментов в `SubstreamRoutingWriter` обязан сохраниться
   (выбранные — файловые потоки, невыбранные — `Stream.Null` в том же порядке), иначе раскладка
   folder-а ломается. Проверить, что `folderStaged` содержит только выбранные подпотоки и что
   публикация не затрагивает невыбранные конечные пути.
3. **Пустые файлы.** Стадия создаётся до folder-цикла, публикуется после всех folder-ов и до
   `Commit()`. Оценить: корректно ли это при отказе folder-а (стадия должна быть удалена откатом),
   и нет ли случая, когда пустой файл публикуется, а данные folder-а — нет.
4. **Откат.** `journal.Rollback()` во внешнем `finally` при `!committed`: восстанавливаются ли
   прежние байты для уже опубликованных folder-ов (сценарий «отказ второго folder-а после
   успешной публикации первого»); удаляются ли неопубликованные стадии; удаляются ли созданные
   каталоги; не удаляется ли файл, существовавший до операции и не имеющий backup.
5. **Согласованная форма путей.** Все ли внешние FS-вызовы ядра обёрнуты через
   `StagedExtractionJournal.ToFileSystemPath` и не осталось ли асимметрии (журнал видит файл,
   а проверка нет), включая `Directory.Exists(root)`, `CreateDirectory`, `CreateDirsTracked`,
   `Directory.Exists(fullPath)`, `File.Exists(fullPath)`, запись staged-файлов. Отдельно:
   не передаётся ли расширенная форма туда, где она не нужна (например, в `fullPaths[]`,
   в метаданные или в `HasFileOnPath`).
6. **Метаданные и commit.** `Commit()` остался до применения метаданных; метаданные применяются
   к `fullPaths[i]` (конечные пути, не стадии). Оценить, не возникает ли окна, в котором файл
   опубликован, но атрибуты/временные метки ещё не применены, и критично ли это для контракта.
7. **Отсутствие изменений вне allowlist** и отсутствие регресса в возвращаемых кодах
   (`InvalidData`/`NotSupported`/`InternalError`/`Ok`), в границе ошибок (`IOException` и
   `UnauthorizedAccessException` → `InternalError`; `ArgumentException`/`NotSupportedException` →
   `InvalidData`), в поведении при `overwrite: false`.
8. **Остаточные риски, созданные шагом.** Есть ли новый класс поведения (например, рост числа
   файлов в каталоге назначения на время операции, остатки `.tmp`/`.bak` при аварии, поведение
   при нехватке места — pre-flight для 7z появится только в B5b).

ФОРМАТ ОТВЕТА (текстом, на русском; код/пути/идентификаторы — в оригинале):
```
VERDICT: APPROVE | APPROVE_WITH_COMMENTS | REQUEST_CHANGES
BLOCKING: <нумерованный список с file:line и конкретным сценарием отказа, либо «нет»>
MAJOR: <...>
MINOR: <...>
ПРОВЕРКИ 1–8: <по одному-два предложения вывода на каждый пункт, с file:line>
ЧТО НЕ ПОКРЫТО ТЕСТАМИ: <список с рекомендацией, в какой шаг отнести>
СОМНЕНИЯ/НЕЯСНОСТИ: <что не смог проверить и почему>
```
Требования к качеству: каждое утверждение подкрепляй `file:line` из фактического кода; не выдавай
предположения за факты — если поведение платформы (Linux/macOS) не подтверждено измерением, так и
напиши; запрещённые формулировки («атомарно», «полностью безопасно», «SEC-001 закрыт») не использовать.
Режим READ-ONLY: ничего не менять, сборку и тесты не запускать, файлы в репозитории не создавать
(в прошлый раз shell-редирект ревьюера создал в корне файл `nul` — на Windows это зарезервированное
имя устройства). Если считаешь решение тимлида (например, отложить обёртку `HasFileOnPath` в B5c
или сохранить `TryPrepareExistingFileForOverwrite` до B6) неверным — скажи прямо, со сценарием.

---

## 6. Аддендум тимлида (по итогам ревью) — пакет vs HEAD, MINOR-1

§2/§3 этого пакета были захвачены ДО доводки тимлида и не соответствуют HEAD `68bbfaf`:

- фактический `git diff b675c7e..68bbfaf --numstat`: **61/44** `SevenZipArchiveDecoder.cs`
  + **204/0** `tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs`
  (в §2 пакета заявлено 51/34 в одном файле);
- хунки обёрток `StagedExtractionJournal.ToFileSystemPath` (`:914`, `:1020`, `:1024`,
  `:1262/:1264`, `:1291/:1293`, `:1323/:1325`, `:1344`) в коммите присутствуют
  (19 вхождений `ToFileSystemPath` в диффе); в тексте §3 их нет.

Кросс-семейное ревью `deepseek/deepseek-flash` (2026-10-18) проведено по ФАКТИЧЕСКОМУ коду HEAD,
а не по тексту §3; расхождение классифицировано ревьюером как MINOR-1, ключевые факты
(numstat, отсутствие pre-flight длины пути в 7z, `StagedSuffixLength = 21`) перепроверены тимлидом
командами git/grep — подтвердились.

Итог ревью: **VERDICT: APPROVE_WITH_COMMENTS**, BLOCKING: нет, MAJOR: 2, MINOR: 6.
Полный отчёт: `.agent/reports/B5A_CROSS_FAMILY_REVIEW_deepseek-flash.md`.
Решения тимлида по находкам — в журнале канонического плана (02_ROADMAP.md) за 2026-10-18.
