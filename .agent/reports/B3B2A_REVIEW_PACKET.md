# Review packet — шаг B3b-2a (PathTooLong + pre-flight проверка длины пути)

> Пакет собран тимлидом (qwen3.8-max) для кросс-семейного ревью. Исполнитель — мидл qwen3.7-plus;
> одна правка внесена тимлидом как архитектором (платформенный лимит macOS). HEAD базы: ec2540e.

## 1. Требования к диффу

- Решение владельца D3: проверка длины пути выбирается по ОС; Windows `\?\` — следующий микро-шаг B3b-2b.
- Значение PathTooLong подтверждено владельцем 2026-10-15; добавляется строго в конец enum (явные значения).
- Проверка выполняется до первой мутации и только для не-каталогов (стадия/backup создаются лишь для файлов).
- Лимит этого шага соответствует ТЕКУЩЕЙ фактической возможности (Windows 260), а не расширенной:
  смягчение лимита и префикс `\?\` — это B3b-2b (другой reason for change).
- Константы не выдумываются: MAX_PATH 260 (Win32 без opt-in; app.manifest не содержит longPathAware),
  MAXPATHLEN 1024 (macOS), PATH_MAX 4096 (прочие POSIX), NAME_MAX 255 (компонент имени, NTFS и POSIX).
  Фактические значения на ubuntu/macos локально НЕ измерены — подтверждаются capability-probe в CI.
- Публичный API меняется только аддитивно; 7z-маршрут, SafeExtraction.cs, ZipStreamExtractor.cs не трогаются.

## 2. Факты верификации тимлида

```text
Rebuild: 0 ошибок, 67 уникальных предупреждений (baseline сохранён)
Lzma.Core.Tests: 1718 passed / 0 failed / 1 skipped (всего 1719)
  пропущен ТОЛЬКО интеграционный тест длинного пути (~300 символов) — на Windows он превышает
  MAX_PATH=260, поэтому видимый Assert.Skip; на ubuntu/macos тест выполняется
Lzma.Ui.Tests: 226 passed / 0 failed / 0 skipped
точечно ZipExtractPathLength: 5 passed / 1 skipped
git diff --name-only: 3 production-файла + 1 новый тестовый; git diff --check: пусто
git diff -U0 | grep public/enum: новых public-членов нет (только internal const/метод и член enum)
Порядок в коде: валидация путей → проверка места → проверка длины → new StagedExtractionJournal()
  → Directory.CreateDirectory(root) (первая мутация)
```

## 3. Дифф production-кода

```diff
diff --git a/src/Lzma.Core/StagedExtractionJournal.cs b/src/Lzma.Core/StagedExtractionJournal.cs
index fe08382..5b952f1 100644
--- a/src/Lzma.Core/StagedExtractionJournal.cs
+++ b/src/Lzma.Core/StagedExtractionJournal.cs
@@ -348,6 +348,40 @@ internal sealed class StagedExtractionJournal
     return Convert.ToHexString(bytes);
   }
 
