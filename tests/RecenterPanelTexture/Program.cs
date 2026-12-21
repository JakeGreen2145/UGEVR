using System;
using Ugevr;
using UnityEngine;
using static Ugevr.PanelAction;

static void Check(bool condition, string reason)
{
    if (!condition) throw new Exception(reason);
}

// Unity indexes lower-left first. Read the text as a viewer looking at the panel.
static Color32 Pixel(Color32[] colors, int x, int top) => colors[(199 - top) * 600 + x];

static void ReadLabel(Color32[] image, string expected, int left, int top, int scale, Color32 ink)
{
    // Independent five-column bitmap signatures, most significant bit at the top.
    string text = "";
    for (int i = 0; i < expected.Length; ++i)
    {
        var columns = new int[5];
        for (int x = 0; x < 5; ++x)
            for (int y = 0; y < 7; ++y)
            {
                var c = Pixel(image, left + (6*i + x)*scale + scale/2, top + y*scale + scale/2);
                if (c == ink) columns[x] |= 64 >> y;
            }
        text += string.Join(",", columns) switch {
            "127,72,76,74,49" => 'R', "127,73,73,73,65" => 'E',
            "62,65,65,65,65" => 'C', "127,48,8,6,127" => 'N',
            "64,64,127,64,64" => 'T', "127,1,1,1,1" => 'L',
            "62,65,65,65,62" => 'O', "49,73,73,73,70" => 'S',
            "127,72,72,72,64" => 'F', "65,65,127,65,65" => 'I',
            "99,20,8,20,99" => 'X', "127,65,65,65,62" => 'D',
            "126,1,14,1,126" => 'W', "31,40,72,40,31" => 'A',
            "127,72,72,72,48" => 'P', "96,16,15,16,96" => 'Y',
            "124,2,1,2,124" => 'V', "0,0,0,0,0" => ' ',
            _ => throw new Exception("unknown glyph " + string.Join(",", columns))
        };
    }
    Check(text == expected, "wrong label " + text);
}

var panel = new RecenterPanelTexture();
var texture = panel.Render(None, None);
Check(texture.wrapMode == TextureWrapMode.Clamp && texture.filterMode == FilterMode.Bilinear, "sampling");
var idle = (Color32[])texture.visible.Clone();
var background = Pixel(idle, 0, 0);
for (int y = 0; y < 200; ++y)
    for (int x = 0; x < 600; ++x)
    {
        var color = Pixel(idle, x, y);
        if (color.a != 255 || (RecenterPanel.AtPixel(x, y) == None && color != background))
            throw new Exception($"layout at {x},{y}");
    }
