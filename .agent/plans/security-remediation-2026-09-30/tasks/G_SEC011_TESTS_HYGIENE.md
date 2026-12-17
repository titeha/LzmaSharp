# Фаза G — SEC-011, правдивость тестов, AUD-001/002/003/007, гигиена, документация

> **Ветка фазы:** отдельные ветки на каждый шаг (`ci/os-matrix`, `tests/interop-truth`,
> `fix/aud002-cancellation`, `fix/aud003-root-scope`, `perf/aud007-collisions`,
> `chore/hygiene`, `docs/honesty`). Каждый шаг — отдельный commit; **не смешивать** CI, код
> и документацию в одном коммите.
> **Основание:** `01_AUDIT_SUMMARY.md` §3 (SEC-011, AUD-001/002/003/007), §4 (DOC-001..004),
> `03_TEST_QUALITY.md` §3 (TST-001..004), §1 (CFG-001, HY-001, xUnit1031).
> **Приёмка:** `acceptance/ACCEPTANCE_G.md`. **Ревью:** `review/REVIEWER_CI_TESTS.md`.

## Обязательный doc-tail каждого шага

Решение владельца 2026-10-12: **после каждого шага** документация проекта
(`docs/**`, `README.md`, `src/Lzma.Core/README.md`, `<Description>` в
`src/Lzma.Core/Lzma.Core.csproj`, XML-комментарии затронутых членов API) приводится в
соответствие с фактическим состоянием. Норматив, карта документов и чек-лист —
`06_DOC_SYNC_RULE.md`. Doc-tail выполняется тем же исполнителем, проверяется тем же
ревьюером и коммитится **отдельно** от кода (Q7 = в). Шаг без doc-tail не принимается.

## Общий контекст

```text
CI      .github/workflows/ci.yml:11–29  единственный job build-test, runs-on: ubuntu-latest,
            шаги: checkout@v4 (fetch-depth 0), setup-dotnet@v4 (global-json-file),
            restore, build -c Release, test -c Release --no-build --verbosity quiet
        .github/workflows/publish-core.yml — по тегу core/*; test Core → pack → SBOM (CycloneDX)
            → (далее публикация через NuGet OIDC trusted publishing)
        actions запинены по тегу (@v4), не по SHA; dependabot.yml отсутствует;
        нет Windows/macOS job, нет fault/security suite, нет job с 7-Zip

TST-001 8 interop-тестов с `if (!File.Exists(@"C:\Program Files\7-Zip\7z.exe")) return;`
            → в CI (ubuntu) всегда «passed», ничего не проверяя (список файлов —
            03_TEST_QUALITY.md §3)

AUD-002 src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:1056–1105 — цикл создания
            каталогов/пустых файлов БЕЗ token.ThrowIfCancellationRequested();
            :1123 — проверка токена только в цикле folder-ов; при folderCount == 0
            (архив только из каталогов/пустых файлов) цикл не выполняется → committed = true
            → операция возвращает Ok при заранее отменённом токене, создав объекты ФС.
            Аналогично :466 ( DecodeToEntries-маршрут) — проверить оба маршрута.

AUD-003 src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs:930–936 — Directory.CreateDirectory(root)
            и createdDirs.Add(root) ВЫПОЛНЯЮТСЯ ДО валидации имён (:945–1030) и вне внутреннего
            try/finally (:1053 … :1195–1213) → ранний return InvalidData из валидационных циклов
            оставляет созданный root (и новых предков) на диске.
            В ZIP-маршруте та же схема: src/Lzma.Core/Zip/ZipExtractor.cs:100–110 (создание root)
            против :88–98 (валидация путей) — проверить и выровнять.

AUD-007 src/Lzma.Ui/Services/StagedVolumeSet.cs:161–175 — вложенный цикл j внутри i:
            для каждой пары (staged, final) вызываются VolumeSpanningWriteStream.VolumePath
            и Path.GetFullPath → O(N²) построений пути.

HY-001  src/Lzma.Core/Ppmd/Ppmd7Model.cs:732 — `Span<byte> tmp = stackalloc byte[6];`
            внутри do…while (CA2014 ×2). Требуется ПРОВЕРКА (IL/поведение), а не предположение.

xUnit1031 8 мест в tests/Lzma.Ui.Tests (список — 03_TEST_QUALITY.md §3 TST-002)

CFG-001 src/Lzma.Core/Lzma.Core.csproj:4 — net8.0, тогда как Directory.Build.props задаёт
            net10.0, а UI/тесты — net10.0. Пакет NuGet собирается для net8.0 (это осознанно
            или исторически — устанавливает владелец).

DOC     docs/SDL.md:29–31 «[действует] Атомарность извлечения с откатом»;
        docs/STAGE4_UI_STATUS.md:102 «Извлечение атомарно»;
        docs/SDL.md:34–36 «[действует] Защита от переполнений размеров»;
        docs/SDL.md:43–45 «[действует] Эталонная сверка … живой интероп … в тестах»;
        docs/SDL.md:44 «[план] SBOM (CycloneDX)» — при этом publish-core.yml уже генерирует SBOM;
        запрещённые формулировки перечислены в docs/plans/04_DOCUMENTATION_AUDIT.md §4/§7
        и AGENTS.md §9.
```

