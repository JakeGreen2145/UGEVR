using System;

namespace Ugevr
{
    internal enum PanelAction { None, Recenter, Close, PreviewFixed, PreviewFollow, Apply, Cancel, Profiles, ReviewProfile, ApplyProfile, SaveProfile, ToggleTilt, ScaleDown, ScaleUp, NextSlot, PreviousDetails, NextDetails, ShowRestart, ShowLive }
    public enum ControlledPanelNavigation { None, Left, Right, Up, Down, Submit, Back }

    // The host draws the same layout it points at. Origin is the panel center,
    // +Z points away from the viewer. All poses share one tracking space in meters.
    internal sealed class RecenterPanel
    {
        public const int Width = 600, Height = 200, PixelsPerMeter = 1000;
        public const int Margin = 20, Split = 420;
        public RigidPose Anchor { get; private set; }
        public bool Visible { get; private set; }
        public bool EditingPlacement { get; private set; }
        internal bool NavigatingPlacement { get; private set; }
        public PanelAction Hover { get; private set; }
        public PanelAction Pressed { get; private set; }
        internal double ScaledPixelsPerMeter { get; private set; } = PixelsPerMeter;
        internal bool ProfileAvailable { get; set; }
        internal bool EditingProfile { get; set; }
        internal bool CanApplyProfile { get; set; }
        internal bool CanSaveTilt { get; set; }
        internal bool CanToggleTilt { get; set; }
        internal bool CanScaleDown { get; set; }
        internal bool CanScaleUp { get; set; }
        internal string ProfileStatus = "", ProfileValues = "", ProfileScale = "", ProfileSlot = "";
        internal bool EditingRestart { get; private set; }
        internal bool ProfileRequestPending { get; set; }
        internal string[] RestartRows { get; set; }
        internal string ProfileHelp { get; private set; }
        internal PanelAction ProfileFocus { get; private set; }
        internal int RestartFocus { get; private set; } = -1;
        internal const int ProfileButtonWidth = 130, ProfileButtonHeight = 44;
        internal const int RestartTabLeft = 440, RestartTabTop = 5, RestartTabHeight = 44;
        internal const int RestartRowTop = 38, RestartRowHeight = 18, RestartButtonTop = 135;
        internal static int ProfileButtonLeft(int index) { return Margin + 140 * (index % 4); }
        internal static int ProfileButtonTop(int index) { return 85 + 50 * (index / 4); }

        static PanelAction LiveFocusAtPixel(int x, int y)
        {
            for (int index = 0; index < 8; ++index)
            {
                int left = ProfileButtonLeft(index), top = ProfileButtonTop(index);
                if (x < left || x >= left + ProfileButtonWidth || y < top || y >= top + ProfileButtonHeight) continue;
                switch (index)
                {
                    case 0: return PanelAction.ReviewProfile;
                    case 1: return PanelAction.ApplyProfile;
                    case 2: return PanelAction.SaveProfile;
                    case 3: return PanelAction.Close;
                    case 4: return PanelAction.ToggleTilt;
                    case 5: return PanelAction.ScaleDown;
                    case 6: return PanelAction.ScaleUp;
                    default: return PanelAction.NextSlot;
                }
            }
            return PanelAction.None;
        }

        internal static PanelAction ProfileAtPixel(int x, int y, bool canApply, bool canSave, bool canToggle,
            bool canScaleDown, bool canScaleUp)
        {
            PanelAction action = LiveFocusAtPixel(x, y);
            if (action == PanelAction.ApplyProfile && !canApply || action == PanelAction.SaveProfile && !canSave ||
                (action == PanelAction.NextSlot || action == PanelAction.ToggleTilt) && !canToggle ||
                action == PanelAction.ScaleDown && !canScaleDown || action == PanelAction.ScaleUp && !canScaleUp)
                return PanelAction.None;
            return action;
        }

