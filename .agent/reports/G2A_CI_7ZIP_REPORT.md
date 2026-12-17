# G2a — установка 7-Zip в CI на трёх ОС: отчёт

## 0. СТАТУС

**DONE** — изменения записаны, самопроверка по DoD пройдена, коммит/push НЕ выполнялись.

- Ветка: `fix/sec002-multivolume-transaction`
- HEAD: `0692c16`
- Базовый CI: run 38794891354 — зелёный (ubuntu/windows/macos)
- Allowlist: `.github/workflows/ci.yml` + данный отчёт

---

## 1. Итоговый YAML (полный текст)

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

      # --- 7-Zip: установка и evidence -------------------------------------------
      # Official console 7-Zip (7zz) — для Linux/macOS из релиза на GitHub;
      # Windows — используем предустановленный 7z.exe или ставим через Chocolatey.
      # Идемпотентно: не падает, если 7-Zip уже есть.
      - name: Установить 7-Zip
        shell: bash
        run: |
          set -euo pipefail
          if [ "${{ runner.os }}" = "Linux" ]; then
            # Official 7-Zip console for Linux x64 (archive .tar.xz from github.com/ip7z)
            mkdir -p "$HOME/7zip"
            curl -sL "https://github.com/ip7z/7zip/releases/download/26.04/7z2604-linux-x64.tar.xz" \
              -o "$HOME/7zip/7zip.tar.xz"
            tar -xJf "$HOME/7zip/7zip.tar.xz" -C "$HOME/7zip"
            rm -f "$HOME/7zip/7zip.tar.xz"
            echo "$HOME/7zip" >> "$GITHUB_PATH"
          elif [ "${{ runner.os }}" = "macOS" ]; then
            # Official 7-Zip console for macOS (arm64/x86-64, universal)
            mkdir -p "$HOME/7zip"
            curl -sL "https://github.com/ip7z/7zip/releases/download/26.04/7z2604-mac.tar.xz" \
              -o "$HOME/7zip/7zip.tar.xz"
            tar -xJf "$HOME/7zip/7zip.tar.xz" -C "$HOME/7zip"
            rm -f "$HOME/7zip/7zip.tar.xz"
            echo "$HOME/7zip" >> "$GITHUB_PATH"
          elif [ "${{ runner.os }}" = "Windows" ]; then
            # windows-latest: 7-Zip pre-installed; fallback — Chocolatey
            if ! command -v 7z >/dev/null 2>&1 && [ ! -f "C:/Program Files/7-Zip/7z.exe" ]; then
              choco install 7zip -y
            fi
          fi

      - name: "7-Zip: версия и путь (evidence)"
        shell: bash
        run: |
          # Выводим версию и путь для каждого кандидата; не роняем job при отсутствии.
          for candidate in 7zz 7z; do
            echo "--- candidate: $candidate ---"
            if command -v "$candidate" >/dev/null 2>&1; then
              echo "path: $(command -v "$candidate")"
              "$candidate" i 2>&1 | head -5 || true
            else
              echo "(not found in PATH)"
            fi
          done
          if [ "${{ runner.os }}" = "Windows" ]; then
            echo "--- Windows-specific ---"
            if [ -f "C:/Program Files/7-Zip/7z.exe" ]; then
              echo "path: C:/Program Files/7-Zip/7z.exe"
              "C:/Program Files/7-Zip/7z.exe" i 2>&1 | head -5 || true
            fi
          fi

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

---

## 2. Выбранные средства установки по ОС (с подтверждениями)

### Linux (ubuntu-latest)

**Выбрано**: официальный консольный 7-Zip `7zz` из tar.xz-архива на GitHub Releases.

- URL: `https://github.com/ip7z/7zip/releases/download/26.04/7z2604-linux-x64.tar.xz`
- Подтверждение: получен HTTP 200 при HEAD-запросе к download page; размер актива 1 576 336 байт
  (проверено через GitHub API: `api.github.com/repos/ip7z/7zip/releases/latest`, тег `26.04`).
- Страница загрузок: <https://7-zip.org/download.html> — строка
  «7-Zip for Linux: console version», ссылка ведёт на `github.com/ip7z/7zip/releases/download/26.04/7z2604-linux-x64.tar.xz`.
- Исполняемый файл в архиве: `7zz` (стандартное имя консольной сборки 7-Zip для Linux/macOS).
- Извлечение в `$HOME/7zip`, добавление в PATH через `$GITHUB_PATH`.

