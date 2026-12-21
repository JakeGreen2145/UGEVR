using System;
using System.Collections.Generic;
using UnityEngine;

namespace Ugevr
{
    public sealed class OverlayLayerLease : IDisposable
    {
        static readonly string[] EmptyErrors=new string[0];
        struct Entry {public GameObject Object;public int Layer;public bool Attempted;}
        readonly List<Entry> entries;
        readonly Dictionary<int,GameObject> owned;
        List<string> errors;
        readonly int sceneScanLimit;
        readonly OverlayWallTiming timing;
        bool applied,disposed;
        public readonly int Layer;
        public int Mask {get {return 1<<Layer;}}
        public int ObjectCount {get {return entries.Count;}}
        public int DestroyedObjects {get;private set;}
        public string[] Errors {get {return errors==null || errors.Count==0 ? EmptyErrors : errors.ToArray();}}
        public OverlayLayerLease(IEnumerable<GameObject> objects,int requestedLayer=-1,int sceneScanLimit=OverlayLayerInventory.DefaultScanLimit,OverlayWallTiming timing=null)
        {
            OverlayLayerInventory.ValidateScanLimit(sceneScanLimit);
            this.sceneScanLimit=sceneScanLimit;
            this.timing=timing;
            if(requestedLayer!=-1 && (requestedLayer<8 || requestedLayer>31))
                throw new ArgumentOutOfRangeException("requestedLayer","UI isolation layer must be -1 for automatic selection or 8 through 31.");
            OverlayLayerInventory inventory=OverlayLayerInventory.Capture(requestedLayer,sceneScanLimit,timing);
            Layer=-1;
            if(requestedLayer!=-1)
            {
                if(inventory.OccupiedCount(requestedLayer)!=0)
                    throw new OverlayLayerSelectionException("Explicit UI isolation layer is occupied by loaded scene objects, including inactive objects.",inventory,requestedLayer);
                Layer=requestedLayer;
            }
            else for(int layer=31;layer>=8;--layer)
                if(inventory.OccupiedCount(layer)==0 && String.IsNullOrEmpty(inventory.Name(layer))) {Layer=layer;break;}
            if(Layer<0) throw new OverlayLayerSelectionException("No unused unnamed scene layer is available for after-effects UI capture.",inventory,requestedLayer);
            var list=objects as List<GameObject>;
            var sized=objects as ICollection<GameObject>;
            int capacity=sized!=null?Math.Min(sized.Count,8192):0;
            entries=new List<Entry>(capacity);
            owned=new Dictionary<int,GameObject>(capacity);
            if(list!=null)
            {
                for(int i=0;i<list.Count;++i)
                    AddOwned(list[i],inventory,requestedLayer);
            }
            else
            {
                foreach(GameObject gameObject in objects)
                    AddOwned(gameObject,inventory,requestedLayer);
            }
        }
        void AddOwned(GameObject gameObject,OverlayLayerInventory inventory,int requestedLayer)
        {
            if(gameObject==null) return;
            int id=gameObject.GetInstanceID();
            if(owned.ContainsKey(id)) return;
            if(entries.Count>=8192) throw new OverlayLayerSelectionException("UI layer selection exceeds 8192 objects; use an explicit profile selection.",inventory,requestedLayer);
            entries.Add(new Entry {Object=gameObject,Layer=gameObject.layer});
            owned.Add(id,gameObject);
        }
        void AddError(string message)
        {
            if(errors==null) errors=new List<string>();
            if(errors.Count<64) errors.Add(message);
        }
        public void Apply()
        {
            if(disposed) throw new ObjectDisposedException("OverlayLayerLease");
            CheckExclusive("before borrow");
            applied=true;
            for(int i=0;i<entries.Count;++i)
            {
                var entry=entries[i];
                if(entry.Object==null) continue;
                entry.Attempted=true;
                entries[i]=entry;
                entry.Object.layer=Layer;
            }
        }
        public void ValidateExclusive(string stage="validation")
        {
            CheckExclusive(stage);
        }
        void CheckExclusive(string stage)
        {
            // Every component's layer/scene ownership belongs to its GameObject.
            // One complete GameObject query includes non-renderers and inactive objects.
            long queryStart=timing==null?0:OverlayWallTiming.Timestamp();
            UnityEngine.Object[] objects=Resources.FindObjectsOfTypeAll(typeof(GameObject));
            long queryTicks=timing==null?0:OverlayWallTiming.Timestamp()-queryStart;
            long inspectionStart=timing==null?0:OverlayWallTiming.Timestamp();
            int scanned=0,targetLayer=Layer;bool complete=false;
            try
            {
                for(int i=0;i<objects.Length;++i)
                {
                    var item=(GameObject)objects[i];
                    if(scanned>=sceneScanLimit) throw new InvalidOperationException("UI layer validation exceeds the configured "+sceneScanLimit+" GameObject inspection limit. The UI pass was skipped.");
                    ++scanned;
                    // Most objects are on other layers. Avoid scene and identity native getters for them.
                    if(item==null || item.layer!=targetLayer) continue;
                    GameObject owner;
                    if(owned.TryGetValue(item.GetInstanceID(),out owner) && owner!=null) continue;
                    var scene=item.scene;
                    if(scene.IsValid() && scene.isLoaded)
                        throw new InvalidOperationException("An unowned scene object entered the isolated UI layer: "+item.name+". The UI pass was skipped.");
                }
                complete=true;
            }
            finally
            {
                if(timing!=null) timing.RecordScan(stage,objects.Length,scanned,complete,queryTicks,OverlayWallTiming.Timestamp()-inspectionStart);
            }
        }
        public void Dispose()
        {
            if(disposed) return;disposed=true;if(!applied) return;
            RecordExclusiveFailure("before layer restoration");
            for(int i=0;i<entries.Count;++i)
            {
                var entry=entries[i];
                if(!entry.Attempted) continue;
                if(entry.Object==null) {++DestroyedObjects;continue;}
                try
                {
                    if(entry.Object.layer==entry.Layer) continue;
                    if(entry.Object.layer!=Layer)
                    {
                        AddError("UI object layer changed while borrowed: "+entry.Object.name+". Its newer layer was preserved.");
                        continue;
                    }
                    entry.Object.layer=entry.Layer;
                    if(entry.Object.layer!=entry.Layer) AddError("UI object layer did not restore: "+entry.Object.name);
                }
                catch(Exception error) {AddError("UI layer restore: "+error.Message);}
            }
            RecordExclusiveFailure("after layer restoration");
        }
        void RecordExclusiveFailure(string stage)
        {
            try {ValidateExclusive(stage);}
            catch(Exception error) {AddError("UI layer exclusivity "+stage+": "+error.Message);}
        }
    }
}
