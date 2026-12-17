# A2. F3 / AUD-005 — красный тест (RED)

## Предусловие
A1 выполнен (отчёт `tasks/F3_DESIGN_REPORT.md`). **Владелец утвердил Вариант B** (решение
F3-Q1, 2026-10-13): observable `Manifest` сохраняет оригинальные строки, внутренний frozen
operational path вычисляется один раз в `SetVolumes`. Варианты A и C1/C2/C3 отклонены;
C3 (freeze destination-стороны) — отдельный follow-up, в этом шаге не выполняется (F3-Q3).

## Тип задачи
Написать **только один красный тест**. Production-код не менять.

## Allowlist (обновлён решениями F3-Q4 = H2 и F3-Q4a, 2026-10-13)

- `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` — добавить один тест.
- `tests/Lzma.Ui.CwdProbe/` — новый **test-only** консольный проект-проба (`Program.cs` +
  `.csproj`) с `ProjectReference` на `src/Lzma.Ui/Lzma.Ui.csproj`; создаётся этим шагом.
- `src/Lzma.Ui/Lzma.Ui.csproj` — **ровно одна строка**
  `<InternalsVisibleTo Include="Lzma.Ui.CwdProbe" />` (прецедент: строка 27 того же файла —
  `<InternalsVisibleTo Include="Lzma.Ui.Tests" />`). Никаких иных правок csproj
  (`OutputType`, `TargetFramework`, пакеты, warning-уровни) не допускается.
- `LzmaSharp.sln` — подключение проекта пробы (F3-Q4a: включать в решение и CI).
- `.github/workflows/` — только если без этого CI не собирает пробу; правка минимальная и
  отдельным коммитом. При неуверенности — `BLOCKED`, не импровизировать.

Запрещено менять любые файлы вне списка; в частности `src/Lzma.Ui/Services/*.cs`
(production-фикс — это шаг A3).

Обоснование H2 (проверено на HEAD `042ffeb`): staged-типы internal —
`StagedVolumeSet.cs:22`, `StagedDestination.cs:14`, `StagedVolumeFileOperations.cs:8`,
поэтому процессу-пробе нужен доступ к internal-сборке; `ProjectReference` на `src/Lzma.Ui`
уже используется в `tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj:18`.

Требования к пробе (F3-Q4a):

- тест-раннер **не** меняет `Environment.CurrentDirectory`; CWD меняется только внутри
  процесса пробы (`ProcessStartInfo.WorkingDirectory` и/или смена в самой пробе);
- xUnit-тест проверяет код возврата и вывод пробы, то есть наблюдаемый инвариант
  (байты sentinel, состав файлов), а не «исключение не брошено»;
- если проба не собрана или недоступна — capability-probe **skip с явной причиной**
  в сообщении (тихий `return` запрещён, TST-001);
- сборка пробы не требует ручных шагов: `dotnet build` решения собирает её.

## Что сделать

Написать тест, который однозначно показывает validate/use inconsistency относительных путей
и при этом **не ломает параллельный xUnit-раннер** (глобальный CWD процесса).

Требуемый сценарий (логика):

1. В отдельном дочернем процессе (или иным способом с изолированным CWD) создать два
   каталога `dirA` и `dirB` в одной временной директории.
2. В `dirA` создать staged-файл с известными байтами; в `dirB` — sentinel-файл с **тем же**
   относительным именем (например, `staged.001`), но другими байтами.
3. Установить CWD = `dirA`; создать `StagedVolumeSet` с **абсолютным** `destinationBasePath`
   в `dirA` и вызвать `SetVolumes` с **относительными** staged-путями.
4. Сменить CWD на `dirB` (в том же изолированном процессе).
5. Вызвать `Commit` (или `Dispose`, в зависимости от утверждённого контракта).
6. Проверить инвариант: операция затронула **ту же path identity, которая была
   валидирована** (файлы в `dirA`), а sentinel в `dirB` остался неизменным.

### Фактическая реализация (2026-10-13, уточнение тимлида)

`destinationBasePath` обязан быть **абсолютным** (в `dirA`), а относительными остаются только
staged-пути. Причина: решением **F3-Q3** destination-сторона (`_destinationBasePath`,
final/backup/conflict/probe-пути) в фиксе **не** замораживается, поэтому при относительном
`destinationBasePath` тест требовал бы свойств, которых вариант B не даёт, и остался бы
красным после корректного фикса.

Фактический RED (HEAD `042ffeb`, проба `tests/Lzma.Ui.CwdProbe`):

```text
exit=0; commit=ok; cwd-before-validation=…\validated; cwd-before-commit=…\switched
Assert.Equal() Failure: Strings differ — Expected: "A1", Actual: "B1"
```

То есть том опубликован по абсолютному назначению, но **из sentinel-файла непроверенного
каталога** — ровно validate/use inconsistency staged-путей manifest.

## Требования к тесту

- Тест должен **падать по нужной причине** (дефект), а не из-за setup/compile/неверной
  инъекции.
- Изменение `Environment.CurrentDirectory` выполняется только в изолированном процессе,
  а не в процессе тест-раннера.
- Тест проверяет наблюдаемый инвариант: байты sentinel и состав файлов, а не только
  отсутствие исключения.
- Имя теста: `SetVolumes_RelativePaths_UseFrozenValidatedPathIdentity` (или эквивалент,
  согласованный с A1).
- Дополнительный in-process seam-тест (§5.3 дизайн-отчёта) в этом шаге **не** пишется —
  отложен решением F3-Q5 до шага TST-003 (журналирование в `StagedFileOperationsFake`).
- **Замечание ревью A1-R (§5, NIT):** проба вызывает `SetVolumes` с относительными
  staged-путями напрямую, поэтому `_stagedBasePath`, производный от `destinationBasePath`,
  может не совпадать с фактическим расположением staged-файлов. Для юнит-теста класса это
  допустимо, но в тесте обязан быть явный комментарий, что сценарий не повторяет
  production-поток через `VolumeSpanningWriteStream` (`LzmaArchiveService.cs:226`).

## Критерии приёмки (RED)

- Тест компилируется; при запуске на текущем HEAD падает (meaningful RED) по причине
  validate/use inconsistency.
- Тест не оставляет временных каталогов/файлов после завершения (cleanup в `finally`).
- Никаких изменений production-файлов.

## Проверки (команды)

```bash
git diff --check
git diff --name-only
dotnet build tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~StagedVolumeSetTests.SetVolumes_RelativePaths_UseFrozenValidatedPathIdentity"
```

Ожидаемый результат: тест **FAIL** (красный), остальные `StagedVolumeSetTests` зелёные
(при необходимости прогон всего класса).

## Формат отчёта

Стандартный (`00_ENVIRONMENT.md` §7). Зафиксировать: причина падения (assert message),
что тест красный именно по нужной причине.