---

## G1. SEC-011: OS matrix в CI

- **Допуск исполнителя:** `WEAK_OK`. **Тип:** routine (CI YAML).
- **Allowlist:** `.github/workflows/ci.yml` (один файл; при необходимости — новый
  `.github/workflows/interop.yml`, тогда G2 отдельным коммитом).

**Что сделать**

1. Превратить job `build-test` в матрицу `os: [ubuntu-latest, windows-latest, macos-latest]`
   с теми же шагами; имя job/шага должно содержать OS.
2. Зафиксировать SDK через существующий `global-json-file: global.json` (не хардкодить версию).
3. Добавить публикацию TRX как artifact (`actions/upload-artifact`) с именем, включающим OS и
   SHA; каталог `TestResults` не коммитить.
4. Если какой-то тест платформенно-зависим и падает на не-Windows (проверить заранее локально
   или первым прогоном), **не отключать его молча**: зафиксировать в отчёте как `BLOCKED`
   с причиной и передать владельцу.
5. Не менять production-код в этом коммите.

**Приёмка G1:** YAML валиден (проверить синтаксис локально доступным способом или первым
push в ветку CI); матрица из трёх ОС; TRX-artifact для каждой ОС; в отчёте — фактический
результат прогона (или явная пометка, что прогон возможен только после push, push не
выполнялся без команды владельца).

---

## G2. TST-001: правдивость interop-тестов

- **Допуск исполнителя:** `WEAK_OK` (тесты + CI). **Рекомендуется выполнять раньше B/C**:
  от него зависит доверие к остальным gate.
- **Allowlist:** 8 файлов interop-тестов (список в `03_TEST_QUALITY.md` §3) **или** один новый
  общий helper-файл в `tests/Lzma.Core.Tests/Helpers/` + правка 8 файлов;
  `.github/workflows/interop.yml` (новый) либо `ci.yml`.

**Что сделать**

1. Ввести один общий capability-probe helper (например, `SevenZipInteropProbe`):
   - ищет `7z` через env-переменную (`LZMASHARP_7Z_PATH`), затем известные пути
     (`C:\Program Files\7-Zip\7z.exe`, `7z` в PATH на Linux/macOS — пакет `p7zip-full`);
   - возвращает путь или `null` вместе с человекочитаемой причиной.
2. Заменить в 8 тестах шаблон `if (!File.Exists(sevenZip)) return;` на:
   - если probe не нашёл инструмент **и** установлен env-флаг `LZMASHARP_REQUIRE_INTEROP=1`
     → `Assert.Fail("interop capability отсутствует: <причина>")`;
   - иначе → явный динамический skip с причиной (механизм xUnit 2.9: `Assert.Skip(...)` —
     проверить доступность API в используемой версии; если недоступен, согласовать
     альтернативу с владельцем: trait + фильтр в CI, но **не** тихий `return`).
3. Добавить CI-job (Windows) с установкой 7-Zip (`choco install 7zip -y` или
   `winget install 7zip.7zip`) и `LZMASHARP_REQUIRE_INTEROP=1`; при отсутствии инструмента
   job обязан падать.
