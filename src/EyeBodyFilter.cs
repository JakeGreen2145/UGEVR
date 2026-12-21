using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // Optional first-person body filter. Never change layers shared with scenery.
    internal sealed class EyeBodyFilter
    {
        readonly string cameraName, parentName, meshName, accessoryParent, accessoryName;
        MeshRenderer accessory;
        Camera owner;
        SkinnedMeshRenderer target;
        float retryAt;
        internal string Status { get; private set; }

        internal EyeBodyFilter(string selector)
        {
            string[] names=selector.Split('/');
            if((names.Length!=3 && names.Length!=5) || Array.Exists(names,n=>n.Trim().Length==0 || n.Trim()!=n))
                throw new ArgumentException("EyeBodyFilter expects camera/parent/mesh with optional /accessoryParent/accessory names.");
            cameraName=names[0]; parentName=names[1]; meshName=names[2];
            if(names.Length==5) {accessoryParent=names[3]; accessoryName=names[4];}
        }

        bool Matches(SkinnedMeshRenderer mesh,Camera camera,float radius)
        {
            if(mesh==null || !mesh.enabled || !mesh.gameObject.activeInHierarchy ||
               mesh.name!=meshName || (camera.cullingMask & (1<<mesh.gameObject.layer))==0) return false;
            var parent=mesh.transform.parent;
            return parent!=null && parent.name==parentName &&
                mesh.bounds.SqrDistance(camera.transform.position)<=radius*radius;
        }

        bool IsAccessory(MeshRenderer mesh)
        {
            return mesh!=null && mesh.enabled && mesh.gameObject.activeInHierarchy &&
                mesh.name==accessoryName && mesh.transform.parent!=null &&
                mesh.transform.parent.name==accessoryParent &&
                mesh.transform.IsChildOf(target.transform.parent);
        }

        internal Borrow Begin(Camera camera,double unitsPerMeter)
        {
            Status="camera_mismatch";
            if(owner!=camera || camera.name!=cameraName)
            {
                target=null; owner=camera; retryAt=0;
                if(camera.name!=cameraName) return default(Borrow);
            }
            float radius=(float)unitsPerMeter;
            if(!Matches(target,camera,radius) || (accessoryName!=null && !IsAccessory(accessory)))
            {
                target=null; accessory=null;
                Status="no_unique_match";
                float now=Time.realtimeSinceStartup;
                if(now<retryAt) return default(Borrow);
                retryAt=now+1f;
                SkinnedMeshRenderer found=null;
                foreach(SkinnedMeshRenderer mesh in UnityEngine.Object.FindObjectsOfType(typeof(SkinnedMeshRenderer)))
                {
                    if(!Matches(mesh,camera,radius)) continue;
                    if(found!=null) return default(Borrow);
                    found=mesh;
                }
                target=found;
                if(target==null) return default(Borrow);
                if(accessoryName!=null)
                {
                    Status="no_unique_accessory";
                    foreach(var mesh in target.transform.parent.GetComponentsInChildren<MeshRenderer>())
                    {
                        if(!IsAccessory(mesh)) continue;
                        if(accessory!=null) {accessory=null;return default(Borrow);}
                        accessory=mesh;
                    }
                    if(accessory==null) return default(Borrow);
                }
            }
            var scope=new Borrow(this);
            try
            {
                scope.Hide();
                Status="borrowed";
                return scope;
            }
            catch {scope.Dispose();throw;}
        }

        internal struct Borrow : IDisposable
        {
            readonly EyeBodyFilter filter;
            readonly Renderer body,attachment;
            readonly ShadowCastingMode bodyMode,attachmentMode;
            bool bodyWritten,attachmentWritten;
            internal Borrow(EyeBodyFilter filter)
            {
                this.filter=filter;
                body=filter.target;
                attachment=filter.accessory;
                bodyMode=body.shadowCastingMode;
                attachmentMode=attachment!=null?attachment.shadowCastingMode:default(ShadowCastingMode);
                bodyWritten=false;
                attachmentWritten=false;
            }
            internal void Hide()
            {
                if(bodyMode!=ShadowCastingMode.ShadowsOnly) Apply(body,ref bodyWritten);
                if(attachment!=null && attachmentMode!=ShadowCastingMode.ShadowsOnly)
                    Apply(attachment,ref attachmentWritten);
            }
            static void Apply(Renderer mesh,ref bool written)
            {
                written=true;
                mesh.shadowCastingMode=ShadowCastingMode.ShadowsOnly;
                if(mesh.shadowCastingMode!=ShadowCastingMode.ShadowsOnly)
                    throw new InvalidOperationException("Body renderer rejected ShadowsOnly.");
            }
            public void Dispose()
            {
                if(filter==null) return;
                filter.Status="restoring";
                try {if(attachmentWritten) Restore(attachment,attachmentMode);}
                finally {if(bodyWritten) Restore(body,bodyMode);}
                if(filter.Status=="restoring")
                    filter.Status=attachment==null?"restored":"restored_with_accessory";
            }
            void Restore(Renderer mesh,ShadowCastingMode original)
            {
                if(mesh==null) {filter.Status="destroyed";return;}
                if(mesh.shadowCastingMode==original) return;
                if(mesh.shadowCastingMode!=ShadowCastingMode.ShadowsOnly)
                {
                    filter.Status="changed_by_game";
                    throw new InvalidOperationException("Body renderer changed during eye rendering. Preserved game state.");
                }
                mesh.shadowCastingMode=original;
                if(mesh.shadowCastingMode!=original)
                    throw new InvalidOperationException("Failed to restore body renderer.");
            }
        }
    }
}
