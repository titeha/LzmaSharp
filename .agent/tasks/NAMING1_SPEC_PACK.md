# SPEC-PACK NAMING-1 — production-фикс: не заменять '\' на '/' на POSIX

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Шаг выявлен диагностикой CI-RED: новый тест `BackslashInFileName_PlatformSpecificHandling`
> на POSIX красный, потому что production-код портит имена файлов, содержащие легальный для
> POSIX символ '\'. Все факты проверены тимлидом чтением кода на HEAD `9d597be`.

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      9d597be
Worktree:  ГРЯЗНЫЙ — незакоммиченные изменения: doc-фикс (docs/plans/CURRENT_WORK_STATE.md,
           src/Lzma.Core/README.md) и шаг CI-RED (tests/Lzma.Ui.Tests/ArchiveEntryNamingTests.cs,
           tests/Lzma.Ui.Tests/LzmaArchiveServiceWriteArchiveTests.cs, docs/TESTS_PLAN.md).
           НЕ трогать, не откатывать, не коммитить.
```

## 2. Дефект (факт по коду)

`src/Lzma.Ui/Services/ArchiveEntryNaming.cs`, метод `ForFileUnderFolder`:

```csharp
string root = rootFolderPath.TrimEnd('/', '\\');
string rootName = Path.GetFileName(root);
string relative = Path.GetRelativePath(root, fileFullPath).Replace('\\', '/');   // ← безусловная замена

return string.IsNullOrEmpty(rootName) ? relative : rootName + "/" + relative;
```

`Replace('\\', '/')` выполняется **на любой ОС**. На Windows это корректно: '\' — разделитель,
и имя записи архива обязано использовать '/'. На POSIX '\' — **легальный символ имени файла**,
поэтому файл `a\b.txt` превращается в имя записи `a/b.txt`, то есть в архиве появляется
несуществующий у пользователя подкаталог `a`, а исходное имя теряется. При извлечении такой
архив gives другую структуру каталогов, чем была выбрана пользователем.

Подтверждение: тест `tests/Lzma.Ui.Tests/ArchiveEntryNamingTests.cs` →
`BackslashInFileName_PlatformSpecificHandling` ожидает на POSIX `"docs/a\\b.txt"` и сейчас
падает (production возвращает `"docs/a/b.txt"`). На Windows тот же тест ожидает
`"docs/a/b.txt"` и проходит.

## 3. Требуемое изменение (минимальное)

Нормализовать разделитель **только на Windows**; на POSIX `Path.GetRelativePath` уже возвращает
пути с '/', поэтому замена не нужна и вредна.

Целевая форма метода (стиль и XML-док сохранить, правка точечная):

```csharp
string root = rootFolderPath.TrimEnd('/', '\\');
string rootName = Path.GetFileName(root);
string relative = Path.GetRelativePath(root, fileFullPath);

if (OperatingSystem.IsWindows())
{
  // На Windows '\' — разделитель пути; имя записи архива всегда использует '/'.
  // На POSIX '\' — легальный символ имени файла, поэтому замена не выполняется.
  relative = relative.Replace('\\', '/');
}

return string.IsNullOrEmpty(rootName) ? relative : rootName + "/" + relative;
```

Дополнительно: в XML-док метода добавить одну строку о платформенной семантике
('\' нормализуется только на Windows; на POSIX сохраняется как часть имени).
Больше изменений не требуется.

## 4. Allowlist (строго)

```text
src/Lzma.Ui/Services/ArchiveEntryNaming.cs   — единственный изменяемый production-файл
.agent/reports/NAMING1_FIX_REPORT.md         — отчёт (инкрементально)
```

Запрещено: менять тесты (они уже написаны шагом CI-RED и корректны), другие production-файлы,
csproj/sln, `.github/**`, `docs/**`, план-файлы; создавать коммиты; выполнять push;
`git add/reset/checkout/stash`.

Запрещено по существу: добавлять нормализацию `..`/`.`, проверку rooted-путей, symlink/reparse
обработку — это SEC-003 (фаза D), не этот шаг; менять публичный/internal API; менять
`TrimEnd('/', '\\')` (он корректен на обеих ОС для выбранных пользователем папок).

## 5. Критерии приёмки (DoD)

- [ ] `git diff --name-only` среди production-файлов содержит только
      `src/Lzma.Ui/Services/ArchiveEntryNaming.cs`.
- [ ] Windows: `dotnet build LzmaSharp.sln -c Release` → 0 ошибок; новых предупреждений нет
      (baseline Rebuild — 67).
- [ ] Windows: `Lzma.Ui.Tests` → **226 passed / 0 failed / 0 skipped**
      (включая `BackslashInFileName_PlatformSpecificHandling` и три ранее упавших naming-теста);
      `Lzma.Core.Tests` → **1699 / 0 / 0**.
- [ ] Linux (если среда доступна: WSL Ubuntu или контейнер с .NET SDK 10.0.101):
      `Lzma.Ui.Tests` → 226 passed / 0 failed; `Lzma.Core.Tests` → 1697 / 0 / 0
      (1697 — факт: два Windows-only theory-кейса на POSIX не порождаются,
      см. `SevenZipArchiveDecoderExtractUnsafePath.Tests.cs:25–28`).
      Если Linux-среда недоступна — написать «Linux-проверка PENDING» и не имитировать её.
- [ ] Поведение на Windows не изменилось: три существующих naming-теста и остальные UI-тесты
      зелёные; ожидания по именам записей те же (`docs/a.txt`, `docs/sub/deep/b.txt`, `docs/sub/b.txt`).
- [ ] `git diff --check` пусто; коммит НЕ создан.
- [ ] В отчёте: фактический дифф, числа прогонов, объяснение, почему замена нужна только
      на Windows, и явное указание, что нормализация `..`/rooted-путей НЕ добавлялась (SEC-003).

## 6. Команды (приложить фактический вывод)

```bash
git status --short
git diff src/Lzma.Ui/Services/ArchiveEntryNaming.cs
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
git diff --name-only
git diff --check
```

Linux (если доступно; артефакты выводить отдельно, чтобы не смешивать с Windows-сборкой):

```bash
wsl.exe -d Ubuntu-24.04 -- bash -lc "cd /mnt/w/Projects/Windows/LzmaSharp && export PATH=\$HOME/.dotnet:\$PATH && dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release -p:ArtifactsPath=/tmp/lzma-artifacts && dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release -p:ArtifactsPath=/tmp/lzma-artifacts"
```

## 7. Отчёт и финальный ответ

Отчёт `.agent/reports/NAMING1_FIX_REPORT.md` — инкрементально, раздел «0. СТАТУС» первым.
Разделы: 0 СТАТУС; 1 фактический дифф; 2 обоснование платформенной семантики;
3 результаты прогонов (Windows, Linux или PENDING); 4 самопроверка по DoD; 5 неясности.

Финальный ответ текстом — по формату:

```text
1. STATUS: DONE | BLOCKED
2. TASK: NAMING-1 — нормализация разделителя только на Windows
3. CHANGED FILES:
4. VERIFICATION: (фактические числа прогонов; git diff --name-only; git diff --check)
5. SELF REVIEW: (почему поведение на Windows не изменилось; что НЕ добавлялось и почему)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид после верификации
7. NEXT ACTION: (ожидание верификации тимлида, Linux-проверки и кросс-семейного ревью)
```

Язык отчёта — русский; код, пути, идентификаторы, точные сообщения — в оригинале.
Числа не выдумывать: только из фактического вывода команд.
