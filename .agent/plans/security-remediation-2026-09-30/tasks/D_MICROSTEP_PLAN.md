# Фаза D (SEC-003) — детальный микрошаговый план и маршрутизация моделей

> Статус: **ЧЕРНОВИК НА УТВЕРЖДЕНИЕ ВЛАДЕЛЬЦА**. Реализация не начинается до утверждения этого
> файла и выполнения D1 (design). Дата: 2026-10-23. Автор: тимлид `qwen3.8-max`.
> Основание: `tasks/D_SEC003_PATH_TRUST.md`, `acceptance/ACCEPTANCE_D.md`, `review/REVIEWER_PATH.md`,
> `03_TEST_QUALITY.md` §4 (PATH-01..04), `04_MODEL_ROUTING.md` (каталог моделей), `06_DOC_SYNC_RULE.md`.
> База: `main` = `96defd7` (после A12 merge), пакет `Ti-Soft.LzmaSharp 1.1.0` опубликован.

---

## 0. Принцип работы (по поручению владельца 2026-10-23)

```text
1. Мягко, на кошачьих лапках: один микрошаг = одна причина изменения = один коммит.
2. Пирог не глотать: шаг ограничен 1 production-файлом ИЛИ 1 test-файлом (+ doc-tail отдельно).
3. Максимальная нагрузка на джунов и мидлов; тимлид — планирование, приёмка, доводка, ревью.
4. deepseek-v4.1-flash считается «около-мидлом»: допускается на security-исполнение ТОЛЬКО при
   полностью утверждённом контракте шага + кросс-модельном сильном ревью + полном gate
   (ограничение каталога 04_MODEL_ROUTING.md §1).
5. После каждого шага: Build Release → точечные тесты → полный Core → UI (если задет UI/сервис)
   → git diff --check → коммит. Зелёное не переписывать без доказанного дефекта.
6. Коммитить часто; doc-tail — отдельным коммитом после push (Q7 = в).
7. Любой выход за allowlist → СТОП, BLOCKED, вопрос тимлиду/владельцу (AGENTS.md §6).
8. Запрещено заявлять «symlink-safe» / «защита от TOCTOU обеспечена» без доказанного профиля.
```

## 1. Цель фазы и её честные границы

**Цель:** закрыть подтверждённые пробелы SEC-003 в извлечении:
(а) гонка «проверка существования → публикация» при `overwrite: false`;
(б) родительские компоненты пути назначения, являющиеся symlink/junction/reparse и ведущие вне root;
(в) отсутствие тестов на ссылки, locked file, read-only каталог, case-sensitivity тома (TST-004).

**Не цель (явно):** полное закрытие TOCTOU при профиле угрозы B (локальный атакующий контролирует
каталог назначения) невозможно без handle-anchored доступа, а он в managed API без P/Invoke
недоступен. P/Invoke/unsafe — отдельное решение владельца (меняет заявленное свойство
«100% managed» в `src/Lzma.Core/README.md` и `docs/SDL.md`). Профиль D (crash/power loss) — вне фазы.

## 2. Факты о текущем коде (якоря, проверены 2026-10-23 на `main` = `96defd7`)

```text
Лексическая валидация (работает, не ослаблять):
  SevenZipArchiveDecoder.SafeExtraction.cs:28   TryBuildSafePath
  SevenZipArchiveDecoder.SafeExtraction.cs:202  HasFileOnPath
  SevenZipArchiveDecoder.SafeExtraction.cs:235  HasFileOnDirectoryPath
Охраны overwrite=false (check-then-act, общий для обоих маршрутов механизм публикации):
  Zip/ZipExtractor.cs:200-203                   File.Exists → if (!overwrite) InvalidData
  SevenZip/Decoding/SevenZipArchiveDecoder.cs:1030   то же (ранняя валидация конфликтов)
  SevenZip/Decoding/SevenZipArchiveDecoder.cs:1132-1135  то же (в цикле записи)
Публикация (фаза B — на неё опираемся, второй механизм НЕ строим):
  StagedExtractionJournal.cs:111  Publish(stagedPath, fullPath)
  StagedExtractionJournal.cs:123  MoveFile(fullPath, backupPath)   — только при overwrite=true
  StagedExtractionJournal.cs:127  MoveFile(stagedPath, fullPath)   — File.Move БЕЗ overwrite
  StagedExtractionJournal.cs:232  откат: MoveFile(BackupPath, FinalPath)
Существующие регрессии, которые обязаны остаться зелёными БЕЗ изменения assert:
  tests/…/SevenZipArchiveDecoderExtractUnsafePath.Tests.cs
  tests/…/SevenZipArchiveDecoderExtractExistingPathConflicts.Tests.cs
  tests/…/SevenZipArchiveDecoderExtractExistingFilesystemConflicts.Tests.cs
  tests/…/SevenZipArchiveDecoderExtractArchiveInternalPathConflicts.Tests.cs
  tests/…/SevenZipArchiveDecoderExtractDuplicateOutputPaths.Tests.cs
  tests/…/SevenZipArchiveDecoderExtractWindowsReservedNames/InvalidCharacters/CaseCollision.Tests.cs
  tests/Lzma.Core.Tests/Zip/ZipExtractPathLength.Tests.cs, ZipStreamExtractorTransactional.Tests.cs
  tests/Lzma.Core.Tests/Platform/PlatformCapabilityProbe.Tests.cs (образец probe+skip-политики)
```

