# ОТЧЁТ P2 — видимые пропуски вместо тихих: `Assert.Skip` (xUnit v3)

## 0. СТАТУС

- `IN_PROGRESS` — правки применяются.
- Репозиторий: `W:\Projects\Windows\LzmaSharp`, ветка `fix/sec002-multivolume-transaction`, HEAD `70e5751`, worktree на старте — CLEAN.
- Все 5 якорей из §4.1–§4.5 spec-pack найдены ДОСЛОВНО (проверено `sed`/`grep -n` до начала правок):
  - `SevenZipArchiveDecoderExtractWindowsCaseCollision.Tests.cs:15-16`
  - `SevenZipArchiveDecoderExtractWindowsInvalidCharacters.Tests.cs:30-31`
  - `SevenZipArchiveDecoderExtractWindowsReservedNames.Tests.cs:32-33`
  - `SevenZipReal7zExtractOverwriteReadOnly.Tests.cs:12-13`
  - `StagedVolumeSetTests.cs` — конец метода `LocateCwdProbe()` (комментарий + `throw new FileNotFoundException(..., candidates[0])`)
- Отмечено расхождение формулировки DoD и §4.5 (см. раздел 6 «неясности»): в `LocateCwdProbe()` есть
  второй `throw new FileNotFoundException` (строка 2171, «Не найден корень решения»), который §4.5
  заменять НЕ предписывает. Он оставлен без изменений.

## 1. Применённые правки

(заполняется по мере применения)

## 2. Grep-доказательства

(заполняется после правок)

## 3. Результаты прогонов на Windows

(заполняется после build/test)

## 4. Ожидаемые изменения метрик на Linux/macOS

(заполняется)

## 5. Самопроверка по DoD

(заполняется)

## 6. Неясности

(заполняется)
