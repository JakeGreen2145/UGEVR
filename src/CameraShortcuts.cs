using System;
using Valve.VR;

namespace Ugevr
{
    // Called only after the active gameplay adapter validated both sources.
    internal sealed class CameraShortcuts
    {
        readonly Action<int,int,int> adjust;
        readonly Action recenter;
        internal bool UsesRightTrigger { get; private set; }
        enum TriggerPage { Idle, Pulling, Active, Release }
        TriggerPage triggerPage;
        bool triggerCanStart = true;
        double? holdStart;
        double lastSample;
        bool consuming, fired;

        internal CameraShortcuts(Action<int,int,int> adjust, Action recenter, bool rightTrigger = false)
        {
            this.adjust=adjust;
            this.recenter=recenter;
            UsesRightTrigger=rightTrigger;
        }

        // Replacement devices pass their own neutral admission before routing.
        internal CameraShortcuts Fresh() { return new CameraShortcuts(adjust,recenter,UsesRightTrigger); }

        internal bool Consume(ulong pressed, double lx, double ly, double rx, double ry, bool neutral,
            bool otherControlsReleased, double now, double pressure = 0)
        {
            const ulong modifier = 1UL << (int)EVRButtonId.k_EButton_ApplicationMenu;
            const ulong buttonA = 1UL << (int)EVRButtonId.k_EButton_A;
            const ulong triggerClick = 1UL << (int)EVRButtonId.k_EButton_Axis1;
            bool centered=lx*lx+ly*ly<=.04 && rx*rx+ry*ry<=.04;
            if (!UsesRightTrigger)
                return ConsumePage((pressed & modifier)!=0,pressed==(modifier | buttonA) && otherControlsReleased && centered,
                    lx,ly,rx,ry,neutral,now);

            neutral = neutral && centered;
            bool cleanPull = centered && otherControlsReleased && (pressed & ~triggerClick)==0;
            if (neutral)
            {
                triggerPage=TriggerPage.Idle;
                triggerCanStart=true;
            }
            else if (triggerPage==TriggerPage.Idle)
            {
                if (pressure<=.02) triggerCanStart=false;
                else triggerPage=triggerCanStart && cleanPull
                    ? TriggerPage.Pulling : TriggerPage.Release;
            }
            if (triggerPage==TriggerPage.Pulling)
            {
                if (!cleanPull || pressure<=.02) triggerPage=TriggerPage.Release;
                else if (pressure>=.8) triggerPage=TriggerPage.Active;
            }
            if (triggerPage==TriggerPage.Active && pressure<.6) triggerPage=TriggerPage.Release;
            bool consumed=ConsumePage(triggerPage==TriggerPage.Active,(pressed & ~triggerClick)==buttonA &&
                otherControlsReleased && centered,lx,ly,rx,ry,neutral,now);
            // Reserve partial pulls and the release tail, even if the page
            // never activated or an earlier gameplay action blocked it.
            return consumed || triggerPage!=TriggerPage.Idle;
        }

        bool ConsumePage(bool active, bool holding, double lx, double ly, double rx, double ry, bool neutral, double now)
        {
            // Never carry a hold across a gap in validated controller samples.
            if (now < lastSample || now-lastSample > .2) holdStart=null;
            lastSample=now;
            if (!active || !holding) holdStart=null;
            if (!active)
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