+  /// <summary>Число символов, которое имя стадии добавляет к полному пути: "." + 16 hex + ".tmp".</summary>
+  internal const int StagedSuffixLength = 21;
+
+  /// <summary>
+  /// Предельная длина одного компонента имени файла. Одинакова для целевых платформ:
+  /// NTFS ограничивает имя 255 символами UTF-16, POSIX — NAME_MAX (обычно 255 байт).
+  /// </summary>
+  internal const int MaxFileNameComponentLength = 255;
+
+  /// <summary>
+  /// Оценивает, выйдет ли имя стадии/backup для <paramref name="fullPath"/> за пределы платформы.
+  /// Проверяются длина последнего компонента имени (с учётом суффикса стадии) и длина полного пути.
+  /// Лимиты полного пути — документированные константы платформ: Windows — MAX_PATH (260) без
+  /// long-path opt-in, macOS — MAXPATHLEN (1024), прочие POSIX — PATH_MAX (4096).
+  /// Фактические значения на ubuntu/macos локально не измерены и подтверждаются capability-probe
+  /// в CI; до подтверждения считаются неподтверждёнными.
+  /// </summary>
+  internal static bool IsPathTooLongForStaging(string fullPath)
+  {
+    string fileName = Path.GetFileName(fullPath);
+
+    // Суффикс стадии удлиняет только последний компонент имени.
+    if (fileName.Length + StagedSuffixLength > MaxFileNameComponentLength)
+      return true;
+
+    // Лимит выбран по платформе: завышенное значение привело бы к тому, что отказ возникнет
+    // на уровне ОС и будет смаплен в общий IOError, то есть шаг потерял бы смысл.
+    int limit = OperatingSystem.IsWindows() ? 260
+        : OperatingSystem.IsMacOS() ? 1024
+        : 4096;
+
+    return fullPath.Length + StagedSuffixLength >= limit;
+  }
+
   private sealed class StagedFileEntry(
       StagedEntryKind kind, string finalPath, string stagedPath, string? backupPath)
   {
diff --git a/src/Lzma.Core/Zip/ZipExtractResult.cs b/src/Lzma.Core/Zip/ZipExtractResult.cs
index b440557..1a43978 100644
--- a/src/Lzma.Core/Zip/ZipExtractResult.cs
+++ b/src/Lzma.Core/Zip/ZipExtractResult.cs
@@ -27,4 +27,13 @@ public enum ZipExtractResult
   /// <see cref="Ok"/>, как отказ.
   /// </summary>
   InsufficientSpace = 4,
+
+  /// <summary>
+  /// Путь назначения или имя временного/backup-файла превышает ограничение платформы.
+  /// Возвращается до первой записи на диск; существующие файлы не изменяются.
+  /// Имя стадии добавляет к полному пути 21 символ, поэтому предельная длина пути назначения
+  /// на 21 символ меньше предела платформы. Потребитель, не распознающий это значение, обязан
+  /// трактовать любой результат, отличный от <see cref="Ok"/>, как отказ.
+  /// </summary>
+  PathTooLong = 5,
 }
diff --git a/src/Lzma.Core/Zip/ZipExtractor.cs b/src/Lzma.Core/Zip/ZipExtractor.cs
index 25548e3..c026668 100644
--- a/src/Lzma.Core/Zip/ZipExtractor.cs
+++ b/src/Lzma.Core/Zip/ZipExtractor.cs
@@ -126,6 +126,15 @@ public static class ZipExtractor
           return ZipExtractResult.InsufficientSpace;
       }
 
+      // Pre-flight: длина пути с учётом имени стадии. Проверка выполняется до первой мутации,
+      // чтобы не начинать операцию, которая откажет на Win32-уровне уже после публикации
+      // предыдущих элементов (и вернула бы общий IOError вместо отличимого состояния).
+      for (int i = 0; i < count; i++)
+      {
+        if (!isDirAt(i) && StagedExtractionJournal.IsPathTooLongForStaging(fullPaths[i]))
+          return ZipExtractResult.PathTooLong;
+      }
+
       var journal = new StagedExtractionJournal();
       bool committed = false;
 
```

## 4. Новый тестовый файл (полностью)

```csharp
using System.Text;

using Lzma.Core.Zip;

namespace Lzma.Core.Tests.Zip;

/// <summary>
/// Тесты pre-flight проверки длины пути перед распаковкой ZIP (SEC-001, шаг B3b-2a).
/// Все тесты детерминированные: построение строк заданной длины, без обращения к реально
/// длинным путям на диске (кроме последнего интеграционного теста).
/// <para>
/// Честная граница: эти тесты проверяют контракт решения и отсутствие записи при превышении
/// длины пути, но НЕ доказывают порядок «проверка строго до первой мутации» — созданный
/// каталог удалился бы откатом в обоих случаях. Порядок обеспечен местом вставки в
/// <c>ExtractCore</c> (после проверки свободного места, до <c>Directory.CreateDirectory(root)</c>)
/// и подтверждён ревью.
/// </para>
/// </summary>
public sealed class ZipExtractPathLengthTests
{
  /// <summary>Создаёт уникальную временную папку (не создавая её на диске).</summary>
  private static string NewTempDir()
    => Path.Combine(Path.GetTempPath(), "lzs-pathlen-" + Guid.NewGuid().ToString("N"));

