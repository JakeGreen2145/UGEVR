using System;
using System.Collections.Generic;
using System.Globalization;
using Ugevr;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;

// Verifies public Gamepad commands and the independently observed hand output.
internal sealed class LocalFeedbackCheck : IDisposable
{
    readonly PublicOwnedGamepad backend;
    readonly LocalRecipient local, peer;
    readonly Gamepad ownedPad, peerPad;
    readonly SyntheticOutput output = new SyntheticOutput();
    readonly FourCC rumble = new FourCC('R', 'M', 'B', 'L');
    GamepadFeedbackContext selected;
    PublicOwnedGamepad.Feedback observer;
    int commands;
    float observedLow, observedHigh;
    InputDevice observedDevice;
    bool attached;

    public LocalFeedbackCheck(PublicOwnedGamepad backend, LocalRecipient local,
        LocalRecipient peer, Gamepad peerPad, int ownedId)
    {
        this.backend = backend;
        this.local = local;
        this.peer = peer;
        this.peerPad = peerPad;
        ownedPad = InputSystem.GetDeviceById(ownedId) as Gamepad;
        Require(ownedPad != null && ownedPad != peerPad, "Missing distinct paired feedback devices");
        selected = new GamepadFeedbackContext
        {
            DeviceId = ownedId, Enabled = true, Focused = true, Session = 1, Source = 1
        };
    }

    public void Run()
    {
        Open();
        Send(peer, peerPad, .75f, .125f);
        Require(observer.IgnoredDevices == 1 && observer.Accepted == 0, "Peer command entered the owned route");
        output.Expect();
        Send(local, ownedPad, .25f, .75f);
        output.Expect("Left 0.25 80 100", "Right 0.75 160 100");
        Send(local, ownedPad, 0, .5f);
        output.Expect("stop Left", "Right 0.5 160 100");
        Send(local, ownedPad, 0, 0);
        output.Expect("stop Right");
        Send(local, ownedPad, .5f, 0);
        output.Expect("Left 0.5 80 100");
        Require(observer.Accepted == 4 && observer.Conversion == "low_left_high_right", "Unexpected channel conversion");
        output.Advance(99);
        Require(output.Level(FeedbackHand.Left) == .5f && output.Level(FeedbackHand.Right) == 0,
            "Synthetic output expired early or leaked to the other channel");
        output.Advance(1);
        observer.Tick(selected);
        Require(output.Level(FeedbackHand.Left) == 0, "Synthetic output exceeded its deadline");
        output.Expect();
        Close();
        output.Expect("stop Left");

        var lost = selected;
        lost.InMenu = true;
        CheckLoss("menu", "context_lost", () => observer.Tick(lost));
        lost = selected;
        lost.Focused = false;
        CheckLoss("focus", "context_lost", () => observer.Tick(lost));
        lost = selected;
        lost.Enabled = false;
        CheckLoss("disable", "context_lost", () => observer.Tick(lost));
        lost = selected;
        lost.Source++;
        CheckLoss("source", "source_changed", () => observer.Tick(lost));
        selected = lost;
        lost = selected;
        lost.Session++;
        CheckLoss("session", "session_changed", () => observer.Tick(lost));
        selected = lost;
        CheckLoss("current", "ownership_lost", () =>
        {
            peerPad.MakeCurrent();
            observer.Tick(selected);
            ownedPad.MakeCurrent();
        });

        Open();
        Send(local, ownedPad, .125f, .875f);
        output.Expect("Left 0.125 80 100", "Right 0.875 160 100");
        backend.Remove();
        ExpectStopped("remove", "ownership_lost");
        Require(backend.CleanupConfirmed && !ownedPad.added && peerPad.added,
            "Owned pad cleanup changed the peer or left the pad alive");
        Require(commands == 18, "Unexpected number of real feedback commands");
        Debug.Log("LOCAL_FEEDBACK commands=18 cases=menu,focus,disable,source,session,current,remove");
    }

