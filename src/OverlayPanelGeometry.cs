using System;
using System.Collections.Generic;

namespace Ugevr
{
    internal sealed class PanelSkewException : InvalidOperationException
    {
        public PanelSkewException() : base("UI copy requires an axis-aligned projected panel.") {}
    }

    // Bottom-left, top-left, top-right, bottom-right in per-eye pixel coordinates.
    public struct PanelPixels
    {
        public readonly int Left, Bottom, Width, Height;
        internal PanelPixels(int left,int bottom,int width,int height)
        {Left=left;Bottom=bottom;Width=width;Height=height;}
        internal static void Validate(Position[] corners,int width,int height)
        {
            if(corners==null || corners.Length!=4 || width<=0 || height<=0)
                throw new ArgumentException("Invalid panel projection.");
            foreach(var p in corners)
                if(!(p.Z>0) || Double.IsInfinity(p.Z) || !(Math.Abs(p.X)<Int32.MaxValue && Math.Abs(p.Y)<Int32.MaxValue))
                    throw new InvalidOperationException("Panel must project in front of the UI camera.");
        }
        public PanelPixels(Position[] corners,int width,int height)
        {
            Validate(corners,width,height);
            // Copy whole pixels inside the common rectangle. Reject skew instead
            // of including off-panel imagery at the corners of a canted view.
            var a=corners[0];var b=corners[1];var c=corners[2];var d=corners[3];
            if(Math.Abs(a.X-b.X)>.25 || Math.Abs(c.X-d.X)>.25 || Math.Abs(a.Y-d.Y)>.25 || Math.Abs(b.Y-c.Y)>.25)
                throw new PanelSkewException();
            Left=Math.Max(0,(int)Math.Ceiling(Math.Max(a.X,b.X)));
            Bottom=Math.Max(0,(int)Math.Ceiling(Math.Max(a.Y,d.Y)));
            int right=Math.Min(width,(int)Math.Floor(Math.Min(c.X,d.X)));
            int top=Math.Min(height,(int)Math.Floor(Math.Min(b.Y,c.Y)));
            if(right<=Left || top<=Bottom)throw new InvalidOperationException("Projected UI panel has no visible pixels.");
            Width=right-Left;Height=top-Bottom;
        }
        public bool SameRegion(PanelPixels other)
        {return Left==other.Left && Bottom==other.Bottom && Width==other.Width && Height==other.Height;}
    }

    // Reuse the runs on subsequent frames. A rotated rectangle in front of
    // the eye projects to a convex quad with clockwise viewport corners.
    internal sealed class PanelCoverage
    {
        internal readonly List<PanelPixels> Runs=new List<PanelPixels>();
        internal readonly Position[] Corners=new Position[4];
        internal bool Oblique {get;private set;}

        internal void Set(Position[] corners,int width,int height,bool oblique)
        {
            Set(corners,width,height,oblique,false);
        }

        internal bool SetVisible(Position[] corners,int width,int height,float near)
        {
            Runs.Clear();
            if (corners==null || corners.Length!=4 || width<=0 || height<=0 || !(near>=0) || Single.IsInfinity(near))
                throw new ArgumentException("Invalid visible panel bounds.");
            for (int i = 0; i < 4; ++i)
                if (!(corners[i].Z > near)) return false;
            Set(corners,width,height,true,true);
            return Runs.Count != 0;
        }

        void Set(Position[] corners,int width,int height,bool oblique,bool allowEmpty)
        {
            Runs.Clear();
            Oblique=oblique;
            if(!oblique)
            {
                Runs.Add(new PanelPixels(corners,width,height));
                return;
            }
            PanelPixels.Validate(corners,width,height);
            Array.Copy(corners,Corners,4);
            double left=width,right=0;
            for(int i=0;i<4;i++)
            {
                Position a=corners[i],b=corners[(i+1)%4],c=corners[(i+2)%4];
                if((b.X-a.X)*(c.Y-b.Y)>=(b.Y-a.Y)*(c.X-b.X))
                {
                    if (allowEmpty) return;
                    throw new InvalidOperationException("Invalid projected panel winding or convexity.");
                }
                left=Math.Min(left,a.X);
                right=Math.Max(right,a.X);
            }
            int end=Math.Min(width,(int)Math.Floor(right));
            for(int x=Math.Max(0,(int)Math.Ceiling(left));x<end;x++)
            {
                double low=0,high=height;
                for(int i=0;i<4;i++)
                {
                    Position a=corners[i],b=corners[(i+1)%4];
                    double dx=b.X-a.X,dy=b.Y-a.Y;
                    // Require dx*(y-ay) <= dy*(x-ax) at all four pixel
                    // corners. Use the more restrictive of the two X edges.
                    double bound=dy*((dy>=0?x:x+1)-a.X);
                    if(dx>0) high=Math.Min(high,a.Y+bound/dx);
                    else if(dx<0) low=Math.Max(low,a.Y+bound/dx);
                    else if(bound<0) { high=0;break; }
                }
                if(high-low<1) continue;
                int bottom=(int)Math.Ceiling(low),top=(int)Math.Floor(high);
                if(top<=bottom) continue;
                int last=Runs.Count-1;
                if(last>=0)
                {
                    PanelPixels prior=Runs[last];
                    if(prior.Left+prior.Width==x && prior.Bottom==bottom && prior.Height==top-bottom)
                    {
                        Runs[last]=new PanelPixels(prior.Left,bottom,prior.Width+1,prior.Height);
                        continue;
                    }
                }
                Runs.Add(new PanelPixels(x,bottom,1,top-bottom));
            }
            if(Runs.Count==0 && !allowEmpty) throw new InvalidOperationException("Projected UI panel has no visible whole pixels.");
        }

