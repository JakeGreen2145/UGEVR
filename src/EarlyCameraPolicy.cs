#if UGEVR_UNITY_EARLY
using System;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Ugevr
{
    internal struct EarlyCameraPolicy
    {
        internal readonly Camera Source;
        readonly int epoch, level;
        readonly string levelName;

        internal EarlyCameraPolicy(int epoch)
        {
            this.epoch = epoch;
            level = Application.loadedLevel;
            levelName = Application.loadedLevelName;
            Source = Select();
        }

        // Level notifications catch reloads of the same level. Poll as well
        // in case the active level changed before its callback reached us.
        internal bool Current(int currentEpoch)
        {
            return Source && epoch == currentEpoch && level == Application.loadedLevel &&
                levelName == Application.loadedLevelName && Select() == Source;
        }

        internal static void RequirePlayer(string version, string device)
        {
            if (!Regex.IsMatch(version ?? "", @"\A(4\.[2-7]\.[0-9]+|5\.0\.0)([fp][0-9]+)?\z"))
                throw new NotSupportedException("Unsupported early Unity player: " + version);
            if (Unity50.Classify(device) != LegacyGraphicsDeviceType.Direct3D11)
                throw new NotSupportedException("Early Mono requires D3D11.");
        }

        static bool Eligible(Camera camera)
        {
            return camera && camera.enabled && camera.gameObject.activeInHierarchy &&
                !camera.orthographic && !camera.targetTexture && camera.cullingMask != 0 &&
                (camera.clearFlags == CameraClearFlags.Skybox || camera.clearFlags == CameraClearFlags.SolidColor);
        }

        static Camera Select()
        {
            var main = Camera.main;
            if (Eligible(main)) return main;
            Camera result = null;
            foreach (var camera in Camera.allCameras)
            {
                if (!Eligible(camera)) continue;
                if (result) return null;
                result = camera;
            }
            return result;
        }
    }
}
#endif
