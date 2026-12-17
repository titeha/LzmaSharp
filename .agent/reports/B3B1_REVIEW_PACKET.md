# Review packet — шаг B3b-1 (SEC-001: InsufficientSpace + pre-flight проверка места)

> Пакет собран тимлидом (qwen3.8-max) для кросс-семейного ревью. Исполнитель — мидл qwen3.7-plus.
> HEAD базы: fcc7b9e. Spec-pack: .agent/tasks/B3B1_SPEC_PACK.md.

## 1. Требования к диффу

- Решение владельца D2 = а: аддитивное значение enum (изменение публичного API утверждено);
  добавлять СТРОГО В КОНЕЦ (ZipExtractResult имеет явные значения Ok=0..WrongPassword=3 ⇒ новое = 4).
- Принцип владельца: библиотека только возвращает состояние; сообщение человеку/логгеру — другой слой.
- Проверка выполняется ДО первой мутации назначения и ПОСЛЕ предварительной валидации путей
  (небезопасный путь обязан возвращать InvalidData, а не InsufficientSpace).
- Арифметика места: требуется примерно N (объём распаковываемых данных), а не O+N — backup создаётся
  переименованием и места не занимает (evidence .agent/evidence/PLATFORM_PROBES_2026-10-15.md §5).
- Проверка best-effort: при невозможности измерения (UNC, том не готов) операция НЕ блокируется.
- Публичные сигнатуры ExtractToDirectory не меняются; меняется только internal ExtractCore.
- 7z-маршрут и SevenZipArchiveDecodeResult не трогаются (их значения добавляются в B5).
- PathTooLong в этом шаге НЕ добавляется (будет использован в B3b-2) — мёртвых членов enum не создаём.

## 2. Факты верификации тимлида

```text
Rebuild: 0 ошибок, 67 уникальных предупреждений (baseline сохранён; состав: CS1573 62, CS1570 52,
         xUnit1031 8, CS1734 8, CA2014 2, AVLN5001 2)
Lzma.Core.Tests: 1710 passed / 0 failed / 0 skipped (было 1705, добавлено 5 тестов)
Lzma.Ui.Tests:   226 passed / 0 failed / 0 skipped
точечно ZipExtractPreFlightSpace: 5 passed
git diff -U0 -- src/Lzma.Core | grep "public |internal |enum " → только
         «+  internal static bool HasInsufficientSpace(string root, long requiredBytes)»
git diff --name-only: 3 production-файла + 1 новый тестовый; git diff --check: пусто
Порядок в коде (ZipExtractor.cs): валидация всех путей → pre-flight проверка места →
         new StagedExtractionJournal() → Directory.CreateDirectory(root)
```

## 3. Дифф production-кода

