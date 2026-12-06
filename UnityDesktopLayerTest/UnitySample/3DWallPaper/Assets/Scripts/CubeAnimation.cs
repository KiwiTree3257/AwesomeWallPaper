
using UnityEngine;

public class CubeAnimation : MonoBehaviour
{
    [SerializeField] private Vector3 rotationSpeed = new Vector3(30f, 60f, 20f);

    void Update()
    {
        transform.Rotate(rotationSpeed * Time.deltaTime);
    }
}
