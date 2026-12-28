using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    // Explicit synchronous host for a controlled environment. The owner must
    // supply successful stdout from the pinned controller resolve command.
    public sealed class StoredVisualAttachment
    {
        // Explicitly approved by a controller grip release. This session value
        // has no authority to overwrite a reviewed profile snapshot.
        internal struct EditorOffset
        {
            internal readonly InWorldAnchor Anchor;
            internal readonly RigidPose Pose;
            internal readonly double Scale;

            internal EditorOffset(InWorldAnchor anchor, RigidPose pose, double scale)
            {
                Anchor = anchor;
                Pose = pose;
                Scale = scale;
            }
        }

        internal sealed class EditorMount
        {
            internal AuthoringHandle Target { get; private set; }
            internal EditorOffset Offset { get; private set; }

            internal void Commit(AuthoringHandle target, EditorOffset offset)
            {
                if (target == null) throw new ArgumentNullException("target");
                Target = target;
                Offset = offset;
            }

            internal void Clear()
            {
                Target = null;
                Offset = default(EditorOffset);
            }
        }

        static readonly Regex Field = new Regex(
            @"\A([a-z0-9_]+): ""((?:[^""\\\x00-\x1f]|\\(?:[""\\/bfnrt]|u[0-9a-fA-F]{4}))*)""\z");
        static readonly Regex Escape = new Regex(@"\\(u[0-9a-fA-F]{4}|.)");

        readonly Thread thread;
        readonly AuthoringBrowser browser;
        readonly AuthoringSelector selector;
        readonly VisualSource source;
        readonly RigidPose offset;
        readonly string reviewed;
        readonly Func<string> resolveCurrent;
        long lastFrame = -1;
        bool retired, drawing;

        internal RigidPose SavedOffset { get { return offset; } }

        public StoredVisualAttachment(Thread mainThread, string snapshot, string gameId, string buildSha256,
            AuthoringSelector reviewedSelector, long selectorRevision, long ruleRevision, long calibrationRevision,
            VisualSource reviewedSource, Func<string> resolveCurrent)
            : this(mainThread, snapshot, gameId, buildSha256, reviewedSelector, selectorRevision, ruleRevision,
                   calibrationRevision, reviewedSource, resolveCurrent, null)
        {
        }

        public StoredVisualAttachment(Thread mainThread, string snapshot, string gameId, string buildSha256,
            AuthoringSelector reviewedSelector, long selectorRevision, long ruleRevision, long calibrationRevision,
            VisualSource reviewedSource, Func<string> resolveCurrent, string selectorRole)
        {
            if (mainThread == null || mainThread != Thread.CurrentThread)
                throw new ArgumentException("Enable the attachment on its Unity thread.");
            if (reviewedSelector == null || resolveCurrent == null || string.IsNullOrEmpty(gameId) ||
                gameId.Length > 64 || !IsHash(buildSha256) ||
                reviewedSource < VisualSource.Hmd || reviewedSource > VisualSource.RightGrip ||
                (selectorRole != null && selectorRole != "attachment"))
                throw new ArgumentException("Incomplete attachment approval.");

            var fields = Parse(snapshot);
            var path = reviewedSelector.Path;
            if (fields.Count != 14 + path.Length + (selectorRole == null ? 0 : 1) ||
                (selectorRole != null && Get(fields, "selector_role") != selectorRole) ||
                reviewedSelector.ComponentType != null ||
                Get(fields, "schema_version") != "1" || Get(fields, "kind") != "visual_attachment_snapshot" ||
                Get(fields, "game_id") != gameId || Get(fields, "build_sha256") != buildSha256 ||
                Get(fields, "scene_name") != reviewedSelector.SceneName || Get(fields, "component_type") != "" ||
                Get(fields, "path_count") != path.Length.ToString(CultureInfo.InvariantCulture) ||
                !RevisionMatches(fields, "selector_revision", selectorRevision) ||
                !RevisionMatches(fields, "rule_revision", ruleRevision) ||
                !RevisionMatches(fields, "calibration_revision", calibrationRevision) ||
                !IsHash(Get(fields, "selector_sha256")) || Get(fields, "source") != reviewedSource.ToString())
                throw new FormatException("Snapshot does not match the reviewed attachment.");
            for (int i = 0; i < path.Length; i++)
                if (Get(fields, "path_" + i.ToString(CultureInfo.InvariantCulture)) != path[i])
                    throw new FormatException("Snapshot does not match the reviewed path.");

            var p = Numbers(Get(fields, "offset_world"), 3);
            var q = Numbers(Get(fields, "rotation_xyzw"), 4);
            if (Math.Abs(q[0]*q[0] + q[1]*q[1] + q[2]*q[2] + q[3]*q[3] - 1) > 0.000001)
                throw new FormatException("Snapshot rotation must have unit length.");
            offset = new RigidPose(new Position(p[0], p[1], p[2]), new Orientation(q[0], q[1], q[2], q[3]));
            thread = mainThread;
            browser = new AuthoringBrowser(mainThread, true);
            selector = reviewedSelector;
            source = reviewedSource;
            reviewed = snapshot;
            this.resolveCurrent = resolveCurrent;
        }

        public AuthoringStatus ResolveTarget(GameObject[] approvedRoots, out AuthoringHandle candidate)
        {
            candidate = null;
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            if (retired || drawing) return AuthoringStatus.Disabled;
            return browser.Resolve(approvedRoots, selector, out candidate);
        }

        // The owning Unity-thread caller must serialize this with profile writes.
        internal bool CheckReviewedSnapshot()
        {
            if (retired) return false;
            try
            {
                if (String.Equals(resolveCurrent(), reviewed, StringComparison.Ordinal)) return true;
                retired = true;
                return false;
            }
            catch
            {
                retired = true;
                throw;
            }
        }

        public bool TryRender(GameObject[] approvedRoots, AuthoringHandle approvedTarget,
            long frame, VisualAttachmentSample sample, Action draw)
        {
            return TryRender(approvedRoots, approvedTarget, frame, sample, null, draw);
        }

        internal bool TryRender(GameObject[] approvedRoots, AuthoringHandle approvedTarget,
            long frame, VisualAttachmentSample sample, RigidPose? sessionOffset, Action draw)
        {
            if (draw == null) throw new ArgumentNullException("draw");
            if (Thread.CurrentThread != thread || retired || drawing || frame <= lastFrame ||
                sample == null || !sample.Trusted || sample.Source != source || sample.Frame != frame ||
                approvedTarget == null || !selector.Matches(approvedTarget.Selector)) return false;

            drawing = true;
            try
            {
                if (browser.Validate(approvedRoots, approvedTarget) != AuthoringStatus.Unique) return false;
                // Consume the frame even if the live lookup or a draw fails.
                lastFrame = frame;
                if (!CheckReviewedSnapshot()) return false;
                return VisualAttachment.TryRenderStatic(approvedTarget, source, sessionOffset ?? offset,
                    browser, approvedRoots, approvedTarget, frame, sample, draw);
            }
            catch
            {
                retired = true;
                throw;
            }
            finally { drawing = false; }
        }

        static bool IsHash(string value)
        {
            if (value == null || value.Length != 64) return false;
            for (int i = 0; i < 64; ++i)
            {
                char c = value[i];
                if ((c < '0' || c > '9') && (c < 'a' || c > 'f')) return false;
            }
            return true;
        }

        static bool RevisionMatches(Dictionary<string, string> fields, string key, long expected)
        {
            return expected > 0 && Get(fields, key) == expected.ToString(CultureInfo.InvariantCulture);
        }

        static string Get(Dictionary<string, string> fields, string key)
        {
            string value;
            if (!fields.TryGetValue(key, out value)) throw new FormatException("Missing snapshot field: " + key);
            return value;
        }

        static Dictionary<string, string> Parse(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 65536)
                throw new FormatException("Missing or oversized attachment snapshot.");
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            var lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (i == lines.Length - 1 && lines[i].Length == 0) break;
                var match = Field.Match(lines[i].TrimEnd('\r'));
                if (!match.Success || fields.ContainsKey(match.Groups[1].Value))
                    throw new FormatException("Invalid or duplicate snapshot field.");
                fields.Add(match.Groups[1].Value, Escape.Replace(match.Groups[2].Value, Decode));
            }
            return fields;
        }

        static string Decode(Match match)
        {
            var token = match.Groups[1].Value;
            switch (token[0])
            {
                case 'u': return ((char)int.Parse(token.Substring(1), NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture)).ToString();
                case 'b': return "\b";
                case 'f': return "\f";
                case 'n': return "\n";
                case 'r': return "\r";
                case 't': return "\t";
                default: return token;
            }
        }

        static double[] Numbers(string value, int length)
        {
            var parts = value.Split(',');
            if (parts.Length != length) throw new FormatException("Wrong calibration vector length.");
            var result = new double[length];
            for (int i = 0; i < length; i++)
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]) ||
                    !(Math.Abs(result[i]) <= float.MaxValue))
                    throw new FormatException("Invalid calibration number.");
            return result;
        }
    }

    // The cooperative host owns reviewed storage, supplies current approved roots,
    // and renders through Current. Reload never approves a substitute live object.
    public sealed class SessionVisualAttachment
    {
        readonly Thread owner=Thread.CurrentThread;
        readonly Func<RebindingVisualAttachment> load;
        readonly Func<VisualAttachmentReset, AuthoringStatus> save;
        bool busy;

        public RebindingVisualAttachment Current { get; private set; }

        public SessionVisualAttachment(Func<RebindingVisualAttachment> load,
            Func<VisualAttachmentReset, AuthoringStatus> save)
        {
            if (load==null || save==null || load.GetInvocationList().Length!=1 || save.GetInvocationList().Length!=1)
                throw new ArgumentException("Supply one reviewed attachment loader and writer.");
            this.load=load;
            this.save=save;
        }

        internal AuthoringStatus Execute(string operation, Func<GameObject[]> roots)
        {
            if (Thread.CurrentThread!=owner) return AuthoringStatus.WrongThread;
            if (busy) return AuthoringStatus.Disabled;
            busy=true;
            try
            {
                switch (operation)
                {
                    case "attachment-save":
                        return Current==null ? AuthoringStatus.Missing : Current.SaveSessionOffset(roots(),save);
                    case "attachment-reload":
                        var candidate=load();
                        if (candidate==null) return AuthoringStatus.Missing;
                        if (ReferenceEquals(Current,candidate)) return AuthoringStatus.Stale;
                        var status=candidate.PrepareReload(roots,Current);
                        if (status!=AuthoringStatus.Unique) return status;
                        if (Current!=null) Current.Detach();
                        Current=candidate;
                        return AuthoringStatus.Unique;
                    case "attachment-detach":
                        DetachCurrent();
                        return AuthoringStatus.Complete;
                    default:
                        return AuthoringStatus.Unavailable;
                }
            }
            finally { busy=false; }
        }

        internal void Detach()
        {
            if (Thread.CurrentThread!=owner || busy)
                throw new InvalidOperationException("Detach the session attachment on its Unity owner.");
            DetachCurrent();
        }

        void DetachCurrent()
        {
            if (Current!=null) Current.Detach();
            Current=null;
        }
    }
}
