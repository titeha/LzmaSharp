# D5 — финальный gate фазы D (SEC-003, path trust)

Дата: 2026-10-23. Автор: тимлид `qwen3.8-max`. Ветка: `fix/sec003-path-trust` (от `main` = `96defd70`).
HEAD на момент gate: `c7e4a1f`. Основание: `tasks/D_SEC003_PATH_TRUST.md`, `acceptance/ACCEPTANCE_D.md`,
`tasks/D_MICROSTEP_PLAN.md`, `tasks/D1_ADDENDUM_THREAT_MODEL.md`.

## 1. Состав выполненных шагов

| Шаг | Коммит | Исполнитель | Результат |
|---|---|---|---|
| D0 ветка + baseline | — (ветка от 96defd70) | тимлид | `.agent/reports/D0_BASELINE.md` |
| D1 design (read-only) | — | `deepseek-v4-pro` (worker, fresh) | `tasks/D1_SEC003_DESIGN_REPORT.md`, 541 строка, 6 разделов |
| D1-addendum threat model + факты по докам | — | `qwen3.7-plus` (части 1,3) + тимлид (часть 2: `mslearn` CLI) | `tasks/D1_ADDENDUM_THREAT_MODEL.md`, 278+ строк |
| D2a characterization + probe `File.Move` | `2d8d6bd` | `qwen3.7-plus` | `Platform/PublishRaceAndMoveProbe.Tests.cs` |
| D2b fix диагностики гонки | — | — | ОТМЕНЁН владельцем (см. §3, отклонение) |
| D3a capability-probe ссылок | `caff8f1` | `qwen3.8-flash` | `Platform/ReparsePointCapabilityProbe.Tests.cs` |
| D3b RED PATH-01/PATH-02 | `5fffb16` | `qwen3.7-plus` | `ExtractThroughReparseParent.Tests.cs`, настоящий RED |
| D3c-1 хелпер + ZIP | `f3a7ad4` | `deepseek-v4-pro` | `HasReparsePointOnPath` (+79) и подключение (+6) |
| D3c-2 подключение в 7z | `ea076dd` | тимлид (wiring-only) | +9 |
| Ревью D3c | — | `deepseek-v4-pro` (reviewer, read-only) | APPROVE_WITH_COMMENTS: 0 BLOCKING / 1 MAJOR / 5 MINOR |
| Fix MAJOR-1 (fail-closed) + MINOR-2 | `a8c2247` | тимлид | 32/10 в `SafeExtraction.cs` |
| D4a fixtures назначения | `bf4ed8a` | `qwen3.7-plus` | `Platform/DestinationCapabilityFixtures.Tests.cs`, 4 теста |
| Doc-tail'и | `b1ed2ea`, `7990f7e`, `c7e4a1f` | джун + тимлид | SDL, TESTS_PLAN, CWS (≤3 файлов на хвост) |

## 2. Платформенная матрица (факты, не оценки)

```text
Локально (Windows 11 Pro 10.0.28000 x64, SDK 10.0.112 при global.json 10.0.101, Release):
  Lzma.Core.Tests  1785 passed / 5 skipped / 1790 total / 0 failed
  Lzma.Ui.Tests    239 passed / 0 failed / 0 skipped
  Build            0 ошибок / 62 предупреждения в Lzma.Core (= baseline; 67 на полном дереве)
CI (публичный API runs/jobs; логи и TRX анонимно — 403, TRX читал владелец):
  40204664877 (caff8f1) — ubuntu/windows/macos success
  40210389162 (ea076dd) — success (symlink-сценарии SEC-003 выполнились на ubuntu и macos)
  40214264356 (b1ed2ea) — success
  40217923440 (7990f7e) — success (после fail-closed фикса)
  40219674655 (bf4ed8a) — success; TRX: ubuntu 1760 passed / 28 skipped, macos 1759 / 29 (всего 1788)
  40222055063 (c7e4a1f) — success
Push каждого коммита сверен отдельным git ls-remote по обоим remote (github.com и gitflic.ru).
```

