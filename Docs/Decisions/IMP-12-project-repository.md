# IMP-12 — project repository: commands saved through the A/B store (R2, pure C#)

Статус: **in progress** (первый срез). Команды координатора теперь сохраняются в настоящий A/B-store из S3, а загрузка проходит через codec и инварианты мира. Импорт/экспорт, миграции и замер на устройстве — впереди. IMP-12 не закрыт.

## Что реализовано (`Infrastructure/Persistence/ProjectRepository.cs`, asmdef без UnityEngine)
- `ProjectRepository : IProjectCommitStore` — мост `CommandCoordinator` → `SaveStore` (slot → flush → readback → marker).
- **Классификация исхода (TX-09 шаг 7):** ошибка до начала записи marker не могла изменить зафиксированную копию → `DefiniteFailure` (координатор: `STORAGE_FAILED`, writer работает дальше). Ошибка на записи marker или после → `Unknown` (writer блокируется до `Reopen` + `CommandCoordinator.Recover`).
- **Open:** `Empty` (нет файлов, можно `CreateNew`), `Ready`, `BackupOffered` (новая копия повреждена, ничего не пишется до `AcceptBackup`), `ReadOnly` (будущий формат, мир не декодируется, нарушены инварианты, identity конверта не совпадает с миром), `Unrecoverable` (файлы есть, целой копии нет; новый проект поверх **не** создаётся).
- Защита от неверного вызова без I/O: чужой worldId, revision ≠ expected + 1, read-only/recovery.
- Время в конверте берётся из переданного clock только как метаданные; доменная логика его не видит (SAVE-02).

## Результаты (локально, .NET 8, 2026-12-06)
`dotnet test Tests/DotNet/HouseBuilder.Core.sln`: **182 passed, 1 skipped** (было 173/1).
- Команды → диск → «перезапуск» → побайтно тот же snapshot, включая историю undo.
- **Сквозной crash-тест (SAVE-T03 + TX-T13):** сбой на каждой файловой операции коммита, в режимах «потеря несброшенного» и «порванная запись», затем потеря питания, открытие, восстановление и повтор той же команды. Всегда: на диске ревизия 0 или 1, никогда смесь; `Committed` ⇒ на диске 1; `Rejected` ⇒ на диске 0; после повтора ровно одна стена (повтор либо применяется, либо возвращает прежний receipt). Встречаются оба исхода — definite и unknown.
- Disk full на записи слота → `STORAGE_FAILED`, старая ревизия, следующий коммит проходит (SAVE-T05 на модели).
- Повреждённая новая копия → backup, без записи до согласия (SAVE-T06); мир с висячим владельцем (docs fixture) → read-only, файлы не трогаются (WM-T07); `schemaVersion: 2` в мире → read-only (SAVE-T08); мусор без marker → unrecoverable, а не новый проект.
- Мутационная проверка: «всегда unknown», «всегда definite», отключение инвариантов при открытии — каждая роняет тесты.

## Ограничения и открытое
- Модель ФС ≠ Android: устройство подтверждало только сам `SaveStore` (S3, 30/30 kill). Связка repository + coordinator на устройстве не запускалась.
- UI выбора backup/read-only нет (R5, error/recovery UX).
- Импорт/экспорт и remap ID (SAVE-12), миграции schemaVersion (SAVE-06), journal + checkpoints для больших миров (SAVE-04) — следующие срезы.
- Межпроцессная блокировка writer — в Unity-адаптере.
