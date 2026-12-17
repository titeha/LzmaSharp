# Review packet — шаг B3b-2b (Windows `\\?\` + обёртки FS-вызовов + смягчение лимита)

> Пакет собран тимлидом (`qwen3.8-max`) для кросс-семейного ревью. Исполнитель — мидл `qwen3.7-plus`.
> HEAD базы: `7419ab5`. Spec-pack: `.agent/tasks/B3B2B_SPEC_PACK.md`.

## 1. Требования к диффу

- Снять интерим-ограничение шага B3b-2a: на Windows пути назначения от 239 символов отклонялись
  `PathTooLong` независимо от long-path opt-in хоста. Ревьюер B3b-2a просил не откладывать этот шаг.
- Обоснование механизма: `src/Lzma.Ui/app.manifest` НЕ содержит `longPathAware` (grep = 0), а Win32
  opt-in требует ОБОИХ условий (реестр `LongPathsEnabled=1` И элемент манифеста приложения);
  библиотека манифестом хоста не управляет. .NET Core/.NET 5+ собственную проверку `MAX_PATH`
  не выполняет — блокирует Win32 (Microsoft Learn).
- Префикс `\\?\` отключает нормализацию Win32: запрещены прямые слэши, `.` и `..`; относительные
  пути всегда ограничены `MAX_PATH`; для UNC применяется `\\?\UNC\server\share`.
- КРИТИЧНО: обёрнуты должны быть ВСЕ файловые вызовы маршрута, а не часть. Без префикса
  `File.Exists` для пути длиннее `MAX_PATH` возвращает `false` на процессе без opt-in ⇒ охрана
  `overwrite: false` не срабатывает, а `RegisterTarget` (обёрнутый) классифицирует элемент как
  `Replaced` ⇒ существующий файл пользователя был бы перезаписан вместо возврата `InvalidData`.
- Логика журнала (порядок операций, per-item catch, семантика отката и очистки) не меняется —
  только способ передачи пути в FS-API.
- Лимит компонента имени 255 сохраняется для всех платформ (NTFS ограничивает имя 255 символами
  UTF-16 независимо от префикса); macOS 1024 и прочие POSIX 4096 не меняются; enum не расширяется
  и не перенумеровывается; `HasFileOnPath`/`HasFileOnDirectoryPath` (общие с 7z) не трогаются.

## 2. Факты верификации тимлида

```text
Rebuild: 0 ошибок, 67 уникальных предупреждений (baseline: CS1573 62, CS1570 52, xUnit1031 8,
         CS1734 8, CA2014 2, AVLN5001 2)
Lzma.Core.Tests: 1730 passed / 0 failed / 0 SKIPPED (до шага было 1722 passed + 1 skipped)
  ⇒ интеграционный тест длинного пути (~300 символов) на Windows больше не пропускается,
    а выполняется — это прямое свидетельство снятия интерим-ограничения
Lzma.Ui.Tests: 226 passed / 0 failed / 0 skipped
точечно ZipExtractPathLength: 17 passed / 0 skipped (10 прежних + 7 новых)
git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |enum )" → ПУСТО (только internal-члены)
grep "File.|Directory." в журнале → прямые вызовы только внутри 7 обёрток (строки 379–385),
  остальные совпадения — комментарии (98, 172)
Обёрнуты в ZipExtractor.cs: 42, 82, 147, 149, 156, 160, 166, 197, 200; ZipStreamExtractor.cs: 98
git diff --name-only: 4 production-файла + 1 тестовый; git diff --check: пусто
```

## 3. Дифф production-кода

```diff
diff --git a/src/Lzma.Core/StagedExtractionJournal.cs b/src/Lzma.Core/StagedExtractionJournal.cs
index 40f9c01..5b14666 100644
--- a/src/Lzma.Core/StagedExtractionJournal.cs
+++ b/src/Lzma.Core/StagedExtractionJournal.cs
@@ -60,7 +60,7 @@ internal sealed class StagedExtractionJournal
     {
       string suffix = GenerateHexSuffix();
       string candidate = fullPath + "." + suffix + ".tmp";
-      if (!File.Exists(candidate))
+      if (!FileExists(candidate))
         return candidate;
     }
 
