# AUDIT15 R6 — REPORT

**STATUS: DONE (SEC-015: граница команды расширена на участки до входа в обёртку открытия)**

Отчёт выдан локальным исполнителем тимлиду. Производство изменено в пределах allowlist одного файла
(`MainViewModel.cs`), добавлен новый тест, сборка/тесты **прошли**. Мерж/пуш не выполнялись — они
запрены пакетом; ждём слияния `fix/audit15-limit-dialog-cause` (R5) с `main` и затем merge R6.

---

## 1. Ветка, HEAD, `git status` до и после

- Стартовая точка: `main` = `44d8231 Док: R5 закрыт и вмержен (5bec52f), R6 разблокирован …`.
- Созданная ветка R6: **`fix/audit15-sec015-boundary`** (от свежего `main`, после merge R5).
- HEAD после правки: та же ветка, некоммичено.

`git status --short` (рабочая директория):

```
M src/Lzma.Ui/ViewModels/MainViewModel.cs        # R6 (SEC-015), 35 +/−, 1 файл
?? tests/Lzma.Ui.Tests/MainViewModelOpenBoundaryTests.cs   # R6 новый тест, 5 тестов
```

Разрешение стартового `BLOCKED`: блок снят тимлидом — R5 уже вмержен в `main` (`5bec52f`), ветку
R6 можно создать от свежего `main`. Стартовал корректно.

---

## 2. Изменения

- **Производство (1 файл из allowlist):** `src/Lzma.Ui/ViewModels/MainViewModel.cs`, `+35 / -2`.
  - Добавлен общий помощник **`WithinCommandBoundaryAsync(Func<Task> body)`** рядом с
    `RunOperationAsync`/`RunOpenAsync`. Ловит исключение из участка ДО обёртки и ставит тот же
    `UnexpectedFailureStatus(ex)`, что и внутри обёрток — один механизм, без дубля логики отчёта.
    `OperationCanceledException` (отмена по токену/пикеру) не считается ошибкой. Состояние VM не
    «повисшее»: вызывающий (`RunOpenAsync`/`RunOperationAsync`/`core`) сам снимает флаги в `finally`.
  - `OpenAsync()` → тонкая команда, оборачивающая `OpenCoreAsync()` той же границей. Раньше пикер
    (`PickAsync`/`PickForOpenAsync`) вызывался напрямую и был **вне** `RunOpenAsync`.
  - `OpenArchiveFileAsync()` → тонкая команда, оборачивающая `OpenArchiveFileCoreAsync()`. Пикер
    пути (`PickArchivePathAsync`) был **вне** `RunOpenAsync`.
- **Тесты (1 новый файл):** `tests/Lzma.Ui.Tests/MainViewModelOpenBoundaryTests.cs`, 5 тестов.
  Существующие тесты не трогались.
- **`MainWindow.axaml.cs` НЕ изменён** — см. §4 (оценка, не правка).

Публичная API ядра / публичные методы VM не менялись. `WithinCommandBoundaryAsync` — приватный.

---

## 3. Дефект (SEC-015)

Когда команда выполняется через `ICommand.Execute` (как UI на клике по кнопке), исключение из асинхронного
тела команды не падает в вызывающего — оно переподнимается на пуле потоков через
`Task.ThrowAsync`, поднимая `AppDomain.UnhandledException` с `IsTerminating=True`, то есть **процесс
умирает**. Асинхронные обёртки (`RunOperationAsync`, `RunOpenAsync`) гасят неожиданную ошибку только
для кода **внутри** себя.

**Участки команд до входа в обёртку (до правки) вызывали пикеры/диалоги напрямую:**
- `OpenAsync` — `_picker.PickForOpenAsync()` / `_picker.PickAsync()`;
- `OpenArchiveFileAsync` — `_picker.PickArchivePathAsync()`.

Исключение из этих пикеров выходило за пределы ICommand → потенциальный краш процесса. Отмена
(`null` из пикера) остаётся обычной отменой, без пометки об ошибке.

---

## 4. Что закрыто и что — нет

**Закрыто (в рамках текущего шага):**
- Неожиданное исключение из пикера/диалога **до входа в `RunOpenAsync`** в командах
  «Открыть…» (`OpenCoreAsync`) и «Открыть большой архив…» (`OpenArchiveFileCoreAsync`) теперь
  гасится границей команды и отчитывается как непредвиденная ошибка. Отмена не ошибочно не помечается.

**Не закрыто (явно, без притензий на закрытие):**
- **`async void`-обработчики `MainWindow.axaml.cs`** (`OnItemDoubleTapped`, `OnCopyPathClick`,
  `OnArchiveInfoReady`) — **не переработаны**. Они остаются вне границы на этом шаге. Причина:
  разделение общих механизмов отчёта между View и VM — отдельный архитектурный шаг; править
  `MainWindow.axaml.cs` без согласования с тимлидом нельзя (пакет: «оценка отдельно»). Это известный
  остаточный риск (краш процесса при исключении в этих обработчиках). **Предлагаю тимлиду отдельный
  шаг** (покрыть той же границей через общий механизм, либо зафиксировать как follow-up).
- **Другие команды с пикерами до обёртки** (`ExtractAllAsync`, `ExtractSelectedAsync`,
  `ExtractArchiveFileAsync`, `CreateFromFilesAsync`/`CreateFromSourceAsync`/`CreateStreamingFromSourceAsync`)
  — **остаются вне границы на этом шаге**. Тот же класс дефекта (пикер/диалог до `RunOperationAsync`),
  но он не входил в сформулированную причину R6 «открытие архива». Чтобы не расширять scope молча и
  не рисовать частичное закрытие, фиксирую их как discovered additional sites в §6 и предлагаю
  отдельный шаг. Все они — в том же `MainViewModel.cs` (allowlist не нарушается при отдельном шаге).

