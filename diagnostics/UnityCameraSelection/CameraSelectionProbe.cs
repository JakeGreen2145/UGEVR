using System;
using System.IO;
using System.Threading;
using Ugevr;
using UnityEngine;

public sealed class CameraSelectionProbe : MonoBehaviour
{
    static void Child(Transform parent)
    {
        var obj = new GameObject("Lens/A");
        obj.transform.SetParent(parent, false);
        obj.AddComponent<MeshRenderer>();
        obj.SetActive(false);
    }

    void Start()
    {
        int code = 1;
        try
        {
            string dir = Path.GetDirectoryName(Application.consoleLogPath);
            var identity = File.ReadAllLines(Path.Combine(dir, "identity.txt"));
            var cameraRoot = new GameObject("ApprovedCamera");
            var approved = cameraRoot.AddComponent<Camera>();
            var excluded = new GameObject("Outside");
            Child(excluded.transform);
            var browser = new AuthoringBrowser(Thread.CurrentThread, true);
            Debug.Log("SELECTION " + Application.unityVersion + " " + SystemInfo.graphicsDeviceType);
            foreach (string name in new[] { "camera-objects", "duplicate" })
            {
                Child(approved.transform);
                string yaml;
                var status = browser.Snapshot(new[] { approved.gameObject }, identity[0], identity[1], out yaml);
                Debug.Log("SELECTION " + name + " " + status + " children=" + approved.transform.childCount);
                if (status != AuthoringStatus.Complete) throw new InvalidOperationException("snapshot failed");
                File.WriteAllText(Path.Combine(dir, name + ".yaml"), yaml, new System.Text.UTF8Encoding(false));
            }
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-controlledCameraOperations") >= 0)
            {
                gameObject.AddComponent<CameraOperationsProbe>().Begin(approved, browser);
                Debug.Log("SELECTION exit 0");
                return;
            }
            code = 0;
        }
        catch (Exception e) { Debug.LogException(e); }
        Debug.Log("SELECTION exit " + code);
        Application.Quit(code);
    }
}
