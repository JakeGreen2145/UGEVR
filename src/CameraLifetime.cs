using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Ugevr
{
    // Main-thread only. Unity can recycle instance IDs, and a persistent camera
    // can survive a scene change. Neither implies continuity of a stereo pair.
    internal sealed partial class CameraLifetime : IDisposable
    {
        readonly RenderActivity activity;
        Camera camera;
        Scene scene;
#if UGEVR_UNITY53 && !UGEVR_UNITY52
        Scene activeScene;
#endif
        int instanceId;
        long selection;
        bool disposed, lost, currentUiName;
        public event Action Releasing;

        public CameraLifetime(RenderActivity activity)
        {
            this.activity=activity;
#if !UGEVR_UNITY53
            SceneManager.activeSceneChanged+=ActiveChanged;
            try { SceneManager.sceneUnloaded+=Unloaded; }
            catch { SceneManager.activeSceneChanged-=ActiveChanged; throw; }
#endif
        }

        void ActiveChanged(Scene previous,Scene next) { Clear(); }
        void Unloaded(Scene removed)
        {
            if(!ReferenceEquals(camera,null) && scene==removed) Clear();
        }

        static bool TryScene(Camera candidate,out Scene result)
        {
            result=default(Scene);
            if(candidate==null || !candidate.enabled) return false;
#if UGEVR_UNITY53
            // There is no per-camera stereoTargetEye override in this profile.
            if (candidate.stereoEnabled) return false;
#endif
            GameObject owner=candidate.gameObject;
            if(owner==null || !owner.activeInHierarchy) return false;
#if UGEVR_UNITY52
            result = SceneManager.GetActiveScene();
            return result.IsValid();
#else
            result=owner.scene;
            return result.IsValid() && result.isLoaded;
#endif
        }

        public static bool DesktopCandidate(Camera candidate, bool allowOrthographic = false)
        {
            Scene ignored;
            return TryScene(candidate,out ignored) && candidate.targetTexture==null && (allowOrthographic || !candidate.orthographic);
        }

        static bool HasUiName(Camera candidate)
        {
            string name=candidate.name ?? String.Empty;
            return name.StartsWith("UICamera",StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("UI Camera",StringComparison.OrdinalIgnoreCase) ||
                name.Equals("UI",StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("HUD",StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Overlay",StringComparison.OrdinalIgnoreCase);
        }

        static bool ClearsColor(Camera candidate)
        {
            var flags=candidate.clearFlags;
            return flags==CameraClearFlags.Skybox || flags==CameraClearFlags.SolidColor;
        }

        static bool IsSceneSizedTarget(RenderTexture target)
        {
            return target!=null && target.IsCreated() && target.width>=256 && target.height>=256;
        }

        // UI hints outweigh clear mode. A depth-only world camera can still
        // be the best source, and menu-only scenes retain a usable fallback.
        static int SceneRank(Camera candidate)
        {
            bool ui=candidate.cullingMask==(1<<5) || HasUiName(candidate);
            return (ui ? 0 : 2)+(ClearsColor(candidate) ? 1 : 0);
        }

        public static bool PreferredMain(Camera candidate, bool allowOrthographic = false)
        {
            return DesktopCandidate(candidate, allowOrthographic) && SceneRank(candidate)==3;
        }

        // Some games (e.g. Escape Simulator) render Camera.main into a full-size
        // offscreen RenderTexture and blit it from an overlay camera. CameraState
        // saves and restores targetTexture, so admit a live color-clearing main
        // camera whose RenderTexture is scene-sized rather than falling back to UI.
        public static bool OffscreenSceneMain(Camera candidate)
        {
            Scene ignored;
            if(!TryScene(candidate,out ignored) || candidate.orthographic) return false;
            return IsSceneSizedTarget(candidate.targetTexture) && SceneRank(candidate)==3;
        }

        // Restrict offscreen Camera.main admission to routes that borrow and
        // restore targetTexture (OpenVR). OpenXR and V5 require DesktopCandidate.
        public static Camera SelectAutomatic(Camera main,Camera[] candidates,int count,bool allowOffscreenMain)
        {
            if(PreferredMain(main) || (allowOffscreenMain && OffscreenSceneMain(main))) return main;
            return Fallback(candidates,count);
        }

        // Allocation-free steady-state check for the currently tracked camera:
        // reuses the cached name classification while re-evaluating mutable
        // rendering properties (enabled/scene/orthographic/target/mask/clear).
        public bool MatchesSelectedMain(Camera candidate,bool allowOffscreenMain)
        {
            if(ReferenceEquals(candidate,null) || !ReferenceEquals(candidate,camera)) return false;
            Validate();
            if(!ReferenceEquals(candidate,camera) || candidate.orthographic || currentUiName ||
               candidate.cullingMask==(1<<5) || !ClearsColor(candidate)) return false;
            var target=candidate.targetTexture;
            return target==null || (allowOffscreenMain && IsSceneSizedTarget(target));
        }

        public static Camera Fallback(Camera[] candidates)
        {
            return candidates==null ? null : Fallback(candidates,candidates.Length);
        }

        public static Camera Fallback(Camera[] candidates,int count, bool allowOrthographic = false)
        {
            if(candidates==null) return null;
            int limit=count<candidates.Length ? count : candidates.Length;
            Camera selected=null;
            int best=-1;
            for(int i=0;i<limit;++i)
            {
                Camera candidate=candidates[i];
                if(!DesktopCandidate(candidate, allowOrthographic)) continue;
                // A portal can display 2D scenes. Avoid picking a HUD or minimap over
                // the regular perspective scene when both cameras are present.
                int rank=SceneRank(candidate) * 2 + (candidate.orthographic ? 0 : 1);
                if(rank>best || (rank==best && candidate.depth>selected.depth))
                {
                    selected=candidate;
                    best=rank;
                }
            }
            return selected;
        }

        void Validate()
        {
            if(ReferenceEquals(camera,null)) return;
#if UGEVR_UNITY53 && !UGEVR_UNITY52
            // 5.3 has no scene events. A persistent camera can stay live
            // across an active-scene switch, so check both scenes on use.
            if (activeScene != SceneManager.GetActiveScene()) { Clear(); return; }
#endif
            Scene current;
            if(!TryScene(camera,out current) || current!=scene || camera.GetInstanceID()!=instanceId)
                Clear();
        }

        public Camera Current { get { Validate(); return camera; } }

        public long Select(Camera candidate)
        {
            if(disposed) return 0;
            Scene next;
            if(!TryScene(candidate,out next)) { Clear(); return 0; }
#if UGEVR_UNITY53
            Validate();
#endif
            int id=candidate.GetInstanceID();
            if(ReferenceEquals(candidate,camera) && next==scene && id==instanceId) return selection;
            // Keep an already admitted feed across a normal switch between
            // two live cameras. New input admission always starts over.
            if(Current!=null)
            {
                if(Releasing!=null) Releasing();
                activity.CameraChanged();
            }
            camera=candidate;
            scene=next;
#if UGEVR_UNITY53 && !UGEVR_UNITY52
            activeScene=SceneManager.GetActiveScene();
#endif
            instanceId=id;
            currentUiName=HasUiName(candidate);
            return ++selection;
        }

        public bool Valid(long token)
        {
            return token>0 && token==selection && Current!=null;
        }

        public bool Submitted(long token,double now)
        {
            if(!Valid(token)) return false;
            activity.Submitted(now,instanceId);
            return true;
        }

        public void Clear()
        {
            if(Releasing!=null) Releasing();
            lost |= !ReferenceEquals(camera,null);
            camera=null;
            scene=default(Scene);
            instanceId=0;
            currentUiName=false;
            activity.Interrupt();
        }

        // Defer input release to the next owner update, outside scene events
        // and the borrowed camera scopes. A replacement cannot erase the loss.
        public bool TakeLoss()
        {
            Validate();
            bool result=lost;
            lost=false;
            return result;
        }

        public void Dispose()
        {
            if(disposed) return;
            disposed=true;
#if !UGEVR_UNITY53
            SceneManager.activeSceneChanged-=ActiveChanged;
            SceneManager.sceneUnloaded-=Unloaded;
#endif
            Clear();
        }
    }
}
