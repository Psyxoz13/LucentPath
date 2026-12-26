# LucentPath REBLUR для Unity DX12

В Renderer Asset выберите **Native Denoiser → A-Trous Filter → Denoiser Mode → Reblur**. Фактический режим виден в **Rendering Debugger → LucentPath → Reconstruction Active**. При недоступном плагине или неподдерживаемом числе сэмплов используется Native Full Rate. При смене режима история сбрасывается.

При 1 SPP и полной плотности REBLUR обрабатывает диффузный свет и отражения первого слоя, включая отражение на стекле. Только пропускание через стекло использует CSAccumulateTransmission и штатный пространственный фильтр. CSResolveReblur объединяет результаты с эмиссией. Для неба и несовпадающих первичных сэмплов берётся текущий цвет. DLSS SR получает готовый композит. Активный RR имеет приоритет и пропускает REBLUR.

LucentPathReblurV2 передаёт NRD текущий и предыдущий сдвиг сэмпла в пикселях входа со знаком, обратным сдвигу проекции. Для оси Y матрицы имеют вид P′ = F P F и V′ = F V, где F = diag(1, −1, 1, 1). Motion равен prevUV − UV без джиттера и prevViewZ − viewZ. Матрицы проекции без джиттера. CSPrepareReblur и CSResolveReblur используют парные NRD_MaterialFactors. R10G10B10A2 отделяет стекло идентификатором 1 от остальных материалов с идентификатором 0. Нули для пропущенных лобов сохраняются для AREA_5X5.

GPU-маркер `LucentPath.DXR.Reblur` включает подготовку и вызов NRD. Пропускание и композиция измеряются отдельно. [Unity 6000.7 Native plug-ins](https://docs.unity3d.com/6000.7/Documentation/Manual/low-level-native-plugin-rendering-extensions.html) · [HLSL Load](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-to-load) · [NRD 4.18](https://github.com/NVIDIA-RTX/NRD/blob/v4.18.0/README.md) · [CommonSettings](https://github.com/NVIDIA-RTX/NRD/blob/v4.18.0/Include/NRDSettings.h)

## Сборка Windows x64

В PowerShell из корня проекта с CMake 3.30+ и установленным MSVC x64 выполните команды. Укажите путь к Unity Editor, содержащему `Data/PluginAPI`.

```powershell
git clone --depth 1 --branch v4.18.0 https://github.com/NVIDIA-RTX/NRD.git Temp/LucentNRD-SDK
cmake -S Temp/LucentNRD-SDK -B Temp/LucentNRD-SDK/build -A x64 -DNRD_NRI=ON -DNRD_STATIC_LIBRARY=ON -DNRI_STATIC_LIBRARY=ON -DNRD_EMBEDS_SPIRV_SHADERS=OFF -DNRD_EMBEDS_DXBC_SHADERS=OFF -DNRD_NORMAL_ENCODING=2
cmake --build Temp/LucentNRD-SDK/build --config Release
cmake -S Native/LucentPathReblur -B Temp/LucentReblurPlugin -A x64 "-DNRD_ROOT=$((Resolve-Path Temp/LucentNRD-SDK).Path)" '-DUNITY_EDITOR_ROOT=E:/UnityProjects/6000.7.1f1/Editor'
cmake --build Temp/LucentReblurPlugin --config Release
Copy-Item -LiteralPath Temp/LucentReblurPlugin/Release/LucentPathReblurV2.dll -Destination Assets/LucentPath/Plugins/x86_64
```

При обновлении SDK синхронизируйте `NRD.hlsli` и сгенерированный `NRDConfig.hlsli` в `Assets/LucentPath/Shaders/ThirdParty/NRD` с собранным экземпляром SDK. [Unity 6000.7 Native plug-in rendering extensions](https://docs.unity3d.com/6000.7/Documentation/Manual/low-level-native-plugin-rendering-extensions.html) · [NRD Integration](https://github.com/NVIDIA-RTX/NRD/blob/v4.18.0/Integration/NRDIntegration.h)
