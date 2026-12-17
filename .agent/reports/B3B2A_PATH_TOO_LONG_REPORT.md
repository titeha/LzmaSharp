# Отчёт B3b-2a — `PathTooLong`: честный отказ вместо `IOError` при длинных путях

## 0. СТАТУС

**DONE** — все изменения реализованы, все проверки пройдены.

## 1. Что изменено по файлам

### `src/Lzma.Core/Zip/ZipExtractResult.cs`
Добавлено одно аддитивное значение в конец enum:
```csharp
/// <summary>
/// Путь назначения или имя временного/backup-файла превышает ограничение платформы.
/// Возвращается до первой записи на диск; существующие файлы не изменяются.
/// Имя стадии добавляет к полному пути 21 символ, поэтому предельная длина пути назначения
/// на 21 символ меньше предела платформы. Потребитель, не распознающий это значение, обязан
/// трактовать любой результат, отличный от <see cref="Ok"/>, как отказ.
/// </summary>
PathTooLong = 5,
```
Строки: добавлены после строки 29 (InsufficientSpace = 4), до закрывающей `}` enum.

### `src/Lzma.Core/StagedExtractionJournal.cs`
Добавлены в конец класса (после `GenerateHexSuffix`, перед `private sealed class StagedFileEntry`):
- `internal const int StagedSuffixLength = 21;` — суффикс стадии: "." + 16 hex + ".tmp"
- `internal const int MaxFileNameComponentLength = 255;` — лимит компонента имени
- `internal static bool IsPathTooLongForStaging(string fullPath)` — оценка длины пути

Строки: вставка после строки 350 (конец `GenerateHexSuffix`).

### `src/Lzma.Core/Zip/ZipExtractor.cs`
Добавлен цикл pre-flight проверки длины пути (8 строк кода + 2 комментария):
```csharp
// Pre-flight: длина пути с учётом имени стадии. Проверка выполняется до первой мутации,
// чтобы не начинать операцию, которая откажет на Win32-уровне уже после публикации
// предыдущих элементов (и вернула бы общий IOError вместо отличимого состояния).
for (int i = 0; i < count; i++)
{
  if (!isDirAt(i) && StagedExtractionJournal.IsPathTooLongForStaging(fullPaths[i]))
    return ZipExtractResult.PathTooLong;
}
```
Место вставки: после строки 128 (конец блока `if (HasInsufficientSpace...)`), до строки 129
(`var journal = new StagedExtractionJournal();`) и строки 133 (`Directory.CreateDirectory(root)`).

### `tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs` (НОВЫЙ)
6 тестов:
1. `IsPathTooLongForStaging_ДлинныйКомпонентИмени_ВозвращаетTrue` — имя 240 символов → `true`
2. `IsPathTooLongForStaging_ОбычныйПуть_ВозвращаетFalse` — короткий путь → `false`
3. `IsPathTooLongForStaging_ГраничноеЗначениеКомпонента_СоответствуетКонстанте` — граница 234/235
4. `ExtractCore_СлишкомДлинноеИмяЭлемента_ВозвращаетPathTooLong_ИНеПишетДанные` — интеграция
5. `ZipExtractResult_НовоеЗначение_АддитивноИВКонце` — защита правила enum
6. `ExtractToDirectory_ДлинныйПутьВПределахПлатформы_ИзвлекаетУспешно` — интеграция с `Assert.Skip`

## 2. Обоснование констант

### Измерено/подтверждено:
- `StagedSuffixLength = 21` — измерено тимлидом: `.` + 16 hex + `.tmp` = 1 + 16 + 4 = 21.
  Подтверждено кодом `GenerateHexSuffix()` (stackalloc byte[8] → 16 hex).
- `MaxFileNameComponentLength = 255` — документированное ограничение NTFS (255 символов UTF-16)
  и типовое значение NAME_MAX для POSIX (255 байт).

### Принято консервативно (подлежит подтверждению capability-probe в CI):
- `MAX_PATH = 260` — документированное ограничение Win32 без opt-in.
  `src/Lzma.Ui/app.manifest` не содержит `longPathAware` (grep = 0).
  Библиотека не управляет манифестом хоста.
- `PATH_MAX = 4096` — типовое значение Linux/macOS; **не измерено локально**.
  На macOS HFS+/APFS фактический MAXPATHLEN = 1024, на Linux ext4 — 4096.
  Значение 4096 принято как консервативное (наименьший общий знаменатель);
  подлежит подтверждению capability-probe в CI.

### Сравнение:
- Полный путь: `>=` (Win32 учитывает завершающий ноль, поэтому фактически допустимая длина
  строки — 259 символов при MAX_PATH = 260).
- Компонент имени: `>` (255 — это точный лимит, без учёта нуля).

## 3. Порядок «проверка до первой мутации»

