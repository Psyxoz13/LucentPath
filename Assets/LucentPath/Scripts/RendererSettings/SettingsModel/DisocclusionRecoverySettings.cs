using System;
using UnityEngine;
using UnityEngine.Serialization;

namespace LucentPath.Rendering.Settings
{
    [Serializable]
    public class DisocclusionRecoverySettings
    {
        public int SpatialBootstrapRadius = 2;
        public float SpatialBootstrapDepthRejectThreshold = .04f;
        public float SpatialBootstrapNormalThreshold = .95f;
        public float SpatialBootstrapDepthPhi = 4f;
        public float SpatialBootstrapNormalPhi = 8f;
        [Range(0f, 1f)] public float HistoryMissSpatialBlend = .8f;
        [Range(0f, 1f)] public float BootstrapCompactionThreshold = .18f;

        [Header("Shadow-aware bootstrap")]
        [Min(0f)] public float SpatialBootstrapLuminancePhi = .1f;

        [Min(0f)] public float SpatialBootstrapLuminanceFloor = .08f;
        [Min(0f)] public float SpatialBootstrapVarianceCutoff = .5f;
        [Range(0f, 1f)] public float SpatialBootstrapVarianceMinBlend = .05f;

        [Header("History repair")]
        [FormerlySerializedAs("YoungHistoryRadius")]
        [Min(0)] public int HistoryFixRadius = 2;
        [FormerlySerializedAs("YoungHistoryVarianceBoost")]
        [Min(1f)] public float RepairVarianceBoost = 3f;
    }
}

