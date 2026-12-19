using UnityEngine;
using UnityEngine.SceneManagement;

// Player-side ground truth. Does not reference the plugin, loader or bridge.
public sealed class Scenario : MonoBehaviour
{
    public Camera original;
    Camera replacement;
    int frame;

    void Awake()
    {
        Debug.Log("HOST_VERSION " + Application.unityVersion);
        DontDestroyOnLoad(gameObject);
    }

    void Update()
    {
        switch (++frame)
        {
            case 10:
                original.transform.position = new Vector3(12, 2, -3);
                break;
            case 15:
                original.enabled = false;
                var obj = new GameObject("Replacement");
                obj.tag = "MainCamera";
                replacement = obj.AddComponent<Camera>();
                obj.transform.position = new Vector3(23, 2, -3);
                obj.transform.rotation = Quaternion.Euler(0, 90, 0);
                break;
            case 20: Destroy(replacement.gameObject); break;
            case 25: original.enabled = true; break;
            case 30: SceneManager.LoadScene(1, LoadSceneMode.Single); break;
            case 40: Application.Quit(0); break;
        }
        if (frame == 8 || frame == 13 || frame == 18 || frame == 23 || frame == 28 || frame == 38)
        {
            Camera c = Camera.main;
            int id = c != null && c.isActiveAndEnabled && c.gameObject.scene.isLoaded ? c.GetInstanceID() : 0;
            int scene = SceneManager.GetActiveScene().handle;
            Debug.Log("HOST_TRUTH " + frame + " " + Time.frameCount + " " + id + " " + scene + " " +
                (id == 0 ? 0 : Mathf.RoundToInt(c.transform.position.x)) + " " +
                (id == 0 ? 0 : Mathf.RoundToInt(c.transform.rotation.y * 1000)));
        }
    }
}
