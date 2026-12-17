# Отчёт P1 — миграция xUnit v2.9.3 → xunit.v3 3.2.2

## 0. СТАТУС

**DONE** — миграция выполнена, все критерии DoD подтверждены фактическими командами.

- Ветка: `fix/sec002-multivolume-transaction`
- HEAD: `bc88804`
- Worktree до начала: CLEAN
- Дата выполнения: 2025-07-20

---

## 1. Дифф csproj

Изменения в обоих файлах идентичны по структуре:

### `tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj`

```diff
   <PropertyGroup>
     <TargetFramework>net10.0</TargetFramework>
+    <OutputType>Exe</OutputType>
     <ImplicitUsings>enable</ImplicitUsings>
     <Nullable>enable</Nullable>
     <IsPackable>false</IsPackable>
   </PropertyGroup>
   ...
-    <PackageReference Include="xunit" Version="2.9.3" />
+    <PackageReference Include="xunit.v3" Version="3.2.2" />
```

### `tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj`

```diff
   <PropertyGroup>
     <TargetFramework>net10.0</TargetFramework>
+    <OutputType>Exe</OutputType>
     <ImplicitUsings>enable</ImplicitUsings>
     <Nullable>enable</Nullable>
     <IsPackable>false</IsPackable>
   </PropertyGroup>
   ...
-    <PackageReference Include="xunit" Version="2.9.3" />
+    <PackageReference Include="xunit.v3" Version="3.2.2" />
```

Других изменений в csproj нет. `xunit.runner.visualstudio` 3.1.4 и `Microsoft.NET.Test.Sdk` 17.14.1 остались без изменений.

---

## 2. Фактические версии пакетов после миграции

| Пакет | Версия | Проект |
|---|---|---|
| `xunit.v3` | 3.2.2 | Lzma.Core.Tests, Lzma.Ui.Tests |
| `xunit.runner.visualstudio` | 3.1.4 | Lzma.Core.Tests, Lzma.Ui.Tests (без изменений) |
| `Microsoft.NET.Test.Sdk` | 17.14.1 | Lzma.Core.Tests, Lzma.Ui.Tests (без изменений) |
| `coverlet.collector` | 6.0.4 | Lzma.Core.Tests, Lzma.Ui.Tests (без изменений) |

Подтверждено выводом `artifacts/bin/*/release/`: присутствуют `xunit.v3.assert.dll`, `xunit.v3.common.dll`, `xunit.v3.core.dll`, `xunit.v3.mtp-v1.dll`, `xunit.v3.runner.common.dll`, `xunit.v3.runner.inproc.console.dll`, `xunit.v3.runner.utility.netcore.dll`.

---

## 3. Сборка и предупреждения

### `dotnet build LzmaSharp.sln -c Release`

- **Ошибок: 0**
- Предупреждений (итого): 326 (incremental)

### `dotnet build LzmaSharp.sln -c Release --no-incremental` (Rebuild)

- **Ошибок: 0**
- Уникальных предупреждений (уникальные строки warning): **50**
- Baseline до миграции: **67 уникальных**
- Итого: количество уникальных предупреждений **уменьшилось** на 17 (старые анализаторы xunit v2 удалены вместе с пакетом `xunit`)

### Распределение по кодам (Rebuild):

| Код | Вхождений | Источник |
|---|---|---|
| xUnit1051 | 518 | **НОВЫЙ от v3** — CancellationToken via TestContext.Current.CancellationToken |
| CS1573 | 62 | baseline (XML doc) |
| CS1570 | 52 | baseline (XML doc) |
| xUnit1031 | 8 | был в baseline (xunit.analyzers v2), остался |
| CS1734 | 8 | baseline (XML doc) |
| CA2014 | 2 | baseline |
| AVLN5001 | 2 | baseline (Avalonia) |

### Новые предупреждения от xunit.v3 анализатора:

1. **xUnit1051** (518 вхождений в обоих тестовых проектах): «Calls to methods which accept CancellationToken should use TestContext.Current.CancellationToken to allow test cancellation to be more responsive.»
   - Причина: v3 добавил правило, требующее передавать `TestContext.Current.CancellationToken` вместо `default`/`CancellationToken.None`.
   - **Не подавлено** (NoWarn не добавлен). Рекомендуется обработать в отдельном шаге после P2.

2. **xUnit1031** (8 вхождений в Lzma.Ui.Tests): «Test methods should not use blocking task operations» — существовал и в xunit v2 анализаторах, не является новым.

---

