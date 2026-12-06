# IMP-09 — commands, change sets, revision, undo (R2, pure C#)

Статус: **in progress**. Координатор команд по нормативному порядку TX-09, change sets, dedup, undo/redo и batch реализованы и покрыты тестами в .NET. Не сделано: связь с реальным хранилищем (IMP-12), экономика в той же транзакции (ledger, quote, компенсация при undo — IMP-23), барьер истории при награде (ADR-15, IMP-25). IMP-09 не закрыт.

## Что реализовано
| Область | Файл | Правило |
|---|---|---|
| Envelope | `Core/Application/CommandEnvelope.cs` | command-envelope.v1, строгий decode (ровно 7 полей); digest = SHA-256 canonical JSON всего envelope |
| Change set | `ChangeSet.cs` | change-set.v1: before/after, null = нет записи; дубли ключа → ошибка (HIST-T01); no-op отбрасываются; сортировка по (scope, collection, record) — digest не зависит от порядка планировщика; `Inverse()` для undo |
| Применение | `ChangeApplier.cs` | before обязан совпасть с текущей записью побайтно, иначе весь набор отклоняется (HIST-T02); только известная обратимая коллекция `game.world.entities`; сцены заказов поддержаны |
| Порты | `Ports.cs` | `ICommandPlanner` (детерминированный, ID через `PlanningContext.NewId`), `IProjectRule`, `IProjectCommitStore` с исходами Durable / DefiniteFailure / Unknown |
| Координатор | `CommandCoordinator.cs` | Preview без мутаций + токен (digest команды, revision, digest плана). Commit: dedup по commandId до проверки ревизии (тот же digest+actor+project → прежний receipt, иначе `COMMAND_ID_CONFLICT`); floor ≤ issued ≤ expected == current; перепланирование; инварианты мира и правила модулей на staged snapshot; сверка с превью; no-op → `NoChanges` без новой ревизии; история, receipt и revision в том же snapshot; запись; публикация и событие только после durability; Unknown → writer заблокирован до `Recover` |
| История | там же | undo/redo — новые команды с новой ревизией; разрешена только вершина стека (GP-T09); обычная операция очищает redo; стек ≤ 1000 |
| Компактация dedup | там же | при превышении retention старые receipts удаляются, `dedupFloorRevision` поднимается до их ревизии → повтор удалённой команды = `COMMAND_EXPIRED` |
| Batch | там же | `game.core.batch`: дети планируются последовательно на staging-состоянии, итог — один change set, одна ревизия, одна запись истории; вложенный batch и undo/redo внутри запрещены (TX-10, TX-T14) |
| Модуль Construction | `Modules/Construction/Domain/ConstructionCommands.cs` (новый asmdef без UnityEngine) | `build_wall` (переиспользует узел в той же точке, точный дубль = no-op), `remove_element` для стены с `reject_dependencies` (зависимые проёмы/отделка/объекты → `DEPENDENCY_UNRESOLVED`, осиротевшие узлы удаляются), правило `WallTopologyRule` (GEO-02 на изменённых уровнях: дробное пересечение, наложение, короткий сегмент) |

## Результаты (локально, .NET 8, 2026-12-06)
`dotnet test Tests/DotNet/HouseBuilder.Core.sln`: **173 passed, 1 skipped** (было 145/1; skip — GEO-T21).
Покрыто: TX-T02, T03, T04, T05 (без валюты), T06, T09, T10, T11, T12, T13, T14; HIST-T01, T02; GP-T09; MOD-T12; детерминизм планов и ID; комната 4×3 м из четырёх стен; восстановление истории после перезагрузки snapshot.
Мутационная проверка: отключение dedup (3 падения), очистки redo (1), проверки before (1), подъёма dedup floor (1), проверки модуля-владельца (1).

## Ограничения и открытое
- Хранилище: `IProjectCommitStore` пока реализован только тестовым двойником; адаптер к `SaveStore` (A/B + marker) и выбор recovery при Unknown — IMP-12.
- Стены не разбиваются при T/X-пересечении в сохранённом графе (это делает только производная топология); разбиение с наследованием ID (WM-T13) — IMP-14/15.
- `remove_element` с `return_objects_to_inventory` и для других типов сущностей — позже (IMP-20/22).
- Экономика (quote, ledger, компенсация при undo, TX-T01/T05 с валютой) — IMP-23; барьер истории при награде (ADR-15) — IMP-25.
- `Core/Application` сейчас в общей сборке `HouseBuilder.Core`; разделение на Core.Contracts/World/Application asmdef — отдельной задачей (ARCHITECTURE матрица).
- Новые сборки и код не прогонялись в Unity Editor / IL2CPP.
