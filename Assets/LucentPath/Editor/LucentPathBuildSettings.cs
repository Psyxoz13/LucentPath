using UnityEditor;
using UnityEngine;

namespace LucentPath.Editor
{
    [FilePath("ProjectSettings/LucentPathBuildSettings.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class LucentPathBuildSettings : ScriptableSingleton<LucentPathBuildSettings>
    {
        private const string _frameGenerationMenu = "Lucent Path/Build Settings/Include DLSS Frame Generation";

        [SerializeField] private bool _includeFrameGeneration = true;

        internal bool IncludeFrameGeneration => _includeFrameGeneration;

        [MenuItem(_frameGenerationMenu)]
        private static void ToggleFrameGeneration()
        {
            instance._includeFrameGeneration = !instance._includeFrameGeneration;
            instance.Save(true);
            Menu.SetChecked(_frameGenerationMenu, instance.IncludeFrameGeneration);
        }

        [MenuItem(_frameGenerationMenu, true)]
        private static bool ValidateFrameGeneration()
        {
            Menu.SetChecked(_frameGenerationMenu, instance.IncludeFrameGeneration);
            return true;
        }
    }
}
