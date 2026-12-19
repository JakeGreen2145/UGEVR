using System;
using System.Runtime.InteropServices;
using System.Threading;
using UGEVR.Actions;

static class Program
{
    [DllImport("ControlledActions", CallingConvention = CallingConvention.Cdecl)]
    static extern ActionStatus BeginActions(ref ActionDescriptor descriptor);
    [DllImport("ControlledActions", CallingConvention = CallingConvention.Cdecl)]
    static extern ActionStatus StopActions();
    [DllImport("ControlledActions", CallingConvention = CallingConvention.Cdecl)]
    static extern ActionStatus NextActions(ActionEvent kind, uint frame);

    static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Action contract failed");
    }

    static void Main()
    {
        var origin = new ActionOrigin { Binding = 42, Source = ActionSource.OpenXR, Profile = ActionProfile.Touch };
        ActionClient client = null;
        ActionBorrow retained = null;
        int count = 0;
        Action<ActionBorrow> observe = borrow => {
            ActionSnapshot sample;
            if (retained != null)
                Check(retained.TryRead(out sample) == ActionStatus.Expired && sample.Buttons == 0);
            retained = borrow;
            Check(borrow.TryRead(out sample) == ActionStatus.Ok);
            Check(sample.Origin.Binding == 42 && sample.Origin.Source == ActionSource.OpenXR &&
                  sample.Origin.Profile == ActionProfile.Index && sample.Generation == 3 && sample.Epoch == 5);
            Check(sample.Frame == (count == 0 ? 1u : 2u) && sample.DisplayTime == 10000000000L + (long)sample.Frame);
            Check(sample.Event == (ActionEvent)(++count));
            if (sample.Event == ActionEvent.Sample)
            {
                Check(sample.MoveX == -1 && sample.MoveY == .25 && sample.LookX == 1 && sample.LookY == -.5 &&
                      sample.Trigger == .75 && sample.Buttons == (ActionButtons.South | ActionButtons.Start));
                sample.Trigger = 0;
                Check(borrow.TryRead(out sample) == ActionStatus.Ok && sample.Trigger == .75);
                var other = new Thread(() => {
                    ActionSnapshot invalid;
                    Check(borrow.TryRead(out invalid) == ActionStatus.WrongThread && invalid.Trigger == 0);
                    Check(client.Stop() == ActionStatus.WrongThread);
                });
                other.Start();
                other.Join();
            }
            else Check(sample.MoveX == 0 && sample.MoveY == 0 && sample.LookX == 0 && sample.LookY == 0 &&
                       sample.Trigger == 0 && sample.Buttons == 0);
            Check(client.Stop() == ActionStatus.Busy);
        };

        Check(ActionClient.Start(BeginActions, StopActions, origin, observe, out client) == ActionStatus.Unsupported);
        origin.Profile = ActionProfile.Index;
        Check(ActionClient.Start(BeginActions, StopActions, origin, observe, out client) == ActionStatus.Ok);
        GC.Collect();
        Check(NextActions(ActionEvent.Admitted, 1) == ActionStatus.Ok);
        Check(NextActions(ActionEvent.Sample, 2) == ActionStatus.Ok);
        Check(NextActions(ActionEvent.Cancelled, 2) == ActionStatus.Ok && count == 3);
        Check(NextActions(ActionEvent.Sample, 3) == ActionStatus.Expired);
        Check(client.Stop() == ActionStatus.Ok);
        Check(NextActions(ActionEvent.Admitted, 3) == ActionStatus.Stopped);
        Check(ActionClient.Start(BeginActions, StopActions, origin, borrow => {
            retained = borrow;
            throw new Exception("Controlled observer failure");
        }, out client) == ActionStatus.Ok);
        Check(NextActions(ActionEvent.Admitted, 3) == ActionStatus.CallbackFailed);
        ActionSnapshot expired;
        Check(retained.TryRead(out expired) == ActionStatus.Expired && expired.Frame == 0);
        Check(NextActions(ActionEvent.Admitted, 4) == ActionStatus.Stopped);
        Check(client.Stop() == ActionStatus.Ok);
        Console.WriteLine("Managed action checks passed on " + Environment.Version);
    }
}
