# Review packet — шаг B6 (атрибуты прежнего файла, TX-EX-06, SEC-001)

Дата: 2026-10-19. Тимлид: qwen3.8-max (дизайн решения). Исполнитель: worker + qwen3.7-plus.
Режим ревью: READ-ONLY (без сборки/тестов/создания файлов/shell-редиректов).

## 1. Требования к шагу и решение тимлида

- Контракт (задание `.agent/plans/security-remediation-2026-09-30/tasks/B_SEC001_TRANSACTIONAL_EXTRACTION.md`
  §B6): атрибуты прежнего файла НЕ мутируются до успеха; при отказе восстанавливаются
  (TX-EX-06). Закрывает MINOR-3 ревью B5a (7z ставил `FileAttributes.Normal` до проверок —
  откат возвращал байты, но не атрибуты) и MINOR-4 ревью B5c (`File.SetAttributes` в этом
  helper'е был последним необёрнутым FS-вызовом маршрута — ложный отказ при `overwrite: true`
  на длинных путях без long-path opt-in).
- РЕШЕНИЕ ТИМЛИДА (оценивай его, а не только дифф): удалить вызов
  `TryPrepareExistingFileForOverwrite` из 7z-маршрута и удалить осиротевший helper —
  выравнивание с ZIP, где вызов удалён в B3: backup-first публикация (rename `final → .bak`,
  затем `staged → final`) не требует снятия ReadOnly (rename разрешён при праве записи на
  каталог), удаление `.bak` с ReadOnly обрабатывается журналом (фикс B3), а откат
  `.bak → final` возвращает ТОТ ЖЕ файловый объект ⇒ байты и атрибуты сохраняются без
  `TrackAttributeChange`. Журнал не тронут, мёртвая ветвь `TrackAttributeChange` не подключалась.
- Осознанное краевое следствие (зафиксировано исполнителем): заблокированный/недоступный на
  запись файл при `overwrite: true` раньше давал ранний `InvalidData` (catch
  `UnauthorizedAccessException`/`IOException` в helper'е), теперь откажет на публикации
  (`IOException` → `InternalError` + корректный откат) либо операция удастся (rename по праву
  на каталог) — как в ZIP.
- Allowlist: `SevenZipArchiveDecoder.cs` (только удаление вызова),
  `SevenZipArchiveDecoder.SafeExtraction.cs` (только удаление helper'а),
  `tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs` (2 новых теста +
  приватные хелперы). Примечание: allowlist задания B6 устарел (не включал decoder) —
  матрица конфликтов 02_ROADMAP.md §5 относит SevenZipArchiveDecoder.cs к B6.
  ЗАПРЕЩЕНО и не тронуто: журнал, ZipExtractor, UI, docs, enum'ы, Dispose-цикл folder-а
  (MINOR-4 ревью B5a — шаг B7), публичный API.

## 2. Факты верификации (тимлид, 2026-10-19; не доверять — перепроверять по коду)

- Ветка `fix/sec002-multivolume-transaction`, базовый HEAD `e215ec5`, изменения НЕ закоммичены.
- `git diff --numstat`: 0/26 `SevenZipArchiveDecoder.SafeExtraction.cs`, 0/3
  `SevenZipArchiveDecoder.cs`, 177/0 тестовый файл. Других изменений нет.
- RED-доказательство (исполнитель, отчёт `.agent/reports/B6_EXECUTION_REPORT.md` §RED):
  TX-EX-06 до фикса падал «атрибуты утрачены: expected ReadOnly|Hidden, actual Normal» —
  правильная причина. Характеризационный тест (240+overwrite) зелёный сразу (ожидалось).
- Прогон тимлида после фикса: полный Rebuild — 0 ошибок, 47 уникальных предупреждений
  (моей методикой подсчёта; baseline не вырос), 0 предупреждений из изменённых файлов;
  `Lzma.Core.Tests` 1755/0/0; `Lzma.Ui.Tests` 226/0/0; точечно Transactional +
  Real7zExtractOverwrite + Preflight — 21 passed (контракты успешной перезаписи ReadOnly
  и метаданных не сломаны).
- Остаточные упоминания `TryPrepareExistingFileForOverwrite`: только `<c>`-текст в комментарии
  нового теста (документация дефекта), не cref — CS1574 не возникает.
- Решение по POSIX (исполнитель): атрибутовая часть TX-EX-06 проверяется только на Windows
  (`if (OperatingSystem.IsWindows())`, комментарий в тесте) — на POSIX `Hidden` не является
  стандартным атрибутом, а `ReadOnly` маппится в бит записи с ФС-зависимым поведением;
  байты проверяются на всех ОС. Тест на POSIX выполняется (не skip) с ослабленной
  атрибутовной частью — оцени честность и достаточность.

## 3. Дифф (production)

diff --git a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs
index 0fb3081..d1b87fe 100644
--- a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs
+++ b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs
@@ -21,32 +21,6 @@ public static partial class SevenZipArchiveDecoder
     }
   }
 
