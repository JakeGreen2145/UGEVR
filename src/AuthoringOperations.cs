using System;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    public enum AuthoringOperationKind { SetMask, ResetProjection, RestoreMask, ResetView, SetDepth, RestoreDepth, ApplyFixtureValue }

    // A cooperating host implements this fixed command on its own component.
    public interface IAuthoringFixtureReceiver
    {
        void ApplyFixtureValue(int value, bool enabled);
    }

    public struct AuthoringFixtureArguments
    {
        public readonly int Value;
        public readonly bool Enabled;

        internal AuthoringFixtureArguments(int value, bool enabled)
        {
            Value = value;
            Enabled = enabled;
        }
    }

    public enum AuthoringOperationStatus
    {
        Unsupported, WrongThread, InvalidRequest, InvalidTarget, Busy, Previewed,
        Stale, Queued, Duplicate, NotApproved, TooEarly, Expired, Cancelled,
        Applied, Unchanged, ExternalChange, Restored, ReadFailed, EffectUnknown
    }

    // The preview itself is the session-local command token. No caller-supplied member names.
    public sealed class AuthoringOperation
    {
        public readonly string Owner;
        public readonly AuthoringHandle Target;
        public readonly AuthoringOperationKind Kind;
        public readonly int? Mask;
        public readonly float? Depth;
        public readonly float? ExpectedDepth;
        public readonly AuthoringFixtureArguments? FixtureArguments;
        public readonly long Frame;
        public const string Phase = "LateUpdate";
        public bool Reversible { get { return Kind == AuthoringOperationKind.SetMask || Kind == AuthoringOperationKind.SetDepth; } }
        internal bool IsRestore { get { return Kind == AuthoringOperationKind.RestoreMask || Kind == AuthoringOperationKind.RestoreDepth; } }
        internal bool ChangesDepth { get { return Kind == AuthoringOperationKind.SetDepth || Kind == AuthoringOperationKind.RestoreDepth; } }
        public string Signature
        {
            get
            {
                switch (Kind)
                {
                    case AuthoringOperationKind.ResetProjection:
                        return "void UnityEngine.Camera.ResetProjectionMatrix()";
                    case AuthoringOperationKind.ResetView:
                        return "void UnityEngine.Camera.ResetWorldToCameraMatrix()";
                    case AuthoringOperationKind.SetDepth:
                    case AuthoringOperationKind.RestoreDepth:
                        return "UnityEngine.Camera.depth = System.Single";
                    case AuthoringOperationKind.ApplyFixtureValue:
                        return "void IAuthoringFixtureReceiver.ApplyFixtureValue(System.Int32, System.Boolean)";
                    default:
                        return "UnityEngine.Camera.cullingMask = System.Int32";
                }
            }
        }

        internal AuthoringOperation(string owner, AuthoringHandle target,
                                    AuthoringOperationKind kind, int? mask, long frame,
                                    float? depth = null, float? expectedDepth = null,
                                    AuthoringFixtureArguments? fixtureArguments = null)
        {
            Owner = owner;
            Target = target;
            Kind = kind;
            Mask = mask;
            Depth = depth;
            ExpectedDepth = expectedDepth;
            FixtureArguments = fixtureArguments;
            Frame = frame;
        }
    }

    public struct AuthoringOperationResult
    {
        public readonly AuthoringOperation Command;
        public readonly AuthoringOperationStatus Status;
        public readonly AuthoringStatus? Validation;

        internal AuthoringOperationResult(AuthoringOperation command, AuthoringOperationStatus status,
                                          AuthoringStatus? validation = null)
        {
            Command = command;
            Status = status;
            Validation = validation;
        }
    }

    public sealed partial class AuthoringOperations
    {
        readonly AuthoringBrowser browser;
        readonly Thread thread = Thread.CurrentThread;
        readonly bool supported;
        readonly Component fixtureReceiver;
        AuthoringOperation pending, applied;
        bool queued, executing;
        int original;

        public AuthoringOperations(AuthoringBrowser browser, bool confirmedMonoApis = false)
            : this(browser, confirmedMonoApis, null)
        {
        }

        public AuthoringOperations(AuthoringBrowser browser, bool confirmedMonoApis, Component fixtureReceiver)
        {
            if (browser == null) throw new ArgumentNullException("browser");
            this.browser = browser;
            supported = confirmedMonoApis;
            if (!ReferenceEquals(fixtureReceiver, null) && !(fixtureReceiver is IAuthoringFixtureReceiver))
                throw new ArgumentException("The fixture receiver must implement the fixed typed contract.", "fixtureReceiver");
            this.fixtureReceiver = fixtureReceiver;
        }

        public AuthoringOperationResult PreviewFixtureValue(GameObject[] roots, string owner,
            AuthoringHandle target, int value, bool enabled, long frame)
        {
            return Preview(roots, new AuthoringOperation(owner, target, AuthoringOperationKind.ApplyFixtureValue,
                null, frame, fixtureArguments: new AuthoringFixtureArguments(value, enabled)));
        }

        public AuthoringOperationResult PreviewMask(GameObject[] roots, string owner,
            AuthoringHandle target, int mask, long frame)
        {
            return Preview(roots, new AuthoringOperation(owner, target,
                AuthoringOperationKind.SetMask, mask, frame));
        }

        public AuthoringOperationResult PreviewResetProjection(GameObject[] roots, string owner,
            AuthoringHandle target, long frame)
        {
            return Preview(roots, new AuthoringOperation(owner, target,
                AuthoringOperationKind.ResetProjection, null, frame));
        }

        public AuthoringOperationResult PreviewResetView(GameObject[] roots, string owner,
            AuthoringHandle target, long frame)
        {
            return Preview(roots, new AuthoringOperation(owner, target,
                AuthoringOperationKind.ResetView, null, frame));
        }

        public AuthoringOperationResult PreviewRestore(GameObject[] roots, AuthoringOperation edit, long frame)
        {
            if (Thread.CurrentThread != thread) return Result(edit, AuthoringOperationStatus.WrongThread);
            if (edit == null || edit != applied) return Result(edit, AuthoringOperationStatus.Stale);
            if (edit.Kind == AuthoringOperationKind.SetDepth)
                return Preview(roots, new AuthoringOperation(edit.Owner, edit.Target,
                    AuthoringOperationKind.RestoreDepth, null, frame, edit.ExpectedDepth, edit.Depth));
            return Preview(roots, new AuthoringOperation(edit.Owner, edit.Target,
                AuthoringOperationKind.RestoreMask, original, frame));
        }

        AuthoringOperationResult Preview(GameObject[] roots, AuthoringOperation command)
        {
            if (Thread.CurrentThread != thread) return Result(command, AuthoringOperationStatus.WrongThread);
            if (!supported) return Result(command, AuthoringOperationStatus.Unsupported);
            if (string.IsNullOrEmpty(command.Owner) || command.Owner.Length > 128 ||
                command.Owner.Trim().Length == 0 || command.Frame < 0 ||
                (command.ChangesDepth && (!IsFinite(command.Depth) || !IsFinite(command.ExpectedDepth))))
                return Result(command, AuthoringOperationStatus.InvalidRequest);
            if (executing || pending != null || (applied != null && !command.IsRestore))
                return Result(command, AuthoringOperationStatus.Busy);
            var validation = ValidateTarget(roots, command);
            if (validation != AuthoringStatus.Unique)
                return InvalidTarget(command, validation);
            if (command.Kind == AuthoringOperationKind.ApplyFixtureValue)
            {
                if (fixtureReceiver == null || !ReferenceEquals(command.Target.Target, fixtureReceiver))
                    return Result(command, AuthoringOperationStatus.Unsupported);
            }
            else if (!(command.Target.Target is Camera)) return Result(command, AuthoringOperationStatus.Unsupported);
            pending = command;
            return Result(command, AuthoringOperationStatus.Previewed);
        }

        public AuthoringOperationResult Approve(AuthoringOperation command)
        {
            if (Thread.CurrentThread != thread) return Result(command, AuthoringOperationStatus.WrongThread);
            if (command == null || command != pending) return Result(command, AuthoringOperationStatus.Stale);
            if (queued) return Result(command, AuthoringOperationStatus.Duplicate);
            queued = true;
            return Result(command, AuthoringOperationStatus.Queued);
        }

        public AuthoringOperationResult Cancel(AuthoringOperation command)
        {
            if (Thread.CurrentThread != thread) return Result(command, AuthoringOperationStatus.WrongThread);
            if (command == null || command != pending) return Result(command, AuthoringOperationStatus.Stale);
            pending = null;
            queued = false;
            return Result(command, AuthoringOperationStatus.Cancelled);
        }

        public AuthoringOperationResult ExecuteLateUpdate(GameObject[] roots, AuthoringOperation command, long frame)
        {
            if (Thread.CurrentThread != thread) return Result(command, AuthoringOperationStatus.WrongThread);
            if (command == null || command != pending) return Result(command, AuthoringOperationStatus.Stale);
            if (!queued) return Result(command, AuthoringOperationStatus.NotApproved);
            if (frame < command.Frame) return Result(command, AuthoringOperationStatus.TooEarly);

            // Consume before any engine access, including validation and reentrant callbacks.
            pending = null;
            queued = false;
            if (frame > command.Frame) return Result(command, AuthoringOperationStatus.Expired);
            executing = true;
            try
            {
                var validation = ValidateTarget(roots, command);
                if (validation != AuthoringStatus.Unique)
                    return InvalidTarget(command, validation);
                if (command.Kind == AuthoringOperationKind.ApplyFixtureValue)
                {
                    var arguments = command.FixtureArguments.Value;
                    ((IAuthoringFixtureReceiver)fixtureReceiver).ApplyFixtureValue(arguments.Value, arguments.Enabled);
                    return Result(command, AuthoringOperationStatus.Applied);
                }
                return Apply((Camera)command.Target.Target, command);
            }
            catch (Exception) { return Result(command, AuthoringOperationStatus.EffectUnknown); }
            finally { executing = false; }
        }

        AuthoringStatus ValidateTarget(GameObject[] roots, AuthoringOperation command)
        {
            var status = browser.Validate(roots, command.Target);
            if (status != AuthoringStatus.Unique)
                return status;

            if (command.Kind == AuthoringOperationKind.ApplyFixtureValue &&
                ReferenceEquals(command.Target.Target, fixtureReceiver))
            {
                GameObject fixtureOwner;
                return browser.ValidateComponentOwner(roots, command.Target, fixtureReceiver, out fixtureOwner);
            }
            if (command.ChangesDepth)
            {
                var camera = command.Target.Target as Camera;
                if (ReferenceEquals(camera, null)) return status; // The preview reports an unsupported type.
                GameObject targetOwner;
                return browser.ValidateComponentOwner(roots, command.Target, camera, out targetOwner);
            }
            if (command.Kind != AuthoringOperationKind.ResetView) return status;

            // The camera type must not silently disambiguate two objects with the same path.
            var selector = command.Target.Selector;
            AuthoringHandle owner;
            return browser.Resolve(roots, new AuthoringSelector(selector.SceneName, selector.Path), out owner);
        }

        AuthoringOperationResult InvalidTarget(AuthoringOperation command, AuthoringStatus validation)
        {
            // Once identity is lost, later matches cannot revive ownership of a prior edit.
            if (command.IsRestore) applied = null;
            return new AuthoringOperationResult(command, AuthoringOperationStatus.InvalidTarget, validation);
        }

        AuthoringOperationResult Apply(Camera camera, AuthoringOperation command)
        {
            if (command.ChangesDepth) return ApplyDepth(camera, command);

            if (command.Kind == AuthoringOperationKind.ResetView)
            {
                camera.ResetWorldToCameraMatrix();
                return Result(command, AuthoringOperationStatus.Applied);
            }

            if (command.Kind == AuthoringOperationKind.ResetProjection)
            {
                camera.ResetProjectionMatrix();
                return Result(command, AuthoringOperationStatus.Applied);
            }

            int current;
            try { current = camera.cullingMask; }
            catch (Exception) { return Result(command, AuthoringOperationStatus.ReadFailed); }

            if (command.Kind == AuthoringOperationKind.RestoreMask)
            {
                var edit = applied;
                applied = null;
                if (current != edit.Mask) return Result(command, AuthoringOperationStatus.ExternalChange);
                camera.cullingMask = original;
                return Result(command, AuthoringOperationStatus.Restored);
            }

            if (current == command.Mask) return Result(command, AuthoringOperationStatus.Unchanged);
            original = current;
            camera.cullingMask = command.Mask.Value;
            applied = command;
            return Result(command, AuthoringOperationStatus.Applied);
        }

        AuthoringOperationResult ApplyDepth(Camera camera, AuthoringOperation command)
        {
            float current;
            try { current = camera.depth; }
            catch (Exception) { return Result(command, AuthoringOperationStatus.ReadFailed); }

            bool restoring = command.IsRestore;
            if (restoring) applied = null;
            if (current != command.ExpectedDepth.Value)
                return Result(command, AuthoringOperationStatus.ExternalChange);
            if (current == command.Depth.Value)
                return Result(command, AuthoringOperationStatus.Unchanged);

            camera.depth = command.Depth.Value;
            if (camera.depth != command.Depth.Value)
                return Result(command, AuthoringOperationStatus.EffectUnknown);
            if (!restoring) applied = command;
            return Result(command, restoring ? AuthoringOperationStatus.Restored : AuthoringOperationStatus.Applied);
        }

        static bool IsFinite(float? value)
        {
            return value.HasValue && !float.IsNaN(value.Value) && !float.IsInfinity(value.Value);
        }

        static AuthoringOperationResult Result(AuthoringOperation command, AuthoringOperationStatus status)
        {
            return new AuthoringOperationResult(command, status);
        }
    }
}
