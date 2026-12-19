using System;
using UnityEngine;
using UnityEngine.SceneManagement;
using Ugevr.Il2Cpp;

// Independent owner of the controlled scenes. Update reads the previous
// LateUpdate, then changes the fixture before the next observation.
public sealed class CameraScenario : MonoBehaviour
{
    public Camera original;
    Camera replacement;
    int stage, sequence, initialScene;
    Snapshot previous;
    bool finished, transitioned;

    internal void Awake() { DontDestroyOnLoad(gameObject); }

    static void Require(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
    }

    Snapshot Read()
    {
        Snapshot s;
        Require(StartupCamera.Read(out s), "missing_snapshot");
        Require(s.sequence == ++sequence, "sequence");
        Debug.Log("UGEVR_SAMPLE " + s.sequence + " " + s.generation + " " + s.camera +
            " " + s.scene + " " + s.destroyed + " " + s.x);
        return s;
    }

    static void Expect(Snapshot s, Camera expected, int generation, bool destroyed, float x)
    {
        Require(s.generation == generation &&
            s.destroyed == (destroyed ? 1 : 0), "lifetime_" + s.sequence + "_" + s.generation + "_" + s.destroyed);
        if (expected == null)
        {
            Require(s.camera == 0 && s.scene == 0 && s.x == 0 && s.qw == 0, "stale_pose");
            return;
        }
        Require(s.camera == expected.GetInstanceID() && s.scene == expected.gameObject.scene.handle, "identity");
        Require(Math.Abs(s.x - x) < .001f && s.y == 2 && s.z == -3 &&
            Math.Abs(s.qx) < .001f && Math.Abs(s.qz) < .001f &&
            Math.Abs(s.qy - .7071068f) < .001f && Math.Abs(s.qw - .7071068f) < .001f, "world_pose");
    }

    static void ExpectPrevious(Snapshot s, Snapshot prior)
    {
        Require(s.generation == prior.generation && s.destroyed == 0 &&
            s.camera == prior.camera && s.scene == prior.scene &&
            s.x == prior.x && s.y == prior.y && s.z == prior.z &&
            s.qx == prior.qx && s.qy == prior.qy && s.qz == prior.qz && s.qw == prior.qw,
            "stale_transition_" + s.sequence);
    }

    internal void Update()
    {
        if (finished) return;
        try
        {
            switch (stage++)
            {
                case 0:
                    initialScene = SceneManager.GetActiveScene().handle;
                    break;
                case 1:
                    Require(original != null, "initial_camera");
                    Expect(Read(), original, 1, false, 11);
                    original.transform.position = new Vector3(12, 2, -3);
                    break;
                case 2:
                    Expect(Read(), original, 1, false, 12);
                    original.enabled = false;
                    GameObject obj = new GameObject("Replacement");
                    obj.tag = "MainCamera";
                    replacement = obj.AddComponent<Camera>();
                    obj.transform.position = new Vector3(23, 2, -3);
                    obj.transform.rotation = Quaternion.Euler(0, 90, 0);
                    break;
                case 3:
                    previous = Read();
                    Expect(previous, replacement, 2, false, 23);
                    Destroy(replacement.gameObject);
                    break;
                case 4:
                    // Destruction can become visible on either side of LateUpdate.
                    Snapshot gap = Read();
                    transitioned = gap.destroyed == 1;
                    if (transitioned) Expect(gap, null, 2, true, 0);
                    else ExpectPrevious(gap, previous);
                    Require(replacement == null, "destroy_pending");
                    break;
                case 5:
                    Expect(Read(), null, 2, !transitioned, 0);
                    original.enabled = true;
                    break;
                case 6:
                    previous = Read();
                    Expect(previous, original, 3, false, 12);
                    SceneManager.LoadScene(1, LoadSceneMode.Single);
                    break;
                case 7:
                    Snapshot change = Read();
                    Require(original == null && Camera.main != null &&
                        SceneManager.GetActiveScene().handle != initialScene, "scene");
                    transitioned = change.destroyed == 1;
                    if (transitioned) Expect(change, Camera.main, 4, true, 37);
                    else ExpectPrevious(change, previous);
                    break;
                case 8:
                    Expect(Read(), Camera.main, 4, !transitioned, 37);
                    StartupCamera.Disable();
                    StartupCamera.Disable();
                    break;
                default:
                    Snapshot empty = default(Snapshot);
                    Require(!StartupCamera.Read(out empty) &&
                        StartupCamera.UgevrCameraV1(StartupCamera.Operation.Read, StartupCamera.Size, ref empty)
                        == StartupCamera.Status.Drained, "drain");
                    if (stage < 12) return;
                    finished = true;
                    Debug.Log("UGEVR_IL2CPP verified=motion,replacement,destroyed,absent,scene,drain");
                    Application.Quit(0);
                    break;
            }
        }
        catch (Exception e)
        {
            finished = true;
            Debug.Log("UGEVR_IL2CPP refusal=scenario_" + e.Message);
            Application.Quit(1);
        }
    }
}
