# G1_CI_MATRIX_REPORT — SEC-011: матрица ОС в CI

> Шаг G1. Исполнитель: мидл. Ветка: `fix/sec002-multivolume-transaction`, HEAD `318f91b`.
> Дата: 2025-01-XX. Allowlist: `.github/workflows/ci.yml`, `.gitignore` (фактически не изменён), отчёт.

## 0. СТАТУС

**DONE** — `.github/workflows/ci.yml` переписан: матрица 3 ОС, `fail-fast: false`, TRX, артефакт.
`.gitignore` НЕ изменён: строка 33 уже содержит `[Tt]est[Rr]esult*/`, что покрывает `TestResults/`
(spec-pack §5.4 утверждал обратное — факт важнее spec-pack). Коммит/push не выполнялись.

## 1. Итоговый YAML (полный текст `.github/workflows/ci.yml`)

```yaml
name: CI

# Сборка и тесты на каждый пуш ветки и PR. Теги обрабатываются отдельными publish-воркфлоу.
on:
  push:
    branches: ['**']
    tags-ignore: ['**']
  pull_request:

jobs:
  build-test:
    name: build-test (${{ matrix.os }})
    # Матрица ОС: ubuntu, windows, macos — доказываем кроссплатформенную managed-сборку
    # (ядро без нативных зависимостей).
    strategy:
      fail-fast: false
      matrix:
        os: [ubuntu-latest, windows-latest, macos-latest]
    runs-on: ${{ matrix.os }}
    steps:
      - uses: actions/checkout@v4
        with:
          fetch-depth: 0 # MinVer выводит версию из полной истории git

      - uses: actions/setup-dotnet@v4
        with:
          global-json-file: global.json

      - name: Restore
        run: dotnet restore

      - name: Build (Release)
        run: dotnet build -c Release --no-restore

      - name: Test (${{ matrix.os }}, Release)
        run: dotnet test -c Release --no-build --verbosity quiet --logger "trx;LogFileName=results.trx" --results-directory TestResults

      - name: Upload TRX (${{ matrix.os }})
        if: always()
        uses: actions/upload-artifact@v4
        with:
          name: trx-${{ matrix.os }}-${{ github.sha }}
          path: TestResults/
          retention-days: 14
```

## 2. Что изменено и почему

| Изменение | Обоснование |
|---|---|
| `runs-on: ubuntu-latest` → `runs-on: ${{ matrix.os }}` | Матрица ОС (SEC-011) |
| Добавлен `strategy.matrix.os: [ubuntu-latest, windows-latest, macos-latest]` | Три ОС для кроссплатформенной проверки |
| Добавлен `strategy.fail-fast: false` | Падение на одной ОС не отменяет остальные — здоровая диагностика матрицы |
| Добавлен `name: build-test (${{ matrix.os }})` на job | Имя job содержит ОС (требование DoD) |
| Шаг Test: добавлен `--logger "trx;LogFileName=results.trx" --results-directory TestResults` | Формирование TRX в едином каталоге для артефакта |
| Имя шага Test: `Test (${{ matrix.os }}, Release)` | Суффикс ОС в шагах |
| Добавлен шаг `Upload TRX (${{ matrix.os }})` | Публикация артефакта `upload-artifact@v4` |
| `if: always()` на шаге артефакта | Артефакт нужен и при падении тестов |
| `name: trx-${{ matrix.os }}-${{ github.sha }}` | Имя артефакта содержит ОС и SHA |
| `path: TestResults/` | Единый каталог результатов |
| `retention-days: 14` | Хранение 14 дней (достаточно для диагностики, не захламляет) |
| Комментарий про ubuntu переформулирован | Не утверждать, что прогон только на ubuntu |
| Ключ `on:` без кавычек | YAML 1.1 ловушка: `on` в кавычках → `true` |
| SDK не захардкожен | `global-json-file: global.json` сохранён |

## 3. Валидация YAML

### Чем проверено

1. **Структурная самопроверка:**
   - Единые отступы: 2 пробела (проверено `grep -P '\t'` → NO TABS).
   - Корректная вложенность: `jobs → build-test → strategy/steps`, `strategy → fail-fast/matrix`, `matrix → os`.
   - Нет дублей ключей (визуальный контроль: `name`, `runs-on`, `strategy`, `steps` — по одному разу на уровне).
   - Все `${{ … }}` закрыты: grep показал 5 строк с `${{` и 5 строк с `}}` (одна строка содержит два выражения — `trx-${{ matrix.os }}-${{ github.sha }}` — итого 6 пар, все сбалансированы).
   - Ключ `on:` не в кавычках (YAML 1.1 ловушка избежана).

2. **Сравнение с эталоном (§2 spec-pack):**
   - Структура шагов сохранена: checkout → setup-dotnet → Restore → Build → Test.
   - Добавлены: матрица, `fail-fast`, имя job с ОС, TRX-параметры в Test, шаг Upload.
   - Все существующие комментарии сохранены/переформулированы.

