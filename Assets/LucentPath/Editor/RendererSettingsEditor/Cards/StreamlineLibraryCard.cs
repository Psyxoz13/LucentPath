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

        public override bool ShouldDraw(RendererSettingsEditorContext context) => Asset?.StreamlineSettings != null;

        public override void BuildUiToolkit(RendererSettingsEditorContext context, VisualElement parent)
        {
            var settings = Asset?.StreamlineSettings;

            if (settings == null)
            {
                return;
            }

            AddTextField(parent, "Runtime Directory", () => settings.RuntimeDirectory, value => settings.RuntimeDirectory = value,
                "Directory containing the Streamline runtime DLLs. Relative paths resolve from the project root.");

            AddTextField(parent, "Log Directory", () => settings.LogDirectory, value => settings.LogDirectory = value,
                "Directory where Streamline writes sl.log and NGX diagnostic files.");

            AddTextField(parent, "NGX Application ID", () => settings.ApplicationId, value => settings.ApplicationId = value,
                "Optional numeric ID assigned by NVIDIA. An empty field uses the Unity project GUID.");

            AddTextField(parent, "NGX Project ID", () => settings.ProjectId, value => settings.ProjectId = value,
                "Optional project GUID override for NGX. An empty field uses the Unity project GUID.");

            AddToggleField(parent, "Load Downloaded Plugins",
                () => settings.IsLoadDownloadedPlugins, value => settings.IsLoadDownloadedPlugins = value,
                "Allows Streamline to load downloaded NVIDIA plugin updates when available.");

            AddToggleField(parent, "Allow OTA Updates",
                () => settings.IsOverTheAirUpdatesAllowed, value => settings.IsOverTheAirUpdatesAllowed = value,
                "Allows Streamline OTA plugin/model updates according to NVIDIA guidance.");
        }
    }
}