    void CheckLoss(string scenario, string reason, Action lose)
    {
        Open();
        Send(local, ownedPad, .125f, .875f);
        output.Expect("Left 0.125 80 100", "Right 0.875 160 100");
        lose();
        ExpectStopped(scenario, reason);
        observer.Tick(selected);
        Send(local, ownedPad, .875f, .125f);
        Require(observer.Accepted == 1 && !observer.Active, "Revoked feedback accepted a later command");
        output.Expect();
        Close();
    }

    void ExpectStopped(string scenario, string reason)
    {
        Require(!observer.Active && observer.Reason == reason && !observer.StopFailed && !observer.DetachFailed,
            "Feedback did not stop cleanly on " + scenario);
        output.Expect("stop Left", "stop Right");
        Require(output.Level(FeedbackHand.Left) == 0 && output.Level(FeedbackHand.Right) == 0,
            "Feedback remained active after " + scenario);
        Debug.LogFormat("LOCAL_FEEDBACK stopped scenario={0} reason={1}", scenario, reason);
    }

    void Open()
    {
        observer = backend.ObserveFeedback(selected, output);
        Require(observer.Active && observer.Accepted == 0, "Feedback observer unavailable: " + observer.Reason);
        output.Expect();
        AttachTrace();
    }

    unsafe void AttachTrace()
    {
        // Installed after the production observer. Reaching this handler proves
        // the observer passed the command through. Claim it here for synthetic pads.
        InputSystem.onDeviceCommand += Trace;
        attached = true;
    }

    unsafe long? Trace(InputDevice device, InputDeviceCommand* command)
    {
        if (command->type != rumble) return null;
        Require(device == ownedPad || device == peerPad, "Rumble addressed an unexpected device");
        Require(command->sizeInBytes == 16 && sizeof(InputDeviceCommand) == 8,
            "Unexpected Input System 1.0.2 rumble ABI");
        var values = (float*)((byte*)command + sizeof(InputDeviceCommand));
        observedDevice = device;
        observedLow = values[0];
        observedHigh = values[1];
        commands++;
        Debug.LogFormat("LOCAL_FEEDBACK command device={0} bytes={1} low={2:R} high={3:R}",
            device.deviceId, command->sizeInBytes, observedLow, observedHigh);
        return 1;
    }

    void Send(LocalRecipient recipient, Gamepad expected, float low, float high)
    {
        int before = commands;
        recipient.SetMotorSpeeds(low, high);
        Require(commands == before + 1 && observedDevice == expected && observedLow == low && observedHigh == high,
            "Recipient command was lost, duplicated or changed");
    }

    unsafe void Close()
    {
        if (attached)
        {
            InputSystem.onDeviceCommand -= Trace;
            attached = false;
        }
        observer?.Dispose();
    }

    public void Dispose() { Close(); }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    sealed class SyntheticOutput : IOwnedFeedbackOutput
    {
        readonly List<string> events = new List<string>();
        readonly int[] deadlines = new int[2];
        readonly float[] levels = new float[2];
        int now;

        public bool Pulse(FeedbackHand hand, float intensity, int frequencyHz, int milliseconds)
        {
            levels[(int)hand] = intensity;
            deadlines[(int)hand] = now + milliseconds;
            events.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1:R} {2} {3}",
                hand, intensity, frequencyHz, milliseconds));
            return true;
        }

        public bool Stop(FeedbackHand hand)
        {
            deadlines[(int)hand] = now;
            events.Add("stop " + hand);
            return true;
        }

        public void Advance(int milliseconds) { now += milliseconds; }
        public float Level(FeedbackHand hand)
        {
            return now < deadlines[(int)hand] ? levels[(int)hand] : 0;
        }

        public void Expect(params string[] expected)
        {
            Require(events.Count == expected.Length, "Unexpected synthetic output: " + string.Join(", ", events.ToArray()));
            for (int i = 0; i < expected.Length; i++)
            {
                Require(events[i] == expected[i], "Wrong synthetic output: " + events[i]);
                Debug.Log("LOCAL_FEEDBACK output " + events[i]);
            }
            events.Clear();
        }
    }
}