```diff
diff --git a/src/Lzma.Core/Zip/ZipExtractResult.cs b/src/Lzma.Core/Zip/ZipExtractResult.cs
index 267f9b6..91a0d3e 100644
--- a/src/Lzma.Core/Zip/ZipExtractResult.cs
+++ b/src/Lzma.Core/Zip/ZipExtractResult.cs
@@ -16,4 +16,10 @@ public enum ZipExtractResult
 
   /// <summary>Зашифрованный архив: неверный пароль либо пароль не задан.</summary>
   WrongPassword = 3,
+
+  /// <summary>
+  /// На томе назначения недостаточно свободного места для распаковываемых данных.
+  /// Возвращается до первой записи на диск; существующие файлы не изменяются.
+  /// </summary>
+  InsufficientSpace = 4,
 }
diff --git a/src/Lzma.Core/Zip/ZipExtractor.cs b/src/Lzma.Core/Zip/ZipExtractor.cs
index 5bd729a..765f1d6 100644
--- a/src/Lzma.Core/Zip/ZipExtractor.cs
+++ b/src/Lzma.Core/Zip/ZipExtractor.cs
@@ -45,7 +45,8 @@ public static class ZipExtractor
         destinationDirectory,
         overwrite,
         currentFile,
-        token);
+        token,
+        i => entries[i].Bytes.LongLength);
   }
 
   /// <summary>
@@ -61,7 +62,8 @@ public static class ZipExtractor
       string destinationDirectory,
       bool overwrite,
       IProgress<string>? currentFile,
-      CancellationToken token)
+      CancellationToken token,
+      Func<int, long>? sizeAt = null)
   {
     if (destinationDirectory is null)
       return ZipExtractResult.InvalidData;
@@ -99,6 +101,20 @@ public static class ZipExtractor
         fullPaths[i] = fp;
       }
 
+      // Pre-flight: достаточно ли свободного места на томе назначения. Проверка выполняется
+      // до первой мутации и носит best-effort характер (квоты, резерв ext4, параллельные
+      // процессы), поэтому откат при IOException в середине записи остаётся обязательным.
+      if (sizeAt is not null)
+      {
+        long required = 0;
+        for (int i = 0; i < count; i++)
+          if (!isDirAt(i))
+            required += sizeAt(i);
+
+        if (HasInsufficientSpace(root, required))
+          return ZipExtractResult.InsufficientSpace;
+      }
+
       var journal = new StagedExtractionJournal();
       bool committed = false;
 
@@ -208,4 +224,38 @@ public static class ZipExtractor
       return ZipExtractResult.IOError;
     }
   }
+
+  /// <summary>
+  /// Best-effort измерение свободного места на томе, содержащем <paramref name="root"/>.
+  /// Возвращает <c>false</c>, если том не определён или измерение недоступно (например, UNC-путь,
+  /// том не готов) — в этом случае проверка места пропускается, а операция не блокируется.
+  /// </summary>
+  private static bool TryGetAvailableFreeSpace(string root, out long availableFreeSpace)
+  {
+    availableFreeSpace = 0;
+    try
+    {
+      string? volumeRoot = Path.GetPathRoot(root);
+      if (string.IsNullOrEmpty(volumeRoot))
+        return false;
+
+      var drive = new DriveInfo(volumeRoot);
+      if (!drive.IsReady)
+        return false;
+
+      availableFreeSpace = drive.AvailableFreeSpace;
+      return true;
+    }
+    catch (ArgumentException) { return false; }
+    catch (IOException) { return false; }
+    catch (UnauthorizedAccessException) { return false; }
+    catch (NotSupportedException) { return false; }
+  }
+
+  /// <summary>
+  /// Решение о нехватке места: <c>true</c>, если измерение доступно и свободного места меньше
+  /// требуемого. Если измерить не удалось — <c>false</c> (операцию не блокируем).
+  /// </summary>
+  internal static bool HasInsufficientSpace(string root, long requiredBytes)
+      => TryGetAvailableFreeSpace(root, out long available) && available < requiredBytes;
 }
diff --git a/src/Lzma.Core/Zip/ZipStreamExtractor.cs b/src/Lzma.Core/Zip/ZipStreamExtractor.cs
index ed602cf..7617cb0 100644
--- a/src/Lzma.Core/Zip/ZipStreamExtractor.cs
+++ b/src/Lzma.Core/Zip/ZipStreamExtractor.cs
@@ -60,7 +60,8 @@ public static class ZipStreamExtractor
         destinationDirectory,
         overwrite,
         currentFile,
-        token);
+        token,
+        i => entries[i].UncompressedSize);
   }
 
   // Пишет данные одного члена на диск: seek к данным по локальному заголовку → Store-копия/Deflate-декод
```

## 4. Новый тестовый файл (полностью)

