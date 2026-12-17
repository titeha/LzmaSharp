# Review packet — шаг B3 (SEC-001: staged-запись в ZIP-маршруте)

> Пакет собран тимлидом (qwen3.8-max) для кросс-семейного ревью. Исполнитель — мидл qwen3.7-plus;
> 4 дефекта найдены и исправлены тимлидом (см. §4). HEAD базы: d69a5a6 (RED-тесты B2).

## 1. Требования к диффу

- Дизайн: `.agent/plans/security-remediation-2026-09-30/tasks/B1_SEC001_DESIGN_REPORT.md` §3.1–§3.6.
- Решения владельца: D1=а (стадинг рядом с назначением, тот же том ⇒ rename), D2/D3 — шаги B3b.
- Verdict архитектора: `REVIEWER_B1_DESIGN.md` §4, требования R1–R8.
- Ключевые инварианты: (1) конечный путь не открывается на запись до проверки результата;
  (2) публикация только после Dispose потока стадии (R1, на Windows rename открытого файла отказывает — измерено);
  (3) backup-first rename: final→bak, затем tmp→final (атрибуты включая ReadOnly переносятся, измерено);
  (4) откат ВСЕЙ операции с восстановлением прежних байт, per-item catch, первичный результат сохраняется;
  (5) файл, существовавший до операции и не имеющий backup, не удаляется никогда;
  (6) tmp/bak строго в том же каталоге (R6, иначе rename вырождается в копирование);
  (7) commit point, затем best-effort cleanup — отказ очистки не отменяет успех;
  (8) публичный API и enum НЕ меняются (это шаг B3b); 7z-маршрут НЕ трогается (B5/B6).

## 2. Факты верификации тимлида

```text
build (Rebuild): 0 ошибок, 67 уникальных предупреждений (baseline сохранён)
Lzma.Core.Tests: 1701 passed / 0 failed / 0 skipped (было 1699+2 RED)
Lzma.Ui.Tests:   226 passed / 0 failed / 0 skipped
точечно ZipStreamExtractorTransactional: 2 passed
git diff --name-only: src/Lzma.Core/Zip/ZipExtractor.cs, src/Lzma.Core/Zip/ZipStreamExtractor.cs
новый файл (untracked): src/Lzma.Core/StagedExtractionJournal.cs
git diff -U0 | grep public/enum: пусто ⇒ публичный API не изменён
git diff --check: пусто
```

## 3. Дифф изменённых файлов