**Предварительный вывод тимлида (требует подтверждения в D1, не принимать на веру):**
после фазы B публикация идёт через `File.Move(staged, final)` БЕЗ флага overwrite, то есть на
Windows отказ при появившемся файле атомарен (MoveFileEx без `MOVEFILE_REPLACE_EXISTING`), а
`FileMode.CreateNew` в чистом виде уже и не нужен — реальный пробел может быть narrower, чем
сформулировано в задании D2:
(1) на POSIX связка «exists-check → rename» неатомарна (окно остаётся);
(2) при появлении файла в окне результат смапится в `IOError`, а не в документированный
`InvalidData` — рассогласование диагностики;
(3) родительские reparse-компоненты не проверяются вовсе (главный пробел).
D1 обязан это измерить/подтвердить и при необходимости пересмотреть состав D2 (изменение состава
шагов — решение владельца, не исполнителя).

## 3. Ветка и правила

```text
Ветка:      fix/sec003-path-trust от main (96defd7). Создаёт тимлид после утверждения плана.
Коммиты:    русские, с категорией («Исправление:», «Тесты:», «Док:», «CI:»); один шаг = 1 коммит
            кода/тестов + 1 коммит doc-tail после push.
Push:       только по команде владельца; каждый push сверять отдельным git ls-remote по КАЖДОМУ
            remote (инцидент 2026-10-19: push на один из двух URL не прошёл, origin/<branch> показал 0).
CI:         ubuntu/windows/macos; логи/TRX анонимно недоступны (403) → для платформенных фактов
            просить владельца читать TRX-артефакт (прецедент: macOS probe).
Baseline:   Core 1775 passed / 1 skipped / 1776; UI 239 / 0 / 0; Build 0 ошибок /
            62 предупреждения в Lzma.Core (67 на полном дереве). Предупреждений не больше baseline.
```

## 4. Роли и модели (каталог `04_MODEL_ROUTING.md`, классы из §1)

| Роль | Модель | Что делает | Что НЕ делает |
|---|---|---|---|
| Тимлид/архитектор | `qwen3.8-max` | план, контракты шагов, приёмка, доводка, финальная сверка, журнал | не тянет исполнение мелких шагов |
| Сеньор-дизайнер | `deepseek-v4-pro` | D1 design, ревью security-диффов (D2b, D3c), разбор спорных фактов | — |
| Около-мидл (исполнение security) | `deepseek-v4.1-flash` | D2b, D3c по утверждённому контракту | design-решения, политика безопасности |
| Мидл | `qwen3.7-plus` (или `deepseek-v4-flash`, `glm-5.2`) | RED-характеризации, fix по готовому контракту, D4b | критические design-решения |
| Джуны | `qwen3.8-flash`, `qwen3.7-flash` | capability-probe, fixtures, тестовые хелперы, doc-tail черновики | security-код, production-логика |
| Ревью диффов | `deepseek-flash` (кросс-семейное, read-only) | все production-диффы; тестовые/doc-only — по решению тимлида | не правит код |
| Внешнее ревью | ChatGPT/Claude (разово, владелец) | D1 (threat model) и D3c (reparse-цепочка) — по желанию владельца | — |

Правило Q3 = в: слабая/средняя модель пишет RED и characterization, минимальный fix делает
сильная модель; задание при этом полностью прописано тимлидом.

## 5. Микрошаги

> Формат карточки: цель / allowlist / исполнитель / ревью / якоря / DoD / проверка / коммит.
> Стоп-точки владельца помечены ⛔.

