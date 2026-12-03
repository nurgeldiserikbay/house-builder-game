# IMP-07 — Unity project skeleton (first Editor/IL2CPP evidence)

Статус: **in progress**. Unity-проект создан, IL2CPP APK запускается на реальном Android-устройстве, доменный smoke 7/7 PASS. IMP-07 не закрыт: нет CI на Unity, полный набор тестов не прогоняется в player, durability при обрыве питания не проверена.

## Окружение (машина владельца, Windows, 2026-12-03)
- Unity 6000.6.8f1 (revision 237b6593792b); Android Build Support: SDK platforms 34/36/37.0, build-tools 36.0.0, NDK r27c (27.2.12479018), OpenJDK Temurin 17.0.18, IL2CPP.
- Пакеты (packages-lock): com.unity.test-framework 1.8.0, com.unity.ext.nunit 2.1.0, com.unity.ide.visualstudio 2.0.26, com.unity.ide.rider 3.1.0, встроенные com.unity.modules.* 1.0.0. URP не добавлен.

## Результаты
| Проверка | Команда | Результат |
|---|---|---|
| Импорт/компиляция | `Unity -batchmode -quit -projectPath .` | Core, Modules.Economy, Infrastructure.Persistence: 0 ошибок, 0 предупреждений CS; `-langversion:9.0`, netstandard2.1 |
| EditMode smoke | `-runTests -testPlatform EditMode` | **4/4 passed** (комната 4×3 = 12 000 000 мм², canonical JSON + SHA-256, покупка + Reconciles, SaveStore commit/open) |
| Android IL2CPP dev | `-buildTarget Android -executeMethod HouseBuilder.Editor.BuildScripts.BuildAndroidDevelopment` | **Succeeded**, 150 с (BuildReport), APK 22 055 512 байт; aapt: minSdk 26, targetSdk 36, только arm64-v8a, libil2cpp.so 10,3 МБ |
| Устройство (2026-12-03) | BootSmoke в `Boot.unity`, `adb logcat -s Unity` | **7/7 PASS** на Samsung Galaxy A51 (SM-A515F), Android 13 / API 33, arm64, Vulkan |

Параллельно `dotnet test Tests/DotNet/HouseBuilder.Core.sln`: 94 passed, 1 skipped (GEO-T21).

## Что в репозитории
- `ProjectSettings/`, `Packages/manifest.json` + `packages-lock.json`, `.meta` файлы.
- `Assets/HouseBuilder/Tests/EditMode` (asmdef только Editor, `UNITY_INCLUDE_TESTS`).
- `Assets/HouseBuilder/Editor/BuildScripts.cs` (asmdef только Editor): Android player settings (IL2CPP, ARM64, minSdk 26, targetSdk 36, Vulkan → GLES3), debug-подпись Unity, вывод вне репозитория (`-hbOutput`).
- `Assets/HouseBuilder/Scenes/Boot.unity` — пустая сцена-заглушка (камера и свет).

## Прогон на устройстве (BootSmoke)
`Assets/HouseBuilder/Presentation/Unity/BootSmoke.cs` (runtime asmdef `HouseBuilder.Presentation.Unity`) при старте выполняет проверки и пишет `[HB-SMOKE]` в лог и на экран. APK: IL2CPP development, `com.thelightcome.housebuilder`, 24 113 814 байт, сборка 89 с.

```
[HB-SMOKE] START unity=6000.6.8f1 platform=Android backend=IL2CPP device=samsung SM-A515F os=Android OS 13 / API-33
[HB-SMOKE] geometry.room_4000x3000 PASS rooms=1 areaMm2=12000000
[HB-SMOKE] canonical_json.sort_and_sha256 PASS sha256=d3626ac30a87e6f7a6428233b3c68299976865fa5508e4267c5415c76af7a772
[HB-SMOKE] canonical_json.vectors PASS valid=6 hostile=10 hostileErrorCodeMatch=10
[HB-SMOKE] economy.purchase_reconciles PASS balance=920 ledger=2 reconciles=true
[HB-SMOKE] modules.registry_build PASS order=game.placement>game.gardening migration=ok cycleRejected=true
[HB-SMOKE] save.memory_roundtrip PASS committed generation=1
[HB-SMOKE] save.file_roundtrip_and_timing PASS commits=20 generation=20 p50Ms=3,14 p95Ms=3,74 minMs=1,51 maxMs=17,93 slotBytes=506
[HB-SMOKE] DONE pass=7 fail=0
```

- IL2CPP/AOT/stripping: ошибок нет (Regex, SHA256, generic-коллекции работают), `link.xml` не понадобился. Это закрывает главный риск S2 на уровне smoke.
- Файловый адаптер `FileDurableFiles` (FileStream + `Flush(true)`): commit p50 3,14 мс, p95 3,74 мс — но слот всего 506 байт; для PERF p95 ≤ 300 мс нужен мир реального размера.
- Время до первой строки после старта activity ≈ 9,5 с в development-сборке со сплэшем — наблюдение, не замер холодного старта.
- В логе одна E-строка: Unity ищет `com.google.android.play.core.assetpacks.AssetPackManager` (Play Asset Delivery не подключён) — на работу не влияет; вернуться при IMP-05/ADR-13.

## Ограничения и открытое
- Package name: `com.thelightcome.housebuilder` — выбор владельца (2026-12-03). Первый APK собирался с заглушкой `com.nurgeldi.housebuilder`.
- S3 на устройстве: durability при kill процесса / обрыве питания (SAVE-T20), disk full (SAVE-T05) и замер commit на реальном мире — **не сделаны**.
- Полный набор xUnit (94 теста) в Unity не перенесён; EditMode — smoke.
- Лицензия в batchmode: в логе «LicensingClient has failed validation; ignoring», но entitlement разрешился. Для CI на Unity нужна отдельная лицензия (не коммитить).
- minSdk 26, ARM64-only, Vulkan+GLES3 — по-прежнему предложения (ADR-18), не решения владельца.
