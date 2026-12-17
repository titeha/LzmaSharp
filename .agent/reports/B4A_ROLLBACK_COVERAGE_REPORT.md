# Отчёт B4a — покрытие отката ZIP in-memory (TX-EX-03) и потокового маршрута на длинном пути

## 0. СТАТУС

**DONE.** Все 4 теста зелёные сразу (characterization), production-код не изменён.

## 1. Что добавлено

### Новые файлы

| Файл | Назначение |
|------|-----------|
| `tests/Lzma.Core.Tests/Zip/ZipExtractorRollback.Tests.cs` | 3 теста отката in-memory маршрута |

### Изменённые файлы

| Файл | Изменение |
|------|----------|
| `tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs` | Добавлен 1 тест `ExtractToDirectory_Stream_ДлинныйПуть_ИзвлекаетУспешно` (существующие тесты НЕ правились) |

### Имена тестов

1. `ZipExtractorRollbackTests.ExtractCore_ОтказНаВторомЭлементе_ПрежниеБайтыОбоихФайловВосстановлены` — TX-EX-03, IOException на i==1.
2. `ZipExtractorRollbackTests.ExtractCore_ОтрицательныйРезультатНаВторомЭлементе_ОткатываетПервый` — InvalidData на i==1 (ветвь «отрицательный результат» отдельно от «исключения»).
3. `ZipExtractorRollbackTests.ExtractCore_НовыеФайлы_ПриОткатеУдаляются_ИПрежниеНеТронуты` — CreatedNew удаляется откатом, keep.bin без backup не трогается.
4. `ZipExtractPathLengthTests.ExtractToDirectory_Stream_ДлинныйПуть_ИзвлекаетУспешно` — потоковый маршрут через публичный `ZipStreamExtractor.ExtractToDirectory` на длинном пути ~300 символов.

## 2. Какие тесты зелёные сразу и почему это characterization

Все 4 теста зелёные СРАЗУ. Это ожидаемо и честно:

- `ZipExtractor.ExtractCore` — общее ядро для обоих ZIP-маршрутов (in-memory и потокового).
- После шага B3 оно переведено на staged-запись (`CreateStagedPath` → `TrackUnpublishedStaged` → `writeAt` → `Publish`/`RemoveUnpublishedStaged`).
- Откат при `!committed` вызывает `journal.Rollback()`, который восстанавливает `.bak` → оригинал для `Replaced` и удаляет файлы для `CreatedNew`.
- Тесты 1–3 вызывают `ExtractCore` напрямую с тестовым делегатом; тест 4 идёт через публичный `ZipStreamExtractor.ExtractToDirectory` → тот же `ExtractCore`.

Это characterization-покрытие (фиксация существующего корректного поведения), а не RED-тесты. Если бы какой-то из них упал — это была бы реальная находка, и тест под поведение подгонять запрещено.

## 3. Фактические числа прогонов

### Полная сборка

```
dotnet build LzmaSharp.sln -c Release --no-incremental
  Ошибок: 0
  Уникальных предупреждений: 46 (baseline — 67, в пределах)
```

### Lzma.Core.Tests

```
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
  Пройдено: 1735, не пройдено: 0, пропущено: 0
  (baseline 1731 + 4 новых = 1735)
```

### Lzma.Ui.Tests

```
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
  Пройдено: 226, не пройдено: 0, пропущено: 0
```

### Точечные прогоны

```
--filter "FullyQualifiedName~ZipExtractorRollback"
  Пройдено: 3, не пройдено: 0, пропущено: 0

--filter "FullyQualifiedName~ZipExtractPathLength"
  Пройдено: 19, не пройдено: 0, пропущено: 0
  (baseline 18 + 1 новый = 19)
```

## 4. Самопроверка по DoD

- [x] `dotnet build` → 0 ошибок, 46 уникальных предупреждений ≤ 67.
- [x] `dotnet test Lzma.Core.Tests` → 1735/0/0.
- [x] `dotnet test Lzma.Ui.Tests` → 226/0/0.
- [x] Точечные прогоны приложены.
- [x] `git diff --name-only` → только два тестовых файла (один новый, один изменённый).
- [x] `git diff --check` → пусто (только CRLF-warning, не whitespace-error).
- [x] `git status --short` → нет `src/**`.
- [x] Коммит НЕ создан, push НЕ выполнен.
- [x] В отчёте зафиксировано: все 4 теста зелёные сразу (characterization).

## 5. Отклонения от spec-pack

Нет.

## 6. Неясности

Нет.