        internal static string RestartRowHelp(int row)
        {
            switch (row)
            {
                case 0: return "RENDER SCALE APPLIES AT NEXT LAUNCH";
                case 1: return "NEAR CLIP APPLIES AT NEXT LAUNCH";
                default: return "EDIT STORED SLOT POSITION ON DESKTOP";
            }
        }

        PanelAction HitProfile(int x, int y)
        {
            if (EditingRestart)
            {
                if (x >= Margin && x < Width - Margin && y >= RestartRowTop &&
                    y < RestartRowTop + 5 * RestartRowHeight && RestartRows != null)
                {
                    RestartFocus = (y - RestartRowTop) / RestartRowHeight;
                    ProfileHelp = RestartRowHelp(RestartFocus);
                }
                if (y >= RestartButtonTop && y < RestartButtonTop + ProfileButtonHeight)
                {
                    if (x >= ProfileButtonLeft(0) && x < ProfileButtonLeft(0) + ProfileButtonWidth)
                        ProfileFocus = PanelAction.ShowLive;
                    else if (x >= ProfileButtonLeft(1) && x < ProfileButtonLeft(1) + ProfileButtonWidth)
                        ProfileFocus = PanelAction.ReviewProfile;
                    else if (x >= ProfileButtonLeft(3) && x < ProfileButtonLeft(3) + ProfileButtonWidth)
                        ProfileFocus = PanelAction.Close;
                }
                return ProfileRequestPending && ProfileFocus != PanelAction.Close ? PanelAction.None : ProfileFocus;
            }

            if (x >= RestartTabLeft && x < RestartTabLeft + ProfileButtonWidth &&
                y >= RestartTabTop && y < RestartTabTop + RestartTabHeight)
            {
                ProfileFocus = PanelAction.ShowRestart;
                return ProfileRequestPending ? PanelAction.None : ProfileFocus;
            }

            ProfileFocus = LiveFocusAtPixel(x, y);
            switch (ProfileFocus)
            {
                case PanelAction.ToggleTilt: ProfileHelp = "RETAIN OR LEVEL GAME PITCH AND ROLL"; break;
                case PanelAction.ScaleDown:
                case PanelAction.ScaleUp: ProfileHelp = "STEP WORLD UNITS PER PHYSICAL METER"; break;
                case PanelAction.NextSlot: ProfileHelp = "SWITCH LOADED SLOT WITHOUT EDITING IT"; break;
                case PanelAction.ApplyProfile: ProfileHelp = "APPLY THE REVIEWED LIVE SETTINGS"; break;
                case PanelAction.SaveProfile: ProfileHelp = "SAVE ACKNOWLEDGED LIVE VALUES"; break;
            }
            var action = ProfileAtPixel(x, y, CanApplyProfile, CanSaveTilt, CanToggleTilt, CanScaleDown, CanScaleUp);
            if (ProfileRequestPending && action != PanelAction.Close) action = PanelAction.None;
            if (action == PanelAction.None && !string.IsNullOrEmpty(ProfileHelp))
            {
                if (ProfileRequestPending) ProfileHelp = "WAIT FOR THE CONTROLLER RESPONSE";
                else if (ProfileStatus == "REQUIRES GAME RESTART") ProfileHelp = "MIXED PLAN NEEDS A GAME RESTART";
                else if (ProfileFocus == PanelAction.SaveProfile) ProfileHelp = "SAVE UNAVAILABLE FOR CURRENT VALUES";
                else if (ProfileFocus == PanelAction.ApplyProfile) ProfileHelp = "NO REVIEWED LIVE PLAN TO APPLY";
                else if (CanToggleTilt) ProfileHelp = "SCALE STEP UNAVAILABLE AT THIS VALUE";
                else ProfileHelp = "REVIEW CURRENT SETTINGS FIRST";
            }
            return action;
        }
        const int DetailRows = 6, DetailColumns = 45;
        internal const int DetailButtonTop = 138, DetailButtonHeight = 42, DetailButtonWidth = 176;
        internal static int DetailButtonLeft(int index) { return Margin + index * 192; }
        string[] detailLines;
        internal bool ShowingDetails { get { return detailLines != null; } }
        internal int DetailPage { get; private set; }
        internal int DetailPageCount { get { return (detailLines.Length + DetailRows - 1) / DetailRows; } }
        internal string[] DetailLines { get { return detailLines; } }

