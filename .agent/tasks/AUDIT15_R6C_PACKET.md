# SPEC-PACK AUDIT15-R6c — SEC-015: `async void`-обработчики MainWindow и точки входа активации

> Выдан тимлидом локальному исполнителю (модель назначает владелец). Файл **самодостаточен**.
> План — `.agent/plans/audit15-remediation.md`, шаг **R6c**. Завершение A5 MAJOR-1 (SEC-015).
> Исполнитель **НЕ мержит в main и НЕ пушит** (включая push ветки). Отчёт — `.agent/reports/AUDIT15_R6C_REPORT.md`.
>
> **Дизайн-решение УТВЕРЖДЕНО тимлидом до кодинга** (§3) — отклоняться от него без согласования нельзя.

## 1. Рамки

- Ветка: **`fix/audit15-sec015-mainwindow`**, создать от свежего `main` (в нём уже есть R6 и R6b).
- Одна причина: непредвиденное исключение в обработчиках View и точках входа активации не должно
  завершать процесс.
- **Allowlist (2 production):** `src/Lzma.Ui/MainWindow.axaml.cs`,
  `src/Lzma.Ui/ViewModels/MainViewModel.cs`. Тест — **один новый** файл в `tests/Lzma.Ui.Tests/`.
  Отчёт; план.
- Запрещено: другие production-файлы, правки существующих тестов, **публичный API ядра**
  (`Lzma.Core`), конфиги, `git reset/clean/checkout/stash`, push, merge в main.
- Изменение поверхности **приложения** (`Lzma.Ui`) допустимо — это не публикуемый пакет.
- Отмена пользователем не считается ошибкой; ошибки не проглатываются молча.

## 2. Что уже есть и что осталось

В `MainViewModel.cs` есть приватный `WithinCommandBoundaryAsync` (R6) и `UnexpectedFailureStatus`.
Покрыты: команды открытия (R6) и extract/create (R6b).

**Осталось (проверено тимлидом чтением `MainWindow.axaml.cs`):**

```text
async void OnOpenArchiveInfo      → await viewModel.BuildArchiveInfoAsync(), затем ShowDialog
async void OnItemDoubleTapped     → await viewModel.ActivateItemAsync(item)
async void OnTreeNodeDoubleTapped → await viewModel.ActivateTreeNodeAsync(node)
ShowOperationDialog               → `_ = window.ShowDialog(this)`  (fire-and-forget, Task не наблюдается)
OnOpenAbout                       → new AboutWindow().ShowDialog(this) (то же)
```

`ActivateItemAsync` / `ActivateTreeNodeAsync` — **публичные точки входа VM**, вызываются из View и
**не обёрнуты**; внутри ведут к `OpenArchiveFromBrowserAsync` (возможен диалог пароля).
Исключение из них или из `ShowDialog` выходит из `async void` → `Dispatcher.UIThread.UnhandledException`
с `IsTerminating = true` → процесс завершается.

## 3. УТВЕРЖДЁННЫЙ дизайн

Две части, обе обязательны:

**(A) VM — обернуть точки входа активации той же границей.**
`ActivateItemAsync` и `ActivateTreeNodeAsync` разделить на тонкую обёртку + core по образцу R6/R6b:
`public Task ActivateItemAsync(ArchiveItem item) => WithinCommandBoundaryAsync(() => ActivateItemCoreAsync(item));`
(и аналогично для дерева). `BuildArchiveInfoAsync` — обернуть, если он является точкой входа команды
(проверить; если это вспомогательный метод, вызываемый только из уже обёрнутого пути, не оборачивать
и зафиксировать в отчёте).

**(B) View — единый отчёт об ошибке через VM, без дублирования логики.**
Добавить в `MainViewModel` **internal**-метод отчёта, переиспользующий существующий
`UnexpectedFailureStatus`, например:
`internal void ReportUiFailure(Exception ex) => StatusMessage = UnexpectedFailureStatus(ex);`
(имя/сигнатура на усмотрение исполнителя, но **один** механизм, без второй копии форматирования).

В `MainWindow.axaml.cs`:
- три `async void`-обработчика обернуть `try/catch (Exception ex) { viewModel.ReportUiFailure(ex); }`
  (получив `viewModel` из `DataContext`; если `DataContext` не VM — молча выйти, как сейчас);
- `OperationCanceledException` не считать непредвиденной ошибкой (согласовать с поведением
  `WithinCommandBoundaryAsync`);
- fire-and-forget `ShowDialog` сделать наблюдаемыми: либо `await` в `async void` под тем же
  `try/catch`, либо явное продолжение, которое передаёт исключение в `ReportUiFailure`.
  Не оставлять необслуженных `Task`.

Требования:
- логика обработчиков не меняется; флаги (`IsOperationWindowActive`) снимаются корректно, в т.ч. при ошибке;
- `IsOperating`/`IsBusy` не «повисают»;
- отмена (закрытие окна, null) не помечается как ошибка.

## 4. Обязательные тесты (RED → GREEN)

Новый файл в `tests/Lzma.Ui.Tests/`. Тесты уровня VM (View-обработчики напрямую не тестируются без
Avalonia-хоста — это допустимо, но **обязательно** зафиксировать в отчёте как непроверенное):

1. **Исключение из `ActivateItemAsync`** (например, бросает сервис/браузер) → не пробрасывается,
   статус содержит тип ошибки и «непредвиденная ошибка», флаги сняты.
2. **Исключение из `ActivateTreeNodeAsync`** → то же.
3. **Отмена/пустой вход** (null item / не-архив) → не ошибка.
4. **Регрессия**: нормальная активация папки/файла работает как прежде.
5. Если `ReportUiFailure` вызывается напрямую — тест, что он ставит тот же формат сообщения,
   что и граница команд (единообразие).

Тесты на исключения должны падать до правки. Приложить вывод до/после.
**Правку закоммитить в ветку до сдачи** — тимлид делает RED откатом production-файла.

## 5. Проверка (приложить фактический вывод)

```text
git switch -c fix/audit15-sec015-mainwindow
dotnet build LzmaSharp.sln -c Release --no-incremental
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release
git status --short
git diff --stat
git diff --check
```

Приёмка: build 0 ошибок; **новых предупреждений нет** (базовый уровень решения — **67**);
UI-тесты и ядро зелёные (числа приложить); RED→GREEN; diff только в allowlist;
публичный API `Lzma.Core` не изменён.

## 6. Формат отчёта

1. Ветка, HEAD, `git status` до/после.
2. Что покрыто: перечислить обработчики и точки входа; что осталось и почему.
3. Фактический дифф; как переиспользован единый механизм отчёта.
4. Тесты: вывод RED и GREEN, числа наборов.
5. Вывод команд §5.
6. Самопроверка: отмена не ошибка, флаги не повисают, `ShowDialog` обслуживаются, API ядра не тронут.
7. **Что НЕ проверялось** (обязательно: поведение View-обработчиков в реальном Avalonia-хосте).

## 7. Стоп / эскалация

- Нужен третий production-файл → `BLOCKED` с обоснованием.
- Требуется изменение публичного API `Lzma.Core` → `BLOCKED`.
- Дизайн §3 не реализуем как описано → вернуть вопрос тимлиду, не менять дизайн самовольно.
- Красные тесты не по своей правке → `BLOCKED`.
- Новые предупреждения сборки → устранить в своих файлах до сдачи.
