# Задание ревьюеру (критику) — глобальный gate SEC-002

## Роль
Adversarial critic (сильная модель). Ищет обходные пути и недоказанные гарантии в сквозном
создании архива (одиночный 7z, ZIP, in-memory, multi-volume). Не пишет код.

## Что передаётся

- `tasks/A10_sec002_global_gate.md` (отчёт gate с call graph).
- Диф диапазона M6→HEAD (или список изменённых файлов и их состояние).
- Ключевые файлы: `LzmaArchiveService.cs`, `StagedDestination.cs`, `StagedVolumeSet.cs`,
  `VolumeSpanningWriteStream.cs`, `StagedVolumeFileOperations.cs`.
- `00_ENVIRONMENT.md` (команды/запреты).

## Проверить обязательно

1. **No-bypass**: каждый path-based create entry point пишет только в staging, а конечный
   путь затрагивается исключительно `Commit` (перенос). Нет прямого `FileMode.Create`/
   `File.WriteAllBytes` для конечного архива.
2. **Preservation**: при отказе записи/валидации/публикации существующий одиночный архив и
   существующий набор томов сохраняются байт-в-байт (в пределах заявленного in-process scope).
3. **Multi-volume**: publish failure rollback удаляет только journaled новые тома и
   восстанавливает journaled backup; посторонние `.NNN`/`.bak` не удаляются.
4. **Lifecycle**: one-shot Commit; retry запрещён; post-commit cleanup failure не откатывает
   опубликованный набор; Dispose идемпотентен и не трогает Committed.
5. **Manifest**: observable original strings; не изменяется через cast; F3 frozen path не
   вернул mutable backing list.
6. **Exception boundary**: controlled = IOException/UnauthorizedAccessException; non-controlled
   не попадает в rollback; primary не теряется.
7. **Честность ограничений**: не заявлены атомарность нескольких `File.Move`, crash/power-loss
   recovery, link/reparse safety.

## Формат ответа

```text
VERDICT: CRITIC_APPROVE | CRITIC_REJECT
FINDINGS: (id, severity, файл, инвариант, минимальная коррекция)
KNOWN_LIMITATIONS_OK: (список ограничений, которые честно задокументированы)
```

`CRITIC_REJECT` — есть обходной путь или недоказанная гарантия, которую нельзя оставить как
known limitation.
