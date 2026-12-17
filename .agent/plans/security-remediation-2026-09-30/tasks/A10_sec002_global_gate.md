# A10. Глобальный gate SEC-002

## Предусловие
A1–A9 завершены, M7 review APPROVE, F3 review APPROVE.

## Тип задачи
Сквозная проверка отсутствия обходных путей и полный прогон. Это финальный gate, а не
новая фича.

## Что сделать

1. **No-bypass call graph**: прочитать `LzmaArchiveService.cs` целиком и доказать, что все
   path-based create entry points (одиночный 7z, ZIP, in-memory `WriteArchiveAsync`,
   multi-volume) идут через `StagedDestination`/`StagedVolumeSet`. Зафиксировать каждую
   точку с file:line. Искать прямые `FileMode.Create`/`File.WriteAllBytes` для конечного
   архива — их быть не должно (кроме staging-файлов с уникальными именами).
2. **Полный прогон**:
   ```bash
   dotnet build -c Release
   dotnet test -c Release --no-build
   ```
   Ожидание: 0 failed, 0 skipped.
3. **Adversarial critic** (сильная модель): передать на review весь diff диапазона
   M6→HEAD + факты call graph (см. `review/REVIEWER_SEC002_GLOBAL.md`).
4. Составить сводку known limitations (не обещать): crash/power-loss recovery, атомарность
   набора из нескольких `File.Move`, link/reparse safety.

## Allowlist
Без изменений production, если только critic не выявит конкретный дефект (тогда — отдельный
узкий шаг). В штатном режиме изменяется только отчёт.

## Deliverable
`SEC002_GATE_REPORT.md` (в ту же папку): call graph с file:line, результаты прогона
(с числом тестов), verdict critic, список known limitations.

## Критерии приёмки

- Все create entry points доказательно проходят через staging (нет прямого truncate
  конечного архива).
- Full solution build/test зелёные; числа зафиксированы.
- Critic verdict `APPROVE` (или перечислены blocking findings, которые оформлены отдельными
  шагами).
- Known limitations сформулированы честно, без запрещённых claims.

## Формат отчёта

Стандартный + итоговый verdict gate.
