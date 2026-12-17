# Отчёт B2 — RED-тесты TX-EX-01 / TX-EX-02

## 0. СТАТУС

**STATUS: DONE** — оба RED-теста добавлены, падают по правильной причине (потеря данных SEC-001),
все остальные тесты проходят, baseline не нарушен.

## 1. Что добавлено

**Файл:** `tests/Lzma.Core.Tests/Zip/ZipStreamExtractorTransactional.Tests.cs` (новый, единственный).

**Имена тестов:**
- `Извлечь_Перезапись_НеверныйПароль_ПрежниеБайтыСохранены_ИНетОстатков` (TX-EX-01)
- `Извлечь_Перезапись_ПовреждённыеДанные_ПрежниеБайтыСохранены_ИНетОстатков` (TX-EX-02)

Оба `[Fact]`, с XML-доками, cleanup в `finally`, assertions ДО cleanup.
Приватные хелперы (`F`, `TempDir`, `MakeFilled`) — внутри файла, без правки общих.

## 2. Фактический текст ошибок (RED-доказательство)

### TX-EX-01: `Извлечь_Перезапись_НеверныйПароль_ПрежниеБайтыСохранены_ИНетОстатков`

```
Сообщение об ошибке:
 прежний файл удалён — потеря данных (SEC-001)
Трассировка стека:
   at Lzma.Core.Tests.Zip.ZipStreamExtractorTransactionalTests.
      Извлечь_Перезапись_НеверныйПароль_ПрежниеБайтыСохранены_ИНетОстатков()
      in W:\Projects\Windows\LzmaSharp\tests\Lzma.Core.Tests\Zip\
         ZipStreamExtractorTransactional.Tests.cs:line 82
```

**Причина:** `Assert.True(File.Exists(target), ...)` — файл `aes.bin` удалён rollback-ом
(`ZipExtractor.cs:185–192`) после обрезания на `ZipStreamExtractor.cs:97`.

### TX-EX-02: `Извлечь_Перезапись_ПовреждённыеДанные_ПрежниеБайтыСохранены_ИНетОстатков`

```
Сообщение об ошибке:
 прежний файл удалён — потеря данных (SEC-001)
Трассировка стека:
   at Lzma.Core.Tests.Zip.ZipStreamExtractorTransactionalTests.
      Извлечь_Перезапись_ПовреждённыеДанные_ПрежниеБайтыСохранены_ИНетОстатков()
      in W:\Projects\Windows\LzmaSharp\tests\Lzma.Core.Tests\Zip\
         ZipStreamExtractorTransactional.Tests.cs:line 164
```

**Причина:** та же — `Assert.True(File.Exists(target), ...)` — файл обрезан и удалён rollback-ом.

Оба падения — именно по целевому инварианту SEC-001 (потеря прежних байт), не по дефекту fixture.

## 3. Числа прогонов

| Проект | Passed | Failed | Skipped |
|--------|--------|--------|---------|
| Lzma.Core.Tests | 1699 | 2 | 0 |
| Lzma.Ui.Tests | 226 | 0 | 0 |

Точечный прогон `--filter "FullyQualifiedName~ZipStreamExtractorTransactional"` → 2 теста, оба failed
с сообщением «прежний файл удалён — потеря данных (SEC-001)».

## 4. Самопроверка по DoD

- [x] Новый файл содержит ровно два `[Fact]`-теста с указанными именами и XML-доками.
- [x] `dotnet build LzmaSharp.sln -c Release` → 0 ошибок, 67 предупреждений (= baseline).
- [x] Оба теста ПАДАЮТ по правильной причине: `File.Exists(target)` == false (потеря данных).
- [x] Остальные 1699 тестов Lzma.Core.Tests проходят; 226 тестов Lzma.Ui.Tests проходят.
- [x] `git status --short` → только `?? tests/Lzma.Core.Tests/Zip/ZipStreamExtractorTransactional.Tests.cs`.
- [x] `git diff --check` пусто, `git diff --name-only` пусто (новый файл untracked).
- [x] Коммит НЕ создан, push НЕ выполнен.

## 5. Отклонения от spec-pack

Отклонений нет. Все требования spec-pack выполнены дословно.

## 6. Неясности

Неясностей нет. Оба теста падают по ожидаемой причине (потеря данных SEC-001),
механизм совпадает с описанным в §4 spec-pack: `ZipStreamExtractor.cs:97` обрезает файл,
затем `ZipExtractor.cs:185–192` удаляет его в rollback.