```diff
diff --git a/src/Lzma.Core/Zip/ZipExtractor.cs b/src/Lzma.Core/Zip/ZipExtractor.cs
index fa61340..5bd729a 100644
--- a/src/Lzma.Core/Zip/ZipExtractor.cs
+++ b/src/Lzma.Core/Zip/ZipExtractor.cs
@@ -37,9 +37,9 @@ public static class ZipExtractor
         entries.Count,
         i => entries[i].Name,
         i => entries[i].IsDirectory,
-        (i, fullPath) =>
+        (i, stagedPath) =>
         {
-          File.WriteAllBytes(fullPath, entries[i].Bytes);
+          File.WriteAllBytes(stagedPath, entries[i].Bytes);
           return ZipExtractResult.Ok;
         },
         destinationDirectory,
@@ -49,8 +49,9 @@ public static class ZipExtractor
   }
 
   /// <summary>
-  /// Общее ядро извлечения: валидация путей, создание каталогов, откат при сбое. Данные каждого
-  /// элемента пишет делегат <paramref name="writeAt"/> (index, полный путь) → результат.
+  /// Общее ядро извлечения: валидация путей, создание каталогов, staged-запись, публикация
+  /// после проверки и откат при сбое. Данные каждого элемента пишет делегат
+  /// <paramref name="writeAt"/> (index, staged-путь) → результат.
   /// </summary>
   internal static ZipExtractResult ExtractCore(
       int count,
@@ -98,14 +99,13 @@ public static class ZipExtractor
         fullPaths[i] = fp;
       }
 
-      var createdDirs = new List<string>();
-      var createdFiles = new List<string>();
+      var journal = new StagedExtractionJournal();
       bool committed = false;
 
       if (!Directory.Exists(root))
       {
         Directory.CreateDirectory(root);
-        createdDirs.Add(root);
+        journal.TrackCreatedDirectory(root);
       }
 
       // Создаёт недостающие уровни каталога, запоминая каждый созданный (для отката).
@@ -122,7 +122,7 @@ public static class ZipExtractor
         {
           string d = missing.Pop();
           Directory.CreateDirectory(d);
-          createdDirs.Add(d);
+          journal.TrackCreatedDirectory(d);
         }
       }
 
@@ -159,44 +159,40 @@ public static class ZipExtractor
           {
             if (!overwrite)
               return ZipExtractResult.InvalidData;
-
-            if (!SevenZipArchiveDecoder.TryPrepareExistingFileForOverwrite(fullPath))
-              return ZipExtractResult.IOError;
           }
 
           CreateDirsTracked(dir);
 
           currentFile?.Report(nameAt(i));
 
-          // Файл добавляется в откат ДО записи — при частичной потоковой записи он тоже удалится.
-          createdFiles.Add(fullPath);
-          ZipExtractResult written = writeAt(i, fullPath);
+          // Staged-запись: делегат пишет во временный файл рядом с конечным путём.
+          string stagedPath = journal.CreateStagedPath(fullPath);
+          journal.TrackUnpublishedStaged(stagedPath);
+          ZipExtractResult written = writeAt(i, stagedPath);
           if (written != ZipExtractResult.Ok)
             return written;
+
+          // Публикация: поток стадии уже закрыт (using внутри делегата), переносим файл на место.
+          journal.Publish(stagedPath, fullPath);
+          journal.RemoveUnpublishedStaged(stagedPath);
         }
 
+        // Все элементы успешно опубликованы — фиксируем.
+        journal.Commit();
         committed = true;
+
+        // Best-effort очистка backup-файлов; отказ не отменяет успех (семантика M4B).
+        try { journal.CleanupAfterCommit(); }
+        catch (IOException) { }
+        catch (UnauthorizedAccessException) { }
+
         return ZipExtractResult.Ok;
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
     }
     catch (OperationCanceledException)
diff --git a/src/Lzma.Core/Zip/ZipStreamExtractor.cs b/src/Lzma.Core/Zip/ZipStreamExtractor.cs
index 275fc7a..ed602cf 100644
--- a/src/Lzma.Core/Zip/ZipStreamExtractor.cs
+++ b/src/Lzma.Core/Zip/ZipStreamExtractor.cs
@@ -56,7 +56,7 @@ public static class ZipStreamExtractor
         entries.Count,
         i => entries[i].Name,
         i => entries[i].IsDirectory,
-        (i, fullPath) => WriteEntry(archive, entries[i], fullPath, token, progress, total, processed, password),
+        (i, stagedPath) => WriteEntry(archive, entries[i], stagedPath, token, progress, total, processed, password),
         destinationDirectory,
         overwrite,
         currentFile,
@@ -66,7 +66,7 @@ public static class ZipStreamExtractor
   // Пишет данные одного члена на диск: seek к данным по локальному заголовку → Store-копия/Deflate-декод
   // (или расшифровка WinZip-AES → декомпрессия для зашифрованных членов).
   private static ZipExtractResult WriteEntry(
-      Stream archive, ZipStreamEntry entry, string fullPath, CancellationToken token,
+      Stream archive, ZipStreamEntry entry, string stagedPath, CancellationToken token,
       IProgress<SevenZipProgress>? progress, long total, long[] processed, byte[]? password)
   {
     // Длины имени/extra берём из ЛОКАЛЬНОГО заголовка (могут отличаться от центрального).
@@ -94,7 +94,7 @@ public static class ZipStreamExtractor
 
     archive.Position = dataStart;
 
-    using var file = new FileStream(fullPath, FileMode.Create, FileAccess.Write);
+    using var file = new FileStream(stagedPath, FileMode.Create, FileAccess.Write);
 
     if (entry.IsEncrypted)
       return WriteEncryptedEntry(archive, entry, file, password, progress, total, processed);
```