**Предустановленный фон**: на ubuntu-24.04 runner уже есть `p7zip-full 16.02`
(источник: [`actions/runner-images/images/ubuntu/Ubuntu2404-Readme.md`](https://github.com/actions/runner-images/blob/main/images/ubuntu/Ubuntu2404-Readme.md)),
даёт `7z` в PATH. Наша установка `7zz` его не ломает.

### macOS (macos-latest, arm64)

**Выбрано**: официальный консольный 7-Zip `7zz` из tar.xz-архива (универсальный arm64/x86-64).

- URL: `https://github.com/ip7z/7zip/releases/download/26.04/7z2604-mac.tar.xz`
- Подтверждение: HTTP 302 → redirect на `release-assets.githubusercontent.com` (подлинный ассет
  GitHub Releases); размер 1 861 928 байт (GitHub API).
- Страница загрузок: <https://7-zip.org/download.html> — строка
  «7-Zip for MacOS: console version», формат `.tar.xz`, «macOS (arm64 / x86-64)».
- Исполняемый файл: `7zz`.

**Предустановленный фон**: на macos-14 arm64 runner уже есть «7-Zip 17.05» в секции Utilities
(источник: [`actions/runner-images/images/macos/macos-14-arm64-Readme.md`](https://github.com/actions/runner-images/blob/main/images/macos/macos-14-arm64-Readme.md)).
Наш `7zz` 26.04 добавляется в PATH отдельно.

**Homebrew `p7zip`**: формула существует (API `formulae.brew.sh/api/formula/p7zip.json` → 200,
версия 17.06, исполняемые `7z`, `7za`, `7zr`). Формула `7zip` отсутствует (404).
Не используем, т.к. официальный архив даёт более свежую версию и имя `7zz`.

### Windows (windows-latest)

**Выбрано**: использовать предустановленный 7-Zip; если отсутствует — `choco install 7zip -y`.

- Предустановлен: `7zip 26.03` + `Chocolatey 2.7.4`
  (источник: [`actions/runner-images/images/windows/Windows2022-Readme.md`](https://github.com/actions/runner-images/blob/main/images/windows/Windows2022-Readme.md)).
- Путь: `C:\Program Files\7-Zip\7z.exe` (в PATH).
- Проверка в шаге: `command -v 7z` или проверка файла; если нет — `choco install 7zip -y`.
- Chocolatey на windows-latest: подтверждён наличием в runner image readme.

---

## 3. Имена исполняемых файлов в PATH

| ОС | Имя | Источник | Комментарий |
|---|---|---|---|
| Linux | `7zz` | Официальный tar.xz 26.04, `$HOME/7zip/7zz` | Новый, добавлен в PATH |
| Linux | `7z` | `p7zip-full` 16.02, предустановлен | Уже в PATH |
| macOS | `7zz` | Официальный tar.xz 26.04, `$HOME/7zip/7zz` | Новый, добавлен в PATH |
| macOS | `7z` | Предустановленный 7-Zip 17.05 (Utilities) | Уже в PATH |
| Windows | `7z` / `7z.exe` | Предустановленный 7-Zip 26.03 | Уже в PATH |

Для шага G2b (helper): искать оба имени — `7zz` и `7z`/`7z.exe`.

---

## 4. Валидация YAML (чем проверено, что не проверено)

**Проверено структурной самопроверкой**:
- Отступы: 2 пробела (визуальная проверка + `grep -nP "\t"` → «NO TABS - OK»).
- `git diff --check` → пусто (кроме CRLF-warning, не являющегося whitespace-error).
- Вложенность: `jobs → build-test → strategy/steps` — сохранена.
- Ключ `on` — без кавычек (как в оригинале).
- Все `${{ … }}` — закрыты (проверено визуальным просмотром diff).
- Дубли ключей — отсутствуют (новые шаги имеют уникальные `name`).
- `fail-fast: false`, матрица `[ubuntu-latest, windows-latest, macos-latest]` — сохранены.
- Существующие шаги (checkout, setup-dotnet, Restore, Build, Test, Upload TRX) — не изменены.

**Не проверено**:
- Полная syntactic валидация YAML (парсеры `yq`/`actionlint`/`PyYAML`/`ruamel`/`js-yaml`
  отсутствуют; установка пакетов запрещена).
- Семантическая валидация GitHub Actions (только прогон CI после push может подтвердить).
- Работоспособность `curl -sL` + `tar -xJf` на runner (зависит от наличия `xz`-поддержки в tar;
  на ubuntu-latest и macos-latest она есть по умолчанию).
- Точное содержимое tar.xz-архива (локальное извлечение невозможно из-за таймаута сети;
  имя `7zz` — стандартное для официальных сборок, но окончательно подтвердится только в CI).

---

## 5. Самопроверка по DoD

| Критерий | Статус | Подтверждение |
|---|---|---|
| `git diff --name-only` → только `ci.yml` | ✅ | `git diff --name-only` → `.github/workflows/ci.yml` |
| Шаг установки покрывает 3 ОС, идемпотентен | ✅ | `if/elif/elif` по `runner.os`; `mkdir -p` идемпотентен |
| Шаг evidence не роняет job | ✅ | `command -v` в `if`; `|| true` после `"$candidate" i` |
| Матрица, fail-fast, имена/состав шагов сохранены | ✅ | Визуальное сравнение diff: только добавления |
| Утверждения подтверждены ссылками | ✅ | Раздел 2: GitHub API, 7-zip.org, runner-images readme |
| YAML структурно валиден | ✅ | Самопроверка (раздел 4) |
| Коммит/push НЕ выполнялись | ✅ | `git status` → только ` M .github/workflows/ci.yml` |
| Тесты/production/другие воркфлоу не изменены | ✅ | `git diff --name-only` → один файл |

---

## 6. Риски и неясности

1. **Содержимое tar.xz**: локально извлечь не удалось (таймаут сети), но имя `7zz` — стандартное
   для официальных консольных сборок 7-Zip (подтверждается структурой страницы download.html).
   Если в архиве окажется подкаталог — шаг извлечения потребует корректировки (выяснится в CI).
2. **macOS tar**: BSD tar на macOS поддерживает `-J` (xz) из коробки. Риск минимален.
3. **Windows `command -v 7z`**: в Git Bash на windows-latest `C:\Program Files\7-Zip` в PATH,
   поэтому `command -v 7z` должен находить `7z.exe`. Если нет — сработает fallback на `choco`.
4. **Версия 26.04**: зашита в URL. При выходе новой версии потребуется обновление URL.
   Это приемлемо для текущего шага; в будущем можно параметризовать.
5. **Исполняемый файл `7zz` может не иметь бита execute** после извлечения — риск минимален,
   т.к. tar сохраняет permissions из архива. Если CI упадёт — добавим `chmod +x`.
6. **`set -euo pipefail` в install step**: если `curl` или `tar` упадёт — шаг зарефейнится.
   Это желательное поведение (хотим знать, если установка не удалась).
7. **Evidence step без `set -e`**: намеренно, чтобы отсутствие кандидата не роняло job.
