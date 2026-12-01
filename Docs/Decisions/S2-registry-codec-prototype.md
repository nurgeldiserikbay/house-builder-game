# S2 / IMP-02 — module registry, component codec, canonical JSON (pure C#)

Статус: **in progress**. Pure C# часть работает и покрыта тестами. Главная цель S2 — прогон под **IL2CPP на Android** — **blocked**: нет Unity Editor/устройства в облачной среде. IMP-02 не закрыт.

## Что реализовано (`Assets/HouseBuilder/Core/Contracts`)
| Область | Файл | Правило |
|---|---|---|
| Значения данных | `Data/DataValue.cs` | дерево JSON без reflection; объекты сохраняют все члены, включая неизвестные (MOD-08); числа только целые |
| Canonical JSON (OD-05, кандидат профиля `hb-canonical-1`) | `Data/CanonicalJson.cs` | ключи по ordinal UTF-16, без пробелов, целые числа, экранирование только `"` `\` и control; SHA-256 по UTF-8. Парсер fail-closed: дубли ключей, float, `-0`, ведущие нули, overflow, одиночные суррогаты, лимиты глубины/размера |
| Манифест и версии | `Modules/ModuleManifest.cs` | namespaced IDs, `MAJOR.MINOR.PATCH`, диапазоны `^x.y.z`, `>=a <b`, точная версия; остальное отклоняется |
| Реестр | `Modules/ModuleRegistry.cs` | staged build: манифесты, required + присутствующие optional зависимости, совместимость версий и coreApi, единственный владелец типа, codec для каждого компонента, циклы; детерминированный порядок активации; ошибка → нет реестра, `ModuleHost` сохраняет прежний (MOD-11) |
| Кодек компонента | `Modules/ComponentEnvelope.cs` | явные codec-объекты (без Activator/Type.GetType), пошаговые миграции v→v+1; неизвестный тип и более новая версия сохраняются без изменений |

## Результаты (локально, 2026-12-01)
`dotnet test Tests/DotNet/HouseBuilder.Core.sln`: **77 passed, 1 skipped** (skip — GEO-T21 из S1).
- MOD-T02 (тестовый модуль Gardening без изменений Core), T03, T04, T05, T11, T13 на уровне домена.
- 6 валидных и 10 враждебных cross-language векторов: независимая Python-реализация (`tools/gen_canonical_vectors.py`) и C# дают одинаковые canonical-строки и SHA-256; CI проверяет, что вектора воспроизводятся.
- CI: Core не ссылается на Modules (MOD-T10, grep-уровень), asmdef модулей без UnityEngine.

## Ограничения и открытое
- **IL2CPP/Android:** не проверено. Риски для проверки: managed code stripping (`Regex`, `SHA256`), AOT для generic-коллекций — сейчас reflection не используется. Нужен прогон EditMode + IL2CPP player build теми же тестами.
- Профиль canonical JSON — кандидат; утвердить в docs (OD-05) вместе с векторами. Числа > int64 и дробные передаются строками (как в schemas).
- Deterministic ID golden vectors (derive из commandId + индекс) — не начаты.
- Тест зависимостей сейчас grep-уровня; полноценный — через asmdef references в Unity (IMP-07).