        internal void OpenDetails(string[] lines)
        {
            var wrapped = new System.Collections.Generic.List<string>();
            foreach (string line in lines)
            {
                string upper = line.ToUpperInvariant();
                for (int start = 0; start < upper.Length; start += DetailColumns)
                    wrapped.Add(upper.Substring(start, Math.Min(DetailColumns, upper.Length - start)));
            }
            detailLines = wrapped.ToArray();
            DetailPage = 0;
        }

        internal string DetailLine(int row)
        {
            int index = DetailPage * DetailRows + row;
            return row < DetailRows && index < detailLines.Length ? detailLines[index] : "";
        }

        internal PanelAction DetailAtPixel(int x, int y)
        {
            if (y < DetailButtonTop || y >= DetailButtonTop + DetailButtonHeight) return PanelAction.None;
            for (int index = 0; index < 3; index++)
            {
                int left = DetailButtonLeft(index);
                if (x < left || x >= left + DetailButtonWidth) continue;
                if (index == 0) return DetailPage > 0 ? PanelAction.PreviousDetails : PanelAction.None;
                if (index == 1) return DetailPage + 1 < DetailPageCount ? PanelAction.NextDetails : PanelAction.None;
                return PanelAction.Close;
            }
            return PanelAction.None;
        }
        internal string[] QuickSettingsRows;
        internal int QuickSettingsFocus;
        long generation, source, frame;
        bool held, contextPress, navigationArmed;

        internal static bool Valid(RigidPose pose)
        {
            Position p=pose.Position;
            Orientation q=pose.Rotation;
            return Math.Abs(p.X)<Double.MaxValue && Math.Abs(p.Y)<Double.MaxValue &&
                Math.Abs(p.Z)<Double.MaxValue && Math.Abs(q.X*q.X+q.Y*q.Y+q.Z*q.Z+q.W*q.W-1)<1e-5;
        }

        internal static bool ValidScale(double scale) { return scale >= .25 && scale <= 4; }

        public void Close()
        {
            Visible=false;
            QuickSettingsRows=null;
            QuickSettingsFocus=0;
            EditingPlacement=false;
            EditingProfile=ProfileAvailable=EditingRestart=ProfileRequestPending=false;
            ProfileFocus=PanelAction.None;
            ProfileHelp=null;
            RestartFocus=-1;
            RestartRows=null;
            detailLines=null;
            DetailPage=0;
            NavigatingPlacement=false;
            contextPress=false;
            navigationArmed=false;
            Hover=Pressed=PanelAction.None;
        }

        public bool Open(long trackingGeneration, long pointerId, long openingFrame, RigidPose head)
        {
            RigidPose anchor;
            if (!TryPlace(head, 1, out anchor)) { Close(); return false; }
            return OpenAt(trackingGeneration, pointerId, openingFrame, anchor);
        }

        internal static bool TryPlace(RigidPose pose, double distance, out RigidPose anchor)
        {
            anchor=default(RigidPose);
            if (!Valid(pose)) return false;
            anchor=new RigidPose(pose.Position+pose.Rotation.Rotate(new Position(0,0,distance)),pose.Rotation);
            return Valid(anchor);
        }

        internal bool OpenAt(long trackingGeneration, long pointerId, long openingFrame, RigidPose anchor,
            bool neutralAlreadyObserved = false, bool editingPlacement = false, double scale = 1)
        {
            Close();
            if (trackingGeneration<=0 || pointerId<=0 || openingFrame<0 || !Valid(anchor) || !ValidScale(scale)) return false;
            Anchor=anchor;
            ScaledPixelsPerMeter=PixelsPerMeter/scale;
            generation=trackingGeneration;
            source=pointerId;
            frame=openingFrame;
            held=!neutralAlreadyObserved;
            EditingPlacement=editingPlacement;
            Visible=true;
            return true;
        }

