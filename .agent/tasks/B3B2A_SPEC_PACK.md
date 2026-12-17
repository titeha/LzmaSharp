# SPEC-PACK B3b-2a — `PathTooLong`: честный отказ вместо `IOError` при длинных путях

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Все `file:line` сверены тимлидом на HEAD `ec2540e`. Шаг PRODUCTION.
> Шаг B3b-2 разделён на два микро-шага (один шаг = один reason for change):
> **B3b-2a** — отказ с отличимым состоянием, соответствующий ТЕКУЩЕЙ возможности;
> **B3b-2b** — расширение возможности на Windows (`\\?\`) и смягчение лимита.
> Решения владельца: D3 (проверка длины пути выбирается по ОС; Windows — `\\?\` в B3b-2b),
> `PathTooLong` как второе аддитивное значение enum — **подтверждено владельцем 2026-10-15**.

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      ec2540e «Док: отразить InsufficientSpace, pre-flight проверку места и факты прогонов»
Worktree:  CLEAN (HEAD == origin)
Baseline:  ЗЕЛЁНЫЙ. Windows: Lzma.Core.Tests 1713/0/0, Lzma.Ui.Tests 226/0/0 (итого 1939);
           Rebuild — 0 ошибок, 67 уникальных предупреждений.
           CI run 39041733534 (076e900) и 39042393856 (ec2540e) — success на трёх ОС.
TFM:       Lzma.Core = net8.0 (библиотека), тесты = net10.0.
```

## 2. Проблема, которую закрывает шаг

Имя стадии добавляет к полному пути **21 символ** (`.{16 hex}.tmp`, столько же у `.{16 hex}.bak`).
Измерено тимлидом: на хосте разработки `LongPathsEnabled = 1`, поэтому проба rename
`target_len 256 → staged_len 301` прошла успешно; на типовой машине (`LongPathsEnabled = 0`,
`MAX_PATH = 260`) путь назначения длиной примерно от 216 символов, работавший до B3
(запись сразу в конечный путь), завершится отказом Win32.

Сегодня этот отказ выглядит как `PathTooLongException` (подкласс `IOException`) →
`ZipExtractResult.IOError` на границе `ZipExtractor.cs`, причём уже после публикации
предыдущих элементов (они откатятся). Цель шага — возвращать **отличимое состояние**
`PathTooLong` до первой мутации, а не общий `IOError` после частичной работы.

Расширение возможности (Windows `\\?\`) — следующий микро-шаг B3b-2b; в этом шаге лимит
соответствует текущей фактической возможности.

## 3. Allowlist (строго)

```text
src/Lzma.Core/Zip/ZipExtractResult.cs                     — одно аддитивное значение enum
src/Lzma.Core/Zip/ZipExtractor.cs                         — pre-flight проверка длины пути
src/Lzma.Core/StagedExtractionJournal.cs                  — internal-помощник оценки длины
tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs   — НОВЫЙ тестовый файл
.agent/reports/B3B2A_PATH_TOO_LONG_REPORT.md              — отчёт (инкрементально)
```

Запрещено: менять `ZipStreamExtractor.cs` и обёртки файловых вызовов (это B3b-2b),
7z-маршрут и `SafeExtraction.cs`, `SevenZipArchiveDecodeResult`, `src/Lzma.Ui/**`, `docs/**`,
csproj/sln, `.github/**`, план-файлы, существующие тесты; добавлять package references;
подавлять предупреждения; создавать коммиты и выполнять push.

## 4. Line map (сверено на HEAD ec2540e)

```text
src/Lzma.Core/Zip/ZipExtractResult.cs (30 строк)
  :9 Ok = 0, :12 InvalidData = 1, :15 IOError = 2, :18 WrongPassword = 3,
  :25 InsufficientSpace = 4          ⇒ следующее свободное явное значение = 5

src/Lzma.Core/Zip/ZipExtractor.cs (334 строки)
  :93   string[] fullPaths = new string[count];      ← начало предварительной валидации путей
  :107–127 блок pre-flight проверки свободного места (sizeAt is not null → сумма → 
        :125 if (HasInsufficientSpace(root, required)) return InsufficientSpace;)
  :129  var journal = new StagedExtractionJournal();
  :133–137 Directory.CreateDirectory(root)           ← ПЕРВАЯ МУТАЦИЯ
  :182  if (Directory.Exists(fullPath))              ← поэлементная проверка конфликта
  :185  if (File.Exists(fullPath))                   ← проверка «существует + overwrite»
  :332  internal static bool HasInsufficientSpace(string root, long requiredBytes)

src/Lzma.Core/StagedExtractionJournal.cs (366 строк)
  :56   public string CreateStagedPath(string fullPath)
  :61   string candidate = fullPath + "." + suffix + ".tmp";     ← суффикс стадии
  :101  string candidate = fullPath + "." + GenerateHexSuffix() + ".bak";
  :119  public void Publish(string stagedPath, string fullPath)
  :344  private static string GenerateHexSuffix()     ← stackalloc byte[8] → 16 hex
```

Проверено тимлидом: `TryBuildSafePath` (`SevenZipArchiveDecoder.SafeExtraction.cs`)
**не ограничивает длину** имени или пути (в теле только проверки сегментов/устройств/выхода
за пределы корня), поэтому длинное имя доходит до стадии валидации `ExtractCore`.

## 5. Требуемая реализация

### 5.1 `ZipExtractResult.cs` — одно аддитивное значение

Добавить **в конец** enum (стиль файла — явные значения, XML-дока обязательна):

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

### 5.2 `StagedExtractionJournal.cs` — internal-помощник оценки длины

Добавить в конец класса (рядом с `GenerateHexSuffix`) два члена. Никакие существующие
методы и файловые вызовы в этом шаге НЕ меняются:

```csharp
  /// <summary>Число символов, которое имя стадии добавляет к полному пути: "." + 16 hex + ".tmp".</summary>
  internal const int StagedSuffixLength = 21;

  /// <summary>
  /// Предельная длина одного компонента имени файла. Одинакова для целевых платформ:
  /// NTFS ограничивает имя 255 символами UTF-16, POSIX — NAME_MAX (обычно 255 байт).
  /// </summary>
  internal const int MaxFileNameComponentLength = 255;

  /// <summary>
  /// Оценивает, выйдет ли имя стадии/backup для <paramref name="fullPath"/> за пределы платформы.
  /// Проверяются длина последнего компонента имени (с учётом суффикса стадии) и длина полного пути.
  /// Лимит полного пути: Windows — MAX_PATH (260), POSIX — консервативный PATH_MAX (4096).
  /// Фактические значения NAME_MAX/PATH_MAX на ubuntu/macos локально не измерены и подтверждаются
  /// capability-probe в CI; до подтверждения считаются неподтверждёнными.
  /// </summary>
  internal static bool IsPathTooLongForStaging(string fullPath)  {
    string fileName = Path.GetFileName(fullPath);

    // Суффикс стадии удлиняет только последний компонент имени.
    if (fileName.Length + StagedSuffixLength > MaxFileNameComponentLength)
      return true;

    int limit = OperatingSystem.IsWindows() ? 260 : 4096;
    return fullPath.Length + StagedSuffixLength >= limit;
  }
```

> **ПОПРАВКА АРХИТЕКТОРА (2026-10-15, по итогам кросс-семейного ревью).** Эскиз выше устарел
> в трёх местах; фактическая реализация отличается, и отклонения обоснованы:
>
> 1. **Лимит полного пути платформенный, а не единый для POSIX:** Windows 260 (`MAX_PATH` без
>    long-path opt-in), **macOS 1024** (`MAXPATHLEN`), прочие POSIX 4096 (`PATH_MAX`). При единых
>    4096 на macOS отказ возник бы на уровне ОС и был бы смаплен в общий `IOError`, то есть шаг
>    потерял бы смысл. Константы оформлены как internal `WindowsMaxPath` / `MacOsMaxPath` /
>    `PosixMaxPath`.
> 2. **Единицы измерения на POSIX — байты UTF-8, а не символы:** `NAME_MAX`/`PATH_MAX` заданы
>    в байтах, поэтому `string.Length` недооценивал длину для не-ASCII имён (128 кириллических
>    символов = 256 байт). Реализовано: на Windows длина в символах UTF-16, на POSIX —
>    `Encoding.UTF8.GetByteCount(...)` для компонента имени и для полного пути.
> 3. **Проверка распространена на каталоги и на `root`** (без суффикса стадии, `extra = 0`):
>    иначе длинное имя каталога давало бы `Directory.CreateDirectory` → `PathTooLongException` →
>    общий `IOError`, то есть цель шага для каталогов не достигалась. Помощник разделён на
>    `IsPathTooLong(fullPath, extraSuffixLength)` и частный случай `IsPathTooLongForStaging(fullPath)`.
>
> Фактические `NAME_MAX`/`PATH_MAX` на ubuntu/macos локально не измерены и подтверждаются
> capability-probe в CI. Картирование всех находок ревью на правки:
> `.agent/reports/B3B2A_REVIEW_RESPONSE.md`.

Обоснование констант (фиксируется в отчёте, не выдумывается):
- `MAX_PATH = 260` — документированное ограничение Win32 без opt-in (реестр `LongPathsEnabled`
  И манифест `longPathAware`); `src/Lzma.Ui/app.manifest` `longPathAware` НЕ содержит (grep = 0),
  а библиотека не управляет манифестом хоста.
- `PATH_MAX = 4096` и `NAME_MAX = 255` — типовые значения Linux/macOS; **не измерены локально**,
  поэтому названы консервативными и подлежат подтверждению capability-probe в CI.
- `>=` (а не `>`) для полного пути намеренно: Win32 учитывает завершающий ноль, поэтому
  фактически допустимая длина строки — 259 символов.

### 5.3 `ZipExtractor.cs` — pre-flight проверка до первой мутации

Вставить **сразу после** блока проверки свободного места (после `:127`, до `:129`
`var journal = new StagedExtractionJournal();`):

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

Каталоги не проверяются намеренно: стадия и backup создаются только для файлов, поэтому
суффикс к имени каталога не добавляется.

### 5.4 Что запрещено менять в этом шаге

- Обёртки файловых вызовов и префикс `\\?\` — это B3b-2b.
- Проверки `Directory.Exists(fullPath)` (:182) и `File.Exists(fullPath)` (:185) — в B3b-2b
  (вместе с `\\?\`), чтобы не смешивать два reason for change.
- Лимиты не «смягчать» и не «ужесточать» произвольно: значения констант и их обоснование — из §5.2.
- Публичные сигнатуры `ExtractToDirectory` обоих классов; enum — только одно новое значение в конец.

## 6. Тесты (новый файл `tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs`)

Все тесты детерминированные: построение строк заданной длины, без обращения к реально длинным
путям на диске (кроме последнего теста, см. п. 5).

1. `IsPathTooLongForStaging_ДлинныйКомпонентИмени_ВозвращаетTrue` — имя файла длиной 240 символов
   (240 + 21 > 255) ⇒ `true`; выполняется на всех ОС (лимит компонента общий).
2. `IsPathTooLongForStaging_ОбычныйПуть_ВозвращаетFalse` — короткий путь ⇒ `false`.
3. `IsPathTooLongForStaging_ГраничноеЗначениеКомпонента_СоответствуетКонстанте` — имя длиной
   ровно `255 - 21 = 234` ⇒ `false`, длиной `235` ⇒ `true` (проверка границы без магии чисел:
   использовать `StagedExtractionJournal.MaxFileNameComponentLength` и `StagedSuffixLength`).
4. `ExtractCore_СлишкомДлинноеИмяЭлемента_ВозвращаетPathTooLong_ИНеПишетДанные` — вызов internal
   `ExtractCore` с именем элемента длиной 300 символов и `sizeAt: null`:
   ожидается `ZipExtractResult.PathTooLong`, каталог назначения НЕ создан, делегат записи
   не вызван ни разу (счётчик).
5. `ZipExtractResult_НовоеЗначение_АддитивноИВКонце` — `Ok == 0`, `InvalidData == 1`, `IOError == 2`,
   `WrongPassword == 3`, `InsufficientSpace == 4`, `PathTooLong == 5`
   (защита правила «только в конец enum»; дополнить существующий аналогичный тест НЕЛЬЗЯ —
   он в другом файле, поэтому здесь отдельный тест на новое значение).
6. `ExtractToDirectory_ДлинныйПутьВПределахПлатформы_ИзвлекаетУспешно` — интеграционная проверка
   того, что путь суммарной длиной ~300 символов с короткими компонентами (каждый < 234 символов)
   извлекается успешно на текущей ОС. Если окружение не позволяет создать такой путь, тест обязан
   упасть с внятным сообщением, а не молча пройти: тихий `return` запрещён; при платформенной
   невозможности использовать `Assert.Skip` с явной причиной (например, корень temp уже настолько
   длинный, что суммарный путь превышает лимит платформы).

Конвенции: namespace `Lzma.Core.Tests.Zip`, русские имена в стиле `Метод_Условие_Ожидание`,
XML-доки, cleanup в `finally`, assertions до cleanup, `NewTempDir()` как в соседних тестах.

## 7. Критерии приёмки (DoD)

- [ ] `dotnet build LzmaSharp.sln -c Release --no-incremental` → 0 ошибок, **не больше 67**
      уникальных предупреждений (новые перечислить и объяснить; подавление запрещено).
- [ ] `dotnet test tests/Lzma.Core.Tests -c Release --no-build` → **1713 + N passed / 0 failed /
      0 skipped** (N — число новых тестов; если тест 6 пропущен на какой-либо ОС, привести причину
      из `Assert.Skip` и объяснить в отчёте).
- [ ] `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 226/0/0.
- [ ] Публичный API изменён только аддитивно: `git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |enum )"`
      показывает только новый член enum; новые `internal`-члены перечислить явно.
- [ ] Проверка длины стоит до `Directory.CreateDirectory(root)` — подтвердить фрагментом диффа.
- [ ] `git diff --name-only` → только четыре файла из allowlist; `git diff --check` пусто;
      коммит НЕ создан, push НЕ выполнен.

## 8. Команды (приложить фактический вывод)

```bash
git status --short
git diff --name-only
git diff --check
git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |internal |enum )" | head -20
dotnet build LzmaSharp.sln -c Release --no-incremental
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~ZipExtractPathLength"
```

## 9. Отчёт и финальный ответ

Отчёт `.agent/reports/B3B2A_PATH_TOO_LONG_REPORT.md` писать **ИНКРЕМЕНТАЛЬНО** («0. СТАТУС» первым,
сохранение после каждого раздела). Разделы: 0 СТАТУС; 1 что изменено по файлам (со строками);
2 обоснование констант (что измерено, что принято консервативно и подлежит пробе в CI);
3 как обеспечен порядок «проверка до первой мутации»; 4 фактические числа прогонов;
5 доказательства по DoD (включая grep public/internal/enum); 6 отклонения от spec-pack;
7 остаточные ограничения (в т.ч. что шаг НЕ расширяет возможность на Windows — это B3b-2b).

Финальный ответ текстом, на русском:

```text
1. STATUS: DONE | BLOCKED
2. TASK: B3b-2a — PathTooLong + pre-flight проверка длины пути
3. CHANGED FILES:
4. VERIFICATION: (фактические числа; grep public/internal/enum; git diff --name-only; git diff --check)
5. SELF REVIEW: (что не менялось; какие константы подтверждены, какие нет; где остались риски)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид
7. NEXT ACTION: (верификация тимлида → кросс-семейное ревью → коммит → push → CI → B3b-2b)
```

Если якорь не совпадает дословно или нужна правка вне allowlist — вернуть `BLOCKED`
с фактическими строками; scope самостоятельно не расширять.