4. Отдельно (Linux-job, по желанию владельца): `p7zip-full` — но учитывать, что `p7zip`
   может не поддерживать экспериментальный GOST и часть BCJ-вариантов; такие расхождения
   фиксировать в отчёте, а не «чинить» кодеки.
5. Не менять смысл существующих interop-проверок (байты, exit code `7z t`/`e`).

**Приёмка G2:** локально (7-Zip установлен) все 8 тестов по-прежнему выполняют реальную
проверку — доказательство: вывод/лог probe и полный suite зелёный; при
`LZMASHARP_REQUIRE_INTEROP=1` и недоступном инструменте тест **падает** (продемонстрировать
в отчёте, например временно указав несуществующий `LZMASHARP_7Z_PATH`); в CI добавлен job,
требующий interop; в `docs/SDL.md` формулировка DOC-002 будет исправлена в G9 (не в этом шаге).

---

## G3. AUD-002: отмена до первой мутации и в циклах entries/directories

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`. **Allowlist:**
  `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs` + один test-файл.
  **Конфликт:** не выполнять параллельно с B5–B7 и C8 (тот же файл).

**Что сделать**

1. RED `CANCEL-01`: архив, содержащий только каталоги и пустые файлы (`folderCount == 0`),
   назначение отсутствует, токен заранее отменён → ожидать `OperationCanceledException`
   (существующая принятая семантика) и **ноль** новых файлов/каталогов на диске.
2. Дополнительно RED: отмена после создания части каталогов → созданные операцией уровни
   удалены, существовавший родитель-sentinel не тронут.
3. Fix: добавить `token.ThrowIfCancellationRequested()` до первой мутации (перед созданием
   root) и в цикле entries/directories; не менять порядок валидации (AUD-003 правится
   отдельным шагом G4 — не смешивать).
4. Сохранить существующую семантику: `OperationCanceledException` пробрасывается (в
   `ZipExtractor.ExtractCore` и в 7z-ядре есть соответствующие catch-блоки — не ломать их).

**Приёмка G3:** RED→GREEN; `SevenZipCancellation.Tests.cs`,
`SevenZipArchiveDecoderSingleEmptyDirectory/SingleEmptyFile/EmptyStreams*`,
`MainViewModelCancelTests.cs` зелёные; полный suite зелёный.

---

## G4. AUD-003: создание root после preflight и внутри cleanup-scope

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW`. **Allowlist:**
  `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs` (+ при выравнивании
  `src/Lzma.Core/Zip/ZipExtractor.cs` — но тогда это два production-файла, допустимо только
  если правка идентична по смыслу и обе покрыты одним тест-файлом; иначе — два шага)
  + один test-файл. **Конфликт:** не параллелить с B5–B7, C8, G3.

**Что сделать**

1. RED `PATH-EMPTY-01`: назначение — отсутствующий вложенный путь (`tmp/a/b/c`), архив с
   недопустимым именем записи (или дубликатом/конфликтом иерархии) → после `InvalidData`
   на диске отсутствуют **все** уровни, созданные операцией (`a`, `a/b`, `a/b/c`);
   существующий предок-sentinel не изменён.
2. Fix: перенести `Directory.CreateDirectory(root)` после чисто лексического preflight
   (валидация имён/дубликатов/иерархии) и внутрь области, на которую распространяется
   cleanup (внутренний `try/finally`), либо расширить cleanup на ранние `return`.
3. Не удалять каталоги, существовавшие до операции; не менять порядок проверок,
   влияющий на возвращаемый результат (`InvalidData` остаётся `InvalidData`).

**Приёмка G4:** RED→GREEN; `SevenZipArchiveDecoderExtractUnsafePath.Tests.cs`,
`…ExtractDuplicateOutputPaths…`, `…ExtractArchiveInternalPathConflicts…`,
`ZipExtractor.Tests.cs` («ВыходЗаПределыПапки_ОтклоняетсяИНичегоНеОстаётся») зелёные;
полный suite зелёный.

---

## G5. AUD-007: линейная проверка staged/final collisions