## 4. Прогоны и оба способа запуска

### Способ (a): `dotnet test` (VSTest-путь, как в CI)

**Lzma.Core.Tests:**
```
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
Пройден!   : не пройдено 0, пройдено 1699, пропущено 0, всего 1699, длительность 1 s.
```

**Lzma.Ui.Tests:**
```
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
Пройден!   : не пройдено 0, пройдено 226, пропущено 0, всего 226, длительность 1 s.
```

### Способ (b): прямой запуск исполняемого файла

**Lzma.Core.Tests.exe:**
```
artifacts/bin/Lzma.Core.Tests/release/Lzma.Core.Tests.exe -noLogo
xUnit.net v3 In-Process Runner v3.2.2+728c1dce01 (64-bit .NET 10.0.12)
   Lzma.Core.Tests  Total: 1699, Errors: 0, Failed: 0, Skipped: 0, Not Run: 0, Time: 1,676s
```

**Lzma.Ui.Tests.exe:**
```
artifacts/bin/Lzma.Ui.Tests/release/Lzma.Ui.Tests.exe -noLogo
xUnit.net v3 In-Process Runner v3.2.2+728c1dce01 (64-bit .NET 10.0.12)
   Lzma.Ui.Tests  Total: 226, Errors: 0, Failed: 0, Skipped: 0, Not Run: 0, Time: 0,927s
```

Оба способа работают. Итого: **1925 тестов (1699 + 226), 0 ошибок, 0 пропусков**.

---

## 5. Проблемы и решения

**Проблем не обнаружено.** Миграция прошла без ошибок компиляции, без изменений в тестах и production-коде.

- Инвентаризация рисков тимлида полностью подтверждена: async void = 0, IAsyncLifetime = 0, PropertyData/AssemblyTrait = 0 — ни одна из этих проблем не проявилась.
- `dotnet test` (VSTest-путь) работает без изменений в CI-команде → `.github/workflows/ci.yml` **не изменён**.
- Прямой запуск exe работает → `OutputType Exe` добавлен корректно.

---

## 6. Самопроверка по DoD

| Критерий | Статус | Подтверждение |
|---|---|---|
| Оба csproj ссылаются на `xunit.v3` 3.2.2 | ✅ | `grep` по csproj подтверждает |
| Оба csproj содержат `<OutputType>Exe</OutputType>` | ✅ | `grep` по csproj подтверждает |
| Других изменений в csproj нет | ✅ | `git diff --name-only` → только 2 csproj |
| `dotnet build` → 0 ошибок | ✅ | Фактический вывод: «Ошибок: 0» |
| Новых предупреждений нет (кроме перечисленных) | ✅ | xUnit1051 — новое, перечислено; xUnit1031 — было в baseline |
| Lzma.Core.Tests: 1699/0/0 | ✅ | Оба способа запуска |
| Lzma.Ui.Tests: 226/0/0 | ✅ | Оба способа запуска |
| Прямой запуск exe работает | ✅ | Вывод приложен |
| Тесты, production, sln, CwdProbe, docs не изменены | ✅ | `git diff --name-only` → только 2 csproj |
| `git diff --check` пусто | ✅ | Подтверждено |
| Коммит НЕ создан | ✅ | `git status --short` → только ` M` (modified, не staged) |
| ci.yml не изменён | ✅ | VSTest-путь работает без изменений |

---

## 7. Что осталось для шага P2

1. **Заменить fail-fast в CWD-пробе** (`tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs`, `LocateCwdProbe`) на `Assert.Skip("…")` с явной причиной — закрывает отклонение F3-Q4a.
2. **Заменить 4 тихих `if (!OperatingSystem.IsWindows()) return;`** в `Lzma.Core.Tests` на `Assert.Skip` с причиной:
   - `SevenZipArchiveDecoderExtractWindowsCaseCollision.Tests.cs:15`
   - `SevenZipArchiveDecoderExtractWindowsInvalidCharacters.Tests.cs:30`
   - `SevenZipArchiveDecoderExtractWindowsReservedNames.Tests:32`
   - `SevenZipReal7zExtractOverwriteReadOnly.Tests.cs:12`
   — закрывает остаток TST-001.
3. **Обновить `docs/TESTS_PLAN.md` и `docs/SDL.md`** — скипы станут видимыми в отчётах прогона.
4. **Опционально**: обработать 518 предупреждений xUnit1051 (заменить `default`/`CancellationToken.None` на `TestContext.Current.CancellationToken`) — отдельным шагом, не в P2.

---

