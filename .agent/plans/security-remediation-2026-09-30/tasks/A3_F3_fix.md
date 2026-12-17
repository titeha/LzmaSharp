# A3. F3 / AUD-005 — минимальный fix (GREEN)

## Предусловие
A2 дал meaningful RED. **Владелец утвердил Вариант B** (F3-Q1, 2026-10-13). A1/A2 завершены.

Действуют решения владельца:

- **F3-Q2:** `FileNotFoundException.FileName` содержит **frozen** (канонический) путь.
- **F3-Q3:** destination-сторона (`_destinationBasePath`, `_stagedBasePath`, final/backup/
  conflict/probe-пути) в этом шаге **не** изменяется, поэтому формулировка закрытия F3 строго
  ограничена: «validate/use consistency для staged-путей manifest», без заявления
  CWD-независимости класса.
- **F3-Q8:** окно «CWD меняется во время записи томов» (`LzmaArchiveService.cs:225–247`,
  `VolumeSpanningWriteStream.cs:129`) остаётся открытым известным ограничением и в этом шаге
  не исправляется.

## Тип задачи
Минимальный production-fix, превращающий красный тест A2 в зелёный. Без попутных изменений.

## Allowlist (строго)
- `src/Lzma.Ui/Services/StagedVolumeSet.cs`

Запрещено менять `StagedDestination.cs`, `LzmaArchiveService.cs`, публичный API и другие файлы.

## Что сделать (Вариант B)

Ввести внутренний замороженный operational path, вычисляемый один раз в `SetVolumes`, и
использовать его во всех последующих файловых операциях `Commit`/`Dispose`/`ProbeStagedVolumes`,
при этом:

1. `Manifest` продолжает возвращать **оригинальные строки** (observable contract M6.2).
2. Валидация в `SetVolumes` и последующий I/O используют **одну и ту же** path identity
   (замороженный абсолютный путь), вычисленный в момент `SetVolumes`.
3. Поведение не меняется для уже-абсолютных путей.
4. Lifecycle (M6), one-shot Commit, pre-mutation checks, M4B commit point, exception boundary —
   сохраняются без изменений.
5. Symlink/reparse разрешение **не добавляется** (никакого `ResolveLinkTarget` и т.п.).

## Требования к реализации

- Минимальный diff: только то, что нужно для fix. Без рефакторинга соседнего кода.
- Не менять OS-aware comparer.
- В XML-комментарии `Commit` явно зафиксировать: `FileNotFoundException.FileName` содержит
  **frozen** (канонический) путь — решение F3-Q2; текст сообщения должен делать это однозначным.
- Не менять `Manifest` на нормализованные строки.

## Критерии приёмки (GREEN)

- Тест A2 становится зелёным.
- Все существующие тесты `StagedVolumeSetTests` зелёные (число — из фактического прогона,
  не из плана; заранее числа не выдумывать).
- `Lzma.Ui.Tests` зелёные (число — из фактического прогона; baseline 2026-10-12: 220 passed).
- `git diff` не содержит попутных изменений; изменён только allowlist-файл.

## Проверки (команды)

```bash
git diff --check
git diff --name-only
dotnet build src/Lzma.Ui/Lzma.Ui.csproj -c Release
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~StagedVolumeSetTests"
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
```

## Формат отчёта

Стандартный. Указать: какой именно diff внесён, что тест A2 зелёный, что старые тесты зелёные.
После этого шага — остановиться и передать диф на review (A4).
