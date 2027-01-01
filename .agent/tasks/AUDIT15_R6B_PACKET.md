# SPEC-PACK AUDIT15-R6b — граница SEC-015: остальные команды с пикерами до обёртки

> Выдан тимлидом локальному исполнителю (модель назначает владелец). Файл **самодостаточен**.
> План — `.agent/plans/audit15-remediation.md`, шаг **R6b**. Продолжение R6 (A5 MAJOR-1).
> Исполнитель **НЕ мержит в main и НЕ пушит**. Отчёт — `.agent/reports/AUDIT15_R6B_REPORT.md`.
>
> **Основание:** R6 закрыл только команды **открытия**. Исполнитель R6 честно зафиксировал
> (отчёт §4, §8), что тот же класс дефекта остаётся в остальных командах с пикерами/диалогами
> **до** входа в `RunOperationAsync`. Этот шаг закрывает их. `MainWindow.axaml.cs` — **вне** этого
> шага (отдельный R6c, требует дизайн-решения о общем механизме отчёта между View и VM).

## 1. Рамки

- Ветка: **`fix/audit15-sec015-remaining-commands`**, создать от свежего `main` (в нём уже есть R6).
- Одна причина: непредвиденное исключение из пикера/диалога до обёртки не должно завершать процесс —
  для **всех** команд, а не только открытия.
- **Allowlist (1 production):** `src/Lzma.Ui/ViewModels/MainViewModel.cs`.
  Тест — **один новый** файл в `tests/Lzma.Ui.Tests/`. Отчёт; план.
- Запрещено: `MainWindow.axaml.cs` и любые другие production-файлы, правки существующих тестов,
  публичный API, конфиги, `git reset/clean/checkout/stash`, push, merge в main.
- **Отмена пользователем не считается ошибкой**; ошибки не проглатываются молча.

## 2. Что уже есть (переиспользовать, не дублировать)

В `MainViewModel.cs` уже есть приватный помощник из R6:

```csharp
private async Task WithinCommandBoundaryAsync(Func<Task> body)
{
  try { await body(); }
  catch (OperationCanceledException) { /* отмена — не ошибка */ }
  catch (Exception ex) { StatusMessage = UnexpectedFailureStatus(ex); }
}
```

Команды открытия уже разделены на тонкую обёртку + core:
`OpenAsync() => WithinCommandBoundaryAsync(OpenCoreAsync)`,
`OpenArchiveFileAsync() => WithinCommandBoundaryAsync(OpenArchiveFileCoreAsync)`.

**Образец применения — тот же самый.** Не изобретать новый механизм.

## 3. Инвентаризация (проверено тимлидом grep'ом; исполнитель обязан перепроверить и дополнить)

Пикеры/диалоги **до** входа в `RunOperationAsync`:

```text
ExtractAllAsync            (~1365)  _folderPicker.PickFolderAsync() (~1384)  → обёртки ~1402/1417
ExtractSelectedAsync       (~1443)  _folderPicker.PickFolderAsync() (~1449)  → обёртки ~1470/1489/1511/1528
ExtractArchiveFileAsync    (~1688)  _picker.PickArchivePathAsync() (~1690)
                                    _folderPicker.PickFolderAsync() (~1695)  → обёртка ~1717
методы с пикерами назначения (~1584, ~1606)                                  → обёртки ~1591/1626
CreateFromFilesAsync       (~1729)  → CreateFromSourceAsync / CreateStreamingFromSourceAsync
CreateFromSourceAsync      (~1790)                                           → обёртка ~1837
CreateStreamingFromSourceAsync (~1868)                                       → обёртка ~1934
```

**Задача исполнителя:** пройти **все** команды, привязанные к `ICommand` (включая create/extract
и любые вспомогательные точки входа), и определить, какие участки выполняются до входа в
`RunOperationAsync`/`RunOpenAsync`. Покрыть их той же границей. Если найдены участки, не вошедшие
в список выше — включить и зафиксировать в отчёте.

Требования:
- разделение «тонкая команда-обёртка + core» по образцу R6; логика команд не меняется;
- двойное оборачивание допустимо (внутренняя обёртка гасит своё, внешняя — участки до неё);
  флаги занятости снимаются в `finally` существующих обёрток — не ломать;
- отмена (null из пикера / `OperationCanceledException`) не помечается как непредвиденная ошибка;
- состояние VM после отказа корректно (не «повисшее»).

## 4. Обязательные тесты (RED → GREEN)

Новый файл в `tests/Lzma.Ui.Tests/` (fake-пикеры по образцу `MainViewModelOpenBoundaryTests.cs`):

1. **Исключение из пикера назначения** в `ExtractAllAsync` → команда не пробрасывает исключение,
   в статусе тип ошибки и «непредвиденная ошибка», флаги сняты.
2. **Исключение из пикера** в `ExtractSelectedAsync` → то же.
3. **Исключение из пикера архива/назначения** в `ExtractArchiveFileAsync` → то же.
4. **Исключение из пикера/диалога в create-команде** → то же.
5. **Отмена** (null из пикера) в каждой из групп → не ошибка, статус без «непредвиденная ошибка».
6. **Регрессия**: нормальные извлечение и создание работают как прежде.

Тесты на исключения должны падать до правки. Приложить вывод до/после.
**RED-проверку тимлид делает откатом production-файла — поэтому правку закоммитить в ветку до сдачи.**

## 5. Проверка (приложить фактический вывод)

```text
git switch -c fix/audit15-sec015-remaining-commands
dotnet build LzmaSharp.sln -c Release --no-incremental
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release
git status --short
git diff --stat
git diff --check
```

Приёмка: build 0 ошибок; **новых предупреждений нет** (базовый уровень решения — **67**);
UI-тесты и ядро зелёные (числа приложить); RED→GREEN; diff только в allowlist.

## 6. Формат отчёта

1. Ветка, HEAD, `git status` до/после.
2. **Полная инвентаризация** команд и участков до обёртки: что покрыто, что осталось и почему.
3. Фактический дифф; как переиспользован `WithinCommandBoundaryAsync`.
4. Тесты: вывод RED и GREEN, числа наборов.
5. Вывод команд §5.
6. Самопроверка: отмена не ошибка, ошибки не глотаются, состояние VM корректно, логика команд не изменена.
7. Что НЕ проверялось; статус `MainWindow` (остаётся R6c).

## 7. Стоп / эскалация

- Нужен второй production-файл (например `MainWindow`) → **не трогать**, зафиксировать как R6c, `BLOCKED`
  только если без него нельзя закрыть заявленную причину.
- Найдены участки, требующие изменения публичного API → `BLOCKED`.
- Красные тесты не по своей правке → `BLOCKED`.
- Новые предупреждения сборки → устранить в своих файлах до сдачи.
