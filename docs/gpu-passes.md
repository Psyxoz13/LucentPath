[Документация](README.md) / [Методика Kitchen](performance.md)

# Car · стоимость проходов GPU после изменений диэлектриков

**Первый приоритет — видимость и освещение вторичных путей.** На неподвижной камере в Native очередь теней занимает 18,74 мс, пересечения продолжений 14,55 мс, вычисление NEE до обработки очереди 8,19 мс. В RR при меньшем внутреннем разрешении первые две стадии всё ещё занимают 9,26 и 9,01 мс. Время подготовки списков выживших путей в обоих случаях не превышает 0,10 мс по медиане.

## Короткая проверка SRP после edb17e6 · 2026-12-27

[Сырые отсчёты](srp-replay.csv) · [Сравнение M1](direct-dxr.md)

Unity 6000.7.1f1, D3D12, RTX 5070, изолированная копия с локальными материалами и сценами. Camera.Render в Editor, выход 960×540, DLSS RR Full Rate, смещение камеры по X на 0,001 за шаг. GPU Recorder измеряет LucentPath.DXR.PathTracingRayGen. Отдельные запуски, чтение счётчика с задержкой. Нулевое значение означает отсутствие замера. В Car исходная серия меняет уровень с 60 до 27 мс, поэтому для описания конца прогона взяты общие шаги 15–19. Медианы в мс.

| Сцена | edb17e6 | Через TraceRay передан луч и состояние перечитано | Повторная загрузка луча и состояния | Итоговая однократная загрузка |
|---|---:|---:|---:|---:|
| Car | 26,855 | 27,674 | 27,610 | 27,173 |
| Kitchen | 15,744 | 16,500 | 16,914 | 17,130 |

Ускорение не подтверждено. Разница в конце серии неблагоприятна, особенно в Kitchen. Отдельные запуски не позволяют установить причину. Подтверждена экономия 32 байт на пиксель рабочих буферов. Вызовы пустых бакетов остаются с нулём групп. Дополнительных async-проходов нет.

На шагах 9 и 19 среднее абсолютное отличие RGB8 от исходного рендера составило 0,71 и 0,71 для Car, 1,14 и 1,13 для Kitchen. Максимумы 49 и 98 соответственно. Два запуска исходного кода на шаге 9 различались в среднем на 1,70 и 1,51. Эта проверка не доказывает эквивалентность всех материалов или временную стабильность.

