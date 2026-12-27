using System.Runtime.InteropServices;

namespace LucentPath.Rendering
{
    [StructLayout(LayoutKind.Sequential)]
#pragma warning disable 0649
    internal struct GpuShadowWork
    {
        public uint PathIndex;
        public uint Flags;
    }
}
