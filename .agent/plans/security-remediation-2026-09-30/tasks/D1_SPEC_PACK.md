# D1 SPEC-PACK — SEC-003 threat model и design (read-only)

> Кому: исполнитель D1 (модель `deepseek-v4-pro`, класс strong/senior).
> От: тимлид `qwen3.8-max`. Дата: 2026-10-23. Ветка: `fix/sec003-path-trust` (от `main` = `96defd7`).
> Полный план фазы: `tasks/D_MICROSTEP_PLAN.md`. Задание фазы: `tasks/D_SEC003_PATH_TRUST.md` §D1.
> Приёмка: `acceptance/ACCEPTANCE_D.md` §D1. Ревью-гайд: `review/REVIEWER_PATH.md`.

## 1. Жёсткие ограничения шага

```text
1. READ-ONLY по всему репозиторию. Единственный файл, который разрешено создать —
   .agent/plans/security-remediation-2026-09-30/tasks/D1_SEC003_DESIGN_REPORT.md
2. НЕ менять production-код, тесты, документацию проекта, конфиги, workflow.
3. НЕ создавать коммиты, НЕ делать git add/commit/checkout/reset/stash/push, НЕ переключать ветку.
4. НЕ предлагать P/Invoke или unsafe: владелец решил 2026-10-23 — остаёмся 100% managed
   (src/Lzma.Core/README.md:3, docs/SDL.md:22-25). Если без P/Invoke что-то не закрывается —
   так и написать, это ожидаемый результат, а не повод предлагать обход.
5. НЕ обещать «защиту от TOCTOU обеспечена» / «symlink-safe» без handle-based обоснования.
   Автоотказ по ACCEPTANCE_D: design обещает закрытие TOCTOU строковой проверкой; предлагает
   P/Invoke без пометки о решении владельца; игнорирует механизм публикации фазы B (строит второй).
6. Не торопиться и не «глотать пирог»: отчёт — это анализ и план, а не реализация.
   Объём ориентировочно 250–500 строк, плотность важнее размера.
7. Каждое утверждение о поведении managed API — СО ССЫЛКОЙ на документацию .NET (приоритет:
   learn.microsoft.com, версия, соответствующая TFM: Lzma.Core = net8.0, тесты/UI = net10.0).
   Если сеть недоступна или факт не подтверждён документом — помечать строкой
   «ТРЕБУЕТ ПРОВЕРКИ ТИМЛИДОМ» и не выдавать предположение за факт.
```

## 2. Решения владельца (получены ЗАРАНЕЕ, обсуждению не подлежат)

```text
- Профиль A (недоверенный архив + приватный каталог назначения) — ЗАКРЫВАЕМ ПОЛНОСТЬЮ.
- Профиль B (локальный атакующий контролирует каталог назначения или его предков) — ЗАКРЫВАЕМ
  ЧАСТИЧНО, без P/Invoke; остаток честно публикуем как ограничение.
- P/Invoke / unsafe — НЕТ.
- Приватный staging-root (D4b) — ОТЛОЖЕН до отдельного решения; в D1 оценить, но не реализовывать
  и не считать утверждённым.
- Профиль C (враждебный вызывающий код в процессе) и D (crash/power loss) — статус определить
  в отчёте (рекомендация тимлида: C — частично существующими защитами, D — вне фазы).
```

## 3. Якоря кода (проверены тимлидом 2026-10-23 на 96defd7 — сверь сам, строки могли поехать)

```text
Лексическая валидация (не ослаблять, регрессии обязаны остаться зелёными без изменения assert):
  src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs:28  TryBuildSafePath
  …SafeExtraction.cs:202 HasFileOnPath;  :235 HasFileOnDirectoryPath
Охраны overwrite=false (check-then-act):
  src/Lzma.Core/Zip/ZipExtractor.cs:200-203
  src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1030 и :1132-1135
Публикация фазы B (на неё опираемся, второй механизм НЕ строим):
  src/Lzma.Core/StagedExtractionJournal.cs:111 Publish; :123 MoveFile(fullPath, backupPath)
  (только при overwrite=true); :127 MoveFile(stagedPath, fullPath) = File.Move БЕЗ overwrite;
  :232 откат MoveFile(BackupPath, FinalPath); :344-350 обёртки MoveFile/FileExists/SetAttributes
  с ToFileSystemPath (расширенная форма \\?\ на Windows от 259 символов)
Pre-flight длины пути/места: StagedExtractionJournal.cs:405-475 (FullPathLimit, IsPathTooLong),
  ZipExtractor.cs:100-145, SevenZipArchiveDecoder.cs:1055-1095
Существующие тесты-якоря (список в tasks/D_MICROSTEP_PLAN.md §2)
Образец capability-probe и skip-политики: tests/Lzma.Core.Tests/Platform/PlatformCapabilityProbe.Tests.cs
```

