using UnityEngine;

public class CameraFly : MonoBehaviour
{
    [SerializeField] private Vector3 _movement;

    private void Update()
    {
        transform.position += _movement * Time.deltaTime;
    }
}