## 4. Полный текст нового файла (с правками тимлида)

```csharp
using System.Security.Cryptography;

namespace Lzma.Core;

/// <summary>
/// Вид записи в журнале staged-извлечения.
/// </summary>
internal enum StagedEntryKind
{
  /// <summary>Файл создан заново (прежнего не было).</summary>
  CreatedNew,

  /// <summary>Файл заменил прежний (существующий был перемещён в .bak).</summary>
  Replaced,

  /// <summary>Каталог создан операцией извлечения.</summary>
  CreatedDir,

  /// <summary>Атрибуты файла были изменены (fallback-сценарий).</summary>
  AttributesChanged,
}

/// <summary>
/// <para>Журнал staged-извлечения: управляет временными путями, публикацией и откатом.
/// Не знает про декодирование, CRC, пароли и форматы архивов — только файловая механика.</para>
/// <para>Lifetime — одна операция извлечения (one-shot, не thread-safe).</para>
/// <para>
/// Формат имён стадии: <c>{fullPath}.{16 hex}.tmp</c>, backup: <c>{fullPath}.{16 hex}.bak</c>.
/// Суффикс генерируется в том же каталоге, что и конечный путь (тот же том ⇒ rename без копирования).
/// </para>
/// </summary>
internal sealed class StagedExtractionJournal
{
  // Записи о файлах (в порядке публикации).
  private readonly List<StagedFileEntry> _files = new();

  // Записи о каталогах (в порядке создания).
  private readonly List<string> _dirs = new();

  // Записи об изменённых атрибутах (fallback).
  private readonly List<AttributeEntry> _attrChanges = new();

  // Флаг точки фиксации: после Commit откат не выполняется (one-shot).
  private bool _committed;

  /// <summary>
  /// Создаёт staged-путь РЯДОМ с конечным (тот же каталог ⇒ тот же том ⇒ rename без копирования).
  /// Формат: <c>{fullPath}.{16 hex}.tmp</c>. При коллизии — повторная генерация.
  /// </summary>
  /// <param name="fullPath">Конечный путь файла.</param>
  /// <returns>Путь для staged-записи (временный файл).</returns>
  public string CreateStagedPath(string fullPath)
  {
    for (int attempt = 0; attempt < 16; attempt++)
    {
      string suffix = GenerateHexSuffix();
      string candidate = fullPath + "." + suffix + ".tmp";
      if (!File.Exists(candidate))
        return candidate;
    }

    // Все попытки дали занятое имя: возвращать существующий путь НЕЛЬЗЯ — FileMode.Create
    // обрезал бы чужой файл. Отказываем явно (граница ExtractCore смаппит в IOError).
    throw new IOException($"Не удалось подобрать уникальное имя staged-файла для \"{fullPath}\".");
  }

  /// <summary>
  /// Регистрирует созданный каталог для отката в обратном порядке.
  /// </summary>
  /// <param name="directory">Путь созданного каталога.</param>
  public void TrackCreatedDirectory(string directory)
  {
    _dirs.Add(directory);
  }

  /// <summary>
  /// Регистрирует элемент перед публикацией. Если конечный файл существует — <see cref="StagedEntryKind.Replaced"/>
  /// (нужен backup), иначе <see cref="StagedEntryKind.CreatedNew"/>.
  /// </summary>
  /// <param name="fullPath">Конечный путь файла.</param>
  /// <param name="backupPath">Путь backup-файла (для <see cref="StagedEntryKind.Replaced"/>) или null.</param>
  /// <returns>Вид записи.</returns>
  public StagedEntryKind RegisterTarget(string fullPath, out string? backupPath)
  {
    if (File.Exists(fullPath))
    {
      string suffix = GenerateHexSuffix();
      backupPath = fullPath + "." + suffix + ".bak";
      return StagedEntryKind.Replaced;
    }

    backupPath = null;
    return StagedEntryKind.CreatedNew;
  }

  /// <summary>
  /// Публикует ОДИН элемент: сначала перемещает прежний файл в backup (если есть),
  /// затем перемещает staged-файл на конечный путь.
  /// Вызывается ТОЛЬКО после успешной записи и Dispose потока стадии.
  /// </summary>
  /// <param name="stagedPath">Путь staged-файла (временный).</param>
  /// <param name="fullPath">Конечный путь публикации.</param>
  public void Publish(string stagedPath, string fullPath)
  {
    StagedEntryKind kind = RegisterTarget(fullPath, out string? backupPath);

    // Запись добавляется в журнал ДО переносов: если второй перенос откажет, прежний файл уже
    // уехал в .bak, и откат обязан вернуть его на место (иначе файл исчезнет из своего имени).
    var entry = new StagedFileEntry(kind, fullPath, stagedPath, backupPath);
    _files.Add(entry);

    if (kind == StagedEntryKind.Replaced && backupPath is not null)
    {
      // Переносим прежний файл в backup (атрибуты, включая ReadOnly, переносятся вместе с файлом).
      File.Move(fullPath, backupPath);
    }

    // Переносим staged на конечный путь.
    File.Move(stagedPath, fullPath);

    entry.Published = true;
  }

  /// <summary>
  /// Точка фиксации: после успешной публикации всех элементов.
  /// После <see cref="Commit"/> вызов <see cref="Rollback"/> не выполняется.
  /// </summary>
  public void Commit()
  {
    // Точка фиксации: после неё откат не выполняется (one-shot), а оставшиеся .bak подлежат
    // best-effort очистке. Флаг хранится в самом журнале, чтобы случайный вызов Rollback
    // не удалил данные пользователя после успешной операции.
    _committed = true;
  }

  /// <summary>
  /// Best-effort удаление .bak/.tmp после <see cref="Commit"/>.
  /// Отказ очистки НЕ отменяет успех операции (семантика M4B).
  /// </summary>
  public void CleanupAfterCommit()
  {
    for (int i = 0; i < _files.Count; i++)
    {
      var entry = _files[i];
      if (entry.BackupPath is not null)
      {
        try { if (File.Exists(entry.BackupPath)) File.Delete(entry.BackupPath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
      }
    }
  }

  /// <summary>
  /// <para>Откат ВСЕЙ операции: обратный порядок журнала, per-item catch.</para>
  /// <para>Порядок действий:</para>
  /// <list type="number">
  /// <item>Опубликованные <see cref="StagedEntryKind.CreatedNew"/> — удалить;</item>
  /// <item><see cref="StagedEntryKind.Replaced"/> — удалить опубликованный новый файл,
  /// затем восстановить backup (bak → final);</item>
  /// <item>Неопубликованные staged-файлы — удалить;</item>
  /// <item><see cref="StagedEntryKind.CreatedDir"/> — удалить в обратном порядке (только пустые);</item>
  /// <item><see cref="StagedEntryKind.AttributesChanged"/> — восстановить исходное значение.</item>
  /// </list>
  /// <para>Файл, существовавший до операции и НЕ имеющий backup, не удаляется НИКОГДА.</para>
  /// </summary>
  public void Rollback()
  {
    // После точки фиксации откат не выполняется: данные уже опубликованы успешно.
    if (_committed)
      return;

    // a) Опубликованные файлы — в обратном порядке.
    for (int i = _files.Count - 1; i >= 0; i--)
    {
      var entry = _files[i];

      if (entry.Published)
      {
        if (entry.Kind == StagedEntryKind.CreatedNew)
        {
          // Опубликованный CreatedNew — удаляем.
          try { if (File.Exists(entry.FinalPath)) File.Delete(entry.FinalPath); }
          catch (IOException) { }
          catch (UnauthorizedAccessException) { }
        }
        else if (entry.Kind == StagedEntryKind.Replaced && entry.BackupPath is not null)
        {
          // Опубликованный Replaced — удаляем новый, восстанавливаем backup.
          try { if (File.Exists(entry.FinalPath)) File.Delete(entry.FinalPath); }
          catch (IOException) { }
          catch (UnauthorizedAccessException) { }

          try { if (File.Exists(entry.BackupPath)) File.Move(entry.BackupPath, entry.FinalPath); }
          catch (IOException) { }
          catch (UnauthorizedAccessException) { }
        }
      }
      else
      {
        // Неопубликованный staged-файл — удаляем tmp.
        try { if (File.Exists(entry.StagedPath)) File.Delete(entry.StagedPath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        // Если прежний файл уже уехал в .bak, а публикация не завершилась (отказ второго
        // переноса) — возвращаем его на место: инвариант «прежние байты на своём имени».
        if (entry.BackupPath is not null)
        {
          try
          {
            if (!File.Exists(entry.FinalPath) && File.Exists(entry.BackupPath))
              File.Move(entry.BackupPath, entry.FinalPath);
          }
          catch (IOException) { }
          catch (UnauthorizedAccessException) { }
        }
      }
    }

    // b) Также удаляем любые неопубликованные staged-файлы, которые не попали в журнал
    // (созданы CreateStagedPath, но RegisterTarget/Publish не вызывались).
    // Это покрывает случай, когда writeAt завершился с ошибкой до Publish.
    // (Не требует отдельного прохода — такие файлы отслеживаются через _unpublishedStaged.)
    for (int i = _unpublishedStaged.Count - 1; i >= 0; i--)
    {
      try { if (File.Exists(_unpublishedStaged[i])) File.Delete(_unpublishedStaged[i]); }
      catch (IOException) { }
      catch (UnauthorizedAccessException) { }
    }

    // c) Атрибуты — восстанавливаем (fallback).
    for (int i = _attrChanges.Count - 1; i >= 0; i--)
    {
      var attr = _attrChanges[i];
      try
      {
        if (File.Exists(attr.Path))
          File.SetAttributes(attr.Path, attr.OriginalAttributes);
      }
      catch (IOException) { }
      catch (UnauthorizedAccessException) { }
    }

    // d) Каталоги — удаляем в обратном порядке (только пустые).
    for (int i = _dirs.Count - 1; i >= 0; i--)
    {
      try
      {
        if (Directory.Exists(_dirs[i]))
          Directory.Delete(_dirs[i], recursive: false);
      }
      catch (IOException) { }
      catch (UnauthorizedAccessException) { }
    }
  }

  /// <summary>
  /// Отмечает staged-путь как «созданный, но ещё не опубликованный» — для удаления при откате,
  /// если запись завершилась сбоем до <see cref="Publish"/>.
  /// </summary>
  /// <param name="stagedPath">Путь staged-файла.</param>
  public void TrackUnpublishedStaged(string stagedPath)
  {
    _unpublishedStaged.Add(stagedPath);
  }

  /// <summary>
  /// Убирает staged-путь из списка неопубликованных (вызывается после успешной публикации,
  /// т.к. файл больше не по этому пути).
  /// </summary>
  /// <param name="stagedPath">Путь staged-файла.</param>
  public void RemoveUnpublishedStaged(string stagedPath)
  {
    _unpublishedStaged.Remove(stagedPath);
  }

  /// <summary>
  /// Регистрирует изменение атрибутов файла (для fallback-восстановления при откате).
  /// </summary>
  /// <param name="path">Путь файла.</param>
  /// <param name="originalAttributes">Исходные атрибуты.</param>
  public void TrackAttributeChange(string path, FileAttributes originalAttributes)
  {
    _attrChanges.Add(new AttributeEntry { Path = path, OriginalAttributes = originalAttributes });
  }

  // Неопубликованные staged-файлы (созданы, но запись не удалась).
  private readonly List<string> _unpublishedStaged = new();

  private static string GenerateHexSuffix()
  {
    Span<byte> bytes = stackalloc byte[8];
    RandomNumberGenerator.Fill(bytes);
    return Convert.ToHexString(bytes);
  }

  private sealed class StagedFileEntry(
      StagedEntryKind kind, string finalPath, string stagedPath, string? backupPath)
  {
    public StagedEntryKind Kind { get; } = kind;
    public string FinalPath { get; } = finalPath;
    public string StagedPath { get; } = stagedPath;
    public string? BackupPath { get; } = backupPath;
    public bool Published { get; set; }
  }

  private struct AttributeEntry
  {
    public string Path;
    public FileAttributes OriginalAttributes;
  }
}
```
