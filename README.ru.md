# LucentPath

[English](README.md) · [Документация](docs/README.md) · [Написание шейдеров](docs/shaders.md) · [Лицензия](LICENSE.md)

LucentPath реализует трассировку путей реального времени с архитектурой wavefront. Рендерер интегрирован в Universal Render Pipeline (URP) через RenderGraph. Целевая платформа — Windows x64 с Direct3D 12 и DXR.

![Сцена Kitchen в LucentPath](docs/images/kitchen-91efa7c/overview.png)

*Кадр Kitchen при 1920 × 1080 на GeForce RTX 5070. Нативная реконструкция, один сэмпл на пиксель.*

## Оглавление

- [Галерея Kitchen](#галерея-kitchen)
- [Требования и запуск](#требования-и-запуск)
- [Документация](#документация)
- [Конвейер рендеринга](#конвейер-рендеринга)
- [Сцены и профилирование](#сцены-и-профилирование)
- [Лицензия](#лицензия)

## Галерея Kitchen

| [![Отражение светильника в полированном мраморе](docs/images/kitchen-91efa7c/marble.png)](docs/images/kitchen-91efa7c/marble.png)<br>Отражение светильника в полированном мраморе | [![Стекло, сатиновый пластик и керамика](docs/images/kitchen-91efa7c/vase.png)](docs/images/kitchen-91efa7c/vase.png)<br>Стекло, сатиновый пластик и керамика |
| :--- | :--- |
| [![Стеклянный самолёт](docs/images/kitchen-91efa7c/glass-plane-t5.png)](docs/images/kitchen-91efa7c/glass-plane-t5.png)<br>Стеклянный самолёт с лимитом пропускания в пять отскоков | [![Фактура обивки в боковом свете](docs/images/kitchen-91efa7c/dining.png)](docs/images/kitchen-91efa7c/dining.png)<br>Фактура обивки в боковом свете |

## Требования и запуск

- Unity **6000.7.1f1**, URP **17.7.0**. Версии зафиксированы в [ProjectVersion.txt](ProjectSettings/ProjectVersion.txt) и [манифесте пакетов](Packages/manifest.json).
- Видеокарта и драйвер с поддержкой Direct3D 12, вычислительных шейдеров, аппаратной трассировки и встроенных запросов RayQuery.
- Git LFS для загрузки мешей сцены Car.

```sh
git lfs install
git clone https://github.com/Psyxoz13/LucentPath.git
```

Откройте проект через Unity Hub, загрузите [Kitchen](Assets/Scenes/Kitchen.unity) и включите Play Mode. В разделе **Window → Analysis → Rendering Debugger → LucentPath** выберите игровую камеру и проверьте **Reconstruction Active** и **Samples Per Pixel**. Параметры запуска DX12, управление камерой и сборка для Windows описаны в [руководстве по запуску](docs/running.md).

## Документация

- [Оглавление документации](docs/README.md)
- [Запуск и сборка для Windows](docs/running.md)
- [Настройка материалов](docs/shaders.md#material-authoring)
- [Написание шейдеров на ShaderLab и HLSL](docs/shaders.md#writing-shaders)
- [Таблица материалов и данные на GPU](docs/shaders.md#material-data-path)
- [Проходы рендеринга](docs/rendering.md)
- [Профилирование GPU](docs/performance.md)

## Конвейер рендеринга

| Этап | Реализация |
| --- | --- |
| Видимость | Шейдеры DXR ray generation и closest hit, компактизация очередей продолжения путей, встроенные теневые запросы |
| Перенос света | Next-event estimation для аналитических источников и окружения, multiple importance sampling, раздельные лимиты отскоков и русская рулетка |
| Материалы | Параметры OpenPBR, шероховатое отражение и пропускание, покрытие, тонкая плёнка, эмиссия и подповерхностное рассеяние |
| Нативная реконструкция | Раздельная история для освещения поверхности, отражения и пропускания, временное накопление и фильтрация à-trous с учётом границ |
| Сэмплирование | Полное, адаптивное и шахматное |
| Опциональные интеграции | [NRD REBLUR](Native/LucentPathReblur/README.md), DLSS Super Resolution, DLAA и [Streamline](Native/LucentPathStreamline/README.md) для Ray Reconstruction, Reflex и Frame Generation |

Основные точки входа в код — [интеграция с URP](Assets/LucentPath/Scripts/RenderPipeline/UrpRenderer/LucentPathUrpRenderer.cs), [рендеринг камеры](Assets/LucentPath/Scripts/RenderPipeline/LucentPathRenderer.cs) и [шейдер генерации лучей](Assets/LucentPath/Shaders/DXR/Passes/DXRLucentPathPass_RayGen.raytrace).

## Сцены и профилирование

| Сцена | Нагрузка |
| --- | --- |
| [Kitchen](Assets/Scenes/Kitchen.unity) | Интерьерное освещение, глянцевые отражения и стекло |
| [Car](Assets/Scenes/Car.unity) | Освещение открытой сцены, растительность и вода |
| [Lights](Assets/Scenes/Lights.unity), [Mirror](Assets/Scenes/Mirror.unity), [Glass](Assets/Scenes/Glass.unity) | Проверки прямого света, отражения и пропускания |

В [руководстве по профилированию](docs/performance.md) указаны ревизия рендерера, оборудование, параметры нагрузки и методика замеров Kitchen.

## Лицензия

Исходный код LucentPath распространяется по [PolyForm Noncommercial 1.0.0](LICENSE.md). Условия сторонних компонентов и ассетов собраны на [странице лицензирования](docs/licensing.md).