- **Допуск исполнителя:** `WEAK_OK` (производительность, поведение не меняется).
- **Allowlist:** `src/Lzma.Ui/Services/StagedVolumeSet.cs` +
  `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` (только characterization-тесты, если нужны).
  **Конфликт:** не параллелить с A2/A3/A6/A7/A8.

**Что сделать**

1. Сначала characterization: убедиться, что существующие 22 теста `StagedVolumeSetTests`
   покрывают duplicate/collision/empty/null/whitespace сценарии (перечислить их в отчёте).
   При пробеле — добавить characterization-тест **до** изменения кода.
2. Fix: один раз построить `HashSet<string>` нормализованных финальных путей
   (`VolumeSpanningWriteStream.VolumePath(_destinationBasePath, j)` + `Path.GetFullPath`,
   comparer `PathComparer` — тот же, что сейчас), затем для каждого staged-пути выполнять
   membership-проверку. Порядок и тексты исключений сохранить (сообщения содержат индекс и
   пути — не менять формулировки, чтобы не сломать тесты на текст).
3. Не менять контракт M6.2 (в `_manifest` сохраняются исходные строки) и не смешивать с F3
   (frozen operational paths) — если F3 уже выполнен, применить тот же frozen-набор путей.

**Приёмка G5:** все `StagedVolumeSetTests` (22 + новые characterization) зелёные без
изменения ожидаемых сообщений; `Lzma.Ui.Tests` полностью зелёный; асимптотика стала O(N)
(обоснование в отчёте: число вызовов `Path.GetFullPath` = 2N вместо N²); wall-clock assert
не добавлялся.

---

## G6. Гигиена: xUnit1031 и HY-001 (CA2014)

- **Допуск исполнителя:** `WEAK_OK`. **Отдельный коммит, без security-правок.**
- **Allowlist:** 8 файлов `tests/Lzma.Ui.Tests` (xUnit1031);
  `src/Lzma.Core/Ppmd/Ppmd7Model.cs` (CA2014) — **только после проверки**.

**Что сделать**

1. xUnit1031: заменить `.Result`/`.Wait()`/`.GetAwaiter().GetResult()` на `async Task` +
   `await` в 8 местах (список в `03_TEST_QUALITY.md` §3). Семантику тестов не менять;
   после правки прогнать `Lzma.Ui.Tests` полностью.
2. HY-001: **сначала доказать**, накапливается ли стек. Минимальный способ без написания
   production-кода: проверить IL метода на число `localloc` (например, через PowerShell +
   `System.Reflection.MethodBody.GetILAsByteArray()` и поиск опкода `FE 0F`) либо измерить
   поведение существующим тестом PPMd на большом объёме данных в потоке с уменьшенным
   стеком. Результаты приложить к отчёту.
3. Если подтверждено накопление — вынести `stackalloc byte[6]` из цикла (одна правка,
   без изменения логики). Если не подтверждено — оставить код как есть и зафиксировать вывод
   в отчёте; предупреждение можно подавить **только** отдельным решением владельца
   (не в этом шаге).
4. Не исправлять XML-doc предупреждения (CS1573/CS1570/CS1734) в этом шаге — это отдельная
   задача (по `docs/plans/04_DOCUMENTATION_AUDIT.md` §8), требующая собственного allowlist.

**Приёмка G6:** xUnit1031 = 0 предупреждений; `Lzma.Ui.Tests` 220+ зелёные; по HY-001 есть
доказательство (IL/поведение), а не предположение; число прочих предупреждений не выросло;
полный suite зелёный.

---

## G7. CFG-001: TargetFramework `Lzma.Core` (решение владельца принято: multi-target)

- **Решение владельца 2026-10-12 (Q14 = в):** multi-target `net8.0;net10.0`, если не
  используются конкретные фичи .NET 10/11; иначе — поднять планку.
  Факт-обоснование: `Lzma.Core` сейчас успешно собирается как `net8.0`
  (baseline 2026-10-12: 0 ошибок), следовательно net10-only API в коде не используются.
  Если в ходе фаз B–G понадобится net10-only API — это отдельная эскалация владельцу.
