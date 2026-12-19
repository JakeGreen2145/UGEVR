using System;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    public enum AuthoringVisibilityPass { EyeColor, Shadow, Additional }

    // Explicit profile-host boundary. The host schedules separate color and non-color passes.
    public sealed class AuthoringProfileVisibility
    {
        readonly Thread owner = Thread.CurrentThread;
        readonly AuthoringBrowser browser;
        readonly AuthoringVisibilityRecord reviewed;
        readonly Func<AuthoringVisibilityRecord> readCurrent;
        bool enabled, busy;
        AuthoringHandle offered, approved;
        AuthoringRendererScope scope;

        public AuthoringProfileVisibility(AuthoringVisibilityRecord reviewed, string runningGame, string runningBuild,
            Func<AuthoringVisibilityRecord> readCurrent, bool explicitlyEnabled = false)
        {
            if (reviewed == null || reviewed.Removed || reviewed.Game != runningGame ||
                reviewed.Build != runningBuild || readCurrent == null)
                throw new ArgumentException("Expected a reviewed visibility rule for the running profile.");
            this.reviewed = reviewed;
            this.readCurrent = readCurrent;
            enabled = explicitlyEnabled;
            browser = new AuthoringBrowser(owner, explicitlyEnabled);
        }

        public AuthoringStatus Inspect(GameObject[] roots, out AuthoringHandle candidate)
        {
            candidate = null;
            if (Thread.CurrentThread != owner) return AuthoringStatus.WrongThread;
            if (!enabled || busy) return AuthoringStatus.Disabled;
            ClearApproval();
            busy = true;
            try
            {
                if (!CheckRecord()) return AuthoringStatus.Disabled;
                AuthoringHandle match;
                var status = browser.Resolve(roots, reviewed.Renderer, out match);
                if (status != AuthoringStatus.Unique) return status;
                status = ValidateRenderer(roots, match);
                if (status == AuthoringStatus.Unique) candidate = offered = match;
                return status;
            }
            finally { busy = false; }
        }

        public AuthoringStatus Confirm(GameObject[] roots, AuthoringHandle candidate)
        {
            if (Thread.CurrentThread != owner) return AuthoringStatus.WrongThread;
            if (!enabled || busy) return AuthoringStatus.Disabled;
            if (candidate == null || !ReferenceEquals(candidate, offered)) return AuthoringStatus.Stale;
            offered = null;
            busy = true;
            try
            {
                if (!CheckRecord()) return AuthoringStatus.Disabled;
                var status = ValidateRenderer(roots, candidate);
                if (status == AuthoringStatus.Unique)
                {
                    approved = candidate;
                    scope = new AuthoringRendererScope(candidate, AuthoringRendererMode.Hidden);
                }
                return status;
            }
            finally { busy = false; }
        }

        // A non-color pass is drawn normally by the caller after this returns Disabled.
        public AuthoringRendererResult Render(GameObject[] roots, AuthoringVisibilityPass pass, Action draw)
        {
            if (draw == null) throw new ArgumentNullException("draw");
            if (Thread.CurrentThread != owner) return AuthoringRendererResult.Disabled;
            if (busy) return AuthoringRendererResult.Overlap;
            if (!enabled || scope == null ||
                pass != AuthoringVisibilityPass.EyeColor) return AuthoringRendererResult.Disabled;
            busy = true;
            try
            {
                if (!CheckRecord()) return AuthoringRendererResult.Disabled;
                var result = scope.Render(browser, roots, approved, draw);
                if (result == AuthoringRendererResult.InvalidSelection) ClearApproval();
                return result;
            }
            catch { Retire(); throw; }
            finally { busy = false; }
        }

        public AuthoringStatus Disable()
        {
            if (Thread.CurrentThread != owner) return AuthoringStatus.WrongThread;
            if (busy) return AuthoringStatus.Disabled;
            Retire();
            return AuthoringStatus.Complete;
        }

        AuthoringStatus ValidateRenderer(GameObject[] roots, AuthoringHandle handle)
        {
            var status = browser.Validate(roots, handle);
            if (status != AuthoringStatus.Unique) return status;
            var component = handle.Target as Renderer;
            if (component == null || (component.GetType() != typeof(MeshRenderer) &&
                                      component.GetType() != typeof(SkinnedMeshRenderer)))
                return AuthoringStatus.UnsupportedComponent;
            GameObject selectedOwner;
            return browser.ValidateComponentOwner(roots, handle, component, out selectedOwner);
        }

        bool CheckRecord()
        {
            try
            {
                if (reviewed.Matches(readCurrent())) return true;
                Retire();
                return false;
            }
            catch { Retire(); throw; }
        }

        void ClearApproval()
        {
            offered = approved = null;
            scope = null;
        }

        void Retire()
        {
            enabled = false;
            ClearApproval();
        }
    }
}
