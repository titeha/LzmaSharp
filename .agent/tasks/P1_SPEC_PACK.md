# SPEC-PACK P1 — миграция тестовых проектов xUnit v2.9.3 → xunit.v3 (3.2.2)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Цель владельца (решение «б → а»): после того как interop-тесты стали требовать 7-Zip (G2, закрыт),
> получить динамический skip (`Assert.Skip`) и убрать fail-fast/тихие `return` следующим шагом (P2).
> Этот шаг — ТОЛЬКО миграция пакетов и конфигурации. Тесты не менять.

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      bc88804 «Док: отразить выполнение interop-проверок в CI на трёх ОС»
Worktree:  CLEAN
CI:        run 38805951680 (bc88804) — success на ubuntu/windows/macos
Прогоны:   Lzma.Core.Tests 1699/0/0, Lzma.Ui.Tests 226/0/0 (итого 1925), build 0 ошибок,
           Rebuild — 67 уникальных предупреждений (baseline)
```

## 2. Почему v3, а не v4 (решение тимлида, факты)

- Фактические версии пакета `xunit.v3` (NuGet flat-container API): стабильные
  `1.0.0 … 3.2.2` и `4.0.0 … 4.0.2`.
- xUnit v4 требует Microsoft Testing Platform; `dotnet test` больше не запускает v4-проекты
  через VSTest ⇒ пришлось бы менять команду прогона в CI и способ получения TRX.
- v3 сохраняет оба пути: VSTest (через `xunit.runner.visualstudio` ≥ 3.0.0 — у нас 3.1.4)
  и прямой запуск исполняемого файла. `Assert.Skip` (динамический skip) в v3 **есть** —
  это и есть цель миграции.
- Вывод: мигрируем на `xunit.v3` **3.2.2**. Переход на v4 — отдельное решение владельца
  (не выполнять в этом шаге).

## 3. Инвентаризация рисков (выполнена тимлидом, факты)

```text
TargetFramework net10.0                     — v3 требует .NET 8+  ⇒ подходит
SDK-style проекты                           — v3 поддерживает только SDK-style ⇒ подходит
async void тестов                           — 0  (v3 их fast-fail'ит)
IAsyncLifetime                              — 0 файлов (в v3 наследует IAsyncDisposable)
PropertyDataAttribute / AssemblyTraitAttribute — 0 (3 совпадения grep оказались комментариями
                                                 про байты «PropertyData[1]» в 7z-фикстурах)
xunit.abstractions / xunit.console          — не используются
xunit.runner.visualstudio                   — 3.1.4 (≥ 3.0.0, требование v3 выполнено)
Microsoft.NET.Test.Sdk                      — 17.14.1 (остаётся для VSTest)
OutputType в тестовых проектах              — отсутствует (Library по умолчанию) ⇒ нужно Exe
Третьего тестового проекта нет: tests/Lzma.Ui.CwdProbe — это консольная проба, не тесты
```

## 4. Allowlist (строго)

```text
tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj
tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj
.github/workflows/ci.yml        — ТОЛЬКО если после миграции `dotnet test` перестанет работать
                                  и потребуется изменить команду прогона/получения TRX
.agent/reports/P1_XUNIT_V3_REPORT.md — отчёт (инкрементально)
```

Запрещено: менять тесты (`.cs` в tests/**), production-код (`src/**`), `LzmaSharp.sln`,
`tests/Lzma.Ui.CwdProbe/**`, `docs/**`, план-файлы; создавать коммиты; выполнять push;
переходить на xunit.v4; устанавливать глобальные инструменты.

## 5. Что сделать

1. В обоих тестовых csproj заменить пакет:
   `<PackageReference Include="xunit" Version="2.9.3" />` →
   `<PackageReference Include="xunit.v3" Version="3.2.2" />`.
2. В обоих тестовых csproj добавить `<OutputType>Exe</OutputType>` (v3-проект — исполняемый).
   Существующие свойства (`TargetFramework`, `IsPackable`, и т.д.) не менять. В `Directory.Build.props`
   уже заданы `TargetFramework net10.0`, `Nullable`, `ImplicitUsings`, `UseArtifactsOutput`,
   `ArtifactsPath` — не дублировать их в csproj.
3. `xunit.runner.visualstudio` и `Microsoft.NET.Test.Sdk` оставить как есть (3.1.4 / 17.14.1).
4. Выполнить restore + сборку + прогоны (§7). Если появятся ошибки компиляции из-за изменений API
   (по инвентаризации их быть не должно) — зафиксировать КАЖДУЮ с фактическим текстом ошибки
   и вернуть `BLOCKED`, не правя тесты самостоятельно.
5. Проверить ОБА способа запуска:
   a. `dotnet test <проект> -c Release --no-build` (VSTest-путь, как сейчас в CI);
   b. прямой запуск собранного исполняемого файла из `artifacts/bin/<Project>/release/`
      (например, `<Project>.exe` на Windows) с флагом списка/прогона — убедиться, что проект
      действительно стал самозапускаемым.
6. Если (a) перестал работать (например, xunit.v3 требует MTP-режим), НЕ менять CI молча:
   зафиксировать фактический вывод ошибки, предложить минимальное изменение команды в
   `.github/workflows/ci.yml` (с сохранением TRX-артефакта) и пометить в отчёте как решение
   для подтверждения тимлидом. Правку CI выполнять только при неизбежности.
7. Подсчитать предупреждения: новых относительно baseline (67 уникальных при Rebuild) быть не должно.
   Если v3 добавляет анализаторные предупреждения — перечислить их в отчёте, НЕ подавлять
   (`NoWarn`) без решения тимлида.

## 6. Критерии приёмки (DoD)

- [ ] Оба csproj ссылаются на `xunit.v3` 3.2.2 и содержат `<OutputType>Exe</OutputType>`;
      других изменений в csproj нет.
- [ ] `dotnet build LzmaSharp.sln -c Release` → 0 ошибок; новых предупреждений нет
      (Rebuild — 67 уникальных, как baseline; любые новые перечислены в отчёте).
- [ ] `dotnet test tests/Lzma.Core.Tests/… -c Release --no-build` → **1699 passed / 0 failed /
      0 skipped** (числа должны совпасть с текущими; любое расхождение — найти причину и
      зафиксировать, не «подгонять»).
- [ ] `dotnet test tests/Lzma.Ui.Tests/… -c Release --no-build` → **226 passed / 0 failed / 0 skipped**.
- [ ] Прямой запуск исполняемого файла тестов работает (вывод приложить).
- [ ] Тесты, production-код, sln, проба CwdProbe, docs не изменены
      (`git diff --name-only` → только два csproj, плюс ci.yml только при неизбежности).
- [ ] `git diff --check` пусто; коммит НЕ создан.
- [ ] В отчёте: фактические версии пакетов после миграции, оба способа запуска, числа прогонов,
      новые предупреждения (или их отсутствие), что осталось для шага P2.

## 7. Команды (приложить фактический вывод)

```bash
git status --short
git diff --name-only
git diff
dotnet restore LzmaSharp.sln
dotnet build LzmaSharp.sln -c Release
dotnet build LzmaSharp.sln -c Release --no-incremental   # подсчёт уникальных предупреждений
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
# прямой запуск (путь уточнить по факту сборки):
ls artifacts/bin/Lzma.Core.Tests/release/
artifacts/bin/Lzma.Core.Tests/release/Lzma.Core.Tests.exe -help   # или эквивалент
git diff --check
```

## 8. Что будет в следующем шаге P2 (в этом шаге НЕ делать)

После успешной миграции отдельным шагом:
- заменить fail-fast в CWD-пробе (`tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs`,
  `LocateCwdProbe`) на `Assert.Skip("…")` с явной причиной — это закрывает отклонение F3-Q4a;
- заменить 4 тихих `if (!OperatingSystem.IsWindows()) return;` в `Lzma.Core.Tests`
  (`SevenZipArchiveDecoderExtractWindowsCaseCollision.Tests.cs:15`,
  `…ExtractWindowsInvalidCharacters.Tests.cs:30`, `…ExtractWindowsReservedNames.Tests.cs:32`,
  `SevenZipReal7zExtractOverwriteReadOnly.Tests.cs:12`) на `Assert.Skip` с причиной —
  это закрывает остаток TST-001;
- обновить `docs/TESTS_PLAN.md` и `docs/SDL.md` (скипы станут видимыми в отчётах прогона).

## 9. Отчёт и финальный ответ

Отчёт `.agent/reports/P1_XUNIT_V3_REPORT.md` — инкрементально, «0. СТАТУС» первым.
Разделы: 0 СТАТУС; 1 дифф csproj; 2 фактические версии пакетов; 3 сборка и предупреждения;
4 прогоны (числа) и оба способа запуска; 5 проблемы и как решены (или BLOCKED с фактами);
6 самопроверка по DoD; 7 что осталось для P2.

Финальный ответ текстом — по формату:

```text
1. STATUS: DONE | BLOCKED
2. TASK: P1 — миграция xUnit v2.9.3 → xunit.v3 3.2.2
3. CHANGED FILES:
4. VERIFICATION: (фактические числа прогонов; версии пакетов; git diff --name-only; git diff --check)
5. SELF REVIEW: (что совпало с инвентаризацией рисков; новые предупреждения; оба способа запуска)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид после зелёного CI
7. NEXT ACTION: (верификация тимлида → коммит → push → CI на трёх ОС → шаг P2 про Assert.Skip)
```

Язык отчёта — русский; идентификаторы, пакеты, команды и точные сообщения ошибок — в оригинале.
Числа не выдумывать: только из фактического вывода команд.
