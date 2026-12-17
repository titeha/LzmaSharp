# Evidence-каталог пакета плана

Создан по решению владельца 2026-10-12 (Q8 = в). Каталог `.agent/` исключён из git
(`.git/info/exclude`), поэтому evidence не попадает в коммиты и не грязнит рабочее дерево.

## Структура

```text
.agent/evidence/<YYYY-MM-DD>_<шаг>/
    REPORT_<шаг>.md      отчёт исполнителя по форме 00_ENVIRONMENT.md §7
    diff.patch           git diff шага (для ревьюера)
    *.trx                результаты dotnet test (--logger trx)
    build.log            вывод dotnet build (с числом ошибок/предупреждений)
    test.log             вывод dotnet test (found/passed/failed/skipped)
    notes.md             заметки ревьюера/оркестратора, вердикт, замечания
```

Примеры имён каталогов: `2026-10-13_A1`, `2026-10-14_A2`, `2026-10-20_G1`.

## Обязательные поля evidence (03_TEST_QUALITY.md §7)

```text
head, branch, dirty_before, dirty_after, sdk, os,
command, exit_code, found, passed, failed, skipped, trx_files,
primary_invariant, reviewer_verdict, deferred_scope
```

Правила:

1. Числа тестов — только из фактического прогона (TRX/консоль), с указанием HEAD.
   Копировать счётчики из старых документов запрещено.
2. Нулевой discovered count, skip-only suite и `exit 0` без реально найденного проекта
   не считаются verification.
3. Targeted / UI / full suite пересекаются: их counts нельзя суммировать как число
   уникальных тестов.
4. `--no-build` допустим только после успешной сборки того же кода.
5. Для сбора baseline разрешено использовать `tools/collect_baseline.py` из внешнего
   аудита (`D:\!SURVIVE!\20260916\Temp\LzmaSharp\LzmaSharp_Audit_2026-09-23\tools\`):
   вывод — только в каталог вне репозитория, флаг `--run-tests` — явно, destructive-операций
   скрипт не выполняет.
6. Перед передачей логов/diff наружу (в т.ч. внешним ручным ревьюерам R3) проверить их на
   секреты: пароли, пути с персональными данными, токены.

## Что здесь не хранится

- Файлы плана и задания (они в `.agent/plans/security-remediation-2026-09-30/`).
- Артефакты сборки (`artifacts/`, `bin/`, `obj/`) и `TestResults` проектов — остаются на
  своих местах и в git не попадают.
- Коммиты: evidence не коммитится.