### D0. Ветка, baseline, контракт фазы — тимлид, без субагентов
- **Цель:** рабочая ветка и зафиксированный baseline, чтобы любой шаг можно было сверить с «до».
- **Allowlist:** ничего в репозитории (только `.agent/**` локально).
- **DoD:** `fix/sec003-path-trust` от `96defd7`; прогон Core+UI записан в журнал; создан
  `.agent/reports/D0_BASELINE.md` (OS, SDK, числа, SHA); spec-pack'и D1 и D2a выданы.
- **Коммит:** нет (ветка создаётся без изменений).

### D1. Threat model и design (read-only) — `deepseek-v4-pro`, приёмка тимлида
- **Цель:** 6 разделов по заданию `D_SEC003_PATH_TRUST.md` → `tasks/D1_SEC003_DESIGN_REPORT.md`:
  (1) профили A/B/C/D — что закрываем, что публикуем как ограничение;
  (2) матрица «механизм → ОС → что закрывает → что остаётся» для `CreateNew`, no-follow флагов,
      `ResolveLinkTarget`/`ReparsePoint`, handle-anchored доступа, приватного staging-root;
  (3) решение по P/Invoke (вынести владельцу, не предлагать как данность);
  (4) план D2…D4 с критерием «что доказывает каждый шаг» + подтверждение/опровержение вывода
      тимлида из §2 про `File.Move` без overwrite;
  (5) capability-probe и skip-политика (право создания symlink на Windows требует привилегии или
      Developer Mode; на Linux обычно доступно; junction создаётся без привилегий — проверить);
  (6) разрешённые документационные формулировки после каждого шага.
- **Allowlist:** только `.md` (отчёт в `.agent/`); production/тесты НЕ трогать, коммитов нет.
- **Требования:** каждое утверждение о managed API — со ссылкой на документацию версии .NET
  проекта (Core = net8.0, UI/tests = net10.0); запрещено обещать закрытие TOCTOU строковой проверкой.
- **Автоотказ (из ACCEPTANCE_D):** design обещает закрытие TOCTOU строковой проверкой; предлагает
  P/Invoke без пометки о решении владельца; игнорирует механизм публикации фазы B.
- **⛔ СТОП-ТОЧКА 1:** после отчёта — решение владельца: профили угроз, P/Invoke (да/нет),
  приватный staging-root (да/нет), состав D2 (по факту design).

### D2a. RED-характеризация гонки публикации — мидл `qwen3.7-plus`
- **Цель:** детерминированно воспроизвести «файл появился между проверкой и публикацией» и
  зафиксировать ФАКТИЧЕСКИЙ результат (сейчас ожидается `IOError`, а документирован `InvalidData`).
- **Allowlist:** один новый test-файл `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipExtractPublishRace.Tests.cs`
  (+ при необходимости один test-only хелпер в `tests/Lzma.Core.Tests/Helpers/`).
- **Механизм детерминизма (без production-seam, если D1 не утвердил иное):** двухшаговый сценарий —
  извлечение архива с двумя элементами, где между публикацией первого и второго файл-цель создаётся
  из `IProgress<string>`-колбэка (прецедент: тест отмены «ПОСЛЕ публикации» в B7 использовал
  progress-callback вместо seam).
- **DoD:** тест(ы)стабильно воспроизводят сценарий; зафиксировано, что прежний файл НЕ перезаписан
  (данные целы) и какой код результата возвращается; характеристика честная (не RED-фикс).
- **Ревью:** тимлид (тестовый шаг); кросс-семейное — по объёму.
- **Коммит:** «Тесты: …».

### D2b. Fix диагностики/атомарности публикации — `deepseek-v4.1-flash` (около-мидл), ревью `deepseek-v4-pro`
- **Цель:** по итогам D1 и D2a привести поведение к документированному: появление файла в окне
  при `overwrite: false` → контролируемый `InvalidData` (а не `IOError`), без ослабления гарантии
  «прежний файл не перезаписывается»; на POSIX — минимизировать окно (например, публикация через
  `File.Move(…, overwrite: false)` с перехватом и маппингом в `InvalidData`).
- **Allowlist:** ОДИН production-файл (`StagedExtractionJournal.cs` — предпочтительно, так как
  публикация общая для ZIP и 7z) + один test-файл. Маршрут `overwrite: true` НЕ менять.
- **DoD:** RED→GREEN; `…ExtractExistingFilesystemConflicts`, `…ExtractExistingPathConflicts`,
  `ZipExtractor.Tests.cs`, `ZipStreamExtractorTransactional.Tests.cs` зелёные без изменения assert;
  полный Core + UI зелёные; предупреждений не больше baseline.
- **Ревью:** кросс-семейное обязательное (production-дифф security-маршрута) + приёмка тимлида.
- **Коммит:** «Исправление: …» + doc-tail «Док: …».