        internal bool SameRegion(PanelCoverage other)
        {
            if(Runs.Count!=other.Runs.Count) return false;
            for(int i=0;i<Runs.Count;i++)
                if(!Runs[i].SameRegion(other.Runs[i])) return false;
            return true;
        }
    }

    public static class OverlayPanelGeometry
    {
        // Translate and uniformly scale the whole stereo rig, including the
        // panel and IPD. Angular size and binocular disparity stay unchanged.
        public const double SliceScale=0.125;
        public static Position SlicePoint(RigidPose head,Position point,double distance)
        {
            return head.Position+head.Rotation.Rotate(new Position(0,0,-4*distance))+
                (point-head.Position)*SliceScale;
        }
        public static double SliceDepth(RigidPose head,RigidPose eye,double distance)
        {
            Position normal;
            return SliceDepth(head,eye,distance,false,out normal);
        }
        public static double SliceDepth(RigidPose head,RigidPose eye,double distance,bool allowOblique,out Position normal)
        {
            var relative=head.Rotation.Inverse()*eye.Rotation;
            var offset=head.Rotation.Inverse().Rotate(eye.Position-head.Position);
            normal=new Position(0,0,1);
            if(Math.Abs(relative.W)<0.99999999)
            {
                if(!allowOblique) throw new InvalidOperationException("Rectangular UI copy requires parallel eyes.");
                normal=relative.Inverse().Rotate(normal);
            }
            return TrackedDepth(distance,offset.Z);
        }
        internal static double TrackedDepth(double distance,double axialOffset)
        {
            if(!Finite(distance) || distance<=0 || !(Math.Abs(axialOffset)<=distance*.25))
                throw new InvalidOperationException("UI depth slice requires eyes near the head plane.");
            return (distance-axialOffset)*SliceScale;
        }
        // For an eye ray (x,y,1), clip.w is its forward depth. Choose the
        // slope using the shallowest corner so |clip.z| <= clip.w never
        // admits more than the parallel slice's 1% head-space depth margin.
        public static double ClipSlope(Position normal,EyeFrustum f)
        {
            double minimum=normal.Z+(Math.Min(normal.X*f.Left,normal.X*f.Right)+
                Math.Min(normal.Y*f.Bottom,normal.Y*f.Top))/f.Near;
            if(!(minimum>=.25) || !Finite(minimum))
                throw new InvalidOperationException("UI frustum grazes or crosses the panel horizon.");
            return 101.0/minimum;
        }
        // Cover one eye from the head-centred plane. Both eyes share
        // the larger width, including a small margin for rasterization.
        public static double CoverWidth(EyeFrustum bounds,Position offset,double distance,double aspect)
        {
            return CoverWidth(bounds,offset,Orientation.Identity,distance,aspect);
        }
        public static double CoverWidth(EyeFrustum bounds,Position offset,Orientation rotation,double distance,double aspect)
        {
            double depth=distance-offset.Z;
            if(!(depth>0 && aspect>0 && bounds.Near>0))
                throw new ArgumentException("Invalid full-view panel geometry.");
            double extent=0;
            for(int i=0;i<4;++i)
            {
                var ray=rotation.Rotate(new Position((i&1)==0?bounds.Left:bounds.Right,
                    (i&2)==0?bounds.Bottom:bounds.Top,bounds.Near));
                if(!(ray.Z>=.25*bounds.Near))throw new InvalidOperationException("UI cannot cover the panel horizon.");
                var hit=offset+ray*(depth/ray.Z);
                extent=Math.Max(extent,Math.Max(Math.Abs(hit.X),Math.Abs(hit.Y)*aspect));
            }
            double width=2.02*extent;
            if(!Finite(width) || width<=0 || width>Single.MaxValue)
                throw new ArgumentException("Invalid full-view panel width.");
            return width;
        }
        // One common physical panel, independent of either eye's frustum.
        public static RigidPose Place(RigidPose head,double distance,double width,double aspect,double pivotX,double pivotY)
        {
            if (!Finite(distance) || !Finite(width) || !Finite(aspect) || distance<=0 || width<=0 || aspect<=0 || !Finite(pivotX) || !Finite(pivotY))
                throw new ArgumentException("A panel needs finite positive dimensions and a finite pivot.");
            var offset=new Position((pivotX-.5)*width,(pivotY-.5)*width/aspect,distance);
            return new RigidPose(head.Position+head.Rotation.Rotate(offset),head.Rotation);
        }
        public static double PixelScale(double worldWidth,double pixelWidth,double parentScale)
        {
            if (!Finite(worldWidth) || !Finite(pixelWidth) || !Finite(parentScale) || worldWidth<=0 || pixelWidth<=0 || parentScale<=0)
                throw new ArgumentException("A panel needs finite positive scale inputs.");
            return worldWidth/pixelWidth/parentScale;
        }
        static bool Finite(double value) {return !Double.IsNaN(value) && !Double.IsInfinity(value);}
    }
}