  private static byte[] Payload(string text) => Encoding.UTF8.GetBytes(text);

  /// <summary>Делегат записи для <c>ExtractCore</c>: пишет байты в staged-путь и считает вызовы.</summary>
  private static Func<int, string, ZipExtractResult> WriteToStaged(ZipEntry[] entries, int[] calls)
    => (i, stagedPath) =>
    {
      calls[0]++;
      File.WriteAllBytes(stagedPath, entries[i].Bytes);
      return ZipExtractResult.Ok;
    };

  /// <summary>
  /// Имя файла длиной 240 символов: 240 + 21 (суффикс стадии) = 261 &gt; 255 (лимит компонента).
  /// Выполняется на всех ОС (лимит компонента общий для NTFS и POSIX).
  /// </summary>
  [Fact]
  public void IsPathTooLongForStaging_ДлинныйКомпонентИмени_ВозвращаетTrue()
  {
    string longName = new string('a', 240);
    string fullPath = Path.Combine("C:\\root", longName);
    Assert.True(StagedExtractionJournal.IsPathTooLongForStaging(fullPath));
  }

  /// <summary>
  /// Короткий путь с обычным именем файла — проверка не должна срабатывать.
  /// </summary>
  [Fact]
  public void IsPathTooLongForStaging_ОбычныйПуть_ВозвращаетFalse()
  {
    string fullPath = Path.Combine("C:\\root", "short.txt");
    Assert.False(StagedExtractionJournal.IsPathTooLongForStaging(fullPath));
  }

  /// <summary>
  /// Граничное значение компонента: имя длиной ровно
  /// <c>MaxFileNameComponentLength - StagedSuffixLength</c> = 234 ⇒ <c>false</c>,
  /// длиной 235 ⇒ <c>true</c>. Проверка границы без магических чисел.
  /// </summary>
  [Fact]
  public void IsPathTooLongForStaging_ГраничноеЗначениеКомпонента_СоответствуетКонстанте()
  {
    int boundary = StagedExtractionJournal.MaxFileNameComponentLength
                 - StagedExtractionJournal.StagedSuffixLength;

    // Используем короткий корень, чтобы проверка полного пути не срабатывала раньше
    // проверки компонента: на Windows лимит полного пути (260) может вступить в игру
    // при длинном корне, и тест будет проверять не границу компонента, а границу пути.
    string root = "C:\\";

    // boundary = 234: 234 + 21 = 255, не > 255 → false (компонент в пределах).
    // Полный путь: 3 + 234 = 237, 237 + 21 = 258 < 260 (путь в пределах).
    string atBoundary = new string('b', boundary);
    string pathAt = Path.Combine(root, atBoundary);
    Assert.False(StagedExtractionJournal.IsPathTooLongForStaging(pathAt));

    // boundary + 1 = 235: 235 + 21 = 256, > 255 → true (компонент превышает лимит).
    // Полный путь: 3 + 235 = 238, 238 + 21 = 259 < 260 (путь в пределах, отказ по компоненту).
    string overBoundary = new string('c', boundary + 1);
    string pathOver = Path.Combine(root, overBoundary);
    Assert.True(StagedExtractionJournal.IsPathTooLongForStaging(pathOver));
  }

  /// <summary>
  /// Главный тест шага: при имени элемента длиной 300 символов (300 + 21 &gt; 255)
  /// <c>ExtractCore</c> возвращает <see cref="ZipExtractResult.PathTooLong"/>,
  /// каталог назначения НЕ создан, делегат записи не вызван ни разу.
  /// </summary>
  [Fact]
  public void ExtractCore_СлишкомДлинноеИмяЭлемента_ВозвращаетPathTooLong_ИНеПишетДанные()
  {
    string longName = new string('x', 300);
    ZipEntry[] entries = [new(longName, Payload("data"), IsDirectory: false)];
    int[] calls = [0];
    string dest = NewTempDir();
    try
    {
      ZipExtractResult result = ZipExtractor.ExtractCore(
          entries.Length,
          i => entries[i].Name,
          i => entries[i].IsDirectory,
          WriteToStaged(entries, calls),
          dest,
          overwrite: false,
          currentFile: null,
          token: CancellationToken.None,
          sizeAt: null);

      Assert.Equal(ZipExtractResult.PathTooLong, result);
      Assert.Equal(0, calls[0]);
      Assert.False(Directory.Exists(dest), "каталог назначения НЕ должен быть создан");
    }
    finally
    {
      if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
    }
  }