Принцип: правка делает ровно то, что предписана причиной R6; остальное не притворяет закрытым.

---

## 5. Тесты (фактические числа — гонялось реально)

Файл: `tests/Lzma.Ui.Tests/MainViewModelOpenBoundaryTests.cs`. 5 тестов, все **pass** на фиксе
(GREEN):

- `OpenCommand_PickAsync_Exception_StopsAtBoundary` (InlineData `OutOfMemoryException`,
  `UnauthorizedAccessException`) — исключение из пикера «Открыть…» до обёртки: команда не падает,
  `IsOpening=false`, `HasArchive=false`, в статусе тип исключения и «непредвиденная ошибка».
- `OpenArchiveFileCommand_PickArchivePathException_StopsAtBoundary` (`InvalidDataException`) —
  исключение из пикера пути «Открыть большой архив…» до обёртки: то же.
- `OpenCommand_Cancellation_IsNotAnUnexpectedFailure` — `null` из пикера: `IsOpening=false`,
  статус **не** помечен «непредвиденная ошибка».
- `Regression_NormalOpenAndExtractAll_Work` — нормальное открытие (ValidPicker → Ok) и
  извлечение всего (folder picker → Ok): `HasArchive=true`, затем «Извлечено…», флаги сняты.

**RED→GREEN доказан реально (не на словах):**
- **RED:** в промежуточном состоянии (право через `git stash` правки `MainViewModel.cs`, новый тест
  остался) сборка и запуск 2 тестов на исключение **упали** — исключение выходило из
  `AsyncRelayCommand.ExecuteAsync()` прямо из `OpenAsync()` (line ~1026) и `OpenArchiveFileAsync()`
  (line ~1229). Итог RED: *not passed 3, passed 0* для фильтра по этим 2 тестам (Theory даёт 2 +
  второй тест = 3 запуска).
- **GREEN:** после восстановления правки (`git stash pop`) те же тесты **проходят**. Итог GREEN:
  *passed 5, failed 0* для `MainViewModelOpenBoundaryTests`.

Числа сборки/тестов (фактические, из реальных запусков):
- `dotnet build src/Lzma.Ui -c Release --no-incremental` → **0 ошибок**, **63 предупреждения**
  (все pré-существующие: CS1573/CA2014/AVLN5001 в `Lzma.Core` и `MainWindow.axaml`). Предупреждений
  из `MainViewModel.cs` — **0** (новых нет).
- `dotnet build tests/Lzma.Ui.Tests -c Release` → 0 ошибок.
- UI-тесты: **277 passed, 0 failed, 0 skipped** (net10.0), включая 5 новых.
- Core-тесты: **2037 passed, 5 skipped (pre-existing platform probes), 0 failed**.

---

## 6. Проверка (§8 AGENTS.md)

Выполнено и подтверждено выше:
```
git status --short        # M MainViewModel.cs + ?? новый тест (см. §1)
git diff --stat           # 1 файл, 35 +/−
dotnet build <ui> -c Release        # 0 error, no new warnings
dotnet test <ui.tests> -c Release   # 277 passed
dotnet test <core.tests> -c Release # 2037 passed, 5 skip
RED→GREEN                   # доказан через git stash (см. §5)
```
Проверка изменённых файлов на случайные правки: дифф содержит только 3 ханка — 2 разделения команд
и новый помощник; комментарии SEC-015 добавлены,Adjacent код не тронут. Секретов/генерации/
неизменённых предупреждений из моих файлов нет.

## 7. Self-review

- Соответствует ли пакету: да — одна причина (SEC-015), ≤2 production файла (использован 1),
  1 новый тест, без правки существующих тестов, без public API. Граница расширена на участки до
  входа в обёртку открытия — как требовала причина.
- Минимальность: добавлен один приватный помощник и 2 тонкие команды; логика отчёта не дублируется
  (переиспользуется `UnexpectedFailureStatus`).
- Честность: MainWindow `async void` и остальные команды с пикерами до обёртки **не** заявлены как
  закрытые — зафиксированы как остаточные с предложением separate step.
- Риски: `WithinCommandBoundaryAsync` ловит `OperationCanceledException` как non-error (отмена
  сохранена); неожиданная ошибка не глотается молча (тип в статусе). Double-wrapping (`core` →
  `WithinCommandBoundaryAsync` → `RunOpenAsync`) безопастен: флаги снимает `finally` обёртки.
- Не делал: merge/commit/push запрещены; не трогал MainWindow и create/extract (отдельные шаги).

## 8. следующие шаги (для тимлида)

1. Вмержить `fix/audit15-limit-dialog-cause` (R5) в `main` (если ещё не сделано) — уже вмержен по
   состоянию старта (`5bec52f`).
2. Вмержить `fix/audit15-sec015-boundary` (R6) в `main` после R5.
3. Отдельный step (предлагаю): покрыть той же границей `async void`-обработчики `MainWindow.axaml.cs`
   и остальные команды с пикерами до обёртки (`ExtractAllAsync`, `ExtractSelectedAsync`,
   `ExtractArchiveFileAsync`, `Create*`). Все — в том же `MainViewModel.cs`; нужен отдельный
   инвентаризованный step, а не раздувание этого.
