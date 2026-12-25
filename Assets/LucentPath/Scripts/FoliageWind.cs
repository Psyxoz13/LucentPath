using UnityEngine;

namespace LucentPath.Rendering
{
    [DisallowMultipleComponent]
    public sealed class FoliageWind : MonoBehaviour
    {
        [SerializeField] private Transform[] _plants;
        [SerializeField, Range(0f, 3f)] private float _swayDegrees = 0.65f;
        [SerializeField, Range(0f, 3f)] private float _speed = 1.15f;
        [SerializeField] private Vector2 _direction = new Vector2(1f, 0.35f);

        private Quaternion[] _rest;
        private float[] _phase;

        private void OnEnable()
        {
            if (_plants == null)
                return;

            _rest = new Quaternion[_plants.Length];
            _phase = new float[_plants.Length];
            for (int i = 0; i < _plants.Length; i++)
            {
                var plant = _plants[i];
                if (!plant)
                    continue;

                _rest[i] = plant.localRotation;
                var position = plant.position;
                _phase[i] = position.x * 0.71f + position.z * 0.24f;
            }
        }

        private void LateUpdate()
        {
            if (_rest == null)
                return;

            var axis = new Vector3(_direction.y, 0f, -_direction.x).normalized;
            float time = Time.time * _speed;
            for (int i = 0; i < _rest.Length; i++)
            {
                var plant = _plants[i];
                if (!plant)
                    continue;

                float phase = _phase[i] - time;
                float angle = _swayDegrees * (0.72f * Mathf.Sin(phase) + 0.28f * Mathf.Sin(phase * 2.37f));
                plant.localRotation = Quaternion.AngleAxis(angle, axis) * _rest[i];
            }
        }

        private void OnDisable()
        {
            if (_rest == null)
                return;

            for (int i = 0; i < _rest.Length; i++)
                if (_plants[i])
                    _plants[i].localRotation = _rest[i];

            _rest = null;
        }
    }
}
