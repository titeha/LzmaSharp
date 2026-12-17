# D0 — baseline фазы D (SEC-003)

Дата: 2026-10-23. Автор: тимлид `qwen3.8-max`. Шаг выполнен без субагентов (тривиальный).

```text
Ветка:            fix/sec003-path-trust (создана от main)
Точка ветвления:  96defd7 «Возможность: транзакционное извлечение и создание архивов (SEC-001,
                  SEC-002) — слияние ветки fix/sec002-multivolume-transaction в main (A12)»
main:             96defd7 = github = gitflic (сверено git ls-remote)
Опубликовано:     Ti-Soft.LzmaSharp 1.1.0 (nuget.org flat-container содержит 1.1.0, страница
                  пакета HTTP 200, GitHub Release core/1.1.0 с bom.json/.nupkg/.snupkg)
Worktree:         CLEAN, git diff --check чисто
Хост:             Windows 11 Pro 10.0.28000 (x64), SDK 10.0.112 при global.json 10.0.101
```

## Baseline тестов (НЕ перезапускался на D0 — обоснование)

Дерево `main` (96defd7) байт-идентично дереву `7988afa` (проверено: `git diff --numstat
7988afa 96defd7` пуст), а на `7988afa` прогон уже выполнялся в этой же сессии:

```text
Lzma.Core.Tests:  1775 passed / 1 skipped / 1776 total
Lzma.Ui.Tests:    239 passed / 0 failed / 0 skipped
Build Release:    0 ошибок; 62 предупреждения в Lzma.Core (67 на полном дереве = 62 Core + 5 UI/тесты)
CI на main:       run 39996998662 — все три job'а success (ubuntu/windows/macos)
CI на 7988afa:    run 39992392160 — все три job'а success
```

Повторный прогон на том же содержимом кода не выполнялся по правилу экономии 8 (не
переверифицировать то, что уже проверено в этом же состоянии репозитория). Первый обязательный
полный прогон — после D2a (первый шаг, добавляющий тесты).

## Ограничение диагностики (учесть на всех шагах фазы)

Логи job'ов и TRX-артефакты CI анонимно недоступны (403; веб-UI — «Sign in to view logs»).
Поэтому платформенные факты по ubuntu/macos берём ТОЛЬКО из TRX, прочитанного владельцем
(прецедент: macOS capability-probe, 2026-10-20), либо из локального замера на Windows.
Изобретать числа тестов и причины пропусков запрещено.

## Готовность к D1

- План фазы: `tasks/D_MICROSTEP_PLAN.md` (утверждён владельцем 2026-10-23).
- Решения владельца по стоп-точке 1 получены ЗАРАНЕЕ: профиль A закрываем полностью,
  профиль B — частично, **P/Invoke = НЕТ (остаёмся 100% managed)**, приватный staging-root
  отложен до D4b, ограничение B заявляем честно.
- Spec-pack D1: `tasks/D1_SPEC_PACK.md`. Исполнитель: `deepseek-v4-pro` (класс strong/senior),
  read-only по production и тестам, единственный разрешённый файл для записи — отчёт.