@@ -89,7 +89,7 @@ internal sealed class StagedExtractionJournal
   /// <returns>Вид записи.</returns>
   private StagedEntryKind RegisterTarget(string fullPath, out string? backupPath)
   {
-    if (!File.Exists(fullPath))
+    if (!FileExists(fullPath))
     {
       backupPath = null;
       return StagedEntryKind.CreatedNew;
@@ -100,7 +100,7 @@ internal sealed class StagedExtractionJournal
     for (int attempt = 0; attempt < 16; attempt++)
     {
       string candidate = fullPath + "." + GenerateHexSuffix() + ".bak";
-      if (!File.Exists(candidate))
+      if (!FileExists(candidate))
       {
         backupPath = candidate;
         return StagedEntryKind.Replaced;
@@ -129,11 +129,11 @@ internal sealed class StagedExtractionJournal
     if (kind == StagedEntryKind.Replaced && backupPath is not null)
     {
       // Переносим прежний файл в backup (атрибуты, включая ReadOnly, переносятся вместе с файлом).
-      File.Move(fullPath, backupPath);
+      MoveFile(fullPath, backupPath);
     }
 
     // Переносим staged на конечный путь.
-    File.Move(stagedPath, fullPath);
+    MoveFile(stagedPath, fullPath);
 
     entry.Published = true;
   }
@@ -166,17 +166,17 @@ internal sealed class StagedExtractionJournal
       // бросать исключение наружу (иначе публичный метод упадёт после успешного извлечения).
       try
       {
-        if (!File.Exists(backupPath))
+        if (!FileExists(backupPath))
           continue;
 
         // Backup наследует атрибуты прежнего файла (File.Move переносит их вместе с файлом),
         // включая ReadOnly, а удаление ReadOnly-файла на Windows отказывает. Без снятия атрибута
         // .bak оставался бы в каталоге назначения навсегда (измерено ревьюером на Windows).
-        FileAttributes attrs = File.GetAttributes(backupPath);
+        FileAttributes attrs = GetAttributes(backupPath);
         if ((attrs & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
-          File.SetAttributes(backupPath, attrs & ~FileAttributes.ReadOnly);
+          SetAttributes(backupPath, attrs & ~FileAttributes.ReadOnly);
 
-        File.Delete(backupPath);
+        DeleteFile(backupPath);
       }
       catch (IOException) { }
       catch (UnauthorizedAccessException) { }
@@ -226,7 +226,7 @@ internal sealed class StagedExtractionJournal
         if (entry.Kind == StagedEntryKind.CreatedNew)
         {
           // Опубликованный CreatedNew — удаляем.
-          try { if (File.Exists(entry.FinalPath)) File.Delete(entry.FinalPath); }
+          try { if (FileExists(entry.FinalPath)) DeleteFile(entry.FinalPath); }
           catch (IOException) { }
           catch (UnauthorizedAccessException) { }
 
@@ -235,11 +235,11 @@ internal sealed class StagedExtractionJournal
         else if (entry.Kind == StagedEntryKind.Replaced && entry.BackupPath is not null)
         {
           // Опубликованный Replaced — удаляем новый, восстанавливаем backup.
-          try { if (File.Exists(entry.FinalPath)) File.Delete(entry.FinalPath); }
+          try { if (FileExists(entry.FinalPath)) DeleteFile(entry.FinalPath); }
           catch (IOException) { }
           catch (UnauthorizedAccessException) { }
 
-          try { if (File.Exists(entry.BackupPath)) File.Move(entry.BackupPath, entry.FinalPath); }
+          try { if (FileExists(entry.BackupPath)) MoveFile(entry.BackupPath, entry.FinalPath); }
           catch (IOException) { }
           catch (UnauthorizedAccessException) { }
 
@@ -251,7 +251,7 @@ internal sealed class StagedExtractionJournal
       else
       {
         // Неопубликованный staged-файл — удаляем tmp.
-        try { if (File.Exists(entry.StagedPath)) File.Delete(entry.StagedPath); }
+        try { if (FileExists(entry.StagedPath)) DeleteFile(entry.StagedPath); }
         catch (IOException) { }
         catch (UnauthorizedAccessException) { }
 
@@ -261,8 +261,8 @@ internal sealed class StagedExtractionJournal
         {
           try
           {
-            if (!File.Exists(entry.FinalPath) && File.Exists(entry.BackupPath))
-              File.Move(entry.BackupPath, entry.FinalPath);
+            if (!FileExists(entry.FinalPath) && FileExists(entry.BackupPath))
+              MoveFile(entry.BackupPath, entry.FinalPath);
           }
           catch (IOException) { }
           catch (UnauthorizedAccessException) { }
@@ -275,7 +275,7 @@ internal sealed class StagedExtractionJournal
     // (например, writeAt вернул отрицательный результат). Проход по _files такие файлы не видит.
     for (int i = _unpublishedStaged.Count - 1; i >= 0; i--)
     {
-      try { if (File.Exists(_unpublishedStaged[i])) File.Delete(_unpublishedStaged[i]); }
+      try { if (FileExists(_unpublishedStaged[i])) DeleteFile(_unpublishedStaged[i]); }
       catch (IOException) { }
       catch (UnauthorizedAccessException) { }
     }
@@ -286,8 +286,8 @@ internal sealed class StagedExtractionJournal
       var attr = _attrChanges[i];
       try
       {
-        if (File.Exists(attr.Path))
-          File.SetAttributes(attr.Path, attr.OriginalAttributes);
+        if (FileExists(attr.Path))
+          SetAttributes(attr.Path, attr.OriginalAttributes);
       }
       catch (IOException) { }
       catch (UnauthorizedAccessException) { }
@@ -298,8 +298,8 @@ internal sealed class StagedExtractionJournal
     {
       try
       {
-        if (Directory.Exists(_dirs[i]))
-          Directory.Delete(_dirs[i], recursive: false);
+        if (DirectoryExists(_dirs[i]))
+          DeleteDirectory(_dirs[i]);
       }
       catch (IOException) { }
       catch (UnauthorizedAccessException) { }
@@ -342,6 +342,48 @@ internal sealed class StagedExtractionJournal
   // Неопубликованные staged-файлы (созданы, но запись не удалась).
   private readonly List<string> _unpublishedStaged = new();
 
+  /// <summary>
+  /// На Windows приводит путь к расширенной форме <c>\\?\</c> (для UNC — <c>\\?\UNC\server\share</c>),
+  /// если его длина достигает предела MAX_PATH, что позволяет работать с длинными путями БЕЗ
+  /// long-path opt-in хоста (реестр LongPathsEnabled + longPathAware в манифесте приложения).
+  /// Префикс отключает нормализацию Win32, поэтому путь обязан быть абсолютным и уже
+  /// нормализованным (без <c>.</c> и <c>..</c>); наши пути строятся через Path.GetFullPath и TryBuildSafePath.
+  /// На других ОС и для коротких/относительных/уже расширенных путей возвращает входной путь
+  /// без изменения, поэтому поведение коротких путей не меняется вовсе.
+  /// </summary>
+  internal static string ToFileSystemPath(string path)
+  {
+    if (!OperatingSystem.IsWindows())
+      return path;
+
+    if (path.Length < WindowsMaxPath - 1)
+      return path;
+
+    if (path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
+        path.StartsWith(@"\\.\", StringComparison.Ordinal))
+      return path;
+
+    if (!Path.IsPathRooted(path))
+      return path;   // относительные пути всегда ограничены MAX_PATH, префикс неприменим
+
+    string normalized = path.Replace('/', '\\');
+
+    if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
+      return @"\\?\UNC\" + normalized.Substring(2);
+
+    return @"\\?\" + normalized;
+  }
+
+  // Обёртки файловых вызовов: переводят путь через ToFileSystemPath для расширенной формы
+  // на Windows. Логика журнала не меняется — только способ передачи пути в FS-API.
+  private static bool FileExists(string path) => File.Exists(ToFileSystemPath(path));
+  private static void MoveFile(string from, string to) => File.Move(ToFileSystemPath(from), ToFileSystemPath(to));
+  private static void DeleteFile(string path) => File.Delete(ToFileSystemPath(path));
+  private static FileAttributes GetAttributes(string path) => File.GetAttributes(ToFileSystemPath(path));
+  private static void SetAttributes(string path, FileAttributes value) => File.SetAttributes(ToFileSystemPath(path), value);
+  private static bool DirectoryExists(string path) => Directory.Exists(ToFileSystemPath(path));
+  private static void DeleteDirectory(string path) => Directory.Delete(ToFileSystemPath(path), recursive: false);
+
   private static string GenerateHexSuffix()
   {
     Span<byte> bytes = stackalloc byte[8];
@@ -366,6 +408,13 @@ internal sealed class StagedExtractionJournal
   internal const int MacOsMaxPath = 1024;
   internal const int PosixMaxPath = 4096;
 
+  /// <summary>
+  /// Предел расширенного пути Windows при использовании префикса <c>\\?\</c> (документированное
+  /// значение 32767 с учётом завершающего нуля). Применяется, потому что файловые вызовы маршрута
+  /// переводятся на расширенную форму (<see cref="ToFileSystemPath"/>).
+  /// </summary>
+  internal const int WindowsExtendedMaxPath = 32767;
+
   /// <summary>
   /// Оценивает, выйдет ли имя стадии/backup для <paramref name="fullPath"/> за пределы платформы.
   /// Проверяются длина последнего компонента имени (с учётом суффикса стадии) и длина полного пути.
@@ -399,7 +448,9 @@ internal sealed class StagedExtractionJournal
 
     // Лимит выбран по платформе: завышенное значение привело бы к тому, что отказ возникнет
     // на уровне ОС и будет смаплен в общий IOError, то есть шаг потерял бы смысл.
-    int limit = windows ? WindowsMaxPath : OperatingSystem.IsMacOS() ? MacOsMaxPath : PosixMaxPath;
+    // На Windows используется расширенный лимит (32767), потому что файловые вызовы маршрута
+    // переводятся на префикс \\?\ через ToFileSystemPath.
+    int limit = windows ? WindowsExtendedMaxPath : OperatingSystem.IsMacOS() ? MacOsMaxPath : PosixMaxPath;
     int pathLength = windows ? fullPath.Length : Encoding.UTF8.GetByteCount(fullPath);
 
     return pathLength + extraSuffixLength >= limit;
diff --git a/src/Lzma.Core/Zip/ZipExtractResult.cs b/src/Lzma.Core/Zip/ZipExtractResult.cs
index 6769374..8fd2116 100644
--- a/src/Lzma.Core/Zip/ZipExtractResult.cs
+++ b/src/Lzma.Core/Zip/ZipExtractResult.cs
@@ -30,15 +30,15 @@ public enum ZipExtractResult
 
   /// <summary>
   /// Путь назначения, каталога или имени временного/backup-файла превышает лимит, принятый
-  /// в реализации: Windows — <c>MAX_PATH</c> (260) без long-path opt-in, macOS — <c>MAXPATHLEN</c>
-  /// (1024), прочие POSIX — <c>PATH_MAX</c> (4096); отдельный компонент имени — 255.
+  /// в реализации: Windows — расширенный лимит 32767 (префикс <c>\\?\</c> снимает <c>MAX_PATH</c>),
+  /// macOS — <c>MAXPATHLEN</c> (1024), прочие POSIX — <c>PATH_MAX</c> (4096);
+  /// отдельный компонент имени — 255 (NTFS ограничивает имя 255 символами UTF-16 независимо
+  /// от префикса).
   /// Возвращается до первой записи на диск; существующие файлы не изменяются.
   /// Имя стадии добавляет к полному пути 21 символ, а лимит платформы включает завершающий ноль,
   /// поэтому предельная длина пути назначения на 22 символа меньше лимита.
-  /// Значение отражает принятую модель лимита, а не фактическую конфигурацию конкретного хоста:
-  /// при включённой поддержке длинных путей часть таких путей всё равно отклоняется
-  /// (расширение возможности — отдельный шаг). Потребитель, не распознающий это значение, обязан
-  /// трактовать любой результат, отличный от <see cref="Ok"/>, как отказ.
+  /// Потребитель, не распознающий это значение, обязан трактовать любой результат, отличный от
+  /// <see cref="Ok"/>, как отказ.
   /// </summary>
   PathTooLong = 5,
 }
diff --git a/src/Lzma.Core/Zip/ZipExtractor.cs b/src/Lzma.Core/Zip/ZipExtractor.cs
index cc79155..561c8d9 100644
--- a/src/Lzma.Core/Zip/ZipExtractor.cs
+++ b/src/Lzma.Core/Zip/ZipExtractor.cs
@@ -39,7 +39,7 @@ public static class ZipExtractor
         i => entries[i].IsDirectory,
         (i, stagedPath) =>
         {
-          File.WriteAllBytes(stagedPath, entries[i].Bytes);
+          File.WriteAllBytes(StagedExtractionJournal.ToFileSystemPath(stagedPath), entries[i].Bytes);
           return ZipExtractResult.Ok;
         },
         destinationDirectory,
@@ -79,7 +79,7 @@ public static class ZipExtractor
           ? StringComparer.OrdinalIgnoreCase
           : StringComparer.Ordinal;
 
-      if (File.Exists(root))
+      if (File.Exists(StagedExtractionJournal.ToFileSystemPath(root)))
         return ZipExtractResult.InvalidData;
       if (SevenZipArchiveDecoder.HasFileOnDirectoryPath(root, cmp))
         return ZipExtractResult.InvalidData;
@@ -144,26 +144,26 @@ public static class ZipExtractor
       var journal = new StagedExtractionJournal();
       bool committed = false;
 
-      if (!Directory.Exists(root))
+      if (!Directory.Exists(StagedExtractionJournal.ToFileSystemPath(root)))
       {
-        Directory.CreateDirectory(root);
+        Directory.CreateDirectory(StagedExtractionJournal.ToFileSystemPath(root));
         journal.TrackCreatedDirectory(root);
       }
 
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
+          Directory.CreateDirectory(StagedExtractionJournal.ToFileSystemPath(d));
           journal.TrackCreatedDirectory(d);
         }
       }
@@ -194,10 +194,10 @@ public static class ZipExtractor
             return ZipExtractResult.InvalidData;
 
           // На месте файла уже каталог — конфликт.
-          if (Directory.Exists(fullPath))
+          if (Directory.Exists(StagedExtractionJournal.ToFileSystemPath(fullPath)))
             return ZipExtractResult.InvalidData;
 
-          if (File.Exists(fullPath))
+          if (File.Exists(StagedExtractionJournal.ToFileSystemPath(fullPath)))
           {
             if (!overwrite)
               return ZipExtractResult.InvalidData;
diff --git a/src/Lzma.Core/Zip/ZipStreamExtractor.cs b/src/Lzma.Core/Zip/ZipStreamExtractor.cs
index 7617cb0..4e029c3 100644
--- a/src/Lzma.Core/Zip/ZipStreamExtractor.cs
+++ b/src/Lzma.Core/Zip/ZipStreamExtractor.cs
@@ -95,7 +95,7 @@ public static class ZipStreamExtractor
 
     archive.Position = dataStart;
 
-    using var file = new FileStream(stagedPath, FileMode.Create, FileAccess.Write);
+    using var file = new FileStream(StagedExtractionJournal.ToFileSystemPath(stagedPath), FileMode.Create, FileAccess.Write);
 
     if (entry.IsEncrypted)
       return WriteEncryptedEntry(archive, entry, file, password, progress, total, processed);
```

## 4. Дифф тестового файла

```diff
diff --git a/tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs b/tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs
index 2f68bff..9b0d2ff 100644
--- a/tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs
+++ b/tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs
@@ -193,7 +193,9 @@ public sealed class ZipExtractPathLengthTests
   [Fact]
   public void IsPathTooLong_ГраницаПолногоПути_СоответствуетЛимитуПлатформы()
   {
-    int limit = OperatingSystem.IsWindows() ? StagedExtractionJournal.WindowsMaxPath
+    // На Windows используется расширенный лимит (32767), потому что файловые вызовы
+    // маршрута переводятся на префикс \\?\ через ToFileSystemPath.
+    int limit = OperatingSystem.IsWindows() ? StagedExtractionJournal.WindowsExtendedMaxPath
         : OperatingSystem.IsMacOS() ? StagedExtractionJournal.MacOsMaxPath
         : StagedExtractionJournal.PosixMaxPath;
 
@@ -299,6 +301,124 @@ public sealed class ZipExtractPathLengthTests
     }
   }
 
+  // === Тесты шага B3b-2b: ToFileSystemPath и смягчение лимита ===
+
+  /// <summary>
+  /// Короткий путь возвращается без изменений на всех ОС: на Windows короткая длина
+  /// не достигает порога (259), на других ОС префикс не применяется никогда.
+  /// </summary>
+  [Fact]
+  public void ToFileSystemPath_КороткийПуть_ВозвращаетБезИзменений()
+  {
+    string shortPath = OperatingSystem.IsWindows()
+        ? @"C:\Users\test\file.txt"
+        : "/home/user/file.txt";
+
+    string result = StagedExtractionJournal.ToFileSystemPath(shortPath);
+    Assert.Equal(shortPath, result);
+  }
+
+  /// <summary>
+  /// Путь длиной ≥ 259 символов: на Windows результат начинается с <c>\\?\</c> и не содержит
+  /// прямых слэшей; на других ОС равен входу (префикс не применяется).
+  /// </summary>
+  [Fact]
+  public void ToFileSystemPath_ДлинныйПуть_ДобавляетПрефиксТолькоНаWindows()
+  {
+    // Строим абсолютный путь длиной >= 259 символов из коротких компонентов.
+    string longPath = MakePath(300);
+
+    string result = StagedExtractionJournal.ToFileSystemPath(longPath);
+
+    if (OperatingSystem.IsWindows())
+    {
+      Assert.StartsWith(@"\\?\", result);
+      Assert.DoesNotContain("/", result);
+    }
+    else
+    {
+      Assert.Equal(longPath, result);
+    }
+  }
+
+  /// <summary>
+  /// На Windows UNC-путь <c>\\server\share\...</c> преобразуется в <c>\\?\UNC\server\share\...</c>;
+  /// на других ОС — без изменений.
+  /// </summary>
+  [Fact]
+  public void ToFileSystemPath_Unc_ПреобразуетсяВUncПрефикс()
+  {
+    // UNC-путь длиной >= 259, чтобы префикс применился на Windows.
+    string uncBase = @"\\server\share\";
+    string longComponent = new string('a', 260);
+    string uncPath = uncBase + longComponent;
+
+    string result = StagedExtractionJournal.ToFileSystemPath(uncPath);
+
+    if (OperatingSystem.IsWindows())
+    {
+      Assert.StartsWith(@"\\?\UNC\server\share\", result);
+      Assert.DoesNotContain("/", result);
+    }
+    else
+    {
+      Assert.Equal(uncPath, result);
+    }
+  }
+
+  /// <summary>
+  /// Повторное применение к уже расширенному пути не добавляет второй префикс (идемпотентность).
+  /// На других ОС тривиально верно (вход = выход).
+  /// </summary>
+  [Fact]
+  public void ToFileSystemPath_Идемпотентен()
+  {
+    string longPath = MakePath(300);
+    string first = StagedExtractionJournal.ToFileSystemPath(longPath);
+    string second = StagedExtractionJournal.ToFileSystemPath(first);
+    Assert.Equal(first, second);
+  }
+
+  /// <summary>
+  /// Относительный путь возвращается без изменений на всех ОС (префикс неприменим по документации).
+  /// </summary>
+  [Fact]
+  public void ToFileSystemPath_ОтносительныйПуть_НеРасширяется()
+  {
+    // Относительный путь длиной >= 259 (префикс всё равно не применяется).
+    string relativePath = string.Join("/", Enumerable.Repeat("subdir", 50));
+    Assert.True(relativePath.Length >= 259);
+
+    string result = StagedExtractionJournal.ToFileSystemPath(relativePath);
+    Assert.Equal(relativePath, result);
+  }
+
+  /// <summary>
+  /// Путь длиной ~300 символов: на Windows теперь <c>false</c> (лимит 32767),
+  /// на macOS/Linux — <c>false</c> (300 &lt; 1024/4096). Тест фиксирует снятие интерим-ограничения.
+  /// </summary>
+  [Fact]
+  public void IsPathTooLong_ДлинныйПутьWindows_ВПределахРасширенногоЛимита()
+  {
+    string path300 = MakePath(300);
+    // extra = 0: проверяем именно ветвь полного пути.
+    Assert.False(StagedExtractionJournal.IsPathTooLong(path300, 0));
+  }
+
+  /// <summary>
+  /// Путь длиной >= лимита текущей ОС возвращает <c>true</c> (проверка не стала «резиновой»).
+  /// </summary>
+  [Fact]
+  public void IsPathTooLong_ПревышениеРасширенногоЛимита_ВозвращаетTrue()
+  {
+    int limit = OperatingSystem.IsWindows() ? StagedExtractionJournal.WindowsExtendedMaxPath
+        : OperatingSystem.IsMacOS() ? StagedExtractionJournal.MacOsMaxPath
+        : StagedExtractionJournal.PosixMaxPath;
+
+    string atLimit = MakePath(limit);
+    Assert.True(StagedExtractionJournal.IsPathTooLong(atLimit, 0));
+  }
+
   /// <summary>
   /// Строит путь ровно заданной длины из коротких компонентов (по 100 символов),
   /// чтобы проверка длины полного пути не перекрывалась проверкой компонента имени.
```

## 5. На что тимлид просит обратить особое внимание

1. Полнота обёрток: не осталось ли прямого вызова `File.`/`Directory.` в журнале или ZIP-маршруте,
   который получает длинный путь (частичное применение создаёт обход `overwrite: false`).
2. `ToFileSystemPath`: идемпотентность, отказ для относительных путей, UNC-ветка, замена `/` на
   обратный слэш, порог `WindowsMaxPath - 1` (259) — корректен ли учёт завершающего нуля.
3. Смягчение лимита до 32767: не стало ли оно «резиновым» (есть ли тест на превышение), сохранён ли
   лимит компонента 255, не затронуты ли macOS/POSIX.
4. Дифф enum: изменена ТОЛЬКО XML-дока, значение `PathTooLong = 5` и порядок членов не тронуты.
5. Тесты: детерминированы ли, проверяют ли обе платформенные ветви без пропусков, не ослаблен ли
   смысл существующих тестов B3b-2a (граница `>= limit`, смешанный список, длинный каталог,
   не-ASCII байты на POSIX).
6. Известные ограничения: `HasFileOnPath`/`HasFileOnDirectoryPath` без префикса (общие с 7z,
   вне allowlist); отсутствие нормализации Win32 при `\\?\` (пути с хвостовыми пробелами/точками);
   `DriveInfo` вызывается с обычным `root`, а не с расширенной формой.
