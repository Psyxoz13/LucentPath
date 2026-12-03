using LucentPath.Rendering;
using UnityEditor;
using UnityEditor.Rendering;

namespace LucentPath.Editor.Volume
{
    [CustomEditor(typeof(LucentTonemapVolume))]
    public class LucentTonemapVolumeEditor : VolumeComponentEditor
    {
        private SerializedDataParameter _mode;
        private SerializedDataParameter _look;
        private SerializedDataParameter _defaultContrastLut;
        private SerializedDataParameter _applyInSceneView;

        public override void OnEnable()
        {
            var properties = new PropertyFetcher<LucentTonemapVolume>(serializedObject);

            _mode = Unpack(properties.Find(x => x.Mode));
            _look = Unpack(properties.Find(x => x.Look));
            _defaultContrastLut = Unpack(properties.Find(x => x.DefaultContrastLut));
            _applyInSceneView = Unpack(properties.Find(x => x.ApplyInSceneView));
        }

        public override void OnInspectorGUI()
        {
            PropertyField(_mode);

            var mode = (LucentTonemapMode)_mode.value.intValue;

            bool overrideMode = _mode.overrideState.boolValue;
            if (overrideMode && mode == LucentTonemapMode.None)
                return;

            PropertyField(_applyInSceneView);
            if (!overrideMode || mode == LucentTonemapMode.AgX)
            {
                PropertyField(_look);
                PropertyField(_defaultContrastLut);
            }
            EditorGUILayout.HelpBox("Tonemapping settings switch at 50% effective Volume weight.", MessageType.Info);
        }
    }
}
