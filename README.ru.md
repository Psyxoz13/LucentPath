# LucentPath

**Трассировщик путей реального времени с архитектурой wavefront для Unity 6 и Universal Render Pipeline.**

[English](README.md) · [Запуск и настройка](docs/running.md) · [Как устроен кадр](docs/rendering.md) · [Замеры GPU](docs/performance.md)

![Сцена Kitchen в LucentPath. В окнах за кухонным островом отражаются подвесные светильники](docs/images/kitchen-91efa7c/overview.png)

*Kitchen · 1920 × 1080 · Native · 1 сэмпл на пиксель · GeForce RTX 5070. DLSS и генерация кадров отключены.*

Посмотрите на отражение светильников в окне. При движении камеры оконная рама, отражение и комната за стеклом смещаются по экрану с разной скоростью. Если переносить весь предыдущий кадр по движению стекла, отражение будет тянуться за рамой.

LucentPath раздельно накапливает освещение поверхности, отражение и пропускание. На гладких границах диэлектриков рендерер трассирует дополнительные пути и записывает, куда попали лучи. Это позволяет отдельно решать, какую часть истории отражения можно использовать в новом кадре.

## Галерея Kitchen

Нажмите на кадр, чтобы открыть его в полном разрешении. Все кадры отрендерены в Unity в режиме Play Mode при 1920 × 1080.

| [![Отражение светильника в полированном мраморе](docs/images/kitchen-91efa7c/marble.png)](docs/images/kitchen-91efa7c/marble.png)<br>Отражение светильника в полированном мраморе | [![Стекло, сатиновый пластик и керамика](docs/images/kitchen-91efa7c/vase.png)](docs/images/kitchen-91efa7c/vase.png)<br>Стекло, сатиновый пластик и керамика |
| :--- | :--- |
| [![Стеклянный самолёт](docs/images/kitchen-91efa7c/glass-plane-t5.png)](docs/images/kitchen-91efa7c/glass-plane-t5.png)<br>Стеклянный самолёт с лимитом пропускания в пять отскоков | [![Фактура обивки в боковом свете](docs/images/kitchen-91efa7c/dining.png)](docs/images/kitchen-91efa7c/dining.png)<br>Фактура обивки в боковом свете |

## Первый запуск

В репозитории лежит готовый проект Unity. Проверенная конфигурация — **Windows x64, Direct3D 12, Unity 6000.6.9f1, URP 17.6.0 и GeForce RTX 5070**. Нужна видеокарта с поддержкой аппаратной трассировки лучей и встроенных запросов RayQuery.

```sh
git clone https://github.com/Psyxoz13/LucentPath.git
```

1. Добавьте в Unity Hub папку, где находятся `Assets`, `Packages` и `ProjectSettings`. Откройте её в [указанной версии редактора](ProjectSettings/ProjectVersion.txt). Для загрузки [зависимостей](Packages/manifest.json) Unity нужен Git в PATH.
2. Откройте [Kitchen](Assets/Scenes/Kitchen.unity) и нажмите **Play**. Сцена ShaderWarmup автоматически переходит к следующей сцене только в собранном приложении.
3. Щёлкните по окну Game. Удерживайте **правую кнопку мыши**, чтобы осмотреться. **WASD** перемещают камеру, **Q / E** опускают и поднимают её, **левый Shift** ускоряет движение, **левый Ctrl** замедляет.
4. Откройте **Window → Analysis → Rendering Debugger → LucentPath**. Выберите игровую камеру и проверьте **Reconstruction Active**, **Samples Per Pixel** и лимиты отскоков. Поле **Reconstruction Requested** показывает, какой режим запросили настройки.

### Как посмотреть нативный рендер

Чтобы воспроизвести режим галереи, выберите **Native** в **Reconstruction → Method → Mode**. Затем выберите режим фильтрации в **Native Denoiser → A-Trous Filter → Denoiser Mode**. [LucentPath_Renderer](Assets/Settings/LucentPath_Renderer.asset)

