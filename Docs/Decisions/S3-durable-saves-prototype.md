# S3 / IMP-03 — durable saves: protocol model (pure C#)

Статус: **in progress**. Протокол сохранения и выбор восстановления реализованы и проверены на модели файловой системы с crash injection. **Реальная durability на Android (fsync/rename, power loss, disk full) — blocked**: нужен Unity player + устройство (SAVE-T20). IMP-03 не закрыт.

Docs pin обновлён до `48633d0` (добавлено зеркало `fixtures/persistence/recovery.v1.json`; geometry fixtures не изменились).

## Что реализовано (`Assets/HouseBuilder/Infrastructure/Persistence`, asmdef без UnityEngine)
| Область | Файл | Правило |
|---|---|---|
| Envelope | `SaveEnvelope.cs` | save-envelope.v1: canonical JSON, base64 UTF-8 payload, payloadLength, SHA-256; строгий base64; worldId/modeId/revision payload = envelope; formatVersion > 1 → `UNSUPPORTED_FUTURE_VERSION` (read-only); лимиты до декодирования |
| Commit marker | `CommitMarker.cs` | commit-marker.v1 + framing-кандидат: `json \n sha256(json) \n`; оборванный или изменённый marker недействителен |
| Выбор восстановления | `Recovery.cs` | SAVE-11: максимальная валидная generation с целым и совпадающим slot; повреждён новый slot → recovery с backup; дубли generation не угадываются |
| Store A/B | `SaveStore.cs` | запись неактивного slot → flush → readback и проверка → marker этого slot → flush (точка durability); активные slot/marker не трогаются; после recovery запись только после явного `AcceptBackup`, generation выше всех известных; один writer на экземпляр |

`IDurableFiles` — граница адаптера: `Write` не durable до `Flush`. Android-адаптер обязан доказать эту семантику на устройстве.

## Результаты (локально, 2026-12-01)
`dotnet test Tests/DotNet/HouseBuilder.Core.sln`: **94 passed, 1 skipped** (skip — GEO-T21 из S1).
- 9/9 сценариев `recovery.v1.json` из docs совпадают (SAVE-T21/22/23 на модели).
- Crash injection: обрыв на каждой операции commit, в двух режимах (потеря несброшенных записей и запись наполовину), плюс потеря питания сразу после успешного commit. Итог всегда: старая ревизия, если commit не вернулся, новая — если вернулся; смешанных состояний нет; после сбоя следующий commit работает (SAVE-T03/T04).
- Повреждён последний slot → предложение backup без записи до решения (SAVE-T06/T23); обе копии повреждены → recovery без записи (T07); будущий формат → read-only без записи (T08); unknown payload сохраняется (T09); параллельный commit → `WRITER_BUSY` (T19, только в процессе).
- Мутационная проверка: если сбросить marker раньше slot, тест crash injection падает.

## Ограничения и открытое
- Модель ФС ≠ Android. Нужен on-device crash injection (kill процесса, отключение питания эмулятора), disk full (SAVE-T05), замер времени commit (PERF: p95 ≤ 300 ms) и размера base64-overhead.
- Межпроцессная блокировка writer (file lock) — в адаптере Unity.
- Journal + checkpoints (SAVE-04), миграции (SAVE-06), импорт/remap (SAVE-12) — не начаты.
- Framing marker и выбор файлов — кандидаты; утвердить в docs после S3 на устройстве (OD-06).