- **Допуск исполнителя:** `WEAK_OK`.
- **Allowlist:** `src/Lzma.Core/Lzma.Core.csproj` (+ при multi-target — `Directory.Build.props`),
  **отдельным коммитом** без других правок.

**Что сделать**

1. Перевести `Lzma.Core` на `<TargetFrameworks>net8.0;net10.0</TargetFrameworks>`;
   проверить, что `InternalsVisibleTo`, MinVer, `GenerateDocumentationFile` и упаковка
   (`dotnet pack`) работают для обеих TFM.
2. Прогнать полный build/test на всех TFM (тесты сейчас на net10.0 — убедиться, что
   multi-target не сломал ссылочную модель).
3. Убедиться, что NuGet-описание пакета не обещает поддержку, которая не проверена
   (правку текста — только отдельным docs-only коммитом).
4. Если multi-target оказался невозможным (конфликт MinVer/пакетирования) — вернуть
   `BLOCKED` с выводом, а не откатываться на net8.0 молча.

**Приёмка G7:** решение владельца (multi-target) зафиксировано в журнале отклонений
`02_ROADMAP.md`; build/test зелёные на всех заявленных TFM; `dotnet pack` успешен для обеих
TFM; `InternalsVisibleTo` работает; описание пакета не обещает непроверенной поддержки;
commit не содержит других правок.

---

## G8. SEC-011: SBOM, advisory, pinning

- **Допуск исполнителя:** `WEAK_OK`. **Allowlist:** `.github/workflows/*.yml`,
  `.github/dependabot.yml` (новый) — отдельный коммит.

**Что сделать**

1. Запинить actions по SHA (`actions/checkout`, `actions/setup-dotnet`,
   `actions/upload-artifact`, инструменты SBOM) с комментарием-версией; добавить
   `permissions:` с минимальными правами для каждого job (в `ci.yml` сейчас блок
   `permissions` отсутствует).
2. Добавить `dependabot.yml` (nuget + github-actions) с консервативным расписанием.
3. Добавить в CI шаг `dotnet list package --vulnerable --include-transitive` (или
   `dotnet list package --outdated` + NuGetAudit) с непустым результатом как предупреждением;
   падение job — только при подтверждённой уязвимости высокой критичности.
4. Синхронизировать `docs/SDL.md` по факту: SBOM уже генерируется в `publish-core.yml`
   (правку делать в G9 docs-only коммите, здесь — только YAML).

**Приёмка G8:** workflows валидны; pinning по SHA; минимальные permissions; dependabot
добавлен; production-код не изменён.

---

## G9. DOC-001..004: честность документации

- **Допуск исполнителя:** `WEAK_OK` (docs-only по готовому реестру).
- **Allowlist:** `docs/SDL.md`, `docs/STAGE4_UI_STATUS.md` (до 3 Markdown-файлов за шаг;
  при большем объёме — разбить на несколько docs-only коммитов).

**Что сделать**

1. `docs/SDL.md:29–31`: убрать «**[действует] Атомарность извлечения с откатом**»; заменить
   на фактическое: «откат **созданных** операцией файлов/каталогов; сохранность прежних
   файлов при `overwrite=true` — открытое ограничение SEC-001» (или на подтверждённую
   формулировку после закрытия фазы B).
2. `docs/STAGE4_UI_STATUS.md:102`: убрать «Извлечение **атомарно**»; оставить точное описание
   (валидация путей, CRC, откат созданного) и указать, что UI использует `overwrite:false`.
3. `docs/SDL.md:34–36`: «Защита от переполнений размеров» — перевести в `[частично]` с
   перечислением MET-001/RES-001/002/003 как открытых (или обновить после фазы C).
4. `docs/SDL.md:43–45`: interop — указать, что в CI job без 7-Zip interop-проверки
   не выполняются (или обновить после G2).
5. Проверить весь репозиторий на запрещённые формулировки:
   `grep -rn -E "атомарн|любого размера|работает везде|без риска|полностью безопасно" docs README.md src/*/README.md`
   и сверить каждое вхождение с фактическим состоянием; список вхожений приложить к отчёту.
