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
        int instanceId;
        long selection;
        bool disposed, lost;
        public event Action Releasing;

        public CameraLifetime(RenderActivity activity)
        {
            this.activity=activity;
            SceneManager.activeSceneChanged+=ActiveChanged;
            try { SceneManager.sceneUnloaded+=Unloaded; }
            catch { SceneManager.activeSceneChanged-=ActiveChanged; throw; }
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
            GameObject owner=candidate.gameObject;
            if(owner==null || !owner.activeInHierarchy) return false;
            result=owner.scene;
            return result.IsValid() && result.isLoaded;
        }

        public static bool DesktopCandidate(Camera candidate)
        {
            Scene ignored;
            return TryScene(candidate,out ignored) && candidate.targetTexture==null && !candidate.orthographic;
        }

        // UI hints outweigh clear mode. A depth-only world camera can still
        // be the best source, and menu-only scenes retain a usable fallback.
        static int SceneRank(Camera candidate)
        {
            string name=candidate.name ?? String.Empty;
            bool ui=candidate.cullingMask==(1<<5) ||
                name.StartsWith("UICamera",StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("UI Camera",StringComparison.OrdinalIgnoreCase) ||
                name.Equals("UI",StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("HUD",StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Overlay",StringComparison.OrdinalIgnoreCase);
            var flags=candidate.clearFlags;
            bool clearsColor=flags==CameraClearFlags.Skybox || flags==CameraClearFlags.SolidColor;
            return (ui ? 0 : 2)+(clearsColor ? 1 : 0);
        }

        public static bool PreferredMain(Camera candidate)
        {
            return DesktopCandidate(candidate) && SceneRank(candidate)==3;
        }

        // Some games (e.g. Escape Simulator) render Camera.main into a full-size
        // offscreen RenderTexture and blit it from an overlay camera. CameraState
        // saves and restores targetTexture, so admit a live color-clearing main
        // camera whose RenderTexture is scene-sized rather than falling back to UI.
        public static bool OffscreenSceneMain(Camera candidate)
        {
            Scene ignored;
            if(!TryScene(candidate,out ignored) || candidate.orthographic) return false;
            var target=candidate.targetTexture;
            return target!=null && target.IsCreated() && target.width>=256 && target.height>=256 && SceneRank(candidate)==3;
        }

        public static Camera Fallback(Camera[] candidates)
        {
            return candidates==null ? null : Fallback(candidates,candidates.Length);
        }

        public static Camera Fallback(Camera[] candidates,int count)
        {
            if(candidates==null) return null;
            int limit=count<candidates.Length ? count : candidates.Length;
            Camera selected=null;
            int best=-1;
            for(int i=0;i<limit;++i)
            {
                Camera candidate=candidates[i];
                if(!DesktopCandidate(candidate)) continue;
                int rank=SceneRank(candidate);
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
            instanceId=id;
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
            SceneManager.activeSceneChanged-=ActiveChanged;
            SceneManager.sceneUnloaded-=Unloaded;
            Clear();
        }
    }
}
