using System.Runtime.InteropServices;
using UnityEngine;

namespace LucentPath.Rendering
{
#pragma warning disable 0649
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuStoredHit
    {
        public uint FlagsMaterial;
        public float T;
        public uint InstanceMaterial;
        public uint Reserved;

        public Vector4 PositionPacked;

        public uint PackedNormalsRoughAnisoTangentX;
        public uint PackedNormalsRoughAnisoTangentY;
        public uint PackedNormalsRoughAnisoTangentZ;
        public uint PackedNormalsRoughAnisoTangentW;

        public Vector2 Uv;
    }
#pragma warning restore 0649
}