6. Внутренние ссылки: проверить существование целей изменённых ссылок.
7. **HYP-002 (итог проверки):** зафиксировать в capability-матрице (после создания
   `docs/CAPABILITIES.md`) и в `README.md`/`docs/ARCHITECTURE.md`, что stream-маршрут
   `ExtractToDirectoryFromStream` **не поддерживает EncodedHeader (mhe)** и возвращает
   `NotSupported` (`SevenZipArchiveStreamReader.ReadHeader:19–23` не принимает options).
   Это capability-ограничение, а не «потеря пароля между API»; формулировать без обещаний.
8. **AUD-008 (итог проверки):** финальная сверка единой контрольной точки после A11 —
   в `docs/plans/CURRENT_WORK_STATE.md` один актуальный SHA в front matter, соответствующий
   HEAD; `next_task` отражает фактически следующий шаг; в тексте нет взаимоисключающих
   статусов; закрытые пункты (F1/F2/AUD-004/AUD-006) не числятся открытыми
   (проверить строку `:243` и раздел «Открытые hardening/preflight items»).
9. **Временные меры защиты (внешний аудит, `07_SECURITY_CONTRACT.md` §5):** документировать
   рекомендуемый профиль обработки недоверенных архивов — отдельный ограниченный процесс без
   повышенных привилегий, новый приватный каталог назначения, внешние CPU/memory/disk/time
   квоты, не распаковывать поверх единственных ценных файлов, не запускать извлечённый код
   автоматически, experimental GOST — только явный opt-in. Подавать как **рекомендации и
   смягчение последствий**, а не как исправленный unsafe-маршрут или гарантию.

**Приёмка G9:** запрещённые формулировки отсутствуют либо имеют точный scope и ссылку на
блокирующие тесты; `git diff --name-only` содержит только `.md`; ссылки валидны;
статусы SEC-00x в `docs/plans/SECURITY_REMEDIATION_PLAN.md` не объявляют закрытия без
тестов (обновление статусов — только вместе с соответствующим шагом фазы);
пункты 7–9 выполнены (HYP-002, AUD-008, временные меры) и не выданы за гарантии.

---

## G10. Interop-матрица внешнего аудита (статус `deferred` — только по решению владельца)

- **Допуск исполнителя:** `WEAK_UNDER_REVIEW` для fixture-шагов; решение о составе — **В**.
- **Allowlist:** `tests/Lzma.Core.Tests/**` (один test-файл за шаг), при необходимости
  `tests/Lzma.Core.Tests/SevenZip/TestData/**` (новые fixture) и `.github/workflows/*`
  (job с внешними инструментами).
- **Основание:** внешний аудит, `06_TEST_PLAN.md` §8 (interop matrix) — в план фаз A–F
  не входило, чтобы не потерять фиксировано отдельным шагом.

**Что сделать (по одному container/operation за шаг, только после G2)**

1. Составить матрицу по заявленным в README/container-документации сочетаниям:
   независимый producer → reader LzmaSharp и writer LzmaSharp → независимый reader.
2. ZIP: stored/Deflate, WinZip-AES AE-1 и AE-2, верный/неверный пароль, повреждённые
   tag/CRC, ZIP64 (если заявлен). Отдельно закрыть **HYP-001**: валидный AE-1 с изменённым
   CRC заголовка должен отвергаться по CRC, AE-2 — приниматься; до воспроизведения
   CRC-семантику зашифрованных членов не менять.
3. 7z: обычный/encoded/encrypted header, solid/non-solid, empty streams, частичное
   извлечение, AES, сочетания codec/filter только из проверяемой capability-матрицы.
4. Версии внешних инструментов фиксировать в отчёте; experimental GOST не выдавать за
   стандартную 7-Zip-совместимость.
5. Тесты «наш writer кормит наш reader» доказательством совместимости не считаются.

**Приёмка G10:** каждый шаг матрицы — отдельный commit и отдельный fixture; skip только
через capability-probe с явной причиной (тихий `return` запрещён); результаты внесены в
capability-матрицу (G9); HYP-001 закрыт выводом «подтверждено/не подтверждено» с fixture,
а не предположением.

**Почему `deferred`:** требует внешних инструментов и фиксированных fixture-архивов,
поэтому стартует только после G1/G2 (CI с 7-Zip) и по явной команде владельца.
