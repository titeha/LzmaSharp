# Задание ревьюеру — M7 (double-fault rollback)

## Контекст

`StagedVolumeSet.RestoreBackups` прерывался на первой ошибке `File.Move`, из-за чего
остальные независимые backup не получали попытку восстановления при double fault (backup
fail → restore fail). Fix делает восстановление best-effort для всех backup, собирает
restore-ошибки, сохраняет primary первым, не уничтожает единственную surviving backup copy
и запрещает retry после attempted commit.

## Что передаётся на review

- Diff `src/Lzma.Ui/Services/StagedVolumeSet.cs` (шаг A7).
- Новые тесты `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` (A6 + матрица A8).
- Отчёт `tasks/A5_M7_design.md` (M7_DESIGN_REPORT).
- Результаты проверок исполнителя.

## Проверить обязательно

1. Restore пытается восстановить **все** созданные backup, а не останавливается на первом сбое.
2. Primary-исключение backup-фазы сохраняется первым; restore-ошибки — secondary; форма
   исключения соответствует контракту A5.
3. Единственная surviving backup copy при неудачном restore не удаляется и остаётся
   диагностируемой.
4. Non-controlled backup exception **не** попадает в controlled rollback (граница M6.4B).
5. Повторный `Commit` после attempted commit запрещён без файловых операций.
6. Не введён широкий `catch (Exception)` в backup-фазе.
7. `RollbackPublish`/`TryDelete`/`IsControlledFailure` не изменены без необходимости.
8. Тесты проверяют байты/журнал/порядок primary, а не только `Assert.Throws`.
9. Fake для двух точек отказа корректен: различает индексы и не «подделывает» реальный
   `File.Move` для остальных.

## Формат ответа

По `REVIEWER_GUIDE.md`.
