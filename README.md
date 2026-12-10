# house-builder-game

Unity-клиент House Builder. Спецификации, схемы и эталоны — в [house-builder-docs](https://github.com/nurgeldiserikbay/house-builder-docs); этот репозиторий закрепляет их SHA в `docs-pin.json`.

## Toolchain (docs ADR-18 / REPO-05)
- Unity **6000.6.8f1** (`ProjectSettings/ProjectVersion.txt`), Android targetSdk 36; minSdk 26, IL2CPP ARM64 — предложения до S2–S5.
- Pure C# домен: `Assets/HouseBuilder/Core`, asmdef с `noEngineReferences: true`, язык C# 9 / .NET Standard 2.1.
- Внешний test harness: `Tests/DotNet` (.NET 8, xUnit) компилирует те же исходники, что и Unity.

## Структура
```
Assets/HouseBuilder/Core/World/Geometry   pure C# геометрия (IMP-01 / S1), проверка «внутри участка» (IMP-13)
Assets/HouseBuilder/Core/World/Model      модель мира: стабильные ID, codec world-state, инварианты (IMP-08 / R2)
Assets/HouseBuilder/Core/Application      координатор команд, change sets, undo/redo, batch (IMP-09); сборка модулей и миграция компонентов (IMP-10)
Assets/HouseBuilder/Core/Contracts        canonical JSON, реестр модулей, кодеки (IMP-02 / S2)
Assets/HouseBuilder/Core/Projection       меши без Unity: триангуляция с вырезами, стены с проёмами, плиты, крыши, перевод в оси Unity (IMP-18)
Assets/HouseBuilder/Core/Catalog          каталог: декодеры definition/pack/taxonomy, валидатор, pinned-разрешение (IMP-11)
Assets/HouseBuilder/Modules/Construction  команды стройки: build_wall, remove_element, фундамент, T/X-стыки, проёмы, перекрытия, крыша, перестройка (свойства стены, сдвиг узла, разрез); правила топологии, опор и проёмов (IMP-09, IMP-14…17, IMP-20); Projection — меш каждого элемента из мира (IMP-18)
Assets/HouseBuilder/Modules/Landscape     двор: paint_ground, build_path, build_fence, правило «внутри участка» (IMP-13)
Assets/HouseBuilder/Modules/Economy       экономика (IMP-06 / S6)
Assets/HouseBuilder/Infrastructure        сохранения A/B (IMP-03 / S3), репозиторий проекта, экспорт/импорт (IMP-12)
Assets/HouseBuilder/Presentation/Unity    Unity-адаптеры, dev-режимы, меши (IMP-04 / S4, IMP-07)
Fixtures/docs/                            зеркало fixtures из docs по закреплённому SHA
Tests/DotNet/                             xUnit тесты домена (не заменяют EditMode/PlayMode/device)
Docs/Decisions/                           результаты spikes R1, черновики ADR
tools/verify_docs_pin.py                  проверка зеркала против docs SHA
```
Unity-проект (Packages, ProjectSettings, EditMode-тесты) создан в IMP-07. Как всё устроено и почему — обзор архитектуры в docs: [OVERVIEW.md](https://github.com/nurgeldiserikbay/house-builder-docs/blob/main/docs/OVERVIEW.md).

## Запуск тестов
```
dotnet test Tests/DotNet/HouseBuilder.Core.sln
python tools/verify_docs_pin.py ../house-builder-docs
```
Успешный .NET прогон — evidence только для pure C# логики; Unity/IL2CPP/Android части R1 остаются blocked до запуска на Editor и устройстве.