Check(panel.Render(None, Close) == texture && texture.uploads == 1, "orphan press");
foreach (var button in new[] { Recenter, Close })
{
    Check(panel.Render(button, None) == texture, "replaced texture");
    var hot = (Color32[])texture.visible.Clone();
    int uploads = texture.uploads;
    panel.Render(button, None);
    Check(uploads == texture.uploads, "redundant state upload");
    panel.Render(button, button);
    var down = texture.visible;
    int sample = button == Recenter ? 35 : 435;
    int border = button == Recenter ? 22 : 422;
    Check(Pixel(idle, border, 40) != Pixel(hot, border, 40) &&
          Pixel(down, sample, 40) != Pixel(hot, sample, 40) &&
          Pixel(down, sample, 40) != Pixel(idle, sample, 40), "indistinct states");
    for (int y = 0; y < 200; ++y)
        for (int x = 0; x < 600; ++x)
            if (RecenterPanel.AtPixel(x, y) != button &&
                (Pixel(idle, x, y) != Pixel(hot, x, y) || Pixel(idle, x, y) != Pixel(down, x, y)))
                throw new Exception("state escaped button");
    foreach (var image in new[] { idle, hot, down })
    {
        var white = new Color32(248, 252, 255, 255);
        bool rec = image == down && button == Recenter, close = image == down && button == Close;
        ReadLabel(image, "RECENTER VIEW", 56, rec ? 122 : 118, 4, background);
        ReadLabel(image, "CLOSE", 442, close ? 122 : 118, 4, close ? background : white);
    }
}
// A horizontal ray sweep across the panel at one metre, with the head at the origin.
// Aim from the origin using world-space offsets to pixel centers, independent of AtPixel.
using (var surface = new RecenterPanelTexture())
{
    var model = new RecenterPanel();
    var commands = new PoseCommands();
    var head = new RigidPose(new Position(0, 0, 0), Orientation.Yaw(0));
    Check(model.Open(1, 9, 0, head), "open");
    int frame = 0;
    var hotFill = new Color32(248, 252, 255, 255);
    var pressFill = hotFill;
    var neutral = Pixel(idle, 22, 40);
    var neutralClose = Pixel(idle, 422, 40);
    void Aim(int x, bool held, Color32 left, Color32 right)
    {
        var ray = new RigidPose(head.Position, Orientation.Yaw(Math.Atan((x + .5 - 300) / 1000)));
        Check(model.Sample(1, 9, ++frame, true, ray, held, 1, commands) == None && model.Visible,
              "unexpected action during sweep");
        var data = surface.Render(model.Hover, model.Pressed).visible;
        Check(Pixel(data, 22, 40) == left && Pixel(data, 422, 40) == right, "ray feedback at " + x);
    }
    Aim(20, true, hotFill, neutralClose);       // opening press is held
    Aim(20, false, hotFill, neutralClose);
    Aim(399, true, pressFill, neutralClose);
    Aim(400, true, neutral, neutralClose);      // entering the gap cancels the press
    Aim(419, true, neutral, neutralClose);
    Aim(420, true, neutral, hotFill);      // no press transfer across the gap
    Aim(579, false, neutral, hotFill);
    Aim(579, true, neutral, pressFill);
    model.Sample(1, 9, ++frame, true, default, false, 1, commands);
    Check(!model.Visible && !commands.HasShortcut, "tracking loss");
    Check(model.Open(2, 9, frame, head), "reopen");
    Check(surface.Render(model.Hover, model.Pressed).visible.AsSpan().SequenceEqual(idle),
          "stale highlight on reopen");
}

using (var settings = new RecenterPanelTexture())
{
    var white = new Color32(248, 252, 255, 255);
    var fixedPreview = (Color32[])settings.Render(None,None,true).visible.Clone();
    ReadLabel(fixedPreview,"FIXED",83,37,5,white);
    ReadLabel(fixedPreview,"FOLLOW",358,37,5,white);
    ReadLabel(fixedPreview,"APPLY",83,127,5,white);
    ReadLabel(fixedPreview,"CANCEL",358,127,5,white);
    for (int y=0; y<200; ++y)
        for (int x=0; x<600; ++x)
            Check((Pixel(fixedPreview,x,y)==background) == (RecenterPanel.PlacementAtPixel(x,y)==None),
                "settings hit layout differs from pixels");
    var followPreview = settings.Render(None,None,true,ControlledPanelPlacement.HeadFollow).visible;
    Check(Pixel(fixedPreview,20,20)==Pixel(followPreview,310,20) &&
        Pixel(fixedPreview,310,20)==Pixel(followPreview,20,20) &&
        Pixel(fixedPreview,20,20)!=Pixel(followPreview,20,20),"selected preview indication");
    var navigation = settings.Render(PanelAction.PreviewFollow,
        None,true,ControlledPanelPlacement.Fixed,true).visible;
    Check(Pixel(navigation,310,20)==white && Pixel(navigation,20,20)==Pixel(fixedPreview,20,20),
        "navigation focus stays distinct from staged selection");
    var pointer = settings.Render(PanelAction.PreviewFollow,None,true,ControlledPanelPlacement.Fixed).visible;
    Check(Pixel(pointer,310,20)!=white,"navigation style does not persist in pointer mode");
    Check(settings.Render(None,None).visible.AsSpan().SequenceEqual(idle), "settings texture bleeds into normal panel");
}

