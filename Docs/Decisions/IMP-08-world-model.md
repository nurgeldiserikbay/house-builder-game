# IMP-08 — world model and stable IDs (R2, pure C#)

Статус: **in progress**. Модель проекта, codec world-state, инварианты и детерминированные ID реализованы и покрыты тестами в .NET. IL2CPP-прогон новой проверки BootSmoke и решение по профилю ID (OD-05) — впереди. IMP-08 не закрыт.

Docs pin: `48633d0` (добавлено зеркало `fixtures/schema/world-empty.valid.json` и `world-dangling-owner.domain-invalid.json`).

## Что реализовано (`Assets/HouseBuilder/Core/World/Model`, asmdef Core, без UnityEngine)
| Область | Файл | Правило |
|---|---|---|
| ID | `EntityId.cs` | только канонический lowercase UUID; сравнение ordinal, одинаковое на всех платформах |
| 64-битные поля | `DecimalText.cs` | строгие десятичные строки int64/uint64: без `-0`, ведущих нулей, `+`, пробелов, переполнения |
| Детерминированные ID | `DeterministicIds.cs` | кандидат профиля `hb-entity-id-1`: UUIDv5, namespace = uuid5(URL, `urn:house-builder:entity-id:1`), имя = `{commandId}/{allocationKey}`; 9 векторов из независимого Python (`tools/gen_entity_id_vectors.py`), CI проверяет воспроизводимость |
| Снимок проекта | `ProjectState.cs`, `ProjectStateCodec.cs` | типизированный вид поверх исходных данных: ID, владельцы, ссылки, координаты узлов; всё остальное, включая неизвестные поля, хранится нетронутым, поэтому encode(decode(x)) побайтно совпадает; ошибки с JSON-путём; schemaVersion > 1 → `UNSUPPORTED_FUTURE_VERSION`; лимиты = SECURITY.md (32 МиБ, 2 млн узлов) |
| Инварианты | `WorldInvariants.cs` | WM-07/WM-09: scope сцены, уникальность ID во всём root (сцены заказов, inventory entryId/instanceId, scope ID), dedup floor ≤ revision, висячий владелец, тип владельца по WM-02, циклы владения и креплений (итеративно, O(n)), висячие и межсценовые ссылки, тип цели ссылки, вырожденный сегмент, узлы с другого уровня; результат отсортирован |
| Индекс | `WorldIndex.cs` | производный: сущность по ID, дети по владельцу (отсортированы); не сохраняется |
| Комнаты из мира | `LevelTopology.cs` | стены уровня → `WallGraph.Normalize` → `RoomDetector`; порядок по ID, не зависит от порядка в файле |

## Результаты (локально, .NET 8, 2026-12-06)
`dotnet test Tests/DotNet/HouseBuilder.Core.sln`: **145 passed, 1 skipped** (skip — GEO-T21 из S1; было 100/1).
- WM-T01: docs-fixture `world-empty` и мир с вложенным декором (стол → ваза → цветок) и неизвестными полями — побайтный round-trip.
- WM-T07: docs-fixture `world-dangling-owner` даёт ровно `DANGLING_OWNER` на terrain; висячий узел, цикл владения, цикл креплений, несовпадение типов, узлы чужого уровня.
- WM-T10: построение индекса не меняет снимок. WM-T11: ID совпадают с Python, 1000 ключей без коллизий, повтор даёт те же ID. WM-T12: межсценовое крепление и дубли ID (между сценами, с inventory, scope заказа = root) отклоняются.
- Порядок сущностей в файле не влияет ни на диагностику, ни на комнаты, ни на записанные байты (`WithSceneEntities` сортирует по ID).
- Мутационная проверка: отключение проверки циклов креплений, сортировки при записи или проверки дублей — каждый раз падает тест.
- Найден дефект лимитов: общий лимит JSON 100 000 узлов не пускал мир с ~8000 сущностей; codec мира использует ceilings SECURITY.md.
- BootSmoke получил 8-ю проверку `world.model_ids_invariants` (UUIDv5/SHA-1 под IL2CPP, decode, инварианты, комнаты); логика проверена в .NET-консоли, **на устройстве не запускалась**.

## Открыто
- **Конфликт контракта:** `world-entity.v1` хранит `rotation` (кватернион) и `scale` объекта как дробные JSON-числа, а профиль `hb-canonical-1` (OD-05) допускает только целые. Сейчас мир с дробным поворотом не загружается (fail closed, тест `FractionalRotationIsRejectedByTheCanonicalProfile`). Нужно решение в docs: например, квантованный кватернион целыми (×10⁹) и масштаб в промилле, как `repeatScalePermille` у отделки. До R4 (размещение) не блокирует.
- Профиль детерминированных ID — кандидат; утвердить в docs вместе с canonical JSON (OD-05).
- Codec не заменяет JSON Schema (слой 2 DATA_CONTRACTS): обязательные поля, которые домен не интерпретирует, здесь не проверяются.
- Изменение мира пока только заменой списка сущностей; change set, revision и undo — IMP-09.
- Связь с сохранением (`SaveEnvelope` проверяет только worldId/modeId/revision) — перевести на `ProjectStateCodec` + инварианты в IMP-12.
