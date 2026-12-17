# SPEC-PACK P2 — видимые пропуски вместо тихих: `Assert.Skip` (xUnit v3)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **джун** (`qwen-token-plan-individual/qwen3.8-flash`).
> Все замены написаны тимлидом дословно. Все `file:line` проверены на HEAD `70e5751`.
> Миграция на `xunit.v3` 3.2.2 уже выполнена (шаг P1), поэтому динамический `Assert.Skip` доступен.

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      70e5751 «Док: отразить миграцию на xUnit v3 и правило видимого пропуска тестов»
Worktree:  CLEAN
Фреймворк: xunit.v3 3.2.2, xunit.runner.visualstudio 3.1.4, Microsoft.NET.Test.Sdk 17.14.1,
           OutputType Exe; `dotnet test` работает через VSTest (подтверждено CI на трёх ОС)
Прогоны:   Lzma.Core.Tests 1699/0/0, Lzma.Ui.Tests 226/0/0, build 0 ошибок, 67 предупреждений baseline
```

## 2. Цель шага

Устранить два оставшихся источника «невидимых» пропусков:

1. **TST-001 (остаток):** 4 теста в `Lzma.Core.Tests` молча выходят через
   `if (!OperatingSystem.IsWindows()) return;` — на Linux/macOS они выглядят пройденными.
2. **Отклонение F3-Q4a:** в CWD-пробе отсутствие сборки пробы сейчас приводит к падению
   (`FileNotFoundException`). Это было временной мерой до появления `Assert.Skip`; теперь
   нужен видимый пропуск с явной причиной.

После шага пропуск виден в отчёте прогона (число `Skipped` и причина), а ложно-зелёный
результат невозможен.

## 3. Allowlist (строго)

```text
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractWindowsCaseCollision.Tests.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractWindowsInvalidCharacters.Tests.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractWindowsReservedNames.Tests.cs
tests/Lzma.Core.Tests/SevenZip/Real/SevenZipReal7zExtractOverwriteReadOnly.Tests.cs
tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
.agent/reports/P2_ASSERT_SKIP_REPORT.md   — отчёт (инкрементально)
```

Запрещено: менять production-код (`src/**`), csproj, sln, `.github/**`, `docs/**`, план-файлы,
другие тесты и логику/assert'ы перечисленных тестов (меняется ТОЛЬКО способ пропуска);
создавать коммиты; выполнять push; подавлять предупреждения.

## 4. Правки (применить дословно)

### 4.1 `SevenZipArchiveDecoderExtractWindowsCaseCollision.Tests.cs` (строки 15–16)

НАЙТИ:

```csharp
    if (!OperatingSystem.IsWindows())
      return;
```

ЗАМЕНИТЬ НА:

```csharp
    if (!OperatingSystem.IsWindows())
      Assert.Skip("Коллизия имён, различающихся только регистром, возможна на Windows (NTFS case-insensitive); на других ОС правило не применяется.");
```

### 4.2 `SevenZipArchiveDecoderExtractWindowsInvalidCharacters.Tests.cs` (строки 30–31)

НАЙТИ тот же паттерн и ЗАМЕНИТЬ НА:

```csharp
    if (!OperatingSystem.IsWindows())
      Assert.Skip("Недопустимые в Windows символы имён проверяются только на Windows; на других ОС такие имена легальны.");
```

### 4.3 `SevenZipArchiveDecoderExtractWindowsReservedNames.Tests.cs` (строки 32–33)

НАЙТИ тот же паттерн и ЗАМЕНИТЬ НА:

```csharp
    if (!OperatingSystem.IsWindows())
      Assert.Skip("Зарезервированные имена Windows (CON, NUL и подобные) и обрезка пробелов/точек — правила Windows; на других ОС не применяются.");
```

### 4.4 `SevenZipReal7zExtractOverwriteReadOnly.Tests.cs` (строки 12–13)

НАЙТИ тот же паттерн и ЗАМЕНИТЬ НА:

```csharp
    if (!OperatingSystem.IsWindows())
      Assert.Skip("Атрибут ReadOnly блокирует перезапись только на Windows; на POSIX успех rename определяется правами каталога.");
```

### 4.5 `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` — метод `LocateCwdProbe()`

НАЙТИ блок (конец метода):

```csharp
    // Тихий пропуск запрещён (TST-001): проба входит в решение, поэтому её отсутствие означает,
    // что решение собрано не целиком. Тест обязан сообщить причину, а не стать ложно-зелёным.
    throw new FileNotFoundException(
        $"Проба CWD не собрана. Проверены пути:{Environment.NewLine}  " +
        string.Join($"{Environment.NewLine}  ", candidates) +
        $"{Environment.NewLine}Соберите решение целиком: dotnet build LzmaSharp.sln -c {ToTitleCase(configuration)}.",
        candidates[0]);
```

ЗАМЕНИТЬ НА:

```csharp
    // Видимый пропуск (xUnit v3): проба входит в решение, поэтому её отсутствие означает,
    // что решение собрано не целиком. Пропуск фиксируется в отчёте прогона с причиной,
    // а не превращает тест в ложно-зелёный.
    Assert.Skip(
        $"Проба CWD не собрана; сценарий смены рабочего каталога не проверен. Проверены пути: " +
        string.Join("; ", candidates) +
        $". Соберите решение целиком: dotnet build LzmaSharp.sln -c {ToTitleCase(configuration)}.");
```

Дополнительно в том же файле: если после замены `using System.IO;`/`FileNotFoundException`
больше не используются, их можно оставить (файл использует `File`/`Path`/`Directory` в других
местах) — **не удалять** using'и, чтобы не ломать остальной код.

## 5. Ожидаемые последствия для метрик (знать и проверить)

- На **Windows**: все 4 теста выполняются (как раньше), проба CWD находится ⇒
  `Lzma.Core.Tests` 1699 passed / 0 failed / **0 skipped**; `Lzma.Ui.Tests` 226 / 0 / 0.
- На **Linux/macOS** (в CI): 4 теста станут **skipped с видимой причиной** ⇒
  ожидается `Lzma.Core.Tests` около 1695 passed / 0 failed / **4 skipped**;
  `Lzma.Ui.Tests` 226 / 0 / 0 (проба входит в решение и собирается в CI).
- Это изменение метрик нужно отразить в документации — doc-tail делает тимлид, не исполнитель.

## 6. Критерии приёмки (DoD)

- [ ] Все 5 правок применены дословно; `return;` после `if (!OperatingSystem.IsWindows())`
      в четырёх файлах больше не встречается (подтвердить grep-ом и приложить вывод).
- [ ] В `LocateCwdProbe()` больше нет `throw new FileNotFoundException` (подтвердить grep-ом);
      `Assert.Skip` присутствует.
- [ ] Локально на Windows: `dotnet build LzmaSharp.sln -c Release` → 0 ошибок,
      предупреждений не больше baseline (67 уникальных при Rebuild);
      `Lzma.Core.Tests` → 1699 passed / 0 failed / **0 skipped**;
      `Lzma.Ui.Tests` → 226 passed / 0 failed / 0 skipped.
- [ ] `git diff --name-only` → только 5 файлов из allowlist; `git diff --check` пусто;
      коммит НЕ создан.
- [ ] Assert'ы и логика тестов не изменены (в диффе — только строки пропуска).
- [ ] В отчёте зафиксировано: какие причины пропуска заданы, и что на Linux/macOS появится
      4 видимых skipped (подтверждение — через CI, выполняет тимлид).

## 7. Команды (приложить фактический вывод)

```bash
git status --short
git diff --name-only
git diff
git diff --check
grep -rn -A1 "if (!OperatingSystem.IsWindows())" tests/Lzma.Core.Tests --include=*.cs
grep -n "Assert.Skip" tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractWindowsCaseCollision.Tests.cs tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractWindowsInvalidCharacters.Tests.cs tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractWindowsReservedNames.Tests.cs tests/Lzma.Core.Tests/SevenZip/Real/SevenZipReal7zExtractOverwriteReadOnly.Tests.cs tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
grep -n "FileNotFoundException" tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
```

## 8. Отчёт и финальный ответ

Отчёт `.agent/reports/P2_ASSERT_SKIP_REPORT.md` — инкрементально, «0. СТАТУС» первым.
Разделы: 0 СТАТУС; 1 применённые правки (файл:строка, до/после); 2 grep-доказательства
отсутствия тихих `return` и `FileNotFoundException`; 3 результаты прогонов на Windows
(числа passed/failed/skipped); 4 ожидаемые изменения метрик на Linux/macOS;
5 самопроверка по DoD; 6 неясности.

Финальный ответ текстом — по формату:

```text
1. STATUS: DONE | BLOCKED
2. TASK: P2 — Assert.Skip вместо тихих пропусков
3. CHANGED FILES:
4. VERIFICATION: (фактические числа прогонов; grep-доказательства; git diff --name-only; git diff --check)
5. SELF REVIEW: (что изменилось в метриках и почему это честнее; что не менялось в логике тестов)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид после подтверждения в CI
7. NEXT ACTION: (верификация тимлида → коммит → push → проверка 4 skipped в CI на ubuntu/macos)
```

Язык отчёта и причин пропуска — русский; код, пути, идентификаторы — в оригинале.
Если якорь не находится дословно — вернуть `BLOCKED` с фактическим содержимым строк,
не подбирать похожий текст.
