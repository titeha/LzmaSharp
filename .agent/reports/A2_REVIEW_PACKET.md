# Пакет для независимого ревью диффа шага A2 (F3 / AUD-005, RED-тест)

> Сформирован родителем 2026-10-13. Ревьюер должен быть **кросс-модельным** к исполнителю
> (исполнитель A2 — `qwen3.8-max` в родительском контексте; допустимые ревьюеры:
> `deepseek/deepseek-v4-pro`, `qwen-token-plan-individual/qwen3.7-max`, либо внешний R3).
> Ревьюер не пишет код и не правит файлы; результат — VERDICT + находки.

## 1. Состояние репозитория

```text
Ветка:            fix/sec002-multivolume-transaction
Последний commit: 0690945 «Док: зафиксировать дизайн F3 (frozen path identity) и обновить
                  контрольную точку» (doc-tail шага A1)
Рабочая копия:    ГРЯЗНАЯ — незакоммиченные изменения шага A2 (коммит только по команде владельца)
Production-фикс:  НЕ внесён (это шаг A3). Тест намеренно красный (RED).
```

## 2. Состав диффа

Команды для получения диффа:

```bash
git log --oneline -2
git status --short
git diff --stat
git diff src/Lzma.Ui/Lzma.Ui.csproj LzmaSharp.sln tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
cat tests/Lzma.Ui.CwdProbe/Lzma.Ui.CwdProbe.csproj tests/Lzma.Ui.CwdProbe/Program.cs
git diff docs/TESTS_PLAN.md docs/plans/CURRENT_WORK_STATE.md
```

Фактический состав (проверено):

```text
 LzmaSharp.sln                               |  15 ++   (проект пробы + конфигурации)
 docs/TESTS_PLAN.md                          |  15 ++   (doc-tail: раздел CWD-сценариев)
 docs/plans/CURRENT_WORK_STATE.md            |  19 ++-  (doc-tail: статус A2, next_task → A3)
 src/Lzma.Ui/Lzma.Ui.csproj                  |   1 +   (ровно одна строка InternalsVisibleTo)
 tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs | 203 +++  (тест + 3 private helper + using)
 5 files changed, 250 insertions(+), 3 deletions(-)
Новые файлы: tests/Lzma.Ui.CwdProbe/Lzma.Ui.CwdProbe.csproj (23 строки),
             tests/Lzma.Ui.CwdProbe/Program.cs (55 строк)
```

## 3. Нормативная база

- `docs/plans/F3_PATH_IDENTITY_DESIGN.md` — утверждённый дизайн (tracked).
- `.agent/plans/security-remediation-2026-09-30/tasks/A2_F3_red.md` — задание шага и allowlist
  (обновлён под решения F3-Q4 = H2, F3-Q4a, F3-Q5).
- `.agent/plans/security-remediation-2026-09-30/review/REVIEWER_F3.md` — критерии ревью
  (для диффа A2 профильны пункты 4, 6, 7 и «Проверить обязательно» в целом).
- `.agent/plans/security-remediation-2026-09-30/acceptance/ACCEPTANCE_A.md` §A2 — чек-лист приёмки.
- `.agent/reports/A1R_F3_DESIGN_REVIEW.md` — ревью дизайна (APPROVE_WITH_COMMENTS).

## 4. Проверить обязательно

1. **RED по целевой причине.** Тест падает из-за validate/use inconsistency, а не из-за
   setup/compile/инъекции. Фактический RED (после уточнения сценария тимлидом 2026-10-13):
   `Assert.Equal() Failure: Strings differ — Expected: "A1", Actual: "B1"`, то есть том
   опубликован по абсолютному назначению, но **из sentinel-файла непроверенного каталога**;
   `exit=0`, `commit=ok`, `cwd-before-validation=…\validated`, `cwd-before-commit=…\switched`.

   Уточнение сценария (важно для ревью): `destinationBasePath` в тесте — **абсолютный** путь
   в проверенном каталоге, относительными остались только staged-пути. Причина: решением
   **F3-Q3** destination-сторона в фиксе не замораживается, поэтому относительный
   `destinationBasePath` требовал бы свойств, которых вариант B не даёт, и тест остался бы
   красным после корректного фикса. Правка внесена в `tasks/A2_F3_red.md`
   («Фактическая реализация») и в XML-doc теста.
2. **Изоляция CWD.** `Environment.CurrentDirectory`/`Directory.SetCurrentDirectory` не вызываются
   в процессе тест-раннера: только в `tests/Lzma.Ui.CwdProbe/Program.cs`. Проверить grep-ом:
   `grep -rn "CurrentDirectory" tests/Lzma.Ui.Tests/ src/Lzma.Ui/` → в тест-файле только чтение
   через вывод пробы, установка — только в пробе.