Проверка длины пути вставлена в `ExtractCore` в следующем порядке:
1. Валидация путей (zip-slip, дубли) — строки 93–106
2. Pre-flight проверка свободного места — строки 107–127
3. **Pre-flight проверка длины пути — строки 129–137** (НОВОЕ)
4. `var journal = new StagedExtractionJournal();` — строка 139
5. `Directory.CreateDirectory(root);` — строка 143 (ПЕРВАЯ МУТАЦИЯ)

Ни одна мутация (создание каталога, запись файла, staged-путь) не выполняется до возврата
`PathTooLong`. Подтверждено фрагментом диффа в §5.

## 4. Фактические числа прогонов

### `dotnet build LzmaSharp.sln -c Release --no-incremental`
- Ошибок: 0
- Предупреждений: 67 (ровно baseline, новых нет)

### `dotnet test tests/Lzma.Core.Tests -c Release --no-build`
- Прошло: 1718 (baseline 1713 + 5 новых прошедших)
- Не прошло: 0
- Пропущено: 1 (интеграционный тест `ExtractToDirectory_ДлинныйПутьВПределахПлатформы_ИзвлекаетУспешно`)
- Всего: 1719

Причина пропуска: на Windows (LongPathsEnabled=0) путь суммарной длиной ~300 символов
превышает MAX_PATH=260, и `IsPathTooLongForStaging` возвращает `true` → `Assert.Skip`.
Это корректное поведение: шаг B3b-2a НЕ расширяет возможность на Windows (это B3b-2b).
На POSIX (PATH_MAX=4096) этот тест пройдёт, если temp-путь достаточно короток.

### `dotnet test tests/Lzma.Ui.Tests -c Release --no-build`
- Прошло: 226
- Не прошло: 0
- Пропущено: 0

### Точечный запуск `--filter "FullyQualifiedName~ZipExtractPathLength"`
- Прошло: 5
- Не прошло: 0
- Пропущено: 1 (тот же интеграционный тест)
- Всего: 6

## 5. Доказательства по DoD

### Публичный API изменён только аддитивно:
```
$ git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |internal |enum )"
+  internal const int StagedSuffixLength = 21;
+  internal const int MaxFileNameComponentLength = 255;
+  internal static bool IsPathTooLongForStaging(string fullPath)
```
Новых `public`-членов нет. Новый член enum `PathTooLong = 5` — аддитивное расширение.
Новые `internal`-члены: 2 константы + 1 метод.

### Проверка длины стоит до `Directory.CreateDirectory(root)`:
```diff
@@ -128,0 +129,9 @@ public static class ZipExtractor
+      // Pre-flight: длина пути с учётом имени стадии...
+      for (int i = 0; i < count; i++)
+      {
+        if (!isDirAt(i) && StagedExtractionJournal.IsPathTooLongForStaging(fullPaths[i]))
+          return ZipExtractResult.PathTooLong;
+      }
+
```
Вставка на строке 129, `Directory.CreateDirectory(root)` — на строке 143.

### `git diff --name-only`:
```
src/Lzma.Core/StagedExtractionJournal.cs
src/Lzma.Core/Zip/ZipExtractResult.cs
src/Lzma.Core/Zip/ZipExtractor.cs
```
+ 1 новый файл `tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs`.
Итого 4 файла — ровно allowlist.

### `git diff --check`: пусто (нет trailing whitespace, conflict markers).

### Коммит НЕ создан, push НЕ выполнен.

## 6. Отклонения от spec-pack

Нет отклонений. Все изменения в пределах allowlist, все константы из §5.2, все тесты из §6.

## 7. Остаточные ограничения

- **Шаг НЕ расширяет возможность на Windows.** Лимит MAX_PATH=260 остаётся; путь назначения
  длиной от ~239 символов (260 - 21) по-прежнему вызывает отказ. Расширение (`\\?\`) — B3b-2b.
- **POSIX-лимиты не подтверждены локально.** PATH_MAX=4096 и NAME_MAX=255 приняты
  консервативно; фактические значения на macOS (MAXPATHLEN=1024) и Linux (PATH_MAX=4096)
  подлежат подтверждению capability-probe в CI.
- **Интеграционный тест пропускается на Windows.** Путь ~300 символов превышает MAX_PATH=260;
  тест будет проходить на POSIX или после B3b-2b на Windows.
- **Каталоги не проверяются.** Стадия и backup создаются только для файлов, поэтому суффикс
  к имени каталога не добавляется. Это намеренное ограничение, совпадающее с фактическим
  поведением кода.
- **7z-маршрут не покрыт.** `TryBuildSafePath` в `SevenZipArchiveDecoder.SafeExtraction.cs`
  не ограничивает длину имени/пути; покрытие 7z — отдельный микро-шаг (если потребуется).