[Unity 6000.7 DispatchRays](https://docs.unity3d.com/6000.7/Documentation/ScriptReference/Rendering.CommandBuffer.DispatchRays.html) · [DXR HLSL](https://microsoft.github.io/DirectX-Specs/d3d/Raytracing.html) · [NVIDIA, path tracing performance](https://github.com/NVIDIA-RTX/Whitepapers/blob/main/pt_performance_whitepaper/README.md) · [Microsoft, TraceRay](https://github.com/microsoft/DirectX-Graphics-Samples/blob/master/Samples/Desktop/D3D12Raytracing/src/D3D12RaytracingSimpleLighting/Raytracing.hlsl)

## Условия и достоверность

27 декабря 2026 · рабочая копия f1759be с локальными изменениями Car, материалов и пакетов · Unity Editor 6000.7.1f1, DX12 · RTX 5070, драйвер 617.14. Main Camera, FOV 39°, позиция (−3,05, 1,05, −4,15), кватернион (0,024446, 0,303047, −0,007777, 0,952631). Вывод 1920×1080. Native трассирует 1920×1080, DLSS Quality — 1280×720. Настройки рендера — 1 SPP, глубины 3/4/4, Russian roulette с 2, Path Reuse включён. RR и REBLUR работают в Full Rate. SR со штатным фильтром и Native используют Adaptive + Checkerboard с исходной квотой 75%.

Каждый режим запускался в отдельном Play Mode. После 120 кадров прогрева взяты 180 кадров без скриншотов. В движении на шаге n от 1 до 300 камера сдвигалась вправо относительно исходной позы на 0,28 sin(2πn/90) м и поворачивалась вокруг локальной Y на 4 sin(2πn/90) градусов. Скорость задана на кадр. На маршруте добавлены вложенные маркеры накопления. Порядок запусков указан в таблице.

| Режим (↔ движение) | GPU P50 | GPU P95 | Интервал P50 | Интервал P95 | PathTracingRayGen P50 |
| --- | ---: | ---: | ---: | ---: | ---: |
| RR (rr) | 41,94 | 43,43 | 41,93 | 43,53 | 39,20 |
| SR (sr) | 44,55 | 45,45 | 44,56 | 45,59 | 37,32 |
| Native (nat) | 94,78 | 97,24 | 94,79 | 97,50 | 79,49 |
| REBLUR + SR (srnrd) | 41,91 | 43,62 | 41,95 | 43,63 | 38,60 |
| RR повтор (rr2) | 41,35 | 43,02 | 41,37 | 43,24 | 38,67 |
| SR ↔ (srmove) | 44,27 | 45,48 | 44,29 | 45,62 | 37,00 |
| Native ↔ (natmove) | 92,13 | 93,52 | 92,19 | 94,35 | 76,73 |
| RR ↔ (rrmove) | 39,90 | 40,58 | 40,00 | 41,31 | 37,34 |

**Как читать таблицы.** Время в мс. В таблицах проходов приведена медиана суммы вызовов за кадр. [CSV](car-gpu.csv) содержит также P95 и число блоков. Прочерк означает отсутствие блока. Звёздочка у имени обозначает дополнительный замер для аудита. Остальные имена имеют префикс LucentPath.DXR. Вложенные строки, альтернативные срезы и процентили складывать нельзя. Время кадра получено через FrameTimingManager, интервал — между вызовами beginCameraRendering, маркеры — через Recorder с задержкой в три кадра. Сопоставление только по распределениям внутри прогона.

У первого и повторного RR разница медиан 0,59 мс. Разницу RR и REBLUR в сотые доли мс здесь нельзя считать выигрышем. В архиве CarStages на 79eb0d7 контрольные RR base и end дали 40,04 и 42,60 мс при том же размере и ракурсе. Текущие результаты лежат внутри этого разброса. Изменились материалы, сцена и границы измерений. Для оценки эффекта патча нужен парный A/B с одной версией контента. Замеры Editor с дополнительными маркерами не заменяют [приёмку в Release](performance.md#recreate-the-workload).

## Подготовка кадра и первичная видимость

| Проход | RR | SR | Native | REBLUR + SR | SR ↔ | Native ↔ | RR ↔ |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `Build*` | 0,17 | 0,16 | 0,16 | 0,16 | 0,16 | 0,16 | 0,17 |
| `Decay*` | 0,00 | 0,00 | 0,00 | 0,00 | 0,00 | 0,00 | 0,00 |
| `Adaptive.Guides` | — | 4,03 | 10,90 | — | 4,08 | 10,57 | — |
| `Adaptive.Allocation` | — | 2,45 | 5,99 | — | 2,50 | 5,84 | — |
| `TaaCoverage` | — | — | 5,97 | — | — | 5,81 | — |
| `PrimarySample` | 7,24 | 0,45 | 0,92 | 7,05 | 0,45 | 0,90 | 6,86 |

[Рендерер](../Assets/LucentPath/Scripts/RenderPipeline/LucentPathRenderer.cs) обновляет видимые экземпляры, таблицу материалов и источники. Build охватывает только GPU-команду построения RTAS. Обход сцены на CPU, подготовка текстурных массивов и смена Mesh LOD отдельно не измерены. Decay оборачивает условный вызов CSDecayGuidingField. Нулевое время оболочки не подтверждает запуск ядра.

В [DXR](../Assets/LucentPath/Shaders/DXR/Passes/DXRLucentPathPass_RayGen.raytrace) Adaptive.Guides трассирует первичную видимость и может сохранить payload. Adaptive.Allocation включает RayGenTaaCoverage при наличии владельцев субпикселей, иначе RayGenAdaptiveCoverage, затем RayGenAdaptiveBudget. В Native практически вся стоимость распределения приходится на TaaCoverage. Вне Adaptive этот маркер возможен и перед TAA.

PrimarySample использует сохранённое попадание либо трассирует луч. При сравнении RR и SR видимая экономия в этой строке частично объясняется переносом трассировки в Adaptive.Guides. [Маска](../Assets/LucentPath/Shaders/LucentPathCheckerboard.hlsl) при Guide2.z > 0,5 требует полную частоту даже сверх квоты. Реальный процент пикселей с расчётом освещения этим замером не определён.

## Транспорт по операциям

| Проход | RR | SR | Native | REBLUR + SR | SR ↔ | Native ↔ | RR ↔ |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `Shade.Primary` | 6,53 | 6,81 | 14,59 | 6,46 | 6,74 | 14,03 | 6,29 |
| `Shade.Bounce` | 15,79 | 13,35 | 26,78 | 15,56 | 13,22 | 25,76 | 15,15 |
| `Buckets*` | 0,41 | 0,39 | 0,83 | 0,41 | 0,39 | 0,83 | 0,41 |
| `CoverageLighting` | 14,28 | 12,58 | 25,81 | 14,03 | 12,43 | 24,78 | 13,62 |
| `Light*` | 4,75 | 3,21 | 7,01 | 4,69 | 3,16 | 6,77 | 4,65 |
| `Nee*` | 4,05 | 4,03 | 8,19 | 4,01 | 4,02 | 7,97 | 4,02 |
| `Replay*` | 9,26 | 9,28 | 18,74 | 9,16 | 9,19 | 18,01 | 8,97 |
| `Advance*` | 3,40 | 3,17 | 6,44 | 3,39 | 3,15 | 6,24 | 3,38 |
| `RTASIntersectResolve` | 9,01 | 7,06 | 14,55 | 8,78 | 6,94 | 14,04 | 8,61 |
| `Survivors*` | 0,05 | 0,05 | 0,10 | 0,05 | 0,05 | 0,10 | 0,05 |
| `SpatialPathReuse` | 0,11 | 0,07 | 0,20 | 0,11 | 0,07 | 0,20 | 0,11 |
| `ResolveSecondaryGuides` | — | 0,22 | 0,49 | 0,21 | 0,22 | 0,47 | — |
| `Checker*` | — | 0,27 | 0,59 | — | 0,27 | 0,60 | — |

[Цикл диспетчеризации](../Assets/LucentPath/Scripts/RenderPipeline/DXR/DXRPathTracingRayGenPass.cs) при этих настройках имеет три начальных Shade.Primary и семь Shade.Bounce. Первый маркер включает старт обеих дополнительных плоскостей. CoverageLighting вложен в Shade и объединяет Light и Replay. На пути без уплотнения RayGenCoverageLighting вызывается без отдельного маркера.

- Buckets измеряет CSCompactPaths и CSBuildShadeArgs после CSClearPathArgs. Light запускает RayGenPrimaryLighting по активным индексам основной плоскости.
- Nee охватывает две очереди CSShadeNee на последующих вершинах и дополнительных плоскостях. Replay обрабатывает GpuShadowWork в RayGenCoverageLighting. В очереди есть готовые направляющие теней и запросы повторной оценки освещения. Время Replay не даёт цену отдельного AnyHit, число лучей или долю повторов.
- Advance охватывает обе очереди CSShadeAdvance с выборкой BSDF, обновлением среды, веса и состояния. RTASIntersectResolve включает RayGenMain, обработку попадания или промаха и при нужной глубине CSCompactSurvivingPaths. Только последнее измерено как Survivors.
- SpatialPathReuse включает подготовку пар, завершение продолжений и разрешение ячеек основной плоскости. Первичная очистка ячеек при сбросе находится за пределами этого маркера. ResolveSecondaryGuides формирует направляющие отражения и пропускания. Checker восстанавливает пропуски через CSCheckerboardResolve.

## Те же операции по ветвям

| Проход | RR | SR | Native | REBLUR + SR | SR ↔ | Native ↔ | RR ↔ |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `Main*` | 29,05 | 18,44 | 38,81 | 28,53 | 18,24 | 37,17 | 27,74 |
| `DeltaReflectionPlane` | 0,30 | 2,07 | 4,26 | 0,30 | 2,06 | 4,22 | 0,30 |
| `First*` | 1,56 | 8,04 | 16,26 | 1,55 | 7,92 | 15,73 | 1,53 |
| `Second*` | 0,92 | 1,01 | 1,15 | 0,92 | 1,00 | 1,14 | 0,89 |

Main, First и Second измерены вокруг трёх вызовов DispatchPathPlane. Они уже содержат шейдинг и пересечения из предыдущей таблицы. DeltaReflectionPlane охватывает только два запуска RayGenDeltaReflectionPlane и RayGenSecondDeltaReflectionPlane перед соответствующими циклами.

При одинаковом входе 720p First занимает 8,04 мс в SR и 1,56 мс в RR. В Native — 16,26 мс при стоимости двух запусков 4,25 мс. [SplitPrimaryDielectric](../Assets/LucentPath/Shaders/LucentPathShading.hlsl) при раздельном дальнем освещении допускает смешанные гладкие объёмные диэлектрики. В основной ветви остаётся пропускание, первичный NEE выполняется один раз, отражающая ветвь включает диффузную долю. Для следующей вершины действует более строгий тест. Различия режимов затрагивают и маску, и транспорт. Эту разницу нельзя целиком приписать воде.

## История, фильтрация и вывод

| Проход | RR | SR | Native | REBLUR + SR | SR ↔ | Native ↔ | RR ↔ |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `DLSS.RayReconstruction` | 2,25 | — | — | — | — | — | 2,26 |
| `RRInputs*` | 0,08 | — | — | — | — | — | 0,08 |
| `AccumulateFrame` | — | 2,24 | 4,94 | — | 2,24 | 4,93 | — |
| `NRDPrep*` | — | — | — | 1,26 | — | — | — |
| `Reblur` | — | — | — | 1,10 | — | — | — |
| `Denoise.Surface` | — | 1,27 | 2,65 | — | 1,26 | 2,65 | — |
| `Denoise.Reflection` | — | 1,51 | 3,26 | — | 1,53 | 3,32 | — |
| `Denoise.Transmission` | — | 0,65 | 1,36 | 0,69 | 0,69 | 1,41 | — |
| `Denoise.HistoryFix` | — | 1,40 | 2,83 | 0,24 | 1,49 | 2,95 | — |
| `Denoise.Atrous` | — | 2,01 | 4,46 | 0,44 | 2,00 | 4,44 | — |
| `Denoise.Composite` | — | 0,09 | 0,22 | 0,08 | 0,09 | 0,22 | — |
| `SRInputs*` | — | 0,06 | — | 0,06 | 0,05 | — | — |
| `DLSS.SuperResolution` | — | 0,73 | — | 0,65 | 0,73 | — | — |
| `Motion*` | — | 0,13 | — | 0,13 | 0,13 | — | — |
| `TAA*` | — | — | 2,23 | — | — | 2,49 | — |
| `Blit` | 0,10 | 0,10 | 0,10 | 0,10 | 0,10 | 0,10 | 0,10 |

При успешном RR маркер DLSS.RayReconstruction включает RRInputs (CSPrepareRayReconstruction) и Streamline. Нативное накопление и фильтрация пропускаются. При отказе RR рендерер достраивает вторичные направляющие вне PathTracingRayGen и сбрасывает историю накопления.

[Нативное накопление](../Assets/LucentPath/Scripts/RenderPipeline/DXR/DXRKernelLibrary.cs) и [HLSL](../Assets/LucentPath/Shaders/LucentPathPass_AccumulateFrame.hlsl) в движении, мс

| Проход | SR ↔ | Native ↔ |
| --- | ---: | ---: |
| `CSBuildSurfaceFastHistory*` | 0,079 | 0,169 |
| `CSReflectionPrePass*` | 0,205 | 0,466 |
| `CSClearSecondaryArgs*` | 0,001 | 0,001 |
| `CSClearBootstrapArgs*` | 0,001 | 0,001 |
| `CSCompactSecondary*` | 0,022 | 0,041 |
| `CSFinalizeSecondaryArgs*` | 0,002 | 0,002 |
| `CSAccumulateFrameSpecular*` | 0,018 | 0,035 |
| `CSAccumulateSecondary*` | 1,102 | 2,511 |
| `CSAccumulateFrame*` | 0,614 | 1,373 |
| `CSFinalizeBootstrapArgs*` | 0,002 | 0,002 |
| `CSBootstrapSurface*` | 0,194 | 0,329 |

CSBuildSurfaceFastHistory и CSReflectionPrePass готовят быструю историю и вход отражения. Clear и Finalize обслуживают аргументы косвенного запуска. CSCompactSecondary отбирает пиксели, которые пропускает полноэкранный CSAccumulateFrameSpecular. CSAccumulateSecondary обрабатывает список и занимает около половины AccumulateFrame в Native. CSAccumulateFrame обновляет поверхность, а CSBootstrapSurface обрабатывает список участков, которым нужна начальная оценка. Без уплотнения остаются два полноэкранных накопления после подготовительных стадий.

[Фильтр](../Assets/LucentPath/Scripts/RenderPipeline/Runtime/DenoisePassCore.cs) группирует CSHistoryFix и итерации CSAtrousFilter по сигналам. HistoryFix и Atrous в таблице повторно показывают те же затраты по типу операции. Composite собирает CSBuildLightingAliases либо CSResolveReblur. В [REBLUR](../Assets/LucentPath/Scripts/RenderPipeline/DXR/ReblurFrameResources.cs) NRDPrep включает Reblur (CSPrepareReblur и событие плагина) и CSAccumulateTransmission. Штатный фильтр остаётся только на пропускании.

SRInputs измеряет CSPrepareBuffers до DLSS.SuperResolution. В сам маркер SR может входить CSAntiFirefly. Motion охватывает CSDlssMotionResolve после SR. Даже при фиксированной камере анимация материалов или изменение трансформов могут исключить CSDlssStationaryResolve. Этот проход не зарегистрирован. TAA измеряет CSTaaResolve без последующих копий истории. Blit включает выбранный вариант вывода, в том числе Bloom, тональную компрессию и FXAA при выполнении условий.

Отдельных времён нет для загрузки таблиц, запекания LUT материалов, перестройки CDF и alias-таблиц окружения, CSPresampleEnvironment, очистки ключей теней, копий истории, внутренних стадий плагинов и отдельных операций Blit. CSPrepareFrameGenerationGuides и генерация представляемых кадров не оценивались. Эти затраты нельзя вычислять вычитанием медиан. Полный кадр Editor включает работу за пределами LucentPath.

## Следующие проверки по приоритету

[Измерения очереди теней](shadow-replay.md) уточняют первый пункт для Car. В Native зафиксировано 5,17 млн TraceRay за кадр в девяти запусках Replay. Отдельных записей готовых направляющих в этом ракурсе не было.

1. **Тени.** Разделить записи направляющих и пересчёт освещения в Replay. Записать размер очереди, число запросов видимости и шагов пропускания по глубине и плоскости. В старом CarStages удаление листвы снизило кадр с 40,04 до 27,49 мс, но изменило и видимость, и освещение. Проверять отдельно на одинаковой геометрии и покрытии.
2. **Продолжения и первая ветвь.** Для RayGenMain измерить число активных лучей, долю промахов и вызовы AnyHit по материалам. Сопоставить долю разделённых диэлектриков с First и Main. Контролировать энергию отражения и пропускания, шум и шлейфы на воде. Начинать с трассировки, поскольку уплотнение выживших занимает малую часть RTASIntersectResolve.
3. **Первичная видимость.** Сравнить Adaptive и Full Rate с одним денойзером, одинаковой камерой и разрешением. Записать долю переиспользования payload, размер маски до и после принудительной выборки для преломления, количество лучей покрытия. В Native отдельно проверять TaaCoverage и устойчивость тонких силуэтов.
4. **История.** Снять долю активных вторичных пикселей и время CSAccumulateSecondary, затем профиль отражения по итерациям à-trous. Воспроизвести движение и остановку камеры. Для каждого изменения проверять P50/P95 полного кадра и качество на одном и том же маршруте.

## Первичные источники

[Unity 6000.7 Recorder](https://docs.unity3d.com/6000.7/Documentation/ScriptReference/Profiling.Recorder-gpuElapsedNanoseconds.html) · [Unity FrameTimingManager](https://docs.unity3d.com/6000.7/Documentation/ScriptReference/FrameTimingManager.html) · [UnityCsReference](https://github.com/Unity-Technologies/UnityCsReference/blob/master/Runtime/Profiler/ScriptBindings/Sampler.bindings.cs) · [DXR и HLSL](https://microsoft.github.io/DirectX-Specs/d3d/Raytracing.html) · [NVIDIA RTX Best Practices](https://developer.nvidia.com/blog/best-practices-for-using-nvidia-rtx-ray-tracing-updated/) · [PBRT, диэлектрики](https://pbr-book.org/4ed/Reflection_Models/Dielectric_BSDF) · [NRD](https://github.com/NVIDIA-RTX/NRD) · [Streamline](https://github.com/NVIDIA-RTX/Streamline)
