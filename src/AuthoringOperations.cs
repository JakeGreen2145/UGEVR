using System;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    public enum AuthoringOperationKind { SetMask, ResetProjection, RestoreMask, ResetView }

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
        public readonly long Frame;
        public const string Phase = "LateUpdate";
        public bool Reversible { get { return Kind == AuthoringOperationKind.SetMask; } }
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
                    default:
                        return "UnityEngine.Camera.cullingMask = System.Int32";
                }
            }
        }

        internal AuthoringOperation(string owner, AuthoringHandle target,
                                    AuthoringOperationKind kind, int? mask, long frame)
        {
            Owner = owner;
            Target = target;
            Kind = kind;
            Mask = mask;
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

    public sealed class AuthoringOperations
    {
        readonly AuthoringBrowser browser;
        readonly Thread thread = Thread.CurrentThread;
        readonly bool supported;
        AuthoringOperation pending, applied;
        bool queued, executing;
        int original;

        public AuthoringOperations(AuthoringBrowser browser, bool confirmedMonoApis = false)
        {
            if (browser == null) throw new ArgumentNullException("browser");
            this.browser = browser;
            supported = confirmedMonoApis;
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
            return Preview(roots, new AuthoringOperation(edit.Owner, edit.Target,
                AuthoringOperationKind.RestoreMask, original, frame));
        }

        AuthoringOperationResult Preview(GameObject[] roots, AuthoringOperation command)
        {
            if (Thread.CurrentThread != thread) return Result(command, AuthoringOperationStatus.WrongThread);
            if (!supported) return Result(command, AuthoringOperationStatus.Unsupported);
            if (string.IsNullOrEmpty(command.Owner) || command.Owner.Length > 128 ||
                command.Owner.Trim().Length == 0 || command.Frame < 0)
                return Result(command, AuthoringOperationStatus.InvalidRequest);
            if (executing || pending != null || (applied != null && command.Kind != AuthoringOperationKind.RestoreMask))
                return Result(command, AuthoringOperationStatus.Busy);
            var validation = ValidateTarget(roots, command);
            if (validation != AuthoringStatus.Unique)
                return InvalidTarget(command, validation);
            if (!(command.Target.Target is Camera)) return Result(command, AuthoringOperationStatus.Unsupported);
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
                return Apply((Camera)command.Target.Target, command);
            }
            catch (Exception) { return Result(command, AuthoringOperationStatus.EffectUnknown); }
            finally { executing = false; }
        }

        AuthoringStatus ValidateTarget(GameObject[] roots, AuthoringOperation command)
        {
            var status = browser.Validate(roots, command.Target);
            if (status != AuthoringStatus.Unique || command.Kind != AuthoringOperationKind.ResetView)
                return status;

            // The camera type must not silently disambiguate two objects with the same path.
            var selector = command.Target.Selector;
            AuthoringHandle owner;
            return browser.Resolve(roots, new AuthoringSelector(selector.SceneName, selector.Path), out owner);
        }

        AuthoringOperationResult InvalidTarget(AuthoringOperation command, AuthoringStatus validation)
        {
            // Once identity is lost, later matches cannot revive ownership of a prior edit.
            if (command.Kind == AuthoringOperationKind.RestoreMask) applied = null;
            return new AuthoringOperationResult(command, AuthoringOperationStatus.InvalidTarget, validation);
        }

        AuthoringOperationResult Apply(Camera camera, AuthoringOperation command)
        {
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

        static AuthoringOperationResult Result(AuthoringOperation command, AuthoringOperationStatus status)
        {
            return new AuthoringOperationResult(command, status);
        }
    }
}