-  /// <summary>
-  /// Подготавливает существующий файл к перезаписи.
-  /// Сейчас достаточно снять специальные атрибуты (в первую очередь ReadOnly),
-  /// чтобы обычная запись поверх файла не падала по доступу.
-  /// </summary>
-  internal static bool TryPrepareExistingFileForOverwrite(string fullPath)
-  {
-    try
-    {
-      File.SetAttributes(fullPath, FileAttributes.Normal);
-      return true;
-    }
-    catch (IOException)
-    {
-      return false;
-    }
-    catch (UnauthorizedAccessException)
-    {
-      return false;
-    }
-    catch (ArgumentException)
-    {
-      return false;
-    }
-  }
-
   /// <summary>
   /// Строит безопасный путь назначения для элемента архива.
   /// Запрещает абсолютные пути, пустые сегменты, "."/"..", и выход за пределы root.
diff --git a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
index cbd7e67..050aa14 100644
--- a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
+++ b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
@@ -1127,9 +1127,6 @@ public static partial class SevenZipArchiveDecoder
           {
             if (!overwrite)
               return SevenZipArchiveDecodeResult.InvalidData;
-
-            if (!TryPrepareExistingFileForOverwrite(fullPath))
-              return SevenZipArchiveDecodeResult.InvalidData;
           }
 
           // Пустой файл: создаём staged рядом с назначением, публикация — после commit.

## 4. Тесты шага

`tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs` (+177) — читать с диска:
- `Извлечь_Перезапись_НеверныйПароль_АтрибутыПрежнегоФайлаСохранены` (TX-EX-06): реальная
  фикстура `TestData/Real/aes_lzma2_solid_multifile_pwd_mhe_off.7z`, три sentinel-файла
  с `ReadOnly | Hidden`, неверный пароль, `overwrite: true`; после отказа: байты всех трёх
  членов целы; на Windows дополнительно атрибуты каждого sentinel сохраняют
  `ReadOnly | Hidden`; очистка `TryDeleteTreeWithAttributes` (снятие атрибутов перед удалением);
- `Извлечь_Перезапись_КомпонентИмени240_ПрежниеБайтыСохранены_PathTooLong` (характеризация,
  рекомендация ревью B5b): фикстура штатным writer'ом (приватный `BuildLzma2`), член
  с компонентом 240 символов, sentinel по тому же длинному пути через
  `StagedExtractionJournal.ToFileSystemPath`; `overwrite: true` → `PathTooLong`, байты целы,
  остатков `.tmp`/`.bak` нет;
- существующие тесты TX-EX-04 не изменены.

## 5. На что обратить особое внимание

1. **Полнота удаления**: вызов и helper удалены целиком; блок `if (File.Exists(...))`
   сохранил охрану `overwrite: false` → `InvalidData`; других semantic-потерь нет.
2. **Сохранность атрибутов при откате**: подтвердить по коду журнала (Publish: `final → .bak`
   rename; Rollback: `.bak → final` rename — тот же файловый объект) и по коду маршрута,
   что между снятием (теперь отсутствует) и публикацией НИЧТО не меняет атрибуты назначения
   до успеха; метаданные архива применяются после публикации (`:1344` SetAttributes обёрнут).
3. **Успешный путь**: `.bak` c ReadOnly удаляется в `CleanupAfterCommit` (фикс B3 — снять
   атрибут перед удалением) — не сломалось ли что-то в 7z после удаления helper'а
   (контракты `SevenZipReal7zExtractOverwriteReadOnly`/`…OverwriteMetadata` зелёны — 21 точечно).
4. **Краевое следствие** (§1): заблокированный/недоступный файл при `overwrite: true` —
   ранний `InvalidData` заменён на отказ в публикации (`InternalError` + откат) либо успех.
   Приемлемо ли выравнивание с ZIP; есть ли сценарий, где это пользовательский регресс
   (например, файл с ACL без записи, но каталог с записью: раньше InvalidData, теперь успех —
   данные перезаписаны; считается ли это потерей гарантии?).
5. **Тест TX-EX-06**: достаточность (байты + атрибуты всех трёх членов, включая пустой);
   честность POSIX-ослабления (атрибуты только Windows, байты везде; тест не skip-ается);
   корректность очистки; нет ли зависимости от хоста; характеристика 240 — изолирует ли
   pre-flight до backup ( sentinel не тронут).
6. **Границы**: журнал, ZipExtractor, UI, enum'ы, Dispose-цикл не тронуты; `TrackAttributeChange`
   остался мёртвым (не подключался) — корректно ли это при выбранном механизме (rename-back),
   или ветвь следовало удалить/подключить (удаление — вне allowlist шага).
7. **XML-док/комментарии**: комментарий теста про дефект (упоминание удалённого метода текстом)
   не вводит в заблуждение; доки удалённого helper'а не остались висеть.
8. **Регрессии кодов**: возвращаемые коды и граница ошибок маршрута не изменены;
   поведение `overwrite: false` не затронуто.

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
