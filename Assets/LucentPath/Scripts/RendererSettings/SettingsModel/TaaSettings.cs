using System;

namespace LucentPath.Rendering.Settings
{
    [Serializable]
    public class TaaSettings
    {
        public bool IsEnabled = true;
        public bool IsProjectionJitterEnabled = true;
        public float Feedback = .9f;
    }
}