## 4. Обязательный состав отчёта (6 разделов — по ACCEPTANCE_D)

```text
(1) Профили A/B/C/D: что закрываем, что публикуем как ограничение (с учётом решений §2).
(2) Матрица «механизм → ОС → что закрывает → что остаётся» для КАЖДОГО из:
    - FileMode.CreateNew (и чем он отличается от File.Move без overwrite, который уже есть);
    - no-follow флаги (Windows FILE_FLAG_OPEN_REPARSE_POINT, POSIX O_NOFOLLOW) — недостижимы
      без P/Invoke: зафиксировать как ограничение со ссылкой на документацию;
    - File.ResolveLinkTarget(returnFinalTarget: false/true) и FileAttributes.ReparsePoint —
      что реально обнаруживают, чего НЕ обнаруживают (например, mount point, символьная ссылка
      на каталог в середине пути, гонка после проверки), поведение на net8.0;
    - handle-anchored доступ (открыть root как handle и разрешать имена относительно него) —
      доступен ли в managed API без P/Invoke (SafeFileHandle + относительные пути?);
      честный вывод обязателен;
    - приватный staging-root (извлечение в новый каталог + контролируемая публикация) —
      что даёт против профиля B, чего НЕ даёт, цена (двойной объём, кросс-томные rename,
      ACL/атрибуты), и почему отложен.
(3) Решение по P/Invoke: НЕ предлагается (владелец против). Описать, что именно остаётся
    незакрытым без него (TOCTOU между проверкой и открытием при профиле B), и какими
    НЕ-P/Invoke средствами риск уменьшается (например, публикация переносом без overwrite,
    отказ при reparse-компонентах, приватный каталог назначения как рекомендация потребителю).
(4) План D2…D4 с критерием «что доказывает каждый шаг» — и ОТВЕТ на предварительный вывод
    тимлида (§5 ниже): подтвердить или опровергнуть по коду и документации.
(5) Capability-probe и skip-политика для тестов: создание symbolic link на Windows
    (привилегия SeCreateSymbolicLink / Developer Mode), junction (создаётся без привилегий? —
    проверить средствами .NET без P/Invoke: Directory.CreateSymbolicLink требует привилегии;
    junction через managed API БЕЗ P/Invoke не создаётся — подтвердить или опровергнуть),
    Linux/macOS (обычно доступно). Для каждого сценария — что делать при отсутствии capability
    (видимый Assert.Skip с причиной; тихий return запрещён).
(6) Документационные формулировки, разрешённые ПОСЛЕ каждого шага (и запрещённые): точные
    фразы для SDL/README/Description пакета, чтобы doc-tail не изобретал их на ходу.
```

## 5. Предварительный вывод тимлида — подтвердить или опровергнуть (обязательно)

```text
После фазы B публикация идёт через StagedExtractionJournal.Publish → File.Move(staged, final)
БЕЗ флага overwrite. Гипотеза:
  (а) на Windows это атомарно отказывает, если конечный файл появился после проверки
      (MoveFileEx без MOVEFILE_REPLACE_EXISTING) — то есть FileMode.CreateNew для конечного
      файла фактически уже обеспечен публикацией переносом;
  (б) на POSIX .NET делает exists-check и затем rename — окно гонки остаётся (проверить по
      документации/исходникам .NET и описать точно, а не «по памяти»);
  (в) при срабатывании гонки исключение смапится в ZipExtractResult.IOError /
      SevenZipArchiveDecodeResult.InternalError, а документирован для конфликта InvalidData —
      рассогласование диагностики (проверить маппинг catch-блоков ZipExtractor.cs:238-250 и
      SevenZipArchiveDecoder.cs рядом с finally/rollback);
  (г) главный пробел — родительские компоненты пути назначения (reparse) не проверяются вовсе.
Вывод для плана: если (а)–(в) подтвердятся, шаг D2 сужается до «диагностика + POSIX-окно»,
а основной работой фазы становится D3 (reparse-цепочка). Изменять состав шагов вправе только
владелец — в отчёте дать рекомендацию, но НЕ переписывать план.
```

## 6. DoD и сдача

```text
- Файл .agent/plans/security-remediation-2026-09-30/tasks/D1_SEC003_DESIGN_REPORT.md создан,
  разделы 1–6 присутствуют, каждый факт об API — со ссылкой или пометкой «ТРЕБУЕТ ПРОВЕРКИ».
- git status --short пуст, КРОМЕ нового .md (проверить и приложить вывод команды к отчёту).
- В конце отчёта: (i) список утверждений, требующих проверки тимлидом; (ii) рекомендованная
  разбивка D2/D3 на микрошаги с allowlist; (iii) перечень capability-probe для D3a/D4a.
- Финальный ответ тимлиду — КОРОТКИЙ (до 30 строк): что сделано, ключевые выводы по §5,
  что требует решения/проверки. Полный текст — только в файле отчёта.
```