## 3. Сверка с `acceptance/ACCEPTANCE_D.md`

Общие пункты (на каждом шаге):
- [x] Allowlist соблюдён; `git diff --check` чист; попутных правок нет (проверялось на каждом шаге).
- [x] Лексическая валидация не ослаблена: `…ExtractUnsafePath`, `…WindowsReservedNames`,
      `…WindowsInvalidCharacters`, `…WindowsCaseCollision`, `…ExtractDuplicateOutputPaths` зелёные
      БЕЗ изменения assert.
- [x] Обычные назначения продолжают работать (полные прогоны Core+UI зелёные; позитивный контроль
      в D3a/D4a и существующие интеграционные тесты).
- [x] Платформенно-зависимые тесты с capability-probe; skip только видимый и с причиной
      (`Assert.Skip` 19 в D4a, 17 в D3a, 12 в PlatformCapabilityProbe); тихих `return` нет.
- [x] Формулировок «symlink-safe» / «защита от TOCTOU обеспечена» в отчётах и docs нет
      (grep по добавленным строкам — 0 совпадений).
- [x] Полный gate зелёный; предупреждений не больше baseline.

D1: [x] 6 разделов; [x] профили выбраны (A полностью, B частично, C/D — вне); [x] матрица
«механизм → ОС → закрывает → остаётся» для всех пяти механизмов; [x] ограничение «100% managed»
учтено, P/Invoke вынесен как решение владельца (владелец: НЕТ); [x] утверждения об API со ссылками
(проверены тимлидом через `mslearn`); [x] план D2…D4 с критериями; [x] прямо написано, что остаётся
при профиле B; [x] production/тесты не изменены; [x] шаг остановлен для решения владельца.

D2: **ОТКЛОНЕНИЕ, утверждённое владельцем.** Детерминированный RED именно окна
«проверка существования → публикация» не получен: без production-seam (SEAM-1, отложен)
воспроизвести его невозможно, а `IProgress`-колбэк срабатывает до проверки текущего элемента
(измерено в D2a: сценарий сводится к обычному конфликту → документированный `InvalidData`).
Вместо RED выполнено измерение свойства, которое действительно важно для сохранности данных:
`File.Move(…, overwrite: false)` НЕ заменяет цель молча ни на одной из трёх ОС (probe в CI).
Шаг D2b отменён решением владельца 2026-10-23; остаток — только диагностический
(`IOError`/`InternalError` вместо `InvalidData`), записан в SDL и реестр. `overwrite: true` не менялся.

D3: [x] RED PATH-01 (symlink) и PATH-02 (junction) с внешним sentinel и побайтовой проверкой —
      до фикса оба junction-теста падали с фактом появления файла вне root; после фикса зелёные;
      symlink-сценарии выполнены на ubuntu и macos (на Windows — видимый skip: нет привилегии
      `SeCreateSymbolicLink`); [x] capability-probe с явной причиной skip; [x] фикс не отвергает
      легитимные назначения (обычный каталог — все прежние тесты зелёные); [x] число syscall
      обосновано кэшем `HashSet` на операцию; [x] в отчётах прямо указано, что гонка
      «проверка → открытие» остаётся.

D4: [x] Профиль staging-root — ОТЛОЖЕН владельцем, реализация не выполнялась (второй механизм
      публикации не появился); [~] fixtures добавлены частично и без дублирования: Unicode-алиасы
      (NFC/NFD) и каталог без права записи — в D4a; case-sensitivity тома, длинные пути, locked file —
      уже покрыты `PlatformCapabilityProbe`, `ZipExtractPathLength`, `SevenZipExtractTransactional`;
      относительные пути и смена CWD — НЕ покрыты сознательно (`Directory.CurrentDirectory` —
      состояние процесса, ломает параллельные тесты); [x] прогнаны на Windows, Linux и macOS,
      результаты приложены (числа и TRX-факты в §2); [x] документация обновлена docs-only коммитами;
      [x] запрещённых формулировок нет; [x] полный gate зелёный на всех трёх ОС.