### D3a. Capability-probe для ссылок — джун `qwen3.8-flash`
- **Цель:** измерить на каждой ОС: создаётся ли symbolic link (Windows: привилегия/Developer Mode;
  Linux/macOS: обычно да), создаётся ли junction (Windows, без привилегий), и как ведут себя
  `File.ResolveLinkTarget` / `FileAttributes.ReparsePoint` на каждом типе.
- **Allowlist:** один новый test-файл `tests/Lzma.Core.Tests/Platform/SymlinkCapabilityProbe.Tests.cs`.
- **Политика:** образец — `PlatformCapabilityProbe.Tests.cs`: жёсткое падение только если
  платформа строже модели; иначе видимый `Assert.Skip` с причиной; тихий `return` запрещён.
- **DoD:** probe зелёный локально (Windows) и в CI (ubuntu/macos); факты по каждой ОС записаны
  в отчёт `.agent/reports/D3A_SYMLINK_CAPABILITY.md` (для macOS/чисел — TRX через владельца).
- **Ревью:** тимлид. **Коммит:** «Тесты: …».

### D3b. RED: PATH-01 (symlink) и PATH-02 (junction) — мидл `qwen3.7-plus`
- **Цель:** блокирующие регрессии: в назначении заранее создана ссылка на внешний sentinel-каталог;
  архив содержит запись, проходящую лексическую проверку и попадающую «под» ссылку → извлечение не
  создаёт/не изменяет файл вне root; sentinel не изменён.
- **Allowlist:** один новый test-файл
  `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipExtractReparseParent.Tests.cs`.
- **DoD:** тесты ПАДАЮТ до фикса (настоящий RED, скрин/лог в отчёте) и пропускаются с явной
  причиной при отсутствии capability; внешний sentinel проверяется побайтово.
- **Ревью:** тимлид + кросс-семейное по объёму. **Коммит:** «Тесты: …».

### D3c. Fix: обнаружение reparse-компонентов в цепочке назначения — `deepseek-v4.1-flash`, ревью `deepseek-v4-pro` (+ внешнее по желанию владельца)
- **Цель:** контролируемый отказ, если компонент цепочки от root до цели — reparse point, ведущий
  вне root (профиль по D1). Кэширование результатов в пределах одной операции (требование D1 §5:
  не добавлять syscall на каждый элемент без кэша).
- **Allowlist:** `SevenZipArchiveDecoder.SafeExtraction.cs` + (при необходимости) `Zip/ZipExtractor.cs`
  — но НЕ более двух production-файлов за шаг; если нужен третий — шаг делится.
- **DoD:** RED→GREEN на тех ОС, где есть capability; обычный каталог назначения продолжает работать
  (отдельный тест); число syscall обосновано в отчёте; в отчёте прямо написано, что гонка
  «проверка → открытие» остаётся (если D1 не утвердил handle-based модель).
- **Ревью:** кросс-семейное ОБЯЗАТЕЛЬНО + приёмка тимлида + (рекомендуется) внешнее ревью владельца.
- **Коммит:** «Исправление: …» + doc-tail.

### D4a. Платформенные fixtures — джуны `qwen3.8-flash` / `qwen3.7-flash` (2 параллельных подшага)
- **Цель:** закрыть TST-004: locked file, read-only каталог, case-sensitivity фактического тома,
  длинный путь (>260), Unicode-алиасы (NFC/NFD на macOS), относительные пути и смена CWD.
- **Allowlist:** по одному новому test-файлу на подшаг
  (`tests/Lzma.Core.Tests/Platform/FileSystemFixtures.Tests.cs`,
  `tests/Lzma.Core.Tests/Platform/PathFormFixtures.Tests.cs`).
- **DoD:** каждый сценарий — с capability-probe и явной причиной skip; ничего не утверждается
  «по умолчанию для всех ОС»; часть уже покрыта `PlatformCapabilityProbe` — НЕ дублировать,
  а дополнять (тимлид сверяет состав до выдачи задания).
- **Ревью:** тимлид. **Коммиты:** «Тесты: …» (по одному на подшаг).

### D4b. Профиль «приватный staging-root» — только если утверждён в ⛔ СТОП-ТОЧКЕ 1; исполнитель `qwen3.7-plus`, ревью `deepseek-v4-pro`
- **Цель:** извлечение в новый приватный каталог с последующей контролируемой публикацией тем же
  механизмом фазы B (второй механизм публикации запрещён).
- **Allowlist:** файлы извлечения по решению D1 + один test-файл; шаг делится, если файлов больше.
- **⛔ СТОП-ТОЧКА 2:** утверждение профиля и его границ владельцем ДО реализации.

