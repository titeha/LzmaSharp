# Индекс заданий фаз B–G

> Детальные задания фаз B–G вынесены в отдельные файлы (актуализация 2026-10-12).
> Этот файл — только указатель, чтобы исполнитель не начал работу не с того файла.
> Очередь и статусы — в `02_ROADMAP.md` (единственный источник истины).

| Фаза | Файл задания | Приёмка | Ревью |
|---|---|---|---|
| A (SEC-002: F3, M7, gate, docs) | `tasks/A1_F3_design.md`, `A2_F3_red.md`, `A3_F3_fix.md`, `A5_M7_design.md`, `A6_M7_red.md`, `A7_M7_fix.md`, `A8_M7_matrix.md`, `A10_sec002_global_gate.md`, `A11_doc_sync.md` | `acceptance/ACCEPTANCE_A.md` | `review/REVIEWER_F3.md`, `review/REVIEWER_M7.md`, `review/REVIEWER_SEC002_GLOBAL.md` |
| B (SEC-001: транзакционное извлечение) | `tasks/B_SEC001_TRANSACTIONAL_EXTRACTION.md` (шаги B1–B9) | `acceptance/ACCEPTANCE_B.md` | `review/REVIEWER_SEC001.md` |
| C (SEC-004 + SEC-010 + RES-001/002/003) | `tasks/C_SEC004_SEC010_BUDGETS.md` (C1–C10) | `acceptance/ACCEPTANCE_C.md` | `review/REVIEWER_BUDGETS.md` |
| D (SEC-003: ссылки/reparse/TOCTOU) | `tasks/D_SEC003_PATH_TRUST.md` (D1–D4) | `acceptance/ACCEPTANCE_D.md` | `review/REVIEWER_PATH.md` |
| E (SEC-005 + SEC-006 + KDF-002) | `tasks/E_SEC005_SEC006_KDF_AES.md` (E1–E5) | `acceptance/ACCEPTANCE_E.md` | `review/REVIEWER_KDF_AES.md` |
| F (SEC-007/008/009 + WR-001) | `tasks/F_SEC007_009_POLICY_ERRORS.md` (F1–F7) | `acceptance/ACCEPTANCE_F.md` | `review/REVIEWER_POLICY_ERRORS.md` |
| G (SEC-011, TST-001, AUD-001/002/003/007, гигиена, docs) | `tasks/G_SEC011_TESTS_HYGIENE.md` (G1–G9) | `acceptance/ACCEPTANCE_G.md` | `review/REVIEWER_CI_TESTS.md` |

## Как выдавать шаг исполнителю

1. Открыть файл задания фазы и скопировать в промпт исполнителю **три** блока:
   - «Общий контекст» файла задания (одинаков для всех шагов фазы);
   - секцию конкретного шага (цель, allowlist, что сделать, запреты, приёмка);
   - `00_ENVIRONMENT.md` §1–§7 (окружение, проверки, запреты, формат отчёта).
2. Не передавать исполнителю весь план и другие фазы — это провоцирует scope creep.
3. Всегда прикладывать `06_DOC_SYNC_RULE.md` (обязательный doc-tail после каждого шага:
   документация не должна отставать от кода ни на один шаг; коммит — отдельный).
4. После отчёта исполнителя: выдать ревьюеру соответствующий `review/REVIEWER_*.md` +
   раздел `acceptance/ACCEPTANCE_<фаза>.md` для этого шага + diff + отчёт.
5. При `APPROVE` — обновить статус шага и checkpoint в `02_ROADMAP.md`; commit только по
   команде владельца.
6. При `REJECT` — вернуть шаг исполнителю с замечаниями; после двух неудачных циклов одной
   причины зафиксировать `BLOCKED`.

## Границы фаз (кратко, чтобы не начинать раньше времени)

- **B** не стартует до merge фазы A (конфликт по `StagedVolumeSet.cs` и общему механизму
  публикации).
- **C** можно начинать после B либо параллельно в отдельной ветке, если не затрагиваются те же
  файлы (`02_ROADMAP.md` §5).
- **D** — только после утверждённого D1 (threat model); «просто добавить проверку атрибутов»
  запрещено.
- **E4 и E2** не зависят от E1 и могут быть выполнены раньше (узкие лимиты).
- **F1/F5/F7** меняют контракты поведения → требуют решения владельца до fix.
- **G2** (правдивость interop-тестов) рекомендуется выполнить сразу после A и до B/C.
- **G3/G4/G5** правят файлы, которые также правят B5–B7/C8/A-шаги → строго последовательно.