Doc-tail: [x] после каждого содержательного шага, отдельным коммитом, ≤3 Markdown-файлов;
      [x] CWS обновлён (front matter, разделы, §3 и §6 приведены к факту на D5);
      [x] статус SEC-003 в `SECURITY_REMEDIATION_PLAN.md` изменён только при наличии блокирующей
      production-регрессии на том же SHA (`ExtractThroughReparseParent` на `ea076dd` и далее);
      [x] исторические `STAGE*_STATUS.md` не переписывались (добавлена одна пометка ранее);
      [x] числа тестов взяты из фактических прогонов, а не выдуманы.

## 4. Остатки и ограничения (полный список на момент gate)

1. Окно TOCTOU «проверка → открытие»: ссылки, созданные после проверки, не обнаруживаются.
   Без P/Invoke (решение владельца) недоступны handle-anchored доступ и no-follow флаги →
   профиль B закрыт частично. Единственная мера без P/Invoke — приватный staging-root (D4b), отложен.
2. Диагностический остаток: при появлении файла в окне публикации результат `IOError` (ZIP) /
   `InternalError` (7z) вместо `InvalidData`. Данные не теряются (измерено). D2b отменён до SEAM-1.
3. Mount point общим флагом `ReparsePoint` не обнаруживается (обычный каталог без флага);
   монтирование требует привилегий и лежит вне модели угроз.
4. Ложные отказы возможны на легитимных reparse-объектах не-ссылочной природы
   (placeholder'ы облачных дисков на Windows) — следствие решения «общий флаг без различения типов».
5. Root, указанный пользователем как ссылка, не отвергается (by design); компоненты выше root
   не проверяются.
6. Unicode-нормализация имён (NFC/NFD) — known limitation вне scope SEC-003 (решение владельца
   2026-10-23): на Windows/Linux имена в разных нормализациях различаются (возможны два визуально
   одинаковых файла), на macOS конфликт обнаруживается. Кросс-платформенная эквивалентность
   имён не заявляется.
7. Тестовые пробелы (MINOR-5 ревью, приняты как долг): промежуточный компонент-ссылка,
   элемент-каталог сквозь ссылку, частичное извлечение (`selected`), пустые файлы и solid-folder 7z.
8. Не покрыто в фазе D: смена CWD и относительные пути назначения (сознательно — состояние
   процесса ломает параллельные тесты), POSIX `chmod 000` (требует внешнего процесса или P/Invoke),
   хост с `LongPathsEnabled=0` и UNC-пути.
9. Профили C (враждебный вызывающий код) и D (crash/power loss) фазой D не закрывались.
10. Кросс-семейное ревью проводилось для production-диффов D3c; дифф `a8c2247` (fail-closed)
    и тестовые шаги отдельного ревью не проходили — приняты тимлидом по фактам.

## 5. Вердикт

Фаза D выполнена в утверждённом владельцем объёме. SEC-003 переводится в статус
**«частично закрыт»** с точной формулировкой в реестре `docs/plans/SECURITY_REMEDIATION_PLAN.md`:
профиль A закрыт; профиль B закрыт частично — заранее созданные symlink/junction в цепочке пути
назначения отклоняются до первой записи (блокирующие регрессии RED→GREEN на трёх ОС); остаток —
окно TOCTOU и ограничения из §4. Заявлять «защиту от TOCTOU» или «symlink-safe» по-прежнему запрещено.

Ветка готова к merge в `main` и к релизу **1.2.0** (minor: поведение по умолчанию изменено —
извлечение в назначение со ссылкой в цепочке теперь отклоняется; публичный API не менялся,
новых значений enum нет). Для релиза осталось: строка про обнаружение ссылок и честные границы
в `<Description>` пакета, релизные ноты, merge и тег `core/1.2.0`.