3. **Инварианты проверяются по фактической ФС**, а не по сообщениям production-кода:
   байты опубликованного тома, наличие/байты sentinel, отсутствие staged-тома после переноса,
   отсутствие `*.bak`, отсутствие публикации в непроверенном каталоге. Не assert-only и не
   self-referential.
4. **Production-изменений нет**, кроме одной строки `<InternalsVisibleTo
   Include="Lzma.Ui.CwdProbe" />` в `src/Lzma.Ui/Lzma.Ui.csproj` (разрешено F3-Q4 = H2).
   Проверить дифф csproj: ровно одна добавленная строка, `OutputType`/`TargetFramework`/пакеты
   не изменены.
5. **Отсутствие тихого skip.** Если сборка пробы не найдена, тест падает с сообщением и перечнем
   проверенных путей (см. отклонение в §6). Тихий `return`/«зелёный без проверки» невозможен.
6. **Cleanup.** Временные каталоги удаляются в `finally`; тест не оставляет артефактов в `%TEMP%`
   (исполнитель проверил: 0 остатков `lzmasharp-f3-cwd-*`).
7. **Allowlist соблюдён**: изменены только файлы из §2; `src/Lzma.Ui/Services/*.cs` не тронут.
8. **Совместимость**: остальные тесты не затронуты — `Lzma.Ui.Tests` 221: 220 passed / 1 failed
   (наш RED); `Lzma.Core.Tests` 1699 passed / 0 failed.
9. **Doc-tail** (`06_DOC_SYNC_RULE.md`): `docs/TESTS_PLAN.md` и `docs/plans/CURRENT_WORK_STATE.md`
   соответствуют фактическому состоянию; числа взяты из фактического прогона; явно оговорено,
   что до A3 полный прогон UI-тестов не зелёный; запрещённых формулировок нет.
10. **Соответствие решениям владельца**: F3-Q1 = B (тест различает base и целевое поведение B),
    F3-Q4 = H2 (проект пробы + одна строка InternalsVisibleTo), F3-Q4a (проба в sln и CI;
    поведение при отсутствии сборки — см. отклонение), F3-Q5 (in-process seam-тест НЕ добавлялся).

## 5. Как воспроизвести проверки

```bash
dotnet build LzmaSharp.sln -c Release                 # ожидание: 0 ошибок
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~SetVolumes_RelativePaths_UseFrozenValidatedPathIdentity"
                                                      # ожидание: FAIL на инварианте И1, exit=0 в evidence
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
                                                      # ожидание: 220 passed / 1 failed
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
                                                      # ожидание: 1699 passed / 0 failed
git diff --check                                      # ожидание: пусто
```

Примечание: решение собирается с `UseArtifactsOutput=true` (`Directory.Build.props`), поэтому
сборки лежат в `artifacts/bin/<Project>/<configuration>/`, а не в `bin/<Config>/net10.0/`.

## 6. Отклонение от утверждённого решения (требует оценки ревьюера и владельца)

F3-Q4a предусматривал «capability-probe **skip** с явной причиной». Фактически реализован
**fail-fast**: при отсутствии сборки пробы тест падает с `FileNotFoundException`, сообщением
и перечнем проверенных путей.

Причина: в `xUnit 2.9.3` (версия в `tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj:13`) динамического
skip нет — `Assert.Skip` появился в xUnit v3, а пакет `Xunit.SkippableFact` означает новую
зависимость и правку `tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj`, что вне allowlist шага A2.

Оценка исполнителя: fail-fast строже skip — ложно-зелёный результат невозможен. Отклонение
зафиксировано в журнале `02_ROADMAP.md` §7 и в `docs/TESTS_PLAN.md`.
Вопрос ревьюеру: приемлемо ли это отклонение, или требуется именно skip (тогда нужно решение
владельца о новой зависимости и расширении allowlist).

## 7. Формат ответа ревьюера

```text
VERDICT: APPROVE | APPROVE_WITH_COMMENTS | REJECT
Находки: BLOCKING / MAJOR / MINOR / NIT — по каждой: файл:строка, суть, доказательство
EVIDENCE: фактически выполненные команды и ключевые строки вывода
Вывод по отклонению (§6): приемлемо / требует skip
Готовность A2 к A3: да / нет (что исправить)
```

Блокирующими считаются: RED не по целевой причине; изменение CWD в процессе раннера;
assert-only/self-referential проверки; production-изменения сверх одной строки
`InternalsVisibleTo`; тихий skip; нарушение allowlist.