  /// <summary>
  /// Защита правила «только в конец enum»: существующие значения не изменились, новое значение
  /// <see cref="ZipExtractResult.PathTooLong"/> == 5.
  /// </summary>
  [Fact]
  public void ZipExtractResult_НовоеЗначение_АддитивноИВКонце()
  {
    Assert.Equal(0, (int)ZipExtractResult.Ok);
    Assert.Equal(1, (int)ZipExtractResult.InvalidData);
    Assert.Equal(2, (int)ZipExtractResult.IOError);
    Assert.Equal(3, (int)ZipExtractResult.WrongPassword);
    Assert.Equal(4, (int)ZipExtractResult.InsufficientSpace);
    Assert.Equal(5, (int)ZipExtractResult.PathTooLong);
  }

  /// <summary>
  /// Интеграционная проверка: путь суммарной длиной ~300 символов с короткими компонентами
  /// (каждый &lt; 234 символов) извлекается успешно на текущей ОС.
  /// Если окружение не позволяет создать такой путь, тест использует <c>Assert.Skip</c>
  /// с явной причиной — тихий <c>return</c> запрещён.
  /// </summary>
  [Fact]
  public void ExtractToDirectory_ДлинныйПутьВПределахПлатформы_ИзвлекаетУспешно()
  {
    // Построение: корень temp + уникальная подпапка + длинный (но допустимый) компонент имени.
    string tempBase = Path.GetTempPath();
    string uniqueRoot = Path.Combine(tempBase, "lzs-pathlen-integ-" + Guid.NewGuid().ToString("N"));
    // Компонент имени длиной 200 символов: 200 + 21 = 221 < 255, в пределах лимита компонента.
    string longComponent = new string('d', 200);
    string dest = Path.Combine(uniqueRoot, longComponent);

    // Проверка: суммарный путь + суффикс стадии не превышает лимит платформы.
    string testFilePath = Path.Combine(dest, "file.txt");
    if (StagedExtractionJournal.IsPathTooLongForStaging(testFilePath))
    {
      Assert.Skip($"путь назначения '{testFilePath}' (длина {testFilePath.Length}) " +
                  $"превышает лимит платформы; интеграционный тест пропущен");
    }

    try
    {
      ZipEntry[] entries = [new("file.txt", Payload("long path integration"), IsDirectory: false)];
      int[] calls = [0];

      ZipExtractResult result = ZipExtractor.ExtractCore(
          entries.Length,
          i => entries[i].Name,
          i => entries[i].IsDirectory,
          WriteToStaged(entries, calls),
          dest,
          overwrite: false,
          currentFile: null,
          token: CancellationToken.None,
          sizeAt: null);

      Assert.Equal(ZipExtractResult.Ok, result);
      Assert.Equal(1, calls[0]);
      Assert.Equal("long path integration",
          File.ReadAllText(Path.Combine(dest, "file.txt")));
    }
    finally
    {
      if (Directory.Exists(uniqueRoot)) Directory.Delete(uniqueRoot, recursive: true);
    }
  }
}
```

## 5. На что тимлид просит обратить особое внимание

1. Корректность граничных условий: `>` для компонента имени против `>=` для полного пути
   (учёт завершающего нуля в Win32) — не приводит ли это к отказу валидных путей или пропуску невалидного пути.
2. Правка тимлида (платформенный лимит macOS 1024 вместо 4096): обоснована ли, не слишком ли строга
   (риск отказать валидной операции) и не слишком ли щедра для других POSIX.
3. Тесты: детерминированы ли; не проверяет ли граничный тест inadvertently лимит полного пути вместо
   компонента; корректен ли Assert.Skip в интеграционном тесте (тихий return запрещён).
4. Отсутствие регресса: не изменилось ли поведение для обычных (коротких) путей и для каталогов.
5. Границы шага: не смешан ли reason for change с B3b-2b (обёртки и `\?\` не добавлялись).
