# Отчёт NAMING-1 — нормализация разделителя только на Windows

## 0. СТАТУС

**DONE** — production-фикс выполнен, Windows-прогоны пройдены, Linux PENDING (среда недоступна).

---

## 1. Фактический дифф

Единственный изменённый production-файл: `src/Lzma.Ui/Services/ArchiveEntryNaming.cs`.

```diff
diff --git a/src/Lzma.Ui/Services/ArchiveEntryNaming.cs b/src/Lzma.Ui/Services/ArchiveEntryNaming.cs
index 5a430cd..cdaf421 100644
--- a/src/Lzma.Ui/Services/ArchiveEntryNaming.cs
+++ b/src/Lzma.Ui/Services/ArchiveEntryNaming.cs
@@ -11,6 +11,8 @@ internal static class ArchiveEntryNaming
   /// <summary>
   /// Строит имя записи для файла внутри выбранной папки: имя самой папки как верхний
   /// сегмент + относительный путь файла, разделитель — всегда '/'.
+  /// На Windows '\' нормализуется в '/'; на POSIX '\' — легальный символ имени файла
+  /// и сохраняется без замены.
   /// </summary>
   /// <example>
   /// root = <c>C:\data\docs</c>, file = <c>C:\data\docs\sub\a.txt</c> → <c>docs/sub/a.txt</c>.
@@ -19,7 +21,14 @@ internal static class ArchiveEntryNaming
   {
     string root = rootFolderPath.TrimEnd('/', '\\');
     string rootName = Path.GetFileName(root);
-    string relative = Path.GetRelativePath(root, fileFullPath).Replace('\\', '/');
+    string relative = Path.GetRelativePath(root, fileFullPath);
+
+    if (OperatingSystem.IsWindows())
+    {
+      // На Windows '\' — разделитель пути; имя записи архива всегда использует '/'.
+      // На POSIX '\' — легальный символ имени файла, поэтому замена не выполняется.
+      relative = relative.Replace('\\', '/');
+    }
 
     return string.IsNullOrEmpty(rootName)
         ? relative
```

Содержание изменения:
- Убрана безусловная `.Replace('\\', '/')` из цепочки `Path.GetRelativePath(...)`.
- Добавлен блок `if (OperatingSystem.IsWindows()) { relative = relative.Replace('\\', '/'); }`.
- В XML-док метода добавлены две строки о платформенной семантике.
- `TrimEnd('/', '\\')` не изменён; API не изменён; стиль и форматирование сохранены.

---

## 2. Обоснование платформенной семантики

**Windows**: `'\\'` — разделитель пути (directory separator). `Path.GetRelativePath` на Windows возвращает относительный путь с `'\\'`. Имя записи в архиве (ZIP, 7z, tar) по спецификации формата использует `'/'`. Поэтому нормализация `'\\' → '/'` на Windows обязательна.

**POSIX (Linux, macOS)**: `'\\'` — **легальный символ имени файла** (не разделитель). `Path.GetRelativePath` на POSIX возвращает относительный путь уже с `'/'` как разделителем. Если в имени файла присутствует `'\\'` (например, файл `a\b.txt`), он является частью имени, а не разделителем. Безусловная замена `'\\' → '/'` превращает файл `a\b.txt` в запись `a/b.txt`, то есть создаёт в архиве несуществующий подкаталог `a` с файлом `b.txt` внутри. При извлечении пользователь получает другую структуру каталогов, чем выбирал.

**Вывод**: замена `'\\' → '/'` нужна только на Windows, где `'\\'` — разделитель. На POSIX она вредна.

**Что НЕ добавлялось (и почему)**:
- Нормализация `..` / `.` в путях — это SEC-003 (фаза D), отдельная задача.
- Проверка rooted-путей — тоже SEC-003.
- Обработка symlink / reparse points — SEC-003.
- Изменение `TrimEnd('/', '\\')` — он корректен на обеих ОС для папок, выбранных пользователем.
- Изменение публичного/internal API — не требовалось.

---

## 3. Результаты прогонов

### Windows (host)

**Сборка**: `dotnet build LzmaSharp.sln -c Release`
- Ошибок: 0
- Предупреждений: 5 (все baseline: 1× AVLN5001 в MainWindow.axaml, 4× xUnit1031 в тестовых файлах)
- Новых предупреждений нет.

**Lzma.Ui.Tests**: `dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build`
- Пройдено: **226**
- Не пройдено: **0**
- Пропущено: **0**
- Включая `BackslashInFileName_PlatformSpecificHandling` и три ранее упавших naming-теста.

**Lzma.Core.Tests**: `dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build`
- Пройдено: **1699**
- Не пройдено: **0**
- Пропущено: **0**

### Linux

**PENDING** — среда WSL Ubuntu недоступна (установлен только `docker-desktop`).
Ожидание при появлении среды: UI 226/0/0, Core 1697/0/0 (два Windows-only theory-кейса на POSIX не порождаются).

---

## 4. Самопроверка по DoD

| Критерий | Статус | Подтверждение |
|----------|--------|---------------|
| `git diff --name-only` среди production — только `ArchiveEntryNaming.cs` | ✅ | `src/Lzma.Ui/Services/ArchiveEntryNaming.cs` — единственный production-файл в diff |
| `dotnet build` → 0 ошибок, новых предупреждений нет | ✅ | 0 errors, 5 warnings (все baseline) |
| Windows UI: 226/0/0 | ✅ | Фактический вывод: `пройдено 226, не пройдено 0, пропущено 0` |
| Windows Core: 1699/0/0 | ✅ | Фактический вывод: `пройдено 1699, не пройдено 0, пропущено 0` |
| Linux: 226/0 и 1697/0 | ⏳ PENDING | WSL Ubuntu недоступен |
| Поведение на Windows не изменилось | ✅ | На Windows `OperatingSystem.IsWindows()` → true, замена выполняется как прежде |
| `git diff --check` пусто | ✅ | Проверено по целевому файлу — пусто |
| Коммит НЕ создан | ✅ | `git status --short` показывает только `M` (modified), без `A` или индексированных |
| Нормализация `..`/rooted НЕ добавлялась | ✅ | В коде только `if (OperatingSystem.IsWindows()) { relative = relative.Replace('\\', '/'); }` |

---

## 5. Неясности

- Linux-прогон не выполнен из-за отсутствия Ubuntu в WSL. Требуется среда с .NET SDK 10.0.101 на POSIX для завершения верификации.
- Ожидание по Core на Linux — 1697 (не 1699): два Windows-only theory-кейса из `SevenZipArchiveDecoderExtractUnsafePath.Tests.cs:25–28` на POSIX не порождаются. Факт не верифицирован в этой сессии.
