# SPEC-PACK G2b — правдивость interop-тестов: helper поиска 7-Zip + явный require

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Все факты проверены тимлидом grep-ом на HEAD `e144b22`. При расхождении факт важнее spec-pack →
> `BLOCKED` с фактическим содержимым.

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      e144b22 «CI: устанавливать 7-Zip на ubuntu и macos, печатать версию и путь»
Worktree:  CLEAN
CI:        run для e144b22 — success на ubuntu/windows/macos (7-Zip ставится шагом G2a:
           Linux/macOS — официальный консольный 7zz 26.04 из релиза ip7z/7zip в $HOME/7zip
           и добавляется в PATH; Windows — предустановленный 7z.exe либо choco)
Локально:  7-Zip 26.03 (x64) установлен в C:\Program Files\7-Zip\7z.exe
Прогоны:   Lzma.Core.Tests 1699/0/0, Lzma.Ui.Tests 226/0/0
```

## 2. Цель шага (TST-001)

Устранить ложно-зелёный результат: 8 interop-тестов сейчас молча завершаются, если 7-Zip не найден
по захардкоженному Windows-пути. После шага тест обязан **требовать** настоящий 7-Zip:
если исполняемый файл не найден — тест падает с внятным сообщением (что искали, где, как поставить).

Фактический паттерн во всех 8 файлах (проверено; в четырёх файлах после `return;` есть русский
комментарий, в четырёх — нет):

```csharp
    const string sevenZip = @"C:\Program Files\7-Zip\7z.exe";
    if (!File.Exists(sevenZip))
      return; // Настоящий 7-Zip недоступен в этом окружении.
