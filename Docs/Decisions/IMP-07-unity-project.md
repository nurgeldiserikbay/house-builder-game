# IMP-07 — Unity project skeleton (first Editor/IL2CPP evidence)

Статус: **in progress**. Unity-проект создан и собирается в IL2CPP APK; запуск на устройстве — **blocked** (нет устройства по adb). IMP-07 не закрыт.

## Окружение (машина владельца, Windows, 2026-12-03)
- Unity 6000.6.8f1 (revision 237b6593792b); Android Build Support: SDK platforms 34/36/37.0, build-tools 36.0.0, NDK r27c (27.2.12479018), OpenJDK Temurin 17.0.18, IL2CPP.
- Пакеты (packages-lock): com.unity.test-framework 1.8.0, com.unity.ext.nunit 2.1.0, com.unity.ide.visualstudio 2.0.26, com.unity.ide.rider 3.1.0, встроенные com.unity.modules.* 1.0.0. URP не добавлен.

## Результаты
| Проверка | Команда | Результат |
|---|---|---|
| Импорт/компиляция | `Unity -batchmode -quit -projectPath .` | Core, Modules.Economy, Infrastructure.Persistence: 0 ошибок, 0 предупреждений CS; `-langversion:9.0`, netstandard2.1 |
| EditMode smoke | `-runTests -testPlatform EditMode` | **4/4 passed** (комната 4×3 = 12 000 000 мм², canonical JSON + SHA-256, покупка + Reconciles, SaveStore commit/open) |
| Android IL2CPP dev | `-buildTarget Android -executeMethod HouseBuilder.Editor.BuildScripts.BuildAndroidDevelopment` | **Succeeded**, 150 с (BuildReport), APK 22 055 512 байт; aapt: minSdk 26, targetSdk 36, только arm64-v8a, libil2cpp.so 10,3 МБ |
| Устройство | `adb devices` | нет устройства — **blocked** |

Параллельно `dotnet test Tests/DotNet/HouseBuilder.Core.sln`: 94 passed, 1 skipped (GEO-T21).

## Что в репозитории
- `ProjectSettings/`, `Packages/manifest.json` + `packages-lock.json`, `.meta` файлы.
- `Assets/HouseBuilder/Tests/EditMode` (asmdef только Editor, `UNITY_INCLUDE_TESTS`).
- `Assets/HouseBuilder/Editor/BuildScripts.cs` (asmdef только Editor): Android player settings (IL2CPP, ARM64, minSdk 26, targetSdk 36, Vulkan → GLES3), debug-подпись Unity, вывод вне репозитория (`-hbOutput`).
- `Assets/HouseBuilder/Scenes/Boot.unity` — пустая сцена-заглушка (камера и свет).

## Ограничения и открытое
- Package name: `com.thelightcome.housebuilder` — выбор владельца (2026-12-03). Первый APK собирался с заглушкой `com.nurgeldi.housebuilder`.
- APK содержит только пустую сцену: доменный код в player не вызывается, поэтому IL2CPP stripping/AOT для S2/S3 ещё **не проверены**. Следующий шаг: player-сцена или PlayMode-тест, вызывающие canonical-векторы, реестр и SaveStore с файловым адаптером, затем запуск на устройстве.
- Полный набор xUnit (94 теста) в Unity не перенесён; EditMode — smoke.
- Лицензия в batchmode: в логе «LicensingClient has failed validation; ignoring», но entitlement разрешился. Для CI на Unity нужна отдельная лицензия (не коммитить).
- minSdk 26, ARM64-only, Vulkan+GLES3 — по-прежнему предложения (ADR-18), не решения владельца.
