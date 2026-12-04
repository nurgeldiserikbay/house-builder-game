# S3 / IMP-03 — durable saves: protocol model (pure C#)

Статус: **in progress** (обновлено 2026-12-03: kill-тест на устройстве 30/30, см. ниже). Протокол сохранения и выбор восстановления реализованы и проверены на модели файловой системы с crash injection. **Реальная durability на Android (fsync/rename, power loss, disk full) — blocked**: нужен Unity player + устройство (SAVE-T20). IMP-03 не закрыт.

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

## Прогон на устройстве (2026-12-03, Samsung Galaxy A51, Android 13, IL2CPP)
Режим `SaveCrashProbe` (запуск с `hbmode`/`hbsize`/`hbkillms`, см. `HbLaunchMode`), PC-скрипт `tools/device/save-crash-test.ps1`. Мир 1 МБ, содержимое детерминированно выводится из номера ревизии; адаптер `FileDurableFiles` (FileStream + `Flush(true)`) в `persistentDataPath` (внешнее app-specific хранилище).

| Проверка | Результат |
|---|---|
| `am force-stop` в случайный момент записи | **15/15** PASS |
| SIGKILL изнутри процесса через 1–6 с (`adb shell kill -9` на этом устройстве не работает) | **15/15** PASS |
| Критерий | каждое восстановление `Committed`, `valid=true`, поколение ∈ [последний COMMITTED, +1], рваных/смешанных payload нет; 149 коммитов за прогон |
| `adb reboot` во время записи (синхронизация ядра, **не** потеря питания) | 1 перезагрузка выполнена, восстановление **не проверено** (adb unauthorized после перезагрузки) |
| Потеря питания | **не проверено** — без root на телефоне с несъёмной батареей не моделируется |

**Найден и исправлен дефект:** `SaveEnvelope.Decode` разбирал конверт с лимитами canonical JSON по умолчанию (строка ≤ 1 МиБ), а весь мир хранится одной base64-строкой — мир от ~0,75 МБ не проходил readback (`STORAGE_FAILED`). Лимиты теперь следуют `MaxPayloadBytes`; тест `SAVE_LargeWorldCommitsAndReopens` (100 КБ / 1 МБ / 5 МБ) падал до исправления. `dotnet test`: 97 passed, 1 skipped.

### Время commit на устройстве (20 коммитов, encode + запись + fsync + readback)
| Мир | p50 | p95 | open | слот |
|---|---|---|---|---|
| 100 КБ | 43,9 мс | 50,6 мс | 36,5 мс | 137 073 Б |
| 1 МБ | 487,9 мс | 496,9 мс | 497,0 мс | 1 398 698 Б |
| 5 МБ | 2349 мс | 2388 мс | 2347 мс | 6 991 358 Б |

**PERF p95 ≤ 300 мс выполнен только для 100 КБ.** Открытие почти так же дорого, как commit, — вероятно, время уходит на CPU (base64, SHA-256, разбор JSON при readback), а не на диск; не профилировано. Варианты: хранить payload бинарно (без base64), проверять readback по хешу без полного разбора, журнал + checkpoints (SAVE-04) вместо полной перезаписи мира. Нужен целевой размер мира MVP, чтобы решить, критично ли это.

## Оптимизация commit и лимиты (2026-12-04)
- **Допущение о размере мира** (владелец не задал): базовая сцена PERFORMANCE.md (100 стен, 300 предметов) ≈ 100–300 КБ canonical JSON; stress fixture (до 2000 сегментов × 8 уровней, 3000 экземпляров) ≈ 3–5 МБ. Цель «durable commit простой команды p95 ≤ 300 мс» относится к базовой сцене; полная перезапись stress-мира — это checkpoint (SAVE-04), для него нужен journal, а не ускорение snapshot.
- **Readback без повторного декодирования:** после flush слот сравнивается побайтно с тем, что вернул `Encode`; SHA-256 конверта считается один раз. Полная проверка (base64, checksum, разбор мира) остаётся в `Open`. На ПК (.NET 8, мир из ~5000 объектов): commit 1 МБ 66 → 24 мс, 100 КБ 10,7 → 2,8 мс. На устройстве — перепроверить.
- **Второй дефект лимитов:** мир хранился с общим лимитом 100 000 узлов JSON, поэтому реалистичный stress-мир (~30 тыс. объектов) не проходил разбор и не сохранялся. Лимиты приведены к ceilings из SECURITY.md: конверт 64 МиБ, payload 32 МиБ, бюджет узлов 2 млн; payload больше потолка отклоняется в `Encode` до любой записи (`TOO_LARGE`).
- Тесты: `SAVE_StressShapedWorldWithManyNodesCommitsAndReopens` (падал со старым лимитом), `SAVE_PayloadOverCeilingIsRejectedBeforeAnyWrite`, `SAVE_ReadbackThatDiffersFromWrittenBytesFailsCommitAndKeepsOldRevision`. `dotnet test`: 100 passed, 1 skipped.
- Строковый лимит мира остаётся 1 МиБ UTF-16 единиц; SECURITY.md называет 65 536 code points — согласовать при утверждении профиля (OD-05).

### После оптимизации readback — устройство (Galaxy A51, 2026-12-04, 20 коммитов)
| Мир | p95 было → стало | p50 | open |
|---|---|---|---|
| 100 КБ | 51 → **28 мс** | 22 мс | 42 мс |
| 1 МБ | 497 → **156 мс** | 150 мс | 360 мс |
| 5 МБ | 2390 → **721 мс** | 688 мс | 1720 мс |

Цель p95 ≤ 300 мс теперь выполняется и для 1 МБ. Open в 2–2,5 раза дороже commit (полная проверка base64 + SHA + разбор мира) — следующий кандидат на ускорение (время загрузки).
