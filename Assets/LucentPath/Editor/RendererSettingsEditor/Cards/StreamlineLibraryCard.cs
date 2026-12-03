using UnityEngine.UIElements;

namespace LucentPath.EditorUi.RendererSettings
{
    internal class StreamlineLibraryCard : RendererSettingsEditorCardBase
    {
        public StreamlineLibraryCard(LucentPathRendererSettingsEditor editor)
            : base(
                editor,
                "Streamline Runtime Library",
                "Controls Streamline plugin discovery, log output, and official initialization flags used by the native bridge.")
        { }

        public override bool ShouldDraw(RendererSettingsEditorContext context) => Asset?.StreamlineSettings?.IsRuntimeActive == true;

        public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent)
        {
            var settings = Asset?.StreamlineSettings;

            if (settings == null)
            {
                return;
            }

            RegisterConditionalElement(
                AddTextField(parent, "Runtime Directory", () => settings.RuntimeDirectory, value => settings.RuntimeDirectory = value,
                "Directory containing sl.interposer.dll, sl.common.dll, sl.dlss_d.dll, and nvngx_dlssd.dll. Relative paths are resolved from the Unity project root by the managed bridge."),
                () => settings.IsStreamlineActive);

            RegisterConditionalElement(AddTextField(parent, "Log Directory", () => settings.LogDirectory, value => settings.LogDirectory = value,
                "Directory where Streamline writes sl.log and NGX diagnostic files."),
                () => settings.IsStreamlineActive);

            RegisterConditionalElement(
                AddTextField(parent, "NGX Application ID", () => settings.ApplicationId, value => settings.ApplicationId = value,
                "Optional numeric ID assigned by NVIDIA. An empty field uses the Unity project GUID."),
                () => settings.IsStreamlineActive);

            RegisterConditionalElement(AddTextField(parent, "NGX Project ID", () => settings.ProjectId, value => settings.ProjectId = value,
                "Optional project GUID override for NGX. An empty field uses the Unity project GUID."),
                () => settings.IsStreamlineActive);

            RegisterConditionalElement(
                AddToggleField(
                    parent,
                    "Load Downloaded Plugins",
                    () => settings.IsLoadDownloadedPlugins,
                    value => settings.IsLoadDownloadedPlugins = value,
                    "Allows Streamline to load downloaded NVIDIA plugin updates when available."),
                () => settings.IsStreamlineActive);

            RegisterConditionalElement(
                AddToggleField(
                    parent,
                    "Allow OTA Updates",
                    () => settings.IsOverTheAirUpdatesAllowed,
                    value => settings.IsOverTheAirUpdatesAllowed = value,
                    "Allows Streamline OTA plugin/model updates according to NVIDIA guidance."),
                () => settings.IsStreamlineActive);
        }
    }
}
