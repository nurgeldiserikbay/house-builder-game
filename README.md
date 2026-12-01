# house-builder-game

Unity-клиент House Builder. Спецификации, схемы и эталоны — в [house-builder-docs](https://github.com/nurgeldiserikbay/house-builder-docs); этот репозиторий закрепляет их SHA в `docs-pin.json`.

## Toolchain (docs ADR-18 / REPO-05)
- Unity **6000.6.8f1** (`ProjectSettings/ProjectVersion.txt`), Android targetSdk 36; minSdk 26, IL2CPP ARM64 — предложения до S2–S5.
- Pure C# домен: `Assets/HouseBuilder/Core`, asmdef с `noEngineReferences: true`, язык C# 9 / .NET Standard 2.1.
- Внешний test harness: `Tests/DotNet` (.NET 8, xUnit) компилирует те же исходники, что и Unity.

## Структура
```
Assets/HouseBuilder/Core/World/Geometry   pure C# геометрия (IMP-01 / S1)
Fixtures/docs/                            зеркало fixtures из docs по закреплённому SHA
Tests/DotNet/                             xUnit тесты домена (не заменяют EditMode/PlayMode/device)
Docs/Decisions/                           результаты spikes R1, черновики ADR
tools/verify_docs_pin.py                  проверка зеркала против docs SHA
```
Unity-проект (Packages, ProjectSettings, .meta, EditMode/PlayMode тесты) создаётся в IMP-07 в Editor 6000.6.8f1; до этого `.meta` файлы не коммитятся вручную.

## Запуск тестов
```
dotnet test Tests/DotNet/HouseBuilder.Core.sln
python tools/verify_docs_pin.py ../house-builder-docs
```
Успешный .NET прогон — evidence только для pure C# логики; Unity/IL2CPP/Android части R1 остаются blocked до запуска на Editor и устройстве.