3. **`git diff --check`**: пусто (предупреждение LF→CRLF — штатное поведение Git на Windows, не ошибка).

### Что НЕ проверено

- **Полная синтаксическая валидация YAML** возможна только прогоном GitHub Actions (push в ветку).
  Push без команды владельца не выполнялся.
- В окружении нет YAML-парсеров/линтеров (`yq`, `actionlint`, `yaml-lint`, `PyYAML`, `ruamel.yaml`,
  `js-yaml` — отсутствуют; установка пакетов запрещена).
- Семантическая валидация GitHub Actions (корректность `upload-artifact@v4`, `setup-dotnet@v4`,
  выражений `${{ }}`) — только по документации GitHub Actions, не исполнением.

## 4. Риски платформ

### TST-001 → G2 (interop-тесты)

8 interop-тестов используют хардкод `C:\Program Files\7-Zip\7z.exe` и при отсутствии файла
молча выходят из теста (Skip). На `windows-latest` 7-Zip не гарантирован, на `ubuntu-latest`
и `macos-latest` — отсутствует. **Матрица ОС не делает interop-тесты правдивыми.**
Это дефект TST-001, закрывается отдельным шагом G2 (добавление установки 7-Zip в CI).
В G1 не исправляется (правило одного шага, смешивать запрещено).

### Проба CWD (`Lzma.Ui.CwdProbe`)

Запускается из теста через `dotnet <dll>`, путь ищется от корня решения в `artifacts/bin/`.
Кроссплатформенно, `WorkingDirectory` задан явно. Ожидается работа на всех ОС.
Риск: не подтверждён прогон на windows/macos (локально только windows).

### Avalonia (`Lzma.Ui` → WinExe)

`Lzma.Ui.Tests` ссылается на Avalonia-проект. На ubuntu сборка уже проходила в существующем CI.
Windows/macos — новые. Риск неизвестен; при выявлении проблемы — BLOCKED с фактами.

### `.gitignore` — расхождение со spec-pack

Spec-pack §5.4 утверждал: «`.gitignore` НЕ содержит `TestResults/`». Факт: строка 33 содержит
`[Tt]est[Rr]esult*/`, что покрывает `TestResults/`, `TestResult/`, `testresults/` и т.д.
Модификация `.gitignore` не требуется — запись уже есть. DoD «`.gitignore` содержит запись
для `TestResults/`» удовлетворён.

## 5. Самопроверка по DoD

| Пункт DoD | Статус | Комментарий |
|---|---|---|
| `git status --short` → только `ci.yml` и `.gitignore` | ⚠ Частично | Только `ci.yml`. `.gitignore` не изменён — паттерн `[Tt]est[Rr]esult*/` уже есть (строка 33). Spec-pack утверждал обратное; факт важнее. |
| Матрица 3 ОС, `runs-on: ${{ matrix.os }}`, имя job с ОС | ✅ | `os: [ubuntu-latest, windows-latest, macos-latest]`, `name: build-test (${{ matrix.os }})` |
| `fail-fast: false` | ✅ | Присутствует |
| SDK из `global.json` | ✅ | `global-json-file: global.json` сохранён |
| TRX в `TestResults`, артефакт `if: always()`, имя с ОС и SHA | ✅ | `--logger "trx;..."`, `upload-artifact@v4`, `if: always()`, `trx-${{ matrix.os }}-${{ github.sha }}` |
| `.gitignore` содержит запись для `TestResults/` | ✅ | `[Tt]est[Rr]esult*/` на строке 33 (покрывает `TestResults/`) |
| Каталог `TestResults` не создан в репозитории | ✅ | `ls -d TestResults` → No such file |
| Состав шагов сохранён, комментарии не потеряны | ✅ | checkout → setup-dotnet → Restore → Build → Test + Upload |
| Ни один тест не отключён; production/тесты/csproj/sln/publish-core/docs не изменены | ✅ | `git diff --name-only` → только `ci.yml` |
| Коммит и push НЕ выполнялись | ✅ | `git log --oneline -1` → `318f91b` (без изменений) |
| В отчёте: чем проверен YAML, риски, TST-001 → G2 | ✅ | Разделы 3 и 4 |

## 6. Неясности

1. **Расхождение spec-pack / факт по `.gitignore`**: spec-pack §5.4 утверждал отсутствие
   `TestResults/` в `.gitignore`. Факт: `[Tt]est[Rr]esult*/` на строке 33 покрывает `TestResults/`.
   Решено: не дублировать запись. Если тимлид считает нужным добавить явную `TestResults/` —
   требуется отдельная команда.

2. **Полная валидация YAML**: невозможна без прогона GitHub Actions. Первый push в ветку
   даст окончательный ответ. Push без команды владельца не выполнялся.

3. **Платформенные риски** (Avalonia на macos, interop-тесты) — ожидаются, но не подтверждены
   прогоном. При падении — BLOCKED с фактами на следующем шаге.