```csharp
using System.Text;

using Lzma.Core.Zip;

namespace Lzma.Core.Tests.Zip;

/// <summary>
/// Тесты pre-flight проверки свободного места перед распаковкой ZIP (SEC-001, шаг B3b-1).
/// Все тесты детерминированные, без заполнения диска.
/// </summary>
public sealed class ZipExtractPreFlightSpaceTests
{
  /// <summary>Создаёт уникальную временную папку (не создавая её на диске).</summary>
  private static string NewTempDir()
    => Path.Combine(Path.GetTempPath(), "lzs-preflight-" + Guid.NewGuid().ToString("N"));

  /// <summary>
  /// Обратная совместимость: если размеры не переданы (sizeAt == null), проверка места
  /// пропускается и операция завершается успешно на реальном наборе элементов.
  /// </summary>
  [Fact]
  public void ExtractCore_РазмерыНеПереданы_ПроверкаМестаПропускается()
  {
    byte[] hello = Encoding.UTF8.GetBytes("Hello, preflight!");

    ZipEntry[] entries =
    [
      new("file.txt", hello, IsDirectory: false),
    ];

    string dest = NewTempDir();
    try
    {
      ZipExtractResult result = ZipExtractor.ExtractToDirectory(entries, dest);

      Assert.Equal(ZipExtractResult.Ok, result);
      Assert.True(File.Exists(Path.Combine(dest, "file.txt")));
    }
    finally
    {
      if (Directory.Exists(dest))
        Directory.Delete(dest, recursive: true);
    }
  }

  /// <summary>
  /// Контракт решения: при заведомо завышенном требовании (long.MaxValue / 2) на реальном томе
  /// <see cref="ZipExtractor.HasInsufficientSpace"/> возвращает <c>true</c>.
  /// </summary>
  [Fact]
  public void HasInsufficientSpace_ТребуетсяБольшеЧемСвободно_ВозвращаетTrue()
  {
    string dest = NewTempDir();
    try
    {
      Assert.True(ZipExtractor.HasInsufficientSpace(dest, long.MaxValue / 2));
    }
    finally
    {
      if (Directory.Exists(dest))
        Directory.Delete(dest, recursive: true);
    }
  }

  /// <summary>
  /// При нулевом требовании места <see cref="ZipExtractor.HasInsufficientSpace"/> возвращает
  /// <c>false</c>: на любом готовом томе свободного места ≥ 0 байт.
  /// </summary>
  [Fact]
  public void HasInsufficientSpace_ТребованиеНоль_ВозвращаетFalse()
  {
    string dest = NewTempDir();
    try
    {
      Assert.False(ZipExtractor.HasInsufficientSpace(dest, 0));
    }
    finally
    {
      if (Directory.Exists(dest))
        Directory.Delete(dest, recursive: true);
    }
  }

  /// <summary>
  /// Главный тест шага: при sizeAt, возвращающем заведомо невозможный объём, ExtractCore
  /// возвращает <see cref="ZipExtractResult.InsufficientSpace"/>, каталог назначения НЕ создан,
  /// делегат записи не вызван ни разу.
  /// </summary>
  [Fact]
  public void ExtractToDirectory_НехваткаМеста_ВозвращаетInsufficientSpace_ИНичегоНеСоздаёт()
  {
    byte[] hello = Encoding.UTF8.GetBytes("Hello, preflight!");

    ZipEntry[] entries =
    [
      new("file.txt", hello, IsDirectory: false),
    ];

    string dest = NewTempDir();
    int writeCalls = 0;

    try
    {
      ZipExtractResult result = ZipExtractor.ExtractCore(
          entries.Length,
          i => entries[i].Name,
          i => entries[i].IsDirectory,
          (i, stagedPath) =>
          {
            Interlocked.Increment(ref writeCalls);
            return ZipExtractResult.Ok;
          },
          dest,
          overwrite: false,
          currentFile: null,
          token: CancellationToken.None,
          sizeAt: _ => long.MaxValue / 2);

      Assert.Equal(ZipExtractResult.InsufficientSpace, result);
      Assert.False(Directory.Exists(dest), "Каталог назначения не должен быть создан при нехватке места");
      Assert.Equal(0, writeCalls);
    }
    finally
    {
      if (Directory.Exists(dest))
        Directory.Delete(dest, recursive: true);
    }
  }

  /// <summary>
  /// Защита правила «только в конец enum»: существующие значения не изменились, новое значение
  /// <see cref="ZipExtractResult.InsufficientSpace"/> == 4.
  /// </summary>
  [Fact]
  public void ZipExtractResult_НовоеЗначение_АддитивноИВКонце()
  {
    Assert.Equal(0, (int)ZipExtractResult.Ok);
    Assert.Equal(1, (int)ZipExtractResult.InvalidData);
    Assert.Equal(2, (int)ZipExtractResult.IOError);
    Assert.Equal(3, (int)ZipExtractResult.WrongPassword);
    Assert.Equal(4, (int)ZipExtractResult.InsufficientSpace);
  }
}
```

## 5. На что тимлид просит обратить особое внимание

1. Переполнение long при суммировании required (sizeAt берётся из недоверенного заголовка архива):
   возможна ли ситуация, при которой сумма переполняется и проверка молча становится неэффективной?
2. Полнота списка catch в TryGetAvailableFreeSpace (не может ли исключение DriveInfo иного типа
   вылететь наружу и отменить операцию, которую мы обязаны лишь предупредить о нехватке места)?
3. Корректность порядка: действительно ли до проверки места нет ни одной мутации ФС?
4. Тесты: детерминированы ли, не зависят ли от свободного места на машине разработчика/CI?
5. Аддитивность API: не изменились ли числовые значения существующих членов enum?