        internal void Move(RigidPose anchor) { Anchor=anchor; }

        public static PanelAction AtPixel(int x,int y)
        {
            if (y<Margin || y>=Height-Margin || x<Margin || x>=Width-Margin) return PanelAction.None;
            if (x<Split-Margin) return PanelAction.Recenter;
            return x>=Split ? PanelAction.Close : PanelAction.None;
        }

        internal static void PlacementButtonBounds(PanelAction action, out int left, out int top)
        {
            left = action == PanelAction.PreviewFixed || action == PanelAction.Apply ? Margin : Width / 2 + Margin / 2;
            top = action == PanelAction.PreviewFixed || action == PanelAction.PreviewFollow ? Margin : Height / 2 + Margin / 2;
        }

        internal const int PlacementButtonWidth = Width / 2 - Margin - Margin / 2;
        internal const int PlacementButtonHeight = Height / 2 - Margin - Margin / 2;
        static readonly PanelAction[] PlacementButtons = {
            PanelAction.PreviewFixed, PanelAction.PreviewFollow, PanelAction.Apply, PanelAction.Cancel
        };

        internal static PanelAction PlacementAtPixel(int x, int y)
        {
            foreach (var action in PlacementButtons)
            {
                int left, top;
                PlacementButtonBounds(action, out left, out top);
                if (x >= left && x < left + PlacementButtonWidth && y >= top && y < top + PlacementButtonHeight)
                    return action;
            }
            return PanelAction.None;
        }

        PanelAction Hit(RigidPose aim)
        {
            ProfileFocus=PanelAction.None;
            ProfileHelp=null;
            RestartFocus=-1;
            int x,y;
            if (!TryRayPixel(Anchor,ScaledPixelsPerMeter,aim,out x,out y)) return PanelAction.None;
            if (ShowingDetails) return DetailAtPixel(x,y);
            if (EditingPlacement) return PlacementAtPixel(x,y);
            if (EditingProfile) return HitProfile(x,y);
            if (ProfileAvailable && y >= Margin && y < Height - Margin &&
                x >= 220 && x < Split - Margin) return PanelAction.Profiles;
            return AtPixel(x,y);
        }

        internal static bool TryRayPixel(RigidPose anchor,double pixelsPerMeter,RigidPose aim,out int x,out int y)
        {
            x=y=0;
            Orientation inverse=anchor.Rotation.Inverse();
            Position start=inverse.Rotate(aim.Position-anchor.Position);
            Position ray=inverse.Rotate(aim.Rotation.Rotate(new Position(0,0,1)));
            if (!(start.Z<0 && ray.Z>1e-6)) return false;
            Position hit=start+ray*(-start.Z/ray.Z);
            double px=Width*.5+hit.X*pixelsPerMeter, py=Height*.5-hit.Y*pixelsPerMeter;
            if (!(px>=0 && px<Width && py>=0 && py<Height)) return false;
            x=(int)px;
            y=(int)py;
            return true;
        }

        bool Advance(long trackingGeneration,long pointerId,long currentFrame,bool eligible,double now)
        {
            if (!Visible) return false;
            if (!eligible || trackingGeneration!=generation || pointerId!=source ||
                currentFrame<=frame || currentFrame-frame!=1 || !(now>=0 && now<Double.MaxValue))
            {
                Close();
                return false;
            }
            frame=currentFrame;
            return true;
        }

        // Supply one sample per rendered frame. Lost authority invalidates the
        // fixed anchor and all press state, including across a tracking reset.
        public PanelAction Sample(long trackingGeneration,long pointerId,long currentFrame,
            bool eligible,RigidPose aim,bool down,double now,PoseCommands commands)
        {
            return Sample(trackingGeneration,pointerId,currentFrame,eligible,aim,down,false,now,commands);
        }

