using System.Runtime.InteropServices;
using UnityEngine;

namespace LucentPath.Rendering
{
    [StructLayout(LayoutKind.Sequential)]
#pragma warning disable 0649
    internal struct GpuShadowWork
    {
        public uint PathIndex;
        public uint Flags;
        public Vector4 Guide0;
        public Vector2 Motion;
    }
}
