# Отчёт B5-RED — TX-EX-04 (7z: прежние байты при отказе извлечения с перезаписью)

## 0. СТАТУС

**DONE** — оба RED-теста добавлены, падают по правильной причине (потеря прежних байт), production не тронут.

## 1. Что добавлено

Файл: `tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs`
Namespace: `Lzma.Core.Tests.SevenZip`
Класс: `SevenZipExtractTransactionalTests`

Тесты:
1. `Извлечь_Перезапись_НеверныйПароль_SolidFolder_ПрежниеБайтыВсехЧленовСохранены` — sentinel-файлы для всех трёх членов (`alpha.txt`, `nested/beta.txt`, `empty.bin`), извлечение с неверным паролем и `overwrite: true`, проверка сохранения прежних байт.
2. `Извлечь_Частичное_НеверныйПароль_ПрежниеБайтыВыбранногоЧленаСохранены` — sentinel только для `alpha.txt`, частичное извлечение (`shouldExtract: name => name == "alpha.txt"`), проверка сохранения прежних байт.

Оба теста имеют XML-доки с объяснением, почему они падают на текущем коде (ссылки на `:1098`, `:1146`, `:1195–1211`).

## 2. Фактический текст ошибок (RED-доказательство)

### Тест 1: `Извлечь_Перезапись_НеверныйПароль_SolidFolder_ПрежниеБайтыВсехЧленовСохранены`

```
Сообщение об ошибке:
 прежний файл удалён — потеря данных (SEC-001): alpha.txt
Трассировка стека:
   at Lzma.Core.Tests.SevenZip.SevenZipExtractTransactionalTests.Извлечь_Перезапись_НеверныйПароль_SolidFolder_ПрежниеБайтыВсехЧленовСохранены()
   in W:\Projects\Windows\LzmaSharp\tests\Lzma.Core.Tests\SevenZip\SevenZipExtractTransactional.Tests.cs:line 91
```

### Тест 2: `Извлечь_Частичное_НеверныйПароль_ПрежниеБайтыВыбранногоЧленаСохранены`

```
Сообщение об ошибке:
 прежний файл удалён — потеря данных (SEC-001): alpha.txt
Трассировка стека:
   at Lzma.Core.Tests.SevenZip.SevenZipExtractTransactionalTests.Извлечь_Частичное_НеверныйПароль_ПрежниеБайтыВыбранногоЧленаСохранены()
   in W:\Projects\Windows\LzmaSharp\tests\Lzma.Core.Tests\SevenZip\SevenZipExtractTransactional.Tests.cs:line 153
```

Оба теста падают на `Assert.True(File.Exists(...), "прежний файл удалён — потеря данных (SEC-001)")` — файл `alpha.txt` был обрезан (`:1146`) и удалён откатом (`:1195–1211`). Это именно потеря прежних байт, а не дефект setup.

## 3. Числа прогонов

### `dotnet build LzmaSharp.sln -c Release --no-incremental`

- Ошибок: **0**
- Предупреждений: **67** (совпадает с baseline)
- Новых предупреждений: **0**

### `dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build`

- Пройдено: **1738**
- Не пройдено: **2** (оба новых теста)
- Пропущено: **0**
- Всего: **1740**

### `dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build`

- Пройдено: **226**
- Не пройдено: **0**
- Пропущено: **0**
- Всего: **226**

### Точечный прогон `--filter "FullyQualifiedName~SevenZipExtractTransactional"`

- Всего: **2**
- Не пройдено: **2**
- Текст ошибок — в §2.

## 4. Самопроверка по DoD

- [x] `dotnet build` → 0 ошибок, 67 предупреждений (baseline), новых нет.
- [x] `dotnet test Lzma.Core.Tests` → 1738 passed + 2 failed = 1740.
- [x] `dotnet test Lzma.Ui.Tests` → 226/0/0.
- [x] Точечный прогон → 2 failed, текст ошибок скопирован в §2.
- [x] Причина падения — потеря прежних байт (файл удалён откатом), а не дефект fixture:
  - Чтение фикстуры проходит (`Assert.NotEmpty(archive)` не падает).
  - Sentinel-файлы создаются успешно (setup не падает).
  - `Assert.NotEqual(archiveBytes, sentinelBytes)` проходит (иначе setup упал бы раньше).
  - Падение — именно на `Assert.True(File.Exists(...))` после вызова `ExtractToDirectory`.
- [x] `git status --short` → только `?? tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs`.
- [x] `git diff --name-only` → пусто.
- [x] `git diff --check` → пусто.
- [x] Production-код не изменён.
- [x] Коммит НЕ создан, push НЕ выполнен.

## 5. Отклонения от spec-pack

Нет отклонений. Все file:line из spec-pack сверены с реальным кодом и совпадают.

## 6. Неясности

Нет неясностей. Все факты из spec-pack подтверждены:
- Фикстура найдена по пути `TestData/Real/aes_lzma2_solid_multifile_pwd_mhe_off.7z`.
- Пароль `"LzmaSharp-AES-Stage15"` совпадает с существующими тестами.
- Состав архива (`alpha.txt`, `nested/beta.txt`, `empty.bin`) совпадает.
- Сигнатура `ExtractToDirectory` с `shouldExtract` — на `:751–760`.
- Механизм потери данных (`:1098`, `:1146`, `:1195–1211`) подтверждён реальным кодом.