        internal PanelAction Sample(long trackingGeneration,long pointerId,long currentFrame,
            bool eligible,RigidPose aim,bool down,bool contextDown,double now,PoseCommands commands)
        {
            if (!Advance(trackingGeneration,pointerId,currentFrame,eligible && Valid(aim) && commands!=null,now))
                return PanelAction.None;
            Hover=Hit(aim);
            bool eitherDown=down || contextDown;
            bool chord=down && contextDown;
            if (Hover!=Pressed || chord || (held && eitherDown && contextPress!=contextDown))
                Pressed=PanelAction.None;
            if (eitherDown && !held && !chord)
            {
                Pressed=Hover;
                contextPress=contextDown;
            }
            held=eitherDown;
            if (eitherDown || Pressed==PanelAction.None) return PanelAction.None;
            PanelAction action=contextPress ? (EditingPlacement ? PanelAction.Cancel : PanelAction.Close) : Pressed;
            return Activate(action, now, commands);
        }

        PanelAction Activate(PanelAction action, double now, PoseCommands commands)
        {
            if (action == PanelAction.PreviewFixed || action == PanelAction.PreviewFollow)
            {
                Hover=Pressed=PanelAction.None;
                return action;
            }
            if (ShowingDetails && (action == PanelAction.PreviousDetails || action == PanelAction.NextDetails))
            {
                DetailPage += action == PanelAction.NextDetails ? 1 : -1;
                Hover = Pressed = PanelAction.None;
                return action;
            }
            if (action == PanelAction.Profiles)
            {
                EditingProfile = true;
                Hover = Pressed = PanelAction.None;
                return action;
            }
            if (EditingProfile && (action == PanelAction.ShowRestart || action == PanelAction.ShowLive))
            {
                EditingRestart = action == PanelAction.ShowRestart;
                ProfileFocus = Hover = Pressed = PanelAction.None;
                ProfileHelp = null;
                RestartFocus = -1;
                return action;
            }
            if (EditingProfile && (action == PanelAction.ReviewProfile || action == PanelAction.ApplyProfile ||
                action == PanelAction.SaveProfile || action == PanelAction.ToggleTilt ||
                action == PanelAction.ScaleDown || action == PanelAction.ScaleUp || action == PanelAction.NextSlot))
            {
                Hover = Pressed = PanelAction.None;
                return action;
            }
            Close();
            if (action==PanelAction.Recenter)
            {
                if (commands.HasShortcut) return PanelAction.None;
                commands.RequestShortcut(now,false,true);
            }
            return action;
        }

        // Follow the authored button grid. Use the same hit policy as a ray, including
        // disabled actions, pending requests, restart-only rows and contextual help.
        int profileIndex;
        internal void RequireNeutralNavigation() => navigationArmed = false;

        internal void StartProfileNavigation()
        {
            ProfileAvailable = true;
            profileIndex = 1;
            Hover = PanelAction.Profiles;
        }

        internal void OpenQuickSettingsProfile(double now, PoseCommands commands)
        {
            QuickSettingsRows = null;
            StartProfileNavigation();
            Activate(PanelAction.Profiles, now, commands);
            profileIndex = 0;
        }