| Режим | Что меняется |
| --- | --- |
| Native | Поддерживает адаптивную выборку и Checkerboard. Включённый Checkerboard сокращает число затеняемых пикселей примерно вдвое от выбранного бюджета |
| Native Full Rate | Затеняет каждый пиксель в исходном разрешении |
| Reblur | Передаёт совместимые диффузные и зеркальные сигналы в NVIDIA NRD. Требует DX12 и 1 SPP. Для стекла и неба сохраняется обработка LucentPath |

Если настройки в инспекторе и в кадре расходятся, проверьте **Sampling Profile Override**, **Light Paths Profile Override** и **Native Denoiser Profile Override**. Значения для конкретной камеры могут меняться под действием Volume. Причину сброса накопления показывает **Last History Reset**.

Kitchen берёт **1 SPP** и лимиты отскоков из Renderer Asset. Для кадра со стеклянным самолётом задайте **Transmission Bounces = 5** в **Renderer Defaults → Light Paths** и проверьте эффективное значение в отладчике. Настройки Volume сцены могут переопределять этот лимит. [Настройка Volume](docs/running.md#volumes)

## С чего начать изучение

| Сцена | Что проверить |
| --- | --- |
| [Lights](Assets/Scenes/Lights.unity) | Измените размер прямоугольного источника и проследите за шириной полутени и формой блика |
| [Emission](Assets/Scenes/Emission.unity) | Сравните яркость самой излучающей поверхности и шум на освещённом ею объекте |
| [Mirror](Assets/Scenes/Mirror.unity) | Сопоставьте отражённую геометрию в **ReflectionSignal** с итоговым кадром |
| [Glass](Assets/Scenes/Glass.unity) | Переключайтесь между **ReflectionSignal** и **TransmissionSignal** при движении камеры |
| [Kitchen](Assets/Scenes/Kitchen.unity) | Сравните время кадра внутри комнаты и у верхнего стекла при одинаковых настройках |

Для собственных материалов выберите **Path Tracing RP/Default**. В карте материала красный канал задаёт металличность, зелёный — шероховатость. Если исходная текстура хранит гладкость, её нужно инвертировать. Для первого опыта со стеклом используйте замкнутую сетку с нормалями наружу, нулевую металличность и ненулевой вес пропускания.

## Как устроен рендерер

Кастомный URP-рендерер записывает RenderGraph камеры. Ядро LucentPath управляет структурой ускорения и ресурсами камер, а цикл трассировки чередует DXR и вычислительные шейдеры. После пересечения активные пути собираются в очереди по сложности материала. Один проход оценивает прямое освещение, следующий выбирает направление продолжения пути. [URP-рендерер](Assets/LucentPath/Scripts/RenderPipeline/UrpRenderer/LucentPathUrpRenderer.cs) · [Ядро LucentPath](Assets/LucentPath/Scripts/RenderPipeline/LucentPathRenderer.cs) · [Цикл трассировки](Assets/LucentPath/Scripts/RenderPipeline/DXR/DXRPathTracingRayGenPass.cs)

Для прямого света рендерер явно выбирает источники и направления окружения (NEE). Если до источника можно дойти и при выборке BSDF, вклад обеих стратегий взвешивается с учётом их плотностей вероятности (MIS). Для стекла теневой луч может возвращать цветное пропускание.

Подробные руководства на английском языке содержат ссылки на реализацию.

- [Запуск, материалы, Volume и сборка Windows](docs/running.md)
- [Путь от первичного луча до восстановления истории](docs/rendering.md)
- [Профилирование, позиции камер и результаты Kitchen](docs/performance.md)
- [Создание материалов](Assets/LucentPath/Shaders/Sdk/README.md) · [Интеграция REBLUR](Native/LucentPathReblur/README.md) · [Интеграция Streamline](Native/LucentPathStreamline/README.md)

## Производительность

В двух запусках Windows Release на RTX 5070 при 1920 × 1080, Native с Checkerboard, 1 SPP и лимитах 3 / 4 / 4 отскока время GPU по 95-му перцентилю в движении составило **25,61–26,79 мс** внутри Kitchen и **30,39–31,67 мс** у стекла. DLSS, Ray Reconstruction и генерация кадров были отключены. Обе позиции превысили бюджет **25 мс** для 40 кадров в секунду в этих запусках. Замеры относятся к ревизии до обновления материалов и освещения Kitchen. [Ревизия и протокол замеров](docs/performance.md)