using (var profiles = new RecenterPanelTexture())
{
    var model = new RecenterPanel { ProfileAvailable = true, EditingProfile = true,
        ProfileStatus = "REQUIRES GAME RESTART", ProfileValues = "TILT NOW OFF  SAVED ON" };
    var blocked = profiles.Render(None, None, panel: model);
    Check(RecenterPanel.ProfileAtPixel(20, 85, false, false, false, false, false) == ReviewProfile &&
        RecenterPanel.ProfileAtPixel(150, 85, true, true, true, true, true) == None &&
        RecenterPanel.ProfileAtPixel(160, 85, false, true, true, true, true) == None &&
        RecenterPanel.ProfileAtPixel(300, 85, true, false, true, true, true) == None &&
        RecenterPanel.ProfileAtPixel(440, 128, false, false, false, false, false) == Close &&
        RecenterPanel.ProfileAtPixel(440, 129, true, true, true, true, true) == None &&
        RecenterPanel.ProfileAtPixel(160, 135, true, true, true, false, true) == None &&
        RecenterPanel.ProfileAtPixel(300, 135, true, true, true, true, true) == ScaleUp &&
        RecenterPanel.ProfileAtPixel(440, 135, true, true, true, true, true) == NextSlot,
        "bounded and unavailable profile controls");
    int uploads = blocked.uploads;
    model.CanApplyProfile = true;
    model.CanSaveTilt = true;
    model.ProfileStatus = "LIVE CHANGES PENDING";
    Check(profiles.Render(ApplyProfile, None, panel: model).uploads == uploads + 1 &&
        Pixel(blocked.visible, 160, 85) == new Color32(248, 252, 255, 255) &&
        RecenterPanel.ProfileAtPixel(160, 85, true, true, true, true, true) == ApplyProfile &&
        RecenterPanel.ProfileAtPixel(300, 85, true, true, true, true, true) == SaveProfile, "enabled controls and focus");
}
using (var details = new RecenterPanelTexture())
{
    var model = new RecenterPanel();
    var commands = new PoseCommands();
    var head = new RigidPose(new Position(0, 0, 0), Orientation.Yaw(0));
    Check(model.Open(1, 9, 0, head), "details open");
    model.OpenDetails(new[] { "SNAPSHOT REV 1", "READ ONLY", "WORLD/A/B", "COMPONENTS 2",
        "UNITYENGINE.TRANSFORM", "SNOWMAN ☃", "PLAYER" });
    var first = details.Render(None, None, panel: model);
    int uploads = first.uploads;
    Check(model.DetailAtPixel(20, 138) == None && model.DetailAtPixel(212, 138) == NextDetails &&
          model.DetailAtPixel(404, 179) == Close && model.DetailAtPixel(404, 180) == None,
        "details navigation and close bounds");
    int frame = 0;
    PanelAction Aim(double x, bool down) =>
        model.Sample(1, 9, ++frame, true,
            new RigidPose(new Position(x, -.06, 0), Orientation.Yaw(0)), down, 1, commands);
    Check(Aim(0, false) == None && Aim(0, true) == None && model.Pressed == NextDetails &&
        Aim(0, false) == NextDetails, "details page turns on controller release");
    Check(model.DetailPage == 1 && model.DetailLine(0) == "PLAYER" &&
        details.Render(None, None, panel: model).uploads == uploads + 1, "page change only updates details texture");
    Check(model.DetailAtPixel(212, 138) == None && model.DetailAtPixel(20, 138) == PreviousDetails,
        "page bounds never wrap");
    Aim(.18, true);
    Check(Aim(.18, false) == Close && !model.Visible && !model.ShowingDetails && !commands.HasShortcut,
        "closing details clears page and never invokes recenter");
}
texture.fail = true;
try { panel.Render(None, None); throw new Exception("missed upload failure"); }
catch (InvalidOperationException) {}
texture.fail = false;
int failed = texture.uploads;
panel.Render(Close, Close);
Check(texture.uploads == failed + 1, "cache after failed upload");
panel.Dispose();
panel.Dispose();
Check(texture.destroyed, "texture leak");
try { panel.Render(None, None); throw new Exception("resurrected"); }
catch (ObjectDisposedException) {}
Console.WriteLine("PASS hit regions, upright labels, placement settings, hover/press isolation, reuse, upload failure and disposal");