        PanelAction FocusProfile(ControlledPanelNavigation input)
        {
            ProfileFocus = PanelAction.None;
            RestartFocus = -1;
            ProfileHelp = null;
            bool left = input == ControlledPanelNavigation.Left, right = input == ControlledPanelNavigation.Right;
            bool up = input == ControlledPanelNavigation.Up, down = input == ControlledPanelNavigation.Down;
            if (!EditingProfile)
            {
                if (left && profileIndex > 0) --profileIndex;
                if (right && profileIndex < 2) ++profileIndex;
                return profileIndex == 0 ? PanelAction.Recenter : profileIndex == 1 ? PanelAction.Profiles : PanelAction.Close;
            }
            if (EditingRestart)
            {
                // Negative indices are the five read-only rows above Live/Review/Close.
                if (up && RestartRows != null) profileIndex = Math.Max(-5, Math.Min(0, profileIndex) - 1);
                if (down && profileIndex < 0) ++profileIndex;
                if (profileIndex < 0) return HitProfile(Margin, RestartRowTop + (profileIndex + 5) * RestartRowHeight);
                if (left && profileIndex > 0) --profileIndex;
                if (right && profileIndex < 2) ++profileIndex;
                return HitProfile(ProfileButtonLeft(profileIndex == 2 ? 3 : profileIndex), RestartButtonTop);
            }
            if (up) profileIndex = profileIndex >= 4 ? profileIndex - 4 : -1;
            if (down && profileIndex < 4) profileIndex = profileIndex < 0 ? 3 : profileIndex + 4;
            if (profileIndex < 0) return HitProfile(RestartTabLeft, RestartTabTop);
            if (left && profileIndex % 4 > 0) --profileIndex;
            if (right && profileIndex % 4 < 3) ++profileIndex;
            return HitProfile(ProfileButtonLeft(profileIndex), ProfileButtonTop(profileIndex));
        }

        internal PanelAction NavigateProfile(long trackingGeneration, long pointerId, long currentFrame,
            ControlledPanelNavigation input, bool heldInput, double now, PoseCommands commands)
        {
            if (!Advance(trackingGeneration, pointerId, currentFrame, ProfileAvailable && commands != null, now))
                return PanelAction.None;
            if (!heldInput) navigationArmed = true;
            if (!navigationArmed) input = ControlledPanelNavigation.None;
            if (input != ControlledPanelNavigation.None) navigationArmed = false;
            Hover = FocusProfile(input);
            if (input == ControlledPanelNavigation.Back)
            {
                if (EditingRestart && !ProfileRequestPending) Hover = PanelAction.ShowLive;
                else Hover = PanelAction.Close;
            }
            else if (input != ControlledPanelNavigation.Submit || Hover == PanelAction.None) return PanelAction.None;

            var action = Activate(Hover, now, commands);
            if (action == PanelAction.Profiles || action == PanelAction.ShowRestart || action == PanelAction.ShowLive)
            {
                profileIndex = 0;
                Hover = FocusProfile(ControlledPanelNavigation.None);
            }
            return action;
        }

        internal void StartPlacementNavigation(ControlledPanelPlacement placement)
        {
            NavigatingPlacement = true;
            Hover = placement == ControlledPanelPlacement.HeadFollow ? PanelAction.PreviewFollow : PanelAction.PreviewFixed;
        }

        internal PanelAction Navigate(long trackingGeneration,long pointerId,long currentFrame,
            ControlledPanelNavigation input,double now)
        {
            int index = Array.IndexOf(PlacementButtons,Hover);
            if (!Advance(trackingGeneration,pointerId,currentFrame,NavigatingPlacement && index>=0,now))
                return PanelAction.None;
            if (input==ControlledPanelNavigation.None)
            {
                navigationArmed=true;
                return PanelAction.None;
            }
            if (!navigationArmed) return PanelAction.None;
            navigationArmed=false;
            // The authored layout is Fixed/Follow above Apply/Cancel.
            switch (input)
            {
                case ControlledPanelNavigation.Left: if (index%2==1) --index; break;
                case ControlledPanelNavigation.Right: if (index%2==0) ++index; break;
                case ControlledPanelNavigation.Up: if (index>=2) index-=2; break;
                case ControlledPanelNavigation.Down: if (index<2) index+=2; break;
                case ControlledPanelNavigation.Back:
                    Close();
                    return PanelAction.Cancel;
                case ControlledPanelNavigation.Submit:
                    var action = Hover;
                    if (action==PanelAction.Apply || action==PanelAction.Cancel) Close();
                    return action;
            }
            Hover=PlacementButtons[index];
            return PanelAction.None;
        }
    }
}
