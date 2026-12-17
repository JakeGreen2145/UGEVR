using System;
using Valve.VR;

namespace Ugevr
{
    // Called only after the active gameplay adapter validated both sources.
    internal sealed class CameraShortcuts
    {
        readonly Action<int,int,int> adjust;
        readonly Action recenter;
        double? holdStart;
        double lastSample;
        bool consuming, fired;

        internal CameraShortcuts(Action<int,int,int> adjust, Action recenter)
        {
            this.adjust=adjust;
            this.recenter=recenter;
        }

        // Replacement devices pass their own neutral admission before routing.
        internal CameraShortcuts Fresh() { return new CameraShortcuts(adjust,recenter); }

        internal bool Consume(ulong pressed, double lx, double ly, double rx, double ry, bool neutral,
            bool otherControlsReleased, double now)
        {
            const ulong modifier = 1UL << (int)EVRButtonId.k_EButton_ApplicationMenu;
            const ulong center = modifier | (1UL << (int)EVRButtonId.k_EButton_A);
            // Never carry a hold across a gap in validated controller samples.
            if (now < lastSample || now-lastSample > .2) holdStart=null;
            lastSample=now;
            bool holding=pressed==center && otherControlsReleased && lx*lx+ly*ly<=.04 && rx*rx+ry*ry<=.04;
            if (!holding) holdStart=null;
            if ((pressed & modifier)==0)
            {
                if (!consuming) return false;
                // Cover the release tail even when the modifier comes up first.
                if (neutral) consuming=fired=false;
                else fired=true;
                return true;
            }
            consuming=true;
            if (fired) return true;
            if (holding)
            {
                if (!holdStart.HasValue) holdStart=now;
                else if (now-holdStart.Value>=.75)
                {
                    fired=true;
                    recenter();
                }
                return true;
            }
            int slot=-1, x=0, y=0;
            if (lx*lx+ly*ly<=.04)
            {
                if (Math.Abs(rx)<=.25 && Math.Abs(ry)>=.8) slot=ry>0 ? 1 : 3;
                else if (Math.Abs(ry)<=.25 && Math.Abs(rx)>=.8) slot=rx>0 ? 2 : 0;
            }
            else if (rx*rx+ry*ry<=.04)
            {
                if (Math.Abs(lx)<=.25 && Math.Abs(ly)>=.8) y=ly>0 ? 10 : -10;
                else if (Math.Abs(ly)<=.25 && Math.Abs(lx)>=.8) x=lx>0 ? 10 : -10;
            }
            if (slot>=0 || x!=0 || y!=0)
            {
                fired=true;
                adjust(slot,x,y);
            }
            return true;
        }
    }
}
