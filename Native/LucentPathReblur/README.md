# LucentPath REBLUR для Unity DX12

В Renderer Asset откройте **Native Denoiser → A-Trous Filter → Denoiser Mode**. **Native Full Rate** и **Reblur** используют исходное разрешение, полный набор пикселей и нативную презентацию. Для REBLUR требуется 1 SPP. Режим **Native** использует штатные настройки checkerboard и DLSS. Смена режима сбрасывает историю камеры. Фактический режим виден в **Rendering Debugger → LucentPath → Reconstruction Active**.

REBLUR обрабатывает шумные диффузный и спекулярный сигналы совместимых непрозрачных пикселей. Ветвь использует линейную глубину, нежиттерированный 2.5D motion, roughness, упакованную нормаль и hit distance первого отскока выбранной лобы. Стекло, небо и пиксели с несовпадением владельцев гайда и джиттерного сэмпла берут штатные сигналы LucentPath. В REBLUR-режиме основной Surface fallback берётся из временной истории. Отражения fallback и пропускание сохраняют штатную пространственную фильтрацию. Профилируйте отдельно маркер `LucentPath.DXR.Reblur` и весь кадр, который включает оставшуюся нативную обработку и композицию. [NVIDIA NRD v4.18.0](https://github.com/NVIDIA-RTX/NRD/tree/v4.18.0) · [HLSL Texture.Load](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-to-load)

## Сборка Windows x64

В PowerShell из корня проекта с CMake 3.30+ и установленным MSVC x64 выполните команды. Укажите путь к Unity Editor, содержащему `Data/PluginAPI`.

```powershell
git clone --depth 1 --branch v4.18.0 https://github.com/NVIDIA-RTX/NRD.git Temp/LucentNRD-SDK
cmake -S Temp/LucentNRD-SDK -B Temp/LucentNRD-SDK/build -A x64 -DNRD_NRI=ON -DNRD_STATIC_LIBRARY=ON -DNRI_STATIC_LIBRARY=ON -DNRD_EMBEDS_SPIRV_SHADERS=OFF -DNRD_EMBEDS_DXBC_SHADERS=OFF -DNRD_NORMAL_ENCODING=2
cmake --build Temp/LucentNRD-SDK/build --config Release
cmake -S Native/LucentPathReblur -B Temp/LucentReblurPlugin -A x64 "-DNRD_ROOT=$((Resolve-Path Temp/LucentNRD-SDK).Path)" '-DUNITY_EDITOR_ROOT=E:/UnityProjects/6000.6.9f1/Editor'
cmake --build Temp/LucentReblurPlugin --config Release
Copy-Item -LiteralPath Temp/LucentReblurPlugin/Release/LucentPathReblur.dll -Destination Assets/LucentPath/Plugins/x86_64
```

При обновлении SDK синхронизируйте `NRD.hlsli` и сгенерированный `NRDConfig.hlsli` в `Assets/LucentPath/Shaders/ThirdParty/NRD` с собранным экземпляром SDK. [Unity 6000.6 Native plug-in rendering extensions](https://docs.unity3d.com/6000.6/Documentation/Manual/low-level-native-plugin-rendering-extensions.html) · [NRD Integration](https://github.com/NVIDIA-RTX/NRD/blob/v4.18.0/Integration/NRDIntegration.h)
