using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace LucentPath.Rendering
{
    [CreateAssetMenu(menuName = "Rendering/URP LucentPath Renderer", fileName = "LucentPath_Renderer")]
    public sealed class LucentPathRendererData : LucentPathRendererSettings
    {
        protected override LucentPathUrpCameraPass CreateCameraPass() => new LucentPathRenderPass(this);
    }
}