```

## 3. Allowlist

```text
tests/Lzma.Core.Tests/Helpers/SevenZipInterop.cs                       — НОВЫЙ helper
tests/Lzma.Core.Tests/BZip2/BZip2Encoder.Tests.cs                      (:98–100)
tests/Lzma.Core.Tests/Ppmd/Ppmd7Encoder.Tests.cs                       (:77–79)
tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterAesEncryption.Tests.cs    (:132–134)
tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterAesStreaming.Tests.cs     (:71–73)
tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterBcj2.Tests.cs             (:117–119)
tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterBcj2Streaming.Tests.cs    (:120–122)
tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterLzma2.Tests.cs            (:185–187)
tests/Lzma.Core.Tests/SevenZip/Writing/SevenZipArchiveWriterPpmd.Tests.cs             (:91–93)
.agent/reports/G2B_INTEROP_REQUIRE_REPORT.md                           — отчёт (инкрементально)
```

**Обоснование отклонения от лимита «один тест-файл на шаг»** (фиксируется тимлидом в журнале):
все 8 правок идентичны и механические (замена трёх строк на один вызов helper'а + `using`),
причина изменения одна, проверка — один прогон. Разделение на 8 шагов не дало бы ни качества,
 ни независимой приёмки.

Запрещено: менять production-код (`src/**`), csproj/sln, `.github/**`, `docs/**`, план-файлы,
логику и assert'ы тестов (меняется ТОЛЬКО способ получения пути к 7-Zip); создавать коммиты;
выполнять push; устанавливать пакеты.

## 4. Helper: требуемый контракт

Файл `tests/Lzma.Core.Tests/Helpers/SevenZipInterop.cs`, стиль — как у соседнего
`Helpers/ThrowBeforeCrossingWriteStream.cs` (file-scoped namespace `Lzma.Core.Tests.Helpers`,
`internal`, XML-док на русском):

```text
internal static class SevenZipInterop
  public static string RequireExecutable()
```

Поведение `RequireExecutable()`:

1. Порядок поиска (первый найденный побеждает):
   a. переменная окружения `SEVENZIP_PATH` — если задана: путь обязан существовать, иначе
      исключение с явным сообщением (заданное вручную значение не игнорируется молча);
   b. `7zz` в PATH (официальный консольный 7-Zip — тот, что ставит CI шагом G2a);
   c. `7z` в PATH (пакет дистрибутива, например p7zip-full);
   d. на Windows — `C:\Program Files\7-Zip\7z.exe`.
2. Поиск в PATH: разобрать `Environment.GetEnvironmentVariable("PATH")` по
   `Path.PathSeparator`, для каждого каталога проверить `Path.Combine(dir, name)`, а на Windows
   дополнительно `Path.Combine(dir, name + ".exe")`; возвращать первый существующий файл.
   Процессы не запускать — только проверка существования файла.
3. Возвращать **полный путь** к найденному исполняемому файлу.
4. Если ничего не найдено — бросить исключение (например, `FileNotFoundException`) с сообщением,
   которое содержит: перечень проверенных кандидатов (включая `SEVENZIP_PATH` и записи PATH,
   где искалось имя), и подсказку по установке для трёх ОС (Linux/macOS — официальный `7zz`
   из релиза ip7z/7zip или пакет дистрибутива; Windows — установка 7-Zip либо `SEVENZIP_PATH`).
   Сообщение — на русском, пути и имена в оригинале.
5. Никакого кэширования состояния между вызовами не требуется; метод должен быть идемпотентным
   и потокобезопасным (xUnit может выполнять тесты параллельно).
6. Helper НЕ должен подменять отсутствие 7-Zip «заглушкой» или возвращать null: только путь
   или исключение.

## 5. Правка в 8 тестовых файлах (идентичная)

Заменить три строки паттерна (§2) на одну:

```csharp
    string sevenZip = SevenZipInterop.RequireExecutable();
```

и добавить в блок `using` (в алфавитном порядке среди существующих `using Lzma.*`):

```csharp
using Lzma.Core.Tests.Helpers;
```

Требования:
- остальные строки тестов не менять (assert'ы, аргументы команд, временные каталоги, cleanup);
- комментарии, объяснявшие тихий выход, удалить вместе с ним (их смысл исчез);
- если в файле уже есть `using Lzma.Core.Tests.Helpers;` — не дублировать;
- стиль и отступы surrounding-кода сохранить.

## 6. Критерии приёмки (DoD)

- [ ] `git diff --name-only` → ровно 9 файлов из allowlist (8 тестов + новый helper).
- [ ] В 8 файлах не осталось ни хардкода `C:\Program Files\7-Zip\7z.exe`, ни `return;`
      при отсутствии 7-Zip: проверить grep-ом и приложить вывод.
- [ ] Helper соответствует контракту §4 (порядок поиска, PATH-проба, исключение с внятным
      сообщением, отсутствие заглушек).
- [ ] Локально на Windows (7-Zip 26.03 установлен): `dotnet build LzmaSharp.sln -c Release` →
      0 ошибок, новых предупреждений нет (baseline Rebuild 67);
      `Lzma.Core.Tests` → **1699 passed / 0 failed / 0 skipped** (число не меняется: локально
      тесты и раньше выполнялись); `Lzma.Ui.Tests` → 226 / 0 / 0.
- [ ] Дополнительно доказать, что interop-тесты ДЕЙСТВИТЕЛЬНО выполняются, а не возвращаются:
      приложить вывод прогона с фильтром по одному из них (например,
      `--filter "FullyQualifiedName~BuildArchive_Lzma2_РаспаковываетсяНастоящим7Zip"`) — 1 passed,
      и указать, что найденный исполняемый файл — фактический (в отчёте привести путь,
      который вернул helper; получить его можно временным диагностическим выводом в отчёте,
      НЕ оставляя его в коде).
- [ ] `git diff --check` пусто; коммит НЕ создан; production-код не изменён.
- [ ] В отчёте явно зафиксирован риск: в CI на ubuntu/macos эти тесты начнут выполняться
      впервые (7zz 26.04), поэтому возможны новые падения — это находки о реальной совместимости,
      их нельзя прятать возвратом тихого skip.

## 7. Команды (приложить фактический вывод)

```bash
git status --short
git diff --name-only
git diff --check
grep -rnF 'C:\Program Files\7-Zip\7z.exe' tests/ --include=*.cs
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~РаспаковываетсяНастоящим7Zip"
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
```

## 8. Отчёт и финальный ответ

Отчёт `.agent/reports/G2B_INTEROP_REQUIRE_REPORT.md` — инкрементально, «0. СТАТУС» первым.
Разделы: 0 СТАТУС; 1 helper (полный текст); 2 таблица правок по 8 файлам (строки до/после);
3 какой исполняемый файл фактически найден локально и как это проверено; 4 результаты прогонов;
5 риски (первое реальное выполнение interop в CI на ubuntu/macos); 6 самопроверка по DoD.

Финальный ответ текстом — по формату:

```text
1. STATUS: DONE | BLOCKED
2. TASK: G2b — helper поиска 7-Zip + явный require в 8 interop-тестах
3. CHANGED FILES:
4. VERIFICATION: (фактические числа прогонов; grep-доказательство отсутствия хардкода и тихого
   return; git diff --name-only; git diff --check)
5. SELF REVIEW: (соответствие helper'а контракту §4; что не менялось в тестах; риски)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид после зелёного CI
7. NEXT ACTION: (верификация тимлида → коммит → push → проверка CI на трёх ОС)
```

Язык отчёта, сообщений исключений и комментариев — русский; код, пути, идентификаторы — в оригинале.
Числа не выдумывать: только из фактического вывода команд.
