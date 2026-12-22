using System;
using System.Globalization;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace Ugevr
{
    public sealed class SrpShaderStateRollbackException : Exception
    {
        public Exception PrimaryException { get; }
        public Exception RollbackException { get; }

        public SrpShaderStateRollbackException(Exception primaryException, Exception rollbackException)
            : base(
                "Shader global state rollback failed after primary exception: " +
                (rollbackException != null ? rollbackException.Message : "unknown"),
                rollbackException)
        {
            PrimaryException = primaryException;
            RollbackException = rollbackException;
        }
    }

    public readonly struct SrpShaderStateGuardConfig
    {
        public const string EnvEnableShaderStateGuard = "UGEVR_SRP_SHADER_STATE_GUARD";
        public const int DefaultMaxEntries = 32;
        public const int HardMaxEntries = 128;

        public readonly bool Enabled;
        public readonly int MaxEntries;

        public SrpShaderStateGuardConfig(bool enabled, int maxEntries = DefaultMaxEntries)
        {
            Enabled = enabled;
            if (maxEntries <= 0)
                MaxEntries = DefaultMaxEntries;
            else if (maxEntries > HardMaxEntries)
                MaxEntries = HardMaxEntries;
            else
                MaxEntries = maxEntries;
        }

        public static SrpShaderStateGuardConfig Disabled => new SrpShaderStateGuardConfig(false);

        public static SrpShaderStateGuardConfig Resolve(
            bool configEnabled = false,
            int maxEntries = DefaultMaxEntries,
            Func<string, string> getEnv = null)
        {
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            bool enabled = ParseEnvOverride(env(EnvEnableShaderStateGuard), configEnabled);
            return new SrpShaderStateGuardConfig(enabled, maxEntries);
        }

        static bool ParseEnvOverride(string raw, bool fallback)
        {
            if (string.IsNullOrEmpty(raw)) return fallback;
            string trimmed = raw.Trim();
            if (trimmed == "1" ||
                string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase))
                return true;
            if (trimmed == "0" ||
                string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase))
                return false;
            return fallback;
        }
    }

    public readonly struct SrpShaderStateGuardDiagnostics
    {
        public readonly bool Enabled;
        public readonly bool IsInScope;
        public readonly int RegisteredEntries;
        public readonly int MaxEntries;
        public readonly long ScopesApplied;
        public readonly long EntriesMutatedTotal;
        public readonly long Overflows;
        public readonly long Rollbacks;
        public readonly long RollbackFailures;

        public SrpShaderStateGuardDiagnostics(
            bool enabled,
            bool isInScope,
            int registeredEntries,
            int maxEntries,
            long scopesApplied,
            long entriesMutatedTotal,
            long overflows,
            long rollbacks,
            long rollbackFailures)
        {
            Enabled = enabled;
            IsInScope = isInScope;
            RegisteredEntries = registeredEntries;
            MaxEntries = maxEntries;
            ScopesApplied = scopesApplied;
            EntriesMutatedTotal = entriesMutatedTotal;
            Overflows = overflows;
            Rollbacks = rollbacks;
            RollbackFailures = rollbackFailures;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(224);
            sb.Append("SRP_SHADER_STATE_GUARD enabled=").Append(Enabled ? "true" : "false");
            sb.Append(" inScope=").Append(IsInScope ? "true" : "false");
            sb.Append(" registered=").Append(RegisteredEntries.ToString(CultureInfo.InvariantCulture));
            sb.Append('/').Append(MaxEntries.ToString(CultureInfo.InvariantCulture));
            sb.Append(" scopes=").Append(ScopesApplied.ToString(CultureInfo.InvariantCulture));
            sb.Append(" mutated=").Append(EntriesMutatedTotal.ToString(CultureInfo.InvariantCulture));
            sb.Append(" overflows=").Append(Overflows.ToString(CultureInfo.InvariantCulture));
            sb.Append(" rollbacks=").Append(Rollbacks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" rollbackFailures=").Append(RollbackFailures.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    // Zero-alloc steady-state bridge for UnityEngine.Shader global float/int/keyword state.
    public interface ISrpShaderGlobalStateBridge
    {
        bool IsValid { get; }
        int PropertyToId(string propertyName);
        float GetGlobalFloat(int propertyId);
        void SetGlobalFloat(int propertyId, float value);
        int GetGlobalInt(int propertyId);
        void SetGlobalInt(int propertyId, int value);
        bool IsKeywordEnabled(string keyword);
        void EnableKeyword(string keyword);
        void DisableKeyword(string keyword);
    }

    // Production UnityEngine.Shader bridge bound once via Delegate.CreateDelegate (zero steady-state
    // reflection or heap allocations; fails closed returning null if any required Shader API is absent).
    public sealed class UnityShaderGlobalStateBridge : ISrpShaderGlobalStateBridge
    {
        readonly Func<string, int> propertyToId;
        readonly Func<int, float> getGlobalFloat;
        readonly Action<int, float> setGlobalFloat;
        readonly Func<int, int> getGlobalInt;
        readonly Action<int, int> setGlobalInt;
        readonly Func<string, bool> isKeywordEnabled;
        readonly Action<string> enableKeyword;
        readonly Action<string> disableKeyword;

        public bool IsValid =>
            propertyToId != null &&
            getGlobalFloat != null &&
            setGlobalFloat != null &&
            getGlobalInt != null &&
            setGlobalInt != null &&
            isKeywordEnabled != null &&
            enableKeyword != null &&
            disableKeyword != null;

        public UnityShaderGlobalStateBridge(
            Func<string, int> propertyToId,
            Func<int, float> getGlobalFloat,
            Action<int, float> setGlobalFloat,
            Func<int, int> getGlobalInt,
            Action<int, int> setGlobalInt,
            Func<string, bool> isKeywordEnabled,
            Action<string> enableKeyword,
            Action<string> disableKeyword)
        {
            this.propertyToId = propertyToId;
            this.getGlobalFloat = getGlobalFloat;
            this.setGlobalFloat = setGlobalFloat;
            this.getGlobalInt = getGlobalInt;
            this.setGlobalInt = setGlobalInt;
            this.isKeywordEnabled = isKeywordEnabled;
            this.enableKeyword = enableKeyword;
            this.disableKeyword = disableKeyword;
        }

        public static UnityShaderGlobalStateBridge CreateForUnity()
        {
            Type shaderType = typeof(Shader);
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
            try
            {
                var propToId = BindStatic<Func<string, int>>(shaderType, "PropertyToID", new[] { typeof(string) }, flags);
                var getF = BindStatic<Func<int, float>>(shaderType, "GetGlobalFloat", new[] { typeof(int) }, flags);
                var setF = BindStatic<Action<int, float>>(shaderType, "SetGlobalFloat", new[] { typeof(int), typeof(float) }, flags);
                var getI = BindStatic<Func<int, int>>(shaderType, "GetGlobalInt", new[] { typeof(int) }, flags);
                var setI = BindStatic<Action<int, int>>(shaderType, "SetGlobalInt", new[] { typeof(int), typeof(int) }, flags);
                var isKw = BindStatic<Func<string, bool>>(shaderType, "IsKeywordEnabled", new[] { typeof(string) }, flags);
                var enKw = BindStatic<Action<string>>(shaderType, "EnableKeyword", new[] { typeof(string) }, flags);
                var disKw = BindStatic<Action<string>>(shaderType, "DisableKeyword", new[] { typeof(string) }, flags);

                if (propToId == null || getF == null || setF == null ||
                    getI == null || setI == null ||
                    isKw == null || enKw == null || disKw == null)
                    return null;

                return new UnityShaderGlobalStateBridge(propToId, getF, setF, getI, setI, isKw, enKw, disKw);
            }
            catch
            {
                return null;
            }
        }

        static T BindStatic<T>(Type type, string name, Type[] paramTypes, BindingFlags flags) where T : class
        {
            MethodInfo mi = type.GetMethod(name, flags, null, paramTypes, null);
            if (mi == null) return null;
            return Delegate.CreateDelegate(typeof(T), mi, false) as T;
        }

        public int PropertyToId(string propertyName) => propertyToId(propertyName);
        public float GetGlobalFloat(int propertyId) => getGlobalFloat(propertyId);
        public void SetGlobalFloat(int propertyId, float value) => setGlobalFloat(propertyId, value);
        public int GetGlobalInt(int propertyId) => getGlobalInt(propertyId);
        public void SetGlobalInt(int propertyId, int value) => setGlobalInt(propertyId, value);
        public bool IsKeywordEnabled(string keyword) => isKeywordEnabled(keyword);
        public void EnableKeyword(string keyword) => enableKeyword(keyword);
        public void DisableKeyword(string keyword) => disableKeyword(keyword);
    }

    // Opt-in, zero-alloc-steady-state transactional guard for per-eye Unity shader global state
    // (unity_StereoEyeIndex, stereo/VR keywords, and bounded caller-registered global float/int IDs).
    // Uses record-before-mutate staging, reverse-order restore, stale-copy generation guard, and
    // SrpShaderStateRollbackException preservation on double-throw.
    public sealed class SrpShaderKeywordAndGlobalStateGuard
    {
        public const string StereoEyeIndexPropertyName = "unity_StereoEyeIndex";

        enum EntryKind
        {
            None = 0,
            GlobalFloat = 1,
            GlobalInt = 2,
            Keyword = 3
        }

        struct RegisteredEntry
        {
            public EntryKind Kind;
            public int PropertyId;
            public string Keyword;
            public float LeftFloat;
            public float RightFloat;
            public int LeftInt;
            public int RightInt;
            public bool LeftBool;
            public bool RightBool;
        }

        struct SavedEntry
        {
            public EntryKind Kind;
            public int PropertyId;
            public string Keyword;
            public float OriginalFloat;
            public int OriginalInt;
            public bool OriginalBool;
        }

        public struct StereoShaderStateScope : IDisposable
        {
            readonly SrpShaderKeywordAndGlobalStateGuard owner;
            readonly long generation;
            public readonly int MutatedCount;
            public readonly bool Overflowed;
            bool disposed;

            public bool Active => !disposed && owner != null && owner.IsActiveScope(generation);

            internal StereoShaderStateScope(
                SrpShaderKeywordAndGlobalStateGuard owner,
                long generation,
                int mutatedCount,
                bool overflowed)
            {
                this.owner = owner;
                this.generation = generation;
                MutatedCount = mutatedCount;
                Overflowed = overflowed;
                disposed = false;
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                if (owner != null)
                    owner.EndScope(generation);
            }
        }

        readonly SrpShaderStateGuardConfig config;
        readonly ISrpShaderGlobalStateBridge bridge;
        readonly int stereoEyeIndexPropId;
        readonly RegisteredEntry[] registered;
        readonly SavedEntry[] saved;
        int registeredCount;
        int savedCount;

        bool inScope;
        bool beginning;
        bool restoring;
        long scopeGeneration;
        long scopesApplied;
        long entriesMutatedTotal;
        long overflows;
        long rollbacks;
        long rollbackFailures;

        public SrpShaderStateGuardConfig Config => config;
        public bool Enabled => config.Enabled;
        public bool IsReady => config.Enabled && bridge != null && bridge.IsValid;
        public bool IsInScope => inScope;
        public int RegisteredCount => registeredCount;
        public int StereoEyeIndexPropertyId => stereoEyeIndexPropId;

        public static SrpShaderKeywordAndGlobalStateGuard CreateForUnity(
            SrpShaderStateGuardConfig config,
            ISrpShaderGlobalStateBridge bridge = null)
        {
            if (!config.Enabled) return null;
            ISrpShaderGlobalStateBridge resolved = bridge ?? UnityShaderGlobalStateBridge.CreateForUnity();
            if (resolved == null || !resolved.IsValid) return null;
            return new SrpShaderKeywordAndGlobalStateGuard(config, resolved);
        }

        public SrpShaderKeywordAndGlobalStateGuard(
            SrpShaderStateGuardConfig config,
            ISrpShaderGlobalStateBridge bridge)
        {
            this.config = config;
            this.bridge = bridge;
            registered = new RegisteredEntry[config.MaxEntries];
            saved = new SavedEntry[config.MaxEntries];
            stereoEyeIndexPropId = (bridge != null && bridge.IsValid)
                ? bridge.PropertyToId(StereoEyeIndexPropertyName)
                : -1;
        }

        public bool TryRegisterGlobalFloat(string propertyName, float leftValue, float rightValue)
        {
            if (!IsReady || inScope || beginning || restoring || string.IsNullOrEmpty(propertyName))
                return false;
            int id = bridge.PropertyToId(propertyName);
            return TryRegisterGlobalFloatId(id, leftValue, rightValue);
        }

        public bool TryRegisterGlobalFloatId(int propertyId, float leftValue, float rightValue)
        {
            if (!IsReady || inScope || beginning || restoring)
                return false;
            if (registeredCount >= config.MaxEntries)
            {
                ++overflows;
                return false;
            }
            registered[registeredCount++] = new RegisteredEntry
            {
                Kind = EntryKind.GlobalFloat,
                PropertyId = propertyId,
                LeftFloat = leftValue,
                RightFloat = rightValue
            };
            return true;
        }

        public bool TryRegisterGlobalInt(string propertyName, int leftValue, int rightValue)
        {
            if (!IsReady || inScope || beginning || restoring || string.IsNullOrEmpty(propertyName))
                return false;
            int id = bridge.PropertyToId(propertyName);
            return TryRegisterGlobalIntId(id, leftValue, rightValue);
        }

        public bool TryRegisterGlobalIntId(int propertyId, int leftValue, int rightValue)
        {
            if (!IsReady || inScope || beginning || restoring)
                return false;
            if (registeredCount >= config.MaxEntries)
            {
                ++overflows;
                return false;
            }
            registered[registeredCount++] = new RegisteredEntry
            {
                Kind = EntryKind.GlobalInt,
                PropertyId = propertyId,
                LeftInt = leftValue,
                RightInt = rightValue
            };
            return true;
        }

        public bool TryRegisterKeyword(string keyword, bool leftEnabled, bool rightEnabled)
        {
            if (!IsReady || inScope || beginning || restoring || string.IsNullOrEmpty(keyword))
                return false;
            if (registeredCount >= config.MaxEntries)
            {
                ++overflows;
                return false;
            }
            registered[registeredCount++] = new RegisteredEntry
            {
                Kind = EntryKind.Keyword,
                Keyword = keyword,
                LeftBool = leftEnabled,
                RightBool = rightEnabled
            };
            return true;
        }

        public bool ClearRegisteredEntries()
        {
            if (inScope || beginning || restoring)
                return false;
            if (registeredCount > 0)
            {
                Array.Clear(registered, 0, registeredCount);
                registeredCount = 0;
            }
            return true;
        }

        public void ResetStats()
        {
            scopesApplied = 0;
            entriesMutatedTotal = 0;
            overflows = 0;
            rollbacks = 0;
            rollbackFailures = 0;
        }

        public SrpShaderStateGuardDiagnostics ReadDiagnostics()
        {
            return new SrpShaderStateGuardDiagnostics(
                config.Enabled,
                inScope,
                registeredCount,
                config.MaxEntries,
                scopesApplied,
                entriesMutatedTotal,
                overflows,
                rollbacks,
                rollbackFailures);
        }

        // Begins a record-before-mutate transactional per-eye shader global state scope.
        // Fails closed with Overflowed=true (zero mutations) if total required entries exceed MaxEntries.
        public StereoShaderStateScope BeginEye(int eyeIndex, bool setStereoEyeIndex = true)
        {
            if (!IsReady || inScope || beginning || restoring || (eyeIndex != 0 && eyeIndex != 1))
                return default(StereoShaderStateScope);

            int required = (setStereoEyeIndex ? 1 : 0) + registeredCount;
            if (required == 0)
                return default(StereoShaderStateScope);

            if (required > config.MaxEntries)
            {
                ++overflows;
                return new StereoShaderStateScope(null, 0L, 0, true);
            }

            beginning = true;
            savedCount = 0;
            try
            {
                if (setStereoEyeIndex)
                {
                    float origEye = bridge.GetGlobalFloat(stereoEyeIndexPropId);
                    ref SavedEntry slot = ref saved[savedCount++];
                    slot.Kind = EntryKind.GlobalFloat;
                    slot.PropertyId = stereoEyeIndexPropId;
                    slot.Keyword = null;
                    slot.OriginalFloat = origEye;
                    bridge.SetGlobalFloat(stereoEyeIndexPropId, (float)eyeIndex);
                }

                for (int i = 0; i < registeredCount; ++i)
                {
                    ref RegisteredEntry entry = ref registered[i];
                    if (entry.Kind == EntryKind.GlobalFloat)
                    {
                        float orig = bridge.GetGlobalFloat(entry.PropertyId);
                        ref SavedEntry slot = ref saved[savedCount++];
                        slot.Kind = EntryKind.GlobalFloat;
                        slot.PropertyId = entry.PropertyId;
                        slot.Keyword = null;
                        slot.OriginalFloat = orig;
                        bridge.SetGlobalFloat(entry.PropertyId, eyeIndex == 0 ? entry.LeftFloat : entry.RightFloat);
                    }
                    else if (entry.Kind == EntryKind.GlobalInt)
                    {
                        int orig = bridge.GetGlobalInt(entry.PropertyId);
                        ref SavedEntry slot = ref saved[savedCount++];
                        slot.Kind = EntryKind.GlobalInt;
                        slot.PropertyId = entry.PropertyId;
                        slot.Keyword = null;
                        slot.OriginalInt = orig;
                        bridge.SetGlobalInt(entry.PropertyId, eyeIndex == 0 ? entry.LeftInt : entry.RightInt);
                    }
                    else if (entry.Kind == EntryKind.Keyword)
                    {
                        bool orig = bridge.IsKeywordEnabled(entry.Keyword);
                        ref SavedEntry slot = ref saved[savedCount++];
                        slot.Kind = EntryKind.Keyword;
                        slot.Keyword = entry.Keyword;
                        slot.OriginalBool = orig;
                        bool target = eyeIndex == 0 ? entry.LeftBool : entry.RightBool;
                        if (target)
                            bridge.EnableKeyword(entry.Keyword);
                        else
                            bridge.DisableKeyword(entry.Keyword);
                    }
                }

                ++scopeGeneration;
                inScope = true;
                ++scopesApplied;
                entriesMutatedTotal += savedCount;
                return new StereoShaderStateScope(this, scopeGeneration, savedCount, false);
            }
            catch (Exception primaryEx)
            {
                ++rollbacks;
                Exception firstRollbackEx = RestoreSavedReverseAndClear();
                if (firstRollbackEx != null)
                {
                    ++rollbackFailures;
                    throw new SrpShaderStateRollbackException(primaryEx, firstRollbackEx);
                }
                throw;
            }
            finally
            {
                beginning = false;
            }
        }

        bool IsActiveScope(long generation)
        {
            return inScope && generation == scopeGeneration;
        }

        void EndScope(long generation)
        {
            if (!inScope || restoring || generation != scopeGeneration)
                return;

            restoring = true;
            inScope = false;
            Exception firstRollbackEx;
            try
            {
                firstRollbackEx = RestoreSavedReverseAndClear();
            }
            finally
            {
                restoring = false;
            }
            if (firstRollbackEx != null)
            {
                ++rollbackFailures;
                throw firstRollbackEx;
            }
        }

        Exception RestoreSavedReverseAndClear()
        {
            Exception firstEx = null;
            int count = savedCount;
            savedCount = 0;
            for (int i = count - 1; i >= 0; --i)
            {
                ref SavedEntry slot = ref saved[i];
                EntryKind kind = slot.Kind;
                slot.Kind = EntryKind.None;
                try
                {
                    if (kind == EntryKind.GlobalFloat)
                    {
                        bridge.SetGlobalFloat(slot.PropertyId, slot.OriginalFloat);
                    }
                    else if (kind == EntryKind.GlobalInt)
                    {
                        bridge.SetGlobalInt(slot.PropertyId, slot.OriginalInt);
                    }
                    else if (kind == EntryKind.Keyword)
                    {
                        string kw = slot.Keyword;
                        slot.Keyword = null;
                        if (slot.OriginalBool)
                            bridge.EnableKeyword(kw);
                        else
                            bridge.DisableKeyword(kw);
                    }
                }
                catch (Exception ex)
                {
                    if (firstEx == null)
                        firstEx = ex;
                }
            }
            return firstEx;
        }
    }
}
