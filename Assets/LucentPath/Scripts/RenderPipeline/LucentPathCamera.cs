using UnityEngine;

namespace LucentPath.Rendering
{
    [DisallowMultipleComponent, RequireComponent(typeof(Camera))]
    public sealed class LucentPathCamera : MonoBehaviour
    {
        public bool DisplayOnly;
        public LayerMask VolumeLayerMask = 1;
        public Transform VolumeTrigger;
        public bool AllowHdrOutput = true;
        public Camera[] Overlays = System.Array.Empty<Camera>();
    }
}
