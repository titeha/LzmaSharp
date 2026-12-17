# B6 Execution Report — TX-EX-06: атрибуты прежнего файла не мутируются до успеха

## STATUS: DONE

## TASK

Шаг B6 (SEC-001, LzmaSharp): устранить MINOR-3 ревью B5a — вызов
`TryPrepareExistingFileForOverwrite` сбрасывал `FileAttributes.Normal` на существующий
файл назначения до проверки пароля/CRC; при отказе откат возвращал байты, но атрибуты
(ReadOnly, Hidden) были утрачены.

Решение тимлида: удалить вызов из `SevenZipArchiveDecoder.cs:1127–1133` и удалить
осиротевший helper из `SafeExtraction.cs:24–48`. TrackAttributeChange в журнале НЕ
подключать, журнал НЕ трогать.

## CHANGED FILES (numstat)

```
0	26	src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs
0	 3	src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs
177	0	tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs
```

Только 3 файла allowlist. Коммитов нет.

### Изменения в production-коде

1. **SevenZipArchiveDecoder.cs** — удалены 3 строки: вызов
   `TryPrepareExistingFileForOverwrite(fullPath)` и его `if (!...) return InvalidData`.
   Блок сведён к `if (!overwrite) return InvalidData`.

2. **SevenZipArchiveDecoder.SafeExtraction.cs** — удалён метод
   `TryPrepareExistingFileForOverwrite` (26 строк: XML-док + тело + catch-блоки).
   Единственный вызывающий site удалён выше; grep подтверждает отсутствие в `src/` и `tests/`
   (кроме XML-ссылки в комментарии теста).

### Изменения в тестах

3. **SevenZipExtractTransactional.Tests.cs** — добавлены:
   - `TryDeleteTreeWithAttributes` — helper для снятия ReadOnly/Hidden перед удалением;
   - `BuildLzma2` — приватный helper для сборки архива (копия из Preflight-тестов);
   - TX-EX-06: `Извлечь_Перезапись_НеверныйПароль_АтрибутыПрежнегоФайлаСохранены`;
   - Характеризация: `Извлечь_Перезапись_КомпонентИмени240_ПрежниеБайтыСохранены_PathTooLong`.

Существующие тесты НЕ изменены.

## VERIFICATION

### RED-фаза (до фикса)

**TX-EX-06** — падает по правильной причине:
```
[FAIL] атрибуты утрачены: expected ReadOnly|Hidden, actual Normal
```
Это и есть дефект: `TryPrepareExistingFileForOverwrite` вызывает `File.SetAttributes(Normal)`
до проверки пароля; откат возвращает байты, но атрибуты Normal вместо ReadOnly|Hidden.

**Тест (б) (характеризация)** — зелёный сразу (как и ожидалось):
```
Пройден ...Извлечь_Перезапись_КомпонентИмени240_ПрежниеБайтыСохранены_PathTooLong [42 ms]
```

### GREEN-фаза (после фикса)

```
dotnet test --filter "FullyQualifiedName~SevenZipExtractTransactional" → 4 passed
dotnet test --filter "FullyQualifiedName~SevenZipReal7zExtractOverwrite" → 4 passed
dotnet test --filter "FullyQualifiedName~SevenZipExtractPreflight" → 13 passed
dotnet test Lzma.Core.Tests → 1755 passed (1753 + 2 = 1755)
dotnet test Lzma.Ui.Tests → 226 passed, 0 failed
dotnet build LzmaSharp.sln -c Release → 0 ошибок, 67 предупреждений (baseline не вырос)
```

### Grep-проверки

```
grep -rn "TryPrepareExistingFileForOverwrite" src/ tests/
→ только XML-ссылка в комментарии теста (документация дефекта), не вызов.
```

### Git-проверки

```
git diff --check → OK
git diff --name-only → ровно 3 файла allowlist
git status --short → 3 modified, no commits
```

## SELF REVIEW

### Краевое следствие (зафиксировано для ревьюера)

Заблокированный/недоступный на запись файл при `overwrite:true`:
- **До фикса**: ранний `InvalidData` из `TryPrepareExistingFileForOverwrite` (catch
  `UnauthorizedAccessException`/`IOException`).
- **После фикса**: отказ на публикации (IOException при rename → `InternalError` +
  корректный откат) либо операция удастся (rename по праву на каталог — как в ZIP).
  Выравнивание с ZIP-маршрутом.

### Решение по POSIX-атрибутам

Атрибуты `ReadOnly|Hidden` проверяются только на Windows (`if (OperatingSystem.IsWindows())`).
Обоснование:
- На POSIX `FileAttributes.Hidden` маппится платформой (не стандартный POSIX-атрибут);
  установка может не сохраниться или быть проигнорирована.
- `FileAttributes.ReadOnly` на POSIX маппится в отсутствие бита записи, но поведение
  зависит от файловой системы и прав каталога.
- Критическая часть теста (сохранение байт) проверяется на всех ОС.
- Cleanup (`TryDeleteTreeWithAttributes`) работает на всех ОС: `File.SetAttributes(Normal)`
  перед `Directory.Delete` необходим на Windows; на POSIX это no-op или безвредно.

### Подтверждение: журнал и Dispose-цикл НЕ тронуты

- `StagedExtractionJournal.cs` — нет изменений (не в allowlist, не модифицирован).
- Dispose-цикл folder-а (MINOR-4) — не тронут (это шаг B7).
- `TrackAttributeChange` — НЕ подключался.
- Ни один production-файл кроме двух allowlist-файлов не изменён.

### Существующие тесты не изменены

Добавлены только новые методы и helper'ы. Ни один из 3 существующих тестов
(`Извлечь_Перезапись_НеверныйПароль_SolidFolder_ПрежниеБайтыВсехЧленовСохранены`,
`Извлечь_Частичное_НеверныйПароль_ПрежниеБайтыВыбранногоЧленаСохранены`,
и их данные) не изменён.

## NEXT ACTION

Шаг B7 (MINOR-4 ревью B5a): Dispose-цикл folder-а — exception-safe cleanup.
