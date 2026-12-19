using System;
using Ugevr;
using UnityEngine;

namespace UnityEngine
{
    public class MonoBehaviour : Behaviour {}
}

static class SingleViewChecks
{
    sealed class DesktopLens : MonoBehaviour
    {
        public Camera Scene;
        public int Calls;
        public void OnPreCull()
        {
            Calls++;
            Scene.projectionMatrix = Matrix4x4.Frustum(-1,1,-1,1,1,30);
        }
    }

    sealed class Effect : MonoBehaviour
    {
        public int Calls;
        public void OnPreCull() { Calls++; }
        public void OnRenderImage() {}
    }

    public static void Run(Action<bool,string> check)
    {
        const string option = "-ugevrSingleViewScript=";
        string Pin(Type type) => option + type.FullName + "@" + type.Module.ModuleVersionId;
        var flag = Pin(typeof(DesktopLens));
        var scene = new Camera();
        var script = new DesktopLens { Scene=scene };
        var effect = new Effect();
        var other = new DesktopLens { Scene=new Camera() };
        scene.AttachedComponents = new Component[]{script,effect};
        var listener = Camera.onPreRender;
        var repair = SingleViewScript.Parse(new[]{"game",flag});
        repair.RequireRoute(false,false,false,false,false);
        void Refuse<T>(Action action) where T : Exception
        {
            try { action(); }
            catch(T) { check(true,"Expected single-view refusal"); return; }
            throw new Exception("Missing single-view refusal " + typeof(T).Name);
        }

        check(SingleViewScript.Parse(new[]{"game"})==null,"No camera script override by default");
        Refuse<ArgumentException>(()=>SingleViewScript.Parse(new[]{"game",flag,flag}));
        Refuse<NotSupportedException>(()=>SingleViewScript.Parse(new[]{"game","-ugevrOpenXR",flag}));
        for (int i=0; i<5; i++)
            Refuse<NotSupportedException>(()=>repair.RequireRoute(i==0,i==1,i==2,i==3,i==4));
        Refuse<NotSupportedException>(()=>SingleViewScript.Parse(new[]{"game",Pin(typeof(Effect))}).Begin(scene));
        var stale = option+typeof(DesktopLens).FullName+"@11111111-1111-1111-1111-111111111111";
        Refuse<InvalidOperationException>(()=>SingleViewScript.Parse(new[]{"game",stale}).Begin(scene));
        Refuse<InvalidOperationException>(()=>repair.Begin(new Camera()));
        scene.AttachedComponents = new Component[]{script,effect,new DesktopLens()};
        Refuse<InvalidOperationException>(()=>repair.Begin(scene));
        scene.AttachedComponents = new Component[]{script,effect};
        check(script.enabled && effect.enabled,"Refused selections never disable components");

        float observed = 0;
        scene.RenderAction = () =>
        {
            if (script.enabled) script.OnPreCull();
            if (effect.enabled) effect.OnPreCull();
            if (other.enabled) other.OnPreCull();
            Camera.onPreRender?.Invoke(scene);
            observed = scene.projectionMatrix[0,2];
        };
        foreach (bool enabled in new[]{false,true})
        foreach (int side in new[]{-1,1})
        {
            scene.projectionMatrix = Matrix4x4.Frustum(-4+side,4+side,-3,3,1,30);
            using (var draw = enabled ? repair.Begin(scene) : null)
            {
                scene.Render();
                draw?.Verify();
            }
            check(observed==(enabled ? side*.25f : 0),"Both asymmetric views collapse without repair and survive with it");
            check(script.enabled && effect.enabled && other.enabled && Camera.onPreRender==listener,
                  "Only the selected instance is borrowed for the draw");
        }
        check(script.Calls==2 && effect.Calls==4 && other.Calls==4,"Preserve other effects and same-type scripts on other cameras");
        Refuse<ApplicationException>(()=>
        {
            using (repair.Begin(scene)) throw new ApplicationException("draw failed");
        });
        check(script.enabled && Camera.onPreRender==listener,"Failed draw restores the script and observer");
        scene.Render();
        check(observed==0 && script.Calls==3 && effect.Calls==5,"Desktop lens runs again without the remedy");
        script.enabled=false;
        using (var draw=repair.Begin(scene)) { scene.Render(); draw.Verify(); }
        check(!script.enabled,"Preserve an already disabled writer");
        script.enabled=true;
        using (var draw=repair.Begin(scene))
        {
            script.enabled=true;
            scene.Render();
            Refuse<InvalidOperationException>(draw.Verify);
        }
        check(script.enabled && Camera.onPreRender==listener,"Preserve an intervening re-enable");
        Refuse<InvalidOperationException>(()=>repair.Begin(scene));
        foreach (string fault in new[]{"missing","repeated","transient","late"})
        {
            var fresh=SingleViewScript.Parse(new[]{"game",flag});
            using (var draw=fresh.Begin(scene))
            {
                var saved=scene.projectionMatrix;
                if (fault=="transient") scene.ResetProjectionMatrix();
                if (fault!="missing") Camera.onPreRender?.Invoke(scene);
                if (fault=="repeated") Camera.onPreRender?.Invoke(scene);
                if (fault=="transient") scene.projectionMatrix=saved;
                if (fault=="late") scene.ResetProjectionMatrix();
                Refuse<InvalidOperationException>(draw.Verify);
                scene.projectionMatrix=saved;
            }
            check(script.enabled && Camera.onPreRender==listener,"Restore after "+fault+" projection observation");
        }
    }
}