### D4c. Документация фазы — джун `qwen3.8-flash`, приёмка тимлида
- **Цель:** docs-only коммит: SDL (профили, что закрыто, что осталось), CWS (front matter + раздел),
  при необходимости `README`/`Description` пакета и `TESTS_PLAN` (числа из фактического прогона).
- **Запрещено:** «symlink-safe», «защита от TOCTOU обеспечена» без точного профиля; числа тестов
  выдумывать (только из прогона); переписывать исторические `STAGE*_STATUS.md`.
- **Объём:** ≤3 Markdown-файлов (+ `Description`/XML-доки затронутых членов API).

### D5. Финальный gate фазы — тимлид + `deepseek-v4-pro`
- **Цель:** полный gate: Core + UI + CI на трёх ОС, проверка acceptance-чеков `ACCEPTANCE_D.md`
  по каждому шагу, grep запрещённых формулировок, сверка статуса SEC-003 в реестре
  `docs/plans/SECURITY_REMEDIATION_PLAN.md` (меняется ТОЛЬКО при наличии блокирующей
  production-регрессии на этом же SHA).
- **Deliverable:** `.agent/reports/D5_PHASE_GATE.md`. **⛔ СТОП-ТОЧКА 3:** решение владельца о
  merge в `main` и о следующем релизе (1.2.0).

## 6. Стоп-точки владельца (обязательны)

```text
⛔ 0. Утверждение ЭТОГО плана (состав шагов, модели, правила).
⛔ 1. После D1: профили угроз (A/B/C/D), P/Invoke (да/нет), приватный staging-root (да/нет),
      состав D2 (может сузиться по факту design — см. §2).
⛔ 2. Перед D4b: утверждение профиля staging-root и его границ.
⛔ 3. После D5: merge в main и версия релиза.
Вне плана: любое расширение allowlist, любое изменение публичного API, любое заявление
о закрытии SEC-003 без блокирующих production-регрессий.
```

## 7. Риски и как их держим

| Риск | Мера |
|---|---|
| Ложное чувство безопасности («проверили ReparsePoint → защитились от TOCTOU») | запрет формулировок в D1/D3c/D4c; явная запись остатка в SDL; автоотказ по ACCEPTANCE_D |
| Поломка обычного извлечения (ложные отказы на легитимных назначениях) | обязательный позитивный тест «обычный каталог» в D3c; существующие регрессии без изменения assert |
| Производительность (syscall на каждый компонент пути) | требование D1 §5: оценка + кэширование в пределах операции; замер в D3c |
| Платформенная асимметрия (Windows привилегии на symlink, APFS/NFD, POSIX rename) | capability-probe D3a до написания фикстур; факты из CI-TRX через владельца |
| Слабая модель в security-коде | `deepseek-v4.1-flash` только при утверждённом контракте + сильное кросс-модельное ревью + полный gate (каталог §1) |
| Разрастание шага («проглотить пирог») | allowlist 1 production-файл + 1 test-файл; третий файл → деление шага |
| Невоспроизводимые CI-факты (логи закрыты) | все платформенные утверждения опираются на TRX, прочитанный владельцем, или на локальный замер |

## 8. Бюджетная дисциплина

```text
Одна сессия = 1–2 микрошага (исполнитель + ревью + верификация + doc-tail).
Субагентам выдаются только: D1 (design), D2b, D3c (security-исполнение), ревью production-диффов.
Джунам: D3a, D4a, D4c (черновики doc-tail). Мидлам: D2a, D3b, D4b.
Тимлид сам: D0, D5, приёмка, доводка, журнал, spec-pack'и.
Spec-pack короткий (правило экономии 6): allowlist, точные якоря, целевой код/поведение, DoD,
команды проверки — без пересказа дизайна (ссылка на раздел отчёта D1).
Не запускать детей «на всякий случай» и не переверифицировать то, что уже проверено на этом SHA.
```

## 9. Первый выдаваемый пакет (после утверждения плана)

```text
D1 → deepseek-v4-pro (read-only, STRONG_ONLY): tasks/D_SEC003_PATH_TRUST.md §D1 + §2 настоящего
      плана (факты и предварительный вывод тимлида) + ACCEPTANCE_D §D1 + каталог 04_MODEL_ROUTING
      (ограничения) + якоря кода из §2. Deliverable: tasks/D1_SEC003_DESIGN_REPORT.md.
      Ограничения: production/тесты не менять, коммитов не создавать, P/Invoke не предлагать как
      данность, на механизм публикации фазы B опираться (не строить второй).
```
