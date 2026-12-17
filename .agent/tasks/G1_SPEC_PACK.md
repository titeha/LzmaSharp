# SPEC-PACK G1 — OS matrix в CI (SEC-011)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Шаг routine (CI YAML), production-код не затрагивается. Все факты проверены тимлидом
> на HEAD `318f91b` (2026-10-13). При расхождении факт важнее spec-pack → `BLOCKED`.

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      318f91b «Док: отразить фикс M7 …» (код M7 — d8c43e7)
Worktree:  CLEAN. Коммиты и push — ТОЛЬКО по явной команде владельца (этот шаг их не делает).
CI:        .github/workflows/ci.yml (30 строк, один job на ubuntu-latest)
           .github/workflows/publish-core.yml (NuGet trusted publishing по тегу core/*, SBOM) — НЕ ТРОГАТЬ
Сборка:    Directory.Build.props → UseArtifactsOutput=true, ArtifactsPath=$(repo)/artifacts,
           TargetFramework net10.0; SDK фиксируется global.json (10.0.101)
```

## 2. Текущее содержимое `.github/workflows/ci.yml` (факт, 30 строк)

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
    # ubuntu — заодно доказывает кроссплатформенную managed-сборку (ядро без нативных зависимостей).
    runs-on: ubuntu-latest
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

      - name: Test (Release)
        run: dotnet test -c Release --no-build --verbosity quiet
```

## 3. Allowlist (строго)

```text
.github/workflows/ci.yml   — основная правка (матрица ОС, TRX-artifact)
.gitignore                 — РОВНО одна запись для каталога результатов тестов (см. §5.4)
.agent/reports/G1_CI_MATRIX_REPORT.md — отчёт (инкрементально)
```

Обоснование расширения allowlist (решение тимлида, зафиксировано в журнале `02_ROADMAP.md` §7):
требование приёмки G1 «каталог `TestResults` не коммитить» невыполнимо без записи в `.gitignore`
— сейчас ни `TestResults/`, ни `*.trx` там не упомянуты (проверено grep). Правка `.gitignore`
минимальна и не меняет поведение кода.

Запрещено: менять production-код, тесты, csproj, sln, `publish-core.yml`, `docs/**`,
другие план-файлы; создавать коммиты; выполнять push; запускать `git add/reset/checkout/stash/branch`;
устанавливать пакеты в окружение (в том числе `pip install`) — для валидации YAML использовать
только уже доступные средства (§6).

## 4. Что сделать

1. Превратить job `build-test` в матрицу:
   `strategy: matrix: os: [ubuntu-latest, windows-latest, macos-latest]`,
   `runs-on: ${{ matrix.os }}`, имя job/шага должно содержать ОС
   (например, `name: build-test (${{ matrix.os }})` на уровне job и/или суффиксы в шагах).
   Состав шагов сохранить: checkout (с `fetch-depth: 0` — нужен MinVer), setup-dotnet
   (с `global-json-file: global.json`), Restore, Build (Release), Test (Release).
2. `fail-fast: false` — чтобы падение на одной ОС не отменяло прогоны на других
   (обосновать в отчёте; это требование здравой диагностики матрицы).
3. Версию SDK НЕ хардкодить: оставить `global-json-file: global.json`.
4. В шаг Test добавить формирование TRX и каталога результатов, например:
   `dotnet test -c Release --no-build --verbosity quiet --logger "trx;LogFileName=results.trx" --results-directory TestResults`
   (допустим эквивалентный вариант; важно: TRX создаётся, каталог единый).
5. Добавить шаг публикации артефакта: `actions/upload-artifact@v4` с
   `name: trx-${{ matrix.os }}-${{ github.sha }}` (или эквивалент, содержащий ОС и SHA),
   `path: TestResults/`, `if: always()` (артефакт нужен и при падении тестов),
   `retention-days: 14` (или обосновать иное).
6. Сохранить существующие комментарии и стиль файла (русские комментарии, 2 пробела,
   без табов). Существующий комментарий про ubuntu переформулировать так, чтобы он
   соответствовал матрице (не утверждать, что прогон только на ubuntu).
7. НЕ отключать и НЕ «обходить» тесты. Если известно или выявлено, что какой-то тест
   платформенно-зависим и может упасть на не-Windows, — **не править тест**, а вернуть
   `BLOCKED` с описанием (или зафиксировать в отчёте как риск, если падение не подтверждено).
8. Не добавлять установку 7-Zip или других внешних инструментов: правдивость interop-тестов —
   это отдельный шаг G2, смешивать запрещено (правило одного шага).

## 5. Факты, которые надо учесть (проверены тимлидом)

1. **Interop-тесты**: 8 тестов используют хардкод `C:\Program Files\7-Zip\7z.exe`
   (`BZip2Encoder.Tests.cs:98`, `Ppmd7Encoder.Tests.cs:77`,
   `SevenZipArchiveWriterAesEncryption.Tests.cs:132`, `…AesStreaming.Tests.cs:71`,
   `…Bcj2.Tests.cs:117`, `…Bcj2Streaming.Tests.cs:120`, `…Lzma2.Tests.cs:185`,
   `…Ppmd.Tests.cs:91`) и при отсутствии файла молча выходят из теста. На `windows-latest`
   7-Zip не гарантирован, на ubuntu/macos — отсутствует ⇒ эти тесты фактически не проверяют
   совместимость. **Это дефект TST-001, закрывается шагом G2, в G1 не исправляется.**
   В отчёте G1 — упомянуть как известный риск (матрица ОС не делает interop правдивым).
2. **Проба CWD** (`tests/Lzma.Ui.CwdProbe`, добавлена шагом A2) запускается из теста через
   `dotnet <dll>`; путь к сборке ищется от корня решения в `artifacts/bin/Lzma.Ui.CwdProbe/<config>/`
   с определением конфигурации по сегментам пути (`release`/`debug`, регистронезависимо) —
   кроссплатформенно, `ProcessStartInfo.WorkingDirectory` задан явно. Ожидается работа на всех ОС;
   если проба не найдена, тест падает с явным сообщением (тихий пропуск исключён).
3. **Test-проект `Lzma.Ui.Tests`** ссылается на Avalonia (`Lzma.Ui` — WinExe). На ubuntu сборка
   уже проходила успешно в существующем CI; windows/macos — новые, риск неизвестен.
   При выявлении проблемы — `BLOCKED` с фактами, не молчаливое отключение.
4. **`.gitignore`**: сейчас содержит `artifacts/`, `*.binlog`, `*.obj`, но НЕ содержит
   `TestResults/` и `*.trx` → добавить одну запись (например `TestResults/`), место — рядом
   с другими build-артефактами, стиль существующий.

## 6. Валидация YAML (честно)

В окружении НЕТ ни одного доступного YAML-парсера/линтера (проверено тимлидом:
`yq`, `actionlint`, `yaml-lint`, `PyYAML`, `ruamel.yaml`, `js-yaml` — отсутствуют; `pip` есть,
но установка пакетов запрещена этим шагом; `node v24.21.0` есть, но `js-yaml` не установлен).

Поэтому валидация выполняется так:

1. Структурная самопроверка: единые отступы (2 пробела), отсутствие табов, корректная
   вложенность `jobs → build-test → strategy/steps`, отсутствие дублей ключей,
   все `${{ … }}` выражения закрыты, `on:` не превратился в `true:` (YAML 1.1 ловушка —
   оставить ключ `on` как есть, в кавычки не брать).
2. Сравнение с эталоном: структура шагов и ключей должна совпадать с текущей рабочей
   версией файла (§2), за исключением добавленных матрицы/артефакта/TRX-параметров.
3. В отчёте ОБЯЗАТЕЛЬНО указать: чем проверено и что полная синтаксическая валидация
   возможна только прогоном GitHub Actions (первый push в ветку), а push без команды
   владельца не выполнялся. Это соответствует требованию приёмки G1
   (`ACCEPTANCE_G.md` §G1: «чем проверено — указано в отчёте»).
4. Дополнительно (если доступно без установки пакетов): проверка парсером, который уже
   присутствует в системе — указать факт и команду. Выдумывать результат валидации запрещено.

## 7. Критерии приёмки (DoD)

- [ ] `git status --short` показывает только `.github/workflows/ci.yml` и `.gitignore`.
- [ ] Матрица из трёх ОС: `ubuntu-latest`, `windows-latest`, `macos-latest`; `runs-on: ${{ matrix.os }}`;
      имя job содержит ОС.
- [ ] `fail-fast: false`.
- [ ] SDK из `global.json` (`global-json-file`), версия не захардкожена.
- [ ] Шаг Test формирует TRX в единый каталог `TestResults`; артефакт публикуется
      `actions/upload-artifact@v4` с `if: always()`, имя содержит ОС и SHA.
- [ ] `.gitignore` содержит запись для `TestResults/`; сам каталог в репозитории не создан.
- [ ] Состав шагов сохранён (checkout с `fetch-depth: 0`, setup-dotnet, restore, build, test);
      комментарии не потеряны и не противоречат матрице.
- [ ] Ни один тест не отключён и не обойдён; production-код, тесты, csproj, sln,
      `publish-core.yml`, docs не изменены.
- [ ] Коммит и push НЕ выполнялись.
- [ ] В отчёте: чем проверен YAML, какие риски платформ выявлены/ожидаются, упоминание
      TST-001 как отдельного шага G2.

## 8. Команды (приложить фактический вывод)

```bash
git status --short
git diff --name-only
git diff .github/workflows/ci.yml
git diff .gitignore
git diff --check
git log --oneline -1
```

Сборку и тесты запускать НЕ нужно (шаг не меняет код; локальный прогон матрицы всё равно
не воспроизводит CI). Если исполнитель считает прогон полезным — только
`dotnet build LzmaSharp.sln -c Release` для подтверждения, что решение не сломано
(ожидание: 0 ошибок), и приложить вывод.

## 9. Отчёт и финальный ответ

Отчёт: `.agent/reports/G1_CI_MATRIX_REPORT.md`, писать ИНКРЕМЕНТАЛЬНО, раздел «0. СТАТУС» —
первым и обновлять по ходу (в этой сессии несколько шагов погибли по таймауту, отложив запись).
Разделы: 0 СТАТУС; 1 итоговый YAML (полный текст); 2 что изменено и почему; 3 валидация
(чем проверено, что не проверено); 4 риски платформ (включая TST-001 → G2);
5 самопроверка по DoD; 6 неясности.

Финальный ответ текстом — по формату:

```text
1. STATUS: DONE | BLOCKED
2. TASK: G1 — OS matrix в CI
3. CHANGED FILES:
4. VERIFICATION: (git status --short, git diff --name-only, git diff --check, чем валидирован YAML)
5. SELF REVIEW: (соответствие DoD по пунктам; что осталось непроверенным и почему)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид после верификации
7. NEXT ACTION: (ожидание верификации тимлида и команды владельца на коммит/push; G2 — отдельный шаг)
```

Язык отчёта и комментариев в YAML — русский; идентификаторы, ключи и пути — в оригинале.

## 10. Errata (внесена тимлидом 2026-10-13 по итогам выполнения шага)

Пункт §5.4 и §3 (allowlist) содержали ошибку тимлида: утверждалось, что `.gitignore` не покрывает
каталог результатов тестов. Факт на HEAD `318f91b`: `.gitignore:33` уже содержит
`[Tt]est[Rr]esult*/` (плюс `:121 TestResult.xml`), поэтому `TestResults/` игнорируется и правка
`.gitignore` НЕ потребовалась. Исполнитель корректно отклонил требование spec-pack, сославшись
на факт (правило «факт важнее документа» сработало).

Итог: allowlist шага фактически составил один файл — `.github/workflows/ci.yml`.
Причина ошибки тимлида: поиск по литералу `TestResults` вместо проверки паттернов
(`grep -nE "est.*esult|trx" .gitignore`). Правило на будущее: перед утверждением
«в .gitignore нет X» проверять не только литерал, но и паттерны-маски.
