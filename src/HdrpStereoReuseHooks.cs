using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using UnityEngine;

namespace Ugevr
{
    // Pure IL walker for locating MethodInfo references on Call / Callvirt / Ldftn instructions
    // using only standard System.Reflection.Emit metadata (works on Mono net35 and CoreCLR .NET 10).
    internal static class HdrpMethodBodyScanner
    {
        static readonly OpCode[] SingleByteOpCodes = new OpCode[256];
        static readonly OpCode[] MultiByteOpCodes = new OpCode[256];
        static readonly bool[] SingleByteValid = new bool[256];
        static readonly bool[] MultiByteValid = new bool[256];

        static HdrpMethodBodyScanner()
        {
            var fields = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static);
            for (int i = 0; i < fields.Length; ++i)
            {
                if (fields[i].FieldType != typeof(OpCode)) continue;
                var op = (OpCode)fields[i].GetValue(null);
                ushort v = (ushort)op.Value;
                if (v < 0x100)
                {
                    SingleByteOpCodes[v] = op;
                    SingleByteValid[v] = true;
                }
                else if ((v & 0xFF00) == 0xFE00)
                {
                    byte lo = (byte)(v & 0xFF);
                    MultiByteOpCodes[lo] = op;
                    MultiByteValid[lo] = true;
                }
            }
        }

        public static bool ContainsCallTo(MethodInfo caller, MethodInfo target)
        {
            if (caller == null || target == null) return false;
            var body = caller.GetMethodBody();
            if (body == null) return false;
            var il = body.GetILAsByteArray();
            if (il == null || il.Length == 0) return false;

            var module = caller.Module;
            var typeArgs = caller.DeclaringType != null && caller.DeclaringType.IsGenericType
                ? caller.DeclaringType.GetGenericArguments()
                : Type.EmptyTypes;
            var methodArgs = caller.IsGenericMethod ? caller.GetGenericArguments() : Type.EmptyTypes;

            int i = 0;
            while (i < il.Length)
            {
                if (!TryReadOpCode(il, ref i, out OpCode op))
                    return false;

                if (op == OpCodes.Call || op == OpCodes.Callvirt)
                {
                    if (i + 4 > il.Length) return false;
                    int token = BitConverter.ToInt32(il, i);
                    i += 4;
                    try
                    {
                        var resolved = module.ResolveMethod(token, typeArgs, methodArgs) as MethodInfo;
                        if (resolved != null && IsSameMethod(resolved, target))
                            return true;
                    }
                    catch { }
                    continue;
                }

                if (!TrySkipOperand(il, ref i, op.OperandType))
                    return false;
            }
            return false;
        }

        public static MethodInfo FindUniqueLdftnTarget(MethodInfo container, Func<MethodInfo, bool> predicate)
        {
            if (container == null || predicate == null) return null;
            var body = container.GetMethodBody();
            if (body == null) return null;
            var il = body.GetILAsByteArray();
            if (il == null || il.Length == 0) return null;

            var module = container.Module;
            var typeArgs = container.DeclaringType != null && container.DeclaringType.IsGenericType
                ? container.DeclaringType.GetGenericArguments()
                : Type.EmptyTypes;
            var methodArgs = container.IsGenericMethod ? container.GetGenericArguments() : Type.EmptyTypes;

            MethodInfo found = null;
            int i = 0;
            while (i < il.Length)
            {
                if (!TryReadOpCode(il, ref i, out OpCode op))
                    return null;

                if (op == OpCodes.Ldftn)
                {
                    if (i + 4 > il.Length) return null;
                    int token = BitConverter.ToInt32(il, i);
                    i += 4;
                    try
                    {
                        var resolved = module.ResolveMethod(token, typeArgs, methodArgs) as MethodInfo;
                        if (resolved != null && predicate(resolved))
                        {
                            if (found != null && !IsSameMethod(found, resolved))
                                return null;
                            found = resolved;
                        }
                    }
                    catch { }
                    continue;
                }

                if (!TrySkipOperand(il, ref i, op.OperandType))
                    return null;
            }
            return found;
        }

        static bool IsSameMethod(MethodInfo a, MethodInfo b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.MetadataToken == b.MetadataToken && ReferenceEquals(a.Module, b.Module);
        }

        static bool TryReadOpCode(byte[] il, ref int i, out OpCode op)
        {
            byte b = il[i++];
            if (b == 0xFE)
            {
                if (i >= il.Length)
                {
                    op = default(OpCode);
                    return false;
                }
                byte b2 = il[i++];
                if (!MultiByteValid[b2])
                {
                    op = default(OpCode);
                    return false;
                }
                op = MultiByteOpCodes[b2];
                return true;
            }
            if (!SingleByteValid[b])
            {
                op = default(OpCode);
                return false;
            }
            op = SingleByteOpCodes[b];
            return true;
        }

        static bool TrySkipOperand(byte[] il, ref int i, OperandType operandType)
        {
            switch (operandType)
            {
                case OperandType.InlineNone:
                    return true;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    i += 1;
                    return i <= il.Length;
                case OperandType.InlineVar:
                    i += 2;
                    return i <= il.Length;
                case OperandType.InlineBrTarget:
                case OperandType.InlineField:
                case OperandType.InlineI:
                case OperandType.InlineMethod:
                case OperandType.InlineSig:
                case OperandType.InlineString:
                case OperandType.InlineTok:
                case OperandType.InlineType:
                case OperandType.ShortInlineR:
                    i += 4;
                    return i <= il.Length;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    i += 8;
                    return i <= il.Length;
                case OperandType.InlineSwitch:
                    if (i + 4 > il.Length) return false;
                    int count = BitConverter.ToInt32(il, i);
                    i += 4;
                    if (count < 0) return false;
                    long bytes = (long)count * 4L;
                    if (bytes > il.Length - i) return false;
                    i += (int)bytes;
                    return true;
                default:
                    return false;
            }
        }
    }

    // Zero-allocation generic adapter for HDRP's private struct buffers:
    //   - List<HDShadowData> m_ShadowDatas
    //   - HDDirectionalShadowData m_DirectionalShadowData
    //   - ComputeBuffer m_ShadowDataBuffer / m_DirectionalShadowDataBuffer
    // Instantiated once per pipeline at install time via MakeGenericType(hdShadowDataType, hdDirShadowDataType).
    internal abstract class HdrpShadowBufferAdapter
    {
        public abstract bool HasEye0Snapshot { get; }
        public abstract bool HasPendingCpuRestore { get; }
        public abstract bool HasDirectGpuUpload { get; }

        public abstract bool CanAccessShadowDatas(object mgr, int requiredCount);
        public abstract bool SnapshotEye0(object mgr, int requestCount);
        public abstract bool SwapEye0IntoManagerForSyncData(object mgr, bool applyCameraRelativeShift, Vector3 delta);
        public abstract void RestoreManagerAfterSyncData(object mgr);
        public abstract bool UploadEye0ToGpuBuffers(object mgr, bool applyCameraRelativeShift, Vector3 delta);
        public abstract void ClearSnapshot();

        public static HdrpShadowBufferAdapter TryCreate(Type mgrType, bool requireDirectGpuUpload)
        {
            if (mgrType == null) return null;
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            var shadowDatasField = mgrType.GetField("m_ShadowDatas", instAny);
            var dirDataField = mgrType.GetField("m_DirectionalShadowData", instAny);
            var shadowBufField = mgrType.GetField("m_ShadowDataBuffer", instAny);
            var dirBufField = mgrType.GetField("m_DirectionalShadowDataBuffer", instAny);
            if (shadowDatasField == null || dirDataField == null || shadowBufField == null || dirBufField == null)
                return null;

            Type listType = shadowDatasField.FieldType;
            if (!listType.IsGenericType || listType.GetGenericTypeDefinition() != typeof(List<>))
                return null;
            Type shadowDataType = listType.GetGenericArguments()[0];
            Type dirDataType = dirDataField.FieldType;
            if (!shadowDataType.IsValueType || !dirDataType.IsValueType)
                return null;

            try
            {
                var concrete = typeof(HdrpShadowBufferAdapter<,>).MakeGenericType(shadowDataType, dirDataType);
                var create = concrete.GetMethod("TryCreateTyped", BindingFlags.Static | BindingFlags.Public);
                return create != null
                    ? (HdrpShadowBufferAdapter)create.Invoke(null, new object[]
                    {
                        mgrType, shadowDatasField, dirDataField, shadowBufField, dirBufField, requireDirectGpuUpload
                    })
                    : null;
            }
            catch
            {
                return null;
            }
        }
    }

    internal sealed class HdrpShadowBufferAdapter<TShadowData, TDirectionalData> : HdrpShadowBufferAdapter
        where TShadowData : struct
        where TDirectionalData : struct
    {
        public delegate void DirDataReader(object mgr, out TDirectionalData data);
        public delegate void DirDataWriter(object mgr, ref TDirectionalData data);
        public delegate void ShadowDataShifter(ref TShadowData data, Vector3 delta);
        public delegate void DirectionalDataShifter(ref TDirectionalData data, Vector3 delta);
        public delegate void ShadowBufferUploader(object mgr, List<TShadowData> shadowDatas);
        public delegate void DirBufferUploader(object mgr, TDirectionalData[] dirData);

        readonly Func<object, List<TShadowData>> getShadowDatas;
        readonly DirDataReader readDirData;
        readonly DirDataWriter writeDirData;
        readonly ShadowDataShifter shiftShadowData;
        readonly DirectionalDataShifter shiftDirectionalData;
        readonly ShadowBufferUploader uploadShadowBuffer;
        readonly DirBufferUploader uploadDirBuffer;

        readonly TShadowData[] eye0ShadowDatas = new TShadowData[StereoShadowCascadePlanner.MaxCascades];
        readonly TShadowData[] backupEye1ShadowDatas = new TShadowData[StereoShadowCascadePlanner.MaxCascades];
        readonly List<TShadowData> uploadShadowDataList = new List<TShadowData>(StereoShadowCascadePlanner.MaxCascades);
        readonly TDirectionalData[] uploadDirDataArray = new TDirectionalData[1];

        int eye0Count;
        TDirectionalData eye0DirectionalData;
        bool hasEye0Snapshot;

        object backupManager;
        int backupCount;
        TDirectionalData backupEye1DirectionalData;
        bool backupActive;

        public override bool HasEye0Snapshot => hasEye0Snapshot;
        public override bool HasPendingCpuRestore => backupActive;
        public override bool HasDirectGpuUpload => uploadShadowBuffer != null && uploadDirBuffer != null;

        HdrpShadowBufferAdapter(
            Func<object, List<TShadowData>> getShadowDatas,
            DirDataReader readDirData,
            DirDataWriter writeDirData,
            ShadowDataShifter shiftShadowData,
            DirectionalDataShifter shiftDirectionalData,
            ShadowBufferUploader uploadShadowBuffer,
            DirBufferUploader uploadDirBuffer)
        {
            this.getShadowDatas = getShadowDatas;
            this.readDirData = readDirData;
            this.writeDirData = writeDirData;
            this.shiftShadowData = shiftShadowData;
            this.shiftDirectionalData = shiftDirectionalData;
            this.uploadShadowBuffer = uploadShadowBuffer;
            this.uploadDirBuffer = uploadDirBuffer;
        }

        public static HdrpShadowBufferAdapter TryCreateTyped(
            Type mgrType,
            FieldInfo shadowDatasField,
            FieldInfo dirDataField,
            FieldInfo shadowBufField,
            FieldInfo dirBufField,
            bool requireDirectGpuUpload)
        {
            var getList = HdrpShadowPassSuppressor.CompileFieldGetter<List<TShadowData>>(mgrType, shadowDatasField);
            var readDir = CompileDirDataReader(mgrType, dirDataField);
            var writeDir = CompileDirDataWriter(mgrType, dirDataField);
            var shiftShadow = CompileShadowDataShifter();
            var shiftDir = CompileDirectionalDataShifter();
            var shadowUploader = CompileShadowBufferUploader(mgrType, shadowBufField);
            var dirUploader = CompileDirBufferUploader(mgrType, dirBufField);

            if (getList == null || readDir == null || writeDir == null ||
                shiftShadow == null || shiftDir == null)
                return null;
            if (requireDirectGpuUpload && (shadowUploader == null || dirUploader == null))
                return null;

            return new HdrpShadowBufferAdapter<TShadowData, TDirectionalData>(
                getList, readDir, writeDir, shiftShadow, shiftDir, shadowUploader, dirUploader);
        }

        public override bool CanAccessShadowDatas(object mgr, int requiredCount)
        {
            if (mgr == null || requiredCount <= 0 || requiredCount > StereoShadowCascadePlanner.MaxCascades)
                return false;
            var list = getShadowDatas(mgr);
            return list != null && list.Count >= requiredCount;
        }

        public override bool SnapshotEye0(object mgr, int requestCount)
        {
            hasEye0Snapshot = false;
            eye0Count = 0;
            if (mgr == null || requestCount <= 0 || requestCount > StereoShadowCascadePlanner.MaxCascades)
                return false;
            var list = getShadowDatas(mgr);
            if (list == null || list.Count < requestCount)
                return false;

            for (int i = 0; i < requestCount; ++i)
                eye0ShadowDatas[i] = list[i];
            readDirData(mgr, out eye0DirectionalData);
            eye0Count = requestCount;
            hasEye0Snapshot = true;
            return true;
        }

        public override bool SwapEye0IntoManagerForSyncData(object mgr, bool applyCameraRelativeShift, Vector3 delta)
        {
            if (!hasEye0Snapshot || mgr == null || eye0Count <= 0)
                return false;
            var list = getShadowDatas(mgr);
            if (list == null || list.Count < eye0Count)
                return false;

            // Back up Eye 1's CPU buffers into preallocated scratch (0 B).
            int count = list.Count < backupEye1ShadowDatas.Length ? list.Count : backupEye1ShadowDatas.Length;
            if (count < eye0Count) return false;
            for (int i = 0; i < count; ++i)
                backupEye1ShadowDatas[i] = list[i];
            readDirData(mgr, out backupEye1DirectionalData);
            backupCount = count;
            backupManager = mgr;
            backupActive = true;

            for (int i = 0; i < eye0Count; ++i)
            {
                TShadowData item = eye0ShadowDatas[i];
                if (applyCameraRelativeShift)
                    shiftShadowData(ref item, delta);
                list[i] = item;
            }

            TDirectionalData dir = eye0DirectionalData;
            if (applyCameraRelativeShift)
                shiftDirectionalData(ref dir, delta);
            writeDirData(mgr, ref dir);
            return true;
        }

        public override void RestoreManagerAfterSyncData(object mgr)
        {
            if (!backupActive) return;
            object target = mgr ?? backupManager;
            try
            {
                if (target != null && ReferenceEquals(target, backupManager))
                {
                    var list = getShadowDatas(target);
                    if (list != null)
                    {
                        int restoreCount = backupCount < list.Count ? backupCount : list.Count;
                        for (int i = 0; i < restoreCount; ++i)
                            list[i] = backupEye1ShadowDatas[i];
                    }
                    writeDirData(target, ref backupEye1DirectionalData);
                }
            }
            catch { }
            finally
            {
                backupActive = false;
                backupManager = null;
                backupCount = 0;
            }
        }

        public override bool UploadEye0ToGpuBuffers(object mgr, bool applyCameraRelativeShift, Vector3 delta)
        {
            if (!hasEye0Snapshot || uploadShadowBuffer == null || uploadDirBuffer == null || mgr == null || eye0Count <= 0)
                return false;

            var nativeShadowDatas = getShadowDatas(mgr);
            if (nativeShadowDatas == null)
                return false;

            uploadShadowDataList.Clear();
            for (int i = 0; i < eye0Count; ++i)
            {
                TShadowData item = eye0ShadowDatas[i];
                if (applyCameraRelativeShift)
                    shiftShadowData(ref item, delta);
                uploadShadowDataList.Add(item);
            }

            TDirectionalData dir = eye0DirectionalData;
            if (applyCameraRelativeShift)
                shiftDirectionalData(ref dir, delta);
            uploadDirDataArray[0] = dir;

            try
            {
                uploadShadowBuffer(mgr, uploadShadowDataList);
            }
            catch
            {
                return false;
            }

            try
            {
                uploadDirBuffer(mgr, uploadDirDataArray);
                return true;
            }
            catch
            {
                // Roll back m_ShadowDataBuffer to Eye 1's untouched CPU m_ShadowDatas before
                // allowing native Eye 1 shadow rendering to proceed on fallback.
                try { uploadShadowBuffer(mgr, nativeShadowDatas); }
                catch { }
                return false;
            }
        }

        public override void ClearSnapshot()
        {
            hasEye0Snapshot = false;
            eye0Count = 0;
            uploadShadowDataList.Clear();
        }

        static DirDataReader CompileDirDataReader(Type mgrType, FieldInfo dirDataField)
        {
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_ReadHdrpDirData",
                    typeof(void),
                    new[] { typeof(object), typeof(TDirectionalData).MakeByRefType() },
                    typeof(HdrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, mgrType);
                il.Emit(OpCodes.Ldfld, dirDataField);
                il.Emit(OpCodes.Stobj, typeof(TDirectionalData));
                il.Emit(OpCodes.Ret);
                return (DirDataReader)dm.CreateDelegate(typeof(DirDataReader));
            }
            catch
            {
                return null;
            }
        }

        static DirDataWriter CompileDirDataWriter(Type mgrType, FieldInfo dirDataField)
        {
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_WriteHdrpDirData",
                    typeof(void),
                    new[] { typeof(object), typeof(TDirectionalData).MakeByRefType() },
                    typeof(HdrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, mgrType);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldobj, typeof(TDirectionalData));
                il.Emit(OpCodes.Stfld, dirDataField);
                il.Emit(OpCodes.Ret);
                return (DirDataWriter)dm.CreateDelegate(typeof(DirDataWriter));
            }
            catch
            {
                return null;
            }
        }

        static ShadowDataShifter CompileShadowDataShifter()
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type t = typeof(TShadowData);
            var rot0 = t.GetField("rot0", instAny);
            var rot1 = t.GetField("rot1", instAny);
            var rot2 = t.GetField("rot2", instAny);
            var pos = t.GetField("pos", instAny);
            var shadowToWorld = t.GetField("shadowToWorld", instAny);
            if (rot0 == null || rot0.FieldType != typeof(Vector3) ||
                rot1 == null || rot1.FieldType != typeof(Vector3) ||
                rot2 == null || rot2.FieldType != typeof(Vector3) ||
                pos == null || pos.FieldType != typeof(Vector3) ||
                shadowToWorld == null || shadowToWorld.FieldType != typeof(Matrix4x4))
                return null;

            var helper = typeof(HdrpShadowPassSuppressor).GetMethod(
                "ShiftShadowDataCore", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (helper == null) return null;

            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_ShiftHdrpShadowData",
                    typeof(void),
                    new[] { typeof(TShadowData).MakeByRefType(), typeof(Vector3) },
                    typeof(HdrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, rot0);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, rot1);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, rot2);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldflda, pos);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldflda, shadowToWorld);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, helper);
                il.Emit(OpCodes.Ret);
                return (ShadowDataShifter)dm.CreateDelegate(typeof(ShadowDataShifter));
            }
            catch
            {
                return null;
            }
        }

        static DirectionalDataShifter CompileDirectionalDataShifter()
        {
            FieldInfo fixedElemField;
            var spheresField = HdrpShadowPassSuppressor.ValidateFixedFloatBuffer(
                typeof(TDirectionalData),
                "sphereCascades",
                StereoShadowCascadePlanner.MaxCascades * 4,
                out fixedElemField);
            if (spheresField == null || fixedElemField == null)
                return null;

            var helper = typeof(HdrpShadowPassSuppressor).GetMethod(
                "ShiftFixedSphereCascadesCore", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (helper == null) return null;

            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_ShiftHdrpDirSpheres",
                    typeof(void),
                    new[] { typeof(TDirectionalData).MakeByRefType(), typeof(Vector3) },
                    typeof(HdrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                var pinnedFloat = il.DeclareLocal(typeof(float).MakeByRefType(), true);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldflda, spheresField);
                il.Emit(OpCodes.Ldflda, fixedElemField);
                il.Emit(OpCodes.Stloc, pinnedFloat);

                il.Emit(OpCodes.Ldloc, pinnedFloat);
                il.Emit(OpCodes.Conv_I);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, helper);

                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Conv_U);
                il.Emit(OpCodes.Stloc, pinnedFloat);
                il.Emit(OpCodes.Ret);
                return (DirectionalDataShifter)dm.CreateDelegate(typeof(DirectionalDataShifter));
            }
            catch
            {
                return null;
            }
        }

        static ShadowBufferUploader CompileShadowBufferUploader(Type mgrType, FieldInfo shadowBufField)
        {
            MethodInfo setDataListMethod = FindGenericSetDataListMethod(shadowBufField.FieldType, typeof(TShadowData));
            if (setDataListMethod == null)
                return null;

            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_UploadHdrpShadowDataBuffer",
                    typeof(void),
                    new[] { typeof(object), typeof(List<TShadowData>) },
                    typeof(HdrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, mgrType);
                il.Emit(OpCodes.Ldfld, shadowBufField);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Callvirt, setDataListMethod);
                il.Emit(OpCodes.Ret);
                return (ShadowBufferUploader)dm.CreateDelegate(typeof(ShadowBufferUploader));
            }
            catch
            {
                return null;
            }
        }

        static DirBufferUploader CompileDirBufferUploader(Type mgrType, FieldInfo dirBufField)
        {
            MethodInfo setDataArrayMethod = dirBufField.FieldType.GetMethod(
                "SetData",
                BindingFlags.Instance | BindingFlags.Public,
                null,
                new[] { typeof(Array) },
                null);
            if (setDataArrayMethod == null)
                return null;

            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_UploadHdrpDirDataBuffer",
                    typeof(void),
                    new[] { typeof(object), typeof(TDirectionalData[]) },
                    typeof(HdrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, mgrType);
                il.Emit(OpCodes.Ldfld, dirBufField);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Callvirt, setDataArrayMethod);
                il.Emit(OpCodes.Ret);
                return (DirBufferUploader)dm.CreateDelegate(typeof(DirBufferUploader));
            }
            catch
            {
                return null;
            }
        }

        static MethodInfo FindGenericSetDataListMethod(Type bufferType, Type elemType)
        {
            var methods = bufferType.GetMethods(BindingFlags.Instance | BindingFlags.Public);
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "SetData" || !m.IsGenericMethodDefinition || m.GetGenericArguments().Length != 1)
                    continue;
                var ps = m.GetParameters();
                if (ps.Length != 1) continue;
                var pt = ps[0].ParameterType;
                if (pt.IsGenericType && pt.GetGenericTypeDefinition() == typeof(List<>))
                {
                    try { return m.MakeGenericMethod(elemType); }
                    catch { return null; }
                }
            }
            return null;
        }
    }

    // REA-verified HDRP generation-only shadow pass suppressor implementing ISrpShadowPassSuppressor.
    // Verified against:
    //   1) Unity.RenderPipelines.HighDefinition.Runtime.dll (HDRP 7, Unity 2019.4, non-RenderGraph):
    //      HDRenderPipeline.RenderShadowMaps -> HDShadowManager.RenderShadows -> PushShadowGlobalParams -> SyncData + BindResources.
    //   2) Unity.RenderPipelines.HighDefinition.Runtime.dll (HDRP 14.0.12, Unity 2022.3.62f2 / Lethal Company, RenderGraph):
    //      HDShadowManager.PrepareGPUShadowDatas(CullingResults, HDCamera) uploads m_ShadowDataBuffer / m_DirectionalShadowDataBuffer,
    //      HDRenderPipeline.ExecuteWithRenderGraph -> HDShadowManager.RenderShadows(RenderGraph, in ShaderVariablesGlobal, HDCamera, CullingResults, ref ShadowResult)
    //      -> m_CascadeAtlas (m_UseSharedTexture == true, m_BlurAlgorithm == None) -> HDShadowAtlas.RenderShadowMaps -> RenderFunc callback.
    //
    // Supports BOTH world-space (ShaderConfig.s_CameraRelativeRendering == 0) AND camera-relative HDRP
    // (ShaderConfig.s_CameraRelativeRendering == 1):
    //   - Eye 0: adds +leftCamPos (HDCamera.mainViewConstants.worldSpaceCameraPos) to sphereCascades.xyz
    //     for world-space StereoShadowCoverageVerifier verification, and snapshots Eye 0's HDShadowData[0..N-1]
    //     and HDDirectionalShadowData.
    //   - Eye 1: shifts Eye 0's snapshot by delta = leftCamPos - rightCamPos:
    //       sphereCascades[c].xyz += delta  (for valid w > 0)
    //       HDShadowData[i].pos   -= (dot(rot0, delta), dot(rot1, delta), dot(rot2, delta))
    //       HDShadowData[i].shadowToWorld.m[j, 0..2] += delta.{x,y,z} * m[j, 3]   (j = 0..3)
    //     so Right-eye camera-relative sampling (P - rightCamPos) lands on the exact world-space texels of
    //     Eye 0's retained shadow atlas with ZERO IPD shadow shift, and restores any swapped CPU scratch cleanly.
    public sealed class HdrpShadowPassSuppressor : ISrpShadowPassSuppressor, ISrpLeftEyeShadowCaptureGate, IDisposable
    {
        static HdrpShadowPassSuppressor activeInstance;
        static object skipNextSyncDataForManager;
        static bool pendingShiftSyncData;
        static Vector3 pendingShiftDelta;

        static object rgSuppressAtlasRequestsList;
        static object rgArmedManager;
        static Camera rgArmedCamera;
        static bool rgArmedCamRel;
        static Vector3 rgArmedDelta;
        static bool rgEye1CascadePassRecorded;

        readonly ISrpHookBackend hookBackend;
        readonly object pipelineAsset;
        readonly bool isRenderGraphMode;
        readonly bool isCameraRelative;

        // HDRP 7 non-RenderGraph patched methods
        readonly MethodInfo renderShadowMapsMethod;
        readonly MethodInfo renderShadowsMethod;
        readonly MethodInfo syncDataMethod;
        readonly bool renderShadowsPatched;
        readonly bool syncDataPatched;
        readonly bool renderShadowMapsPatched;

        // HDRP 14 RenderGraph patched methods
        readonly MethodInfo rgExecuteMethod;
        readonly MethodInfo rgPrepareGpuShadowDatasMethod;
        readonly MethodInfo rgRenderShadowsMethod;
        readonly MethodInfo rgAtlasRenderShadowMapsMethod;
        readonly MethodInfo rgAtlasRenderShadowMapsFuncMethod;
        readonly bool rgExecutePatched;
        readonly bool rgPrepareGpuPatched;
        readonly bool rgRenderShadowsPatched;
        readonly bool rgAtlasRenderShadowMapsPatched;
        readonly bool rgAtlasRenderFuncPatched;

        readonly Func<object, Camera> getHdCamera;
        readonly Func<object, Vector3> getHdCameraWorldPos;
        readonly Func<object, int> getShadowRequestCount;
        readonly Func<object, int> getCascadeCount;
        readonly Func<object, object> getShadowDataBuffer;
        readonly Func<object, object> getDirectionalShadowDataBuffer;
        readonly Func<object, object> getCascadeAtlas;
        readonly Func<object, object> getPunctualAtlas;
        readonly Action<object, Vector4[]> readDirectionalSphereCascades;
        readonly Func<object, int, int[], int> readShadowRequestIdentities;
        readonly Func<int> getCameraRelativeRendering;
        readonly HdrpShadowBufferAdapter bufferAdapter;

        // HDRP 14 RenderGraph atlas/pass-data accessors
        readonly Func<object, bool> getAtlasUseSharedTexture;
        readonly Func<object, int> getAtlasBlurAlgorithm;
        readonly Func<object, int> getAtlasWidth;
        readonly Func<object, int> getAtlasHeight;
        readonly Func<object, object> getAtlasShadowRequestsList;
        readonly Func<object, object> getPassDataShadowRequestsList;

        readonly Vector4[] scratchDirectionalSpheres = new Vector4[StereoShadowCascadePlanner.MaxCascades];
        int[] capturedRequestIdentities;
        int[] scratchRequestIdentities;

        object capturedShadowManager;
        object capturedCascadeAtlas;
        int capturedAtlasWidth;
        int capturedAtlasHeight;
        int capturedCascadeCount;
        int capturedShadowRequestCount;
        int capturedDirectionalLightId;
        Vector3 capturedLeftCamPos;
        bool hasEye0ShadowCapture;

        // Pending HDRP 14 Eye 0 state between PrepareGPUShadowDatas and confirmed CascadeAtlas.RenderShadowMaps execution
        object pendingRgEye0Manager;
        object pendingRgEye0Atlas;
        object pendingRgEye0AtlasRequestsList;
        int pendingRgEye0AtlasWidth;
        int pendingRgEye0AtlasHeight;
        int pendingRgEye0Requests;
        int pendingRgEye0Cascades;
        int pendingRgEye0LightId;
        Vector3 pendingRgEye0CamPos;
        int pendingRgEye0Frame = -1;
        long pendingRgEye0PairGen;
        bool pendingRgEye0Prepared;
        bool pendingRgEye0CascadePassRecorded;
        bool pendingRgEye0AwaitingExecution;

        Camera leftEyeCaptureCamera;
        int leftEyeCaptureFrame = -1;
        long leftEyeCapturePairGen;
        int expectedLightInstanceId;
        bool leftEyeCaptureActive;
        readonly float[] expectedUnionCullingMatrix = new float[16];
        bool hasExpectedUnionCullingMatrix;
        readonly StereoShadowCascade[] expectedPlannedCascades = new StereoShadowCascade[StereoShadowCascadePlanner.MaxCascades];
        int expectedPlannedCascadeCount;
        long capturedPairGen;
        int capturedFrame = -1;

        Camera suppressedCamera;
        int suppressedFrame = -1;
        bool suppressed;
        bool ready;
        bool disposed;

        long shadowPassesSkipped;
        long syncDataPreservedCount;
        long cameraRelativeShiftsApplied;
        long fallbackCount;

        public bool IsReady => !disposed && ready && ReferenceEquals(activeInstance, this);
        public bool IsSuppressed => !disposed && suppressed && suppressedCamera != null;
        public bool IsCameraRelative => isCameraRelative;
        public bool IsRenderGraphMode => isRenderGraphMode;
        public long ShadowPassesSkipped => shadowPassesSkipped;
        public long SyncDataPreservedCount => syncDataPreservedCount;
        public long CameraRelativeShiftsApplied => cameraRelativeShiftsApplied;
        public long FallbackCount => fallbackCount;

        // Exact REA-verified HDRP camera-relative shift on a single HDShadowData entry.
        // Given delta = leftCamPos - rightCamPos:
        //   - view_1 = view_0 * Translate(-delta) => pos_1 = pos_0 - (dot(rot0, delta), dot(rot1, delta), dot(rot2, delta))
        //   - invVP_1 = Translate(+delta) * invVP_0 => shadowToWorld_1 = invVP_1^T has
        //     m[j, 0..2] += delta.{x,y,z} * m[j, 3] for j = 0..3.
        internal static void ShiftShadowDataCore(
            Vector3 rot0,
            Vector3 rot1,
            Vector3 rot2,
            ref Vector3 pos,
            ref Matrix4x4 shadowToWorld,
            Vector3 delta)
        {
            pos.x -= rot0.x * delta.x + rot0.y * delta.y + rot0.z * delta.z;
            pos.y -= rot1.x * delta.x + rot1.y * delta.y + rot1.z * delta.z;
            pos.z -= rot2.x * delta.x + rot2.y * delta.y + rot2.z * delta.z;

            for (int row = 0; row < 4; ++row)
            {
                float w = shadowToWorld[row, 3];
                shadowToWorld[row, 0] += delta.x * w;
                shadowToWorld[row, 1] += delta.y * w;
                shadowToWorld[row, 2] += delta.z * w;
            }
        }

        internal static unsafe void ShiftFixedSphereCascadesCore(IntPtr spheresPtr, Vector3 delta)
        {
            float* p = (float*)spheresPtr.ToPointer();
            if (p == null) return;
            for (int c = 0; c < StereoShadowCascadePlanner.MaxCascades; ++c)
            {
                int o = c * 4;
                if (p[o + 3] > 0f)
                {
                    p[o + 0] += delta.x;
                    p[o + 1] += delta.y;
                    p[o + 2] += delta.z;
                }
            }
        }

        public static HdrpShadowPassSuppressor TryInstall(
            object pipelineAsset,
            Action<string> logWarning = null,
            Type hdRenderPipelineTypeOverride = null,
            Type hdShadowManagerTypeOverride = null,
            Type hdCameraTypeOverride = null,
            Type hdShaderConfigTypeOverride = null)
        {
            return TryInstallInternal(
                pipelineAsset,
                logWarning,
                null,
                hdRenderPipelineTypeOverride,
                hdShadowManagerTypeOverride,
                hdCameraTypeOverride,
                hdShaderConfigTypeOverride);
        }

        internal static HdrpShadowPassSuppressor TryInstallInternal(
            object pipelineAsset,
            Action<string> logWarning = null,
            ISrpHookBackend hookBackendOverride = null,
            Type hdRenderPipelineTypeOverride = null,
            Type hdShadowManagerTypeOverride = null,
            Type hdCameraTypeOverride = null,
            Type hdShaderConfigTypeOverride = null)
        {
            if (pipelineAsset == null) return null;
            if (activeInstance != null)
            {
                if (logWarning != null)
                    logWarning("HDRP shadow suppressor already installed; refusing duplicate install.");
                return null;
            }

            try
            {
                var asm = pipelineAsset.GetType().Assembly;
                Type hdrpType = hdRenderPipelineTypeOverride ??
                                asm.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline", false);
                Type mgrType = hdShadowManagerTypeOverride ??
                               asm.GetType("UnityEngine.Rendering.HighDefinition.HDShadowManager", false);
                Type hdCamType = hdCameraTypeOverride ??
                                 asm.GetType("UnityEngine.Rendering.HighDefinition.HDCamera", false);
                Type shaderConfigType = hdShaderConfigTypeOverride ?? ResolveHdrpShaderConfigType(asm);

                if (hdrpType == null || mgrType == null || hdCamType == null || shaderConfigType == null)
                    return null;

                var suppressor = new HdrpShadowPassSuppressor(
                    pipelineAsset, hookBackendOverride, hdrpType, mgrType, hdCamType, shaderConfigType);
                if (!suppressor.IsReady)
                {
                    suppressor.Dispose();
                    return null;
                }
                return suppressor;
            }
            catch (Exception ex)
            {
                if (logWarning != null)
                    logWarning("HDRP shadow suppressor failed closed during install: " + ex.Message);
                return null;
            }
        }

        HdrpShadowPassSuppressor(
            object pipelineAsset,
            ISrpHookBackend hookBackendOverride,
            Type hdrpType,
            Type mgrType,
            Type hdCamType,
            Type shaderConfigType)
        {
            this.pipelineAsset = pipelineAsset;
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            getCameraRelativeRendering = CompileStaticIntFieldGetter(shaderConfigType, "s_CameraRelativeRendering");
            if (getCameraRelativeRendering == null)
                return;
            isCameraRelative = getCameraRelativeRendering() != 0;

            // Bind HDCamera.camera (and mainViewConstants.worldSpaceCameraPos when camera-relative).
            getHdCamera = BindCameraAccessor(hdCamType);
            if (getHdCamera == null) return;
            getHdCameraWorldPos = CompileHdCameraWorldPosGetter(hdCamType);
            if (isCameraRelative && getHdCameraWorldPos == null)
                return;

            // Bind HDShadowManager state/buffer/atlas fields shared across HDRP 7 and HDRP 14.
            var reqCountField = mgrType.GetField("m_ShadowRequestCount", instAny);
            var cascadeCountField = mgrType.GetField("m_CascadeCount", instAny);
            var shadowBufField = mgrType.GetField("m_ShadowDataBuffer", instAny);
            var dirBufField = mgrType.GetField("m_DirectionalShadowDataBuffer", instAny);
            var cascadeAtlasField = mgrType.GetField("m_CascadeAtlas", instAny);
            var punctualAtlasField = mgrType.GetField("m_Atlas", instAny);

            if (reqCountField == null || reqCountField.FieldType != typeof(int) ||
                cascadeCountField == null || cascadeCountField.FieldType != typeof(int) ||
                shadowBufField == null || dirBufField == null ||
                cascadeAtlasField == null || punctualAtlasField == null)
                return;

            getShadowRequestCount = HdrpShadowPassSuppressor.CompileFieldGetter<int>(mgrType, reqCountField);
            getCascadeCount = HdrpShadowPassSuppressor.CompileFieldGetter<int>(mgrType, cascadeCountField);
            getShadowDataBuffer = HdrpShadowPassSuppressor.CompileFieldGetter<object>(mgrType, shadowBufField);
            getDirectionalShadowDataBuffer = HdrpShadowPassSuppressor.CompileFieldGetter<object>(mgrType, dirBufField);
            getCascadeAtlas = HdrpShadowPassSuppressor.CompileFieldGetter<object>(mgrType, cascadeAtlasField);
            getPunctualAtlas = HdrpShadowPassSuppressor.CompileFieldGetter<object>(mgrType, punctualAtlasField);
            readDirectionalSphereCascades = CompileDirectionalSphereCascadeReader(mgrType);

            if (getShadowRequestCount == null || getCascadeCount == null ||
                getShadowDataBuffer == null || getDirectionalShadowDataBuffer == null ||
                getCascadeAtlas == null || getPunctualAtlas == null ||
                readDirectionalSphereCascades == null)
                return;

            // Try non-RenderGraph HDRP 7 path first.
            renderShadowMapsMethod = FindFourArgShadowMethod(hdrpType, "RenderShadowMaps", hdCamType, instAny);
            renderShadowsMethod = FindFourArgShadowMethod(mgrType, "RenderShadows", hdCamType, instAny);
            syncDataMethod = mgrType.GetMethod("SyncData", instAny, null, Type.EmptyTypes, null);
            var bindResourcesMethod = FindSingleArgMethod(mgrType, "BindResources", instAny);
            var prepareParams = SrpReflection.FindSingleMethodByName(hdrpType, "PrepareShadowGlobalParameters", instAny);
            var pushParams = SrpReflection.FindSingleMethodByName(
                hdrpType, "PushShadowGlobalParams", BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            bool hasNonRgPath = renderShadowMapsMethod != null && renderShadowsMethod != null &&
                                syncDataMethod != null && syncDataMethod.ReturnType == typeof(void) &&
                                bindResourcesMethod != null && prepareParams != null && pushParams != null;

            if (hasNonRgPath)
            {
                isRenderGraphMode = false;
                readShadowRequestIdentities = CompileShadowRequestIdentityReader(mgrType, false);
                if (readShadowRequestIdentities == null) return;

                if (isCameraRelative)
                {
                    bufferAdapter = HdrpShadowBufferAdapter.TryCreate(mgrType, false);
                    if (bufferAdapter == null) return;
                }

                var renderShadowParams = renderShadowsMethod.GetParameters();
                if (renderShadowParams == null || renderShadowParams.Length < 4)
                    return;
                Type cullResultsParamType = renderShadowParams[2].ParameterType;
                bool cullResultsByRef = cullResultsParamType.IsByRef;
                Type cullResultsType = cullResultsByRef ? cullResultsParamType.GetElementType() : cullResultsParamType;
                MethodInfo beforeRender;
                MethodInfo afterRender;
                if (!BindHdrpCullingResultsHooks(cullResultsType, cullResultsByRef, out beforeRender, out afterRender))
                    return;

                hookBackend = hookBackendOverride ?? new HarmonySrpHookBackend("dev.ugevr.srp.hdrp.shadow." + Guid.NewGuid().ToString("N"));
                activeInstance = this;
                ClearStaticTransientState();

                try
                {
                    var beforeSync = typeof(HdrpShadowPassSuppressor).GetMethod("BeforeSyncData", BindingFlags.Static | BindingFlags.NonPublic);
                    var afterSync = isCameraRelative
                        ? typeof(HdrpShadowPassSuppressor).GetMethod("AfterSyncData", BindingFlags.Static | BindingFlags.NonPublic)
                        : null;
                    var afterShadowMaps = typeof(HdrpShadowPassSuppressor).GetMethod("AfterRenderShadowMaps", BindingFlags.Static | BindingFlags.NonPublic);

                    hookBackend.Patch(renderShadowsMethod, beforeRender, afterRender, null, null);
                    renderShadowsPatched = true;
                    hookBackend.Patch(syncDataMethod, beforeSync, afterSync, null, null);
                    syncDataPatched = true;
                    hookBackend.Patch(renderShadowMapsMethod, null, null, null, afterShadowMaps);
                    renderShadowMapsPatched = true;

                    ready = true;
                }
                catch
                {
                    UnpatchAllSafe();
                    activeInstance = null;
                    ClearStaticTransientState();
                    ready = false;
                }
                return;
            }

            // Otherwise try HDRP 14 RenderGraph path (Lethal Company HDRP 14.0.12 verified).
            isRenderGraphMode = true;
            readShadowRequestIdentities = CompileShadowRequestIdentityReader(mgrType, true);
            if (readShadowRequestIdentities == null) return;

            bufferAdapter = HdrpShadowBufferAdapter.TryCreate(mgrType, true);
            if (bufferAdapter == null) return;

            rgExecuteMethod = FindExecuteWithRenderGraphMethod(hdrpType, instAny);
            rgPrepareGpuShadowDatasMethod = FindPrepareGpuShadowDatasMethod(mgrType, hdCamType, instAny);
            var pushGlobalMethod = FindSingleArgMethod(mgrType, "PushGlobalParameters", instAny);
            if (rgExecuteMethod == null || rgPrepareGpuShadowDatasMethod == null || pushGlobalMethod == null)
                return;

            var prepParams = rgPrepareGpuShadowDatasMethod.GetParameters();
            Type rgCullParamType = prepParams[0].ParameterType;
            bool rgCullByRef = rgCullParamType.IsByRef;
            Type rgCullType = rgCullByRef ? rgCullParamType.GetElementType() : rgCullParamType;
            if (rgCullType == null || !rgCullType.IsValueType)
                return;

            rgRenderShadowsMethod = FindRenderGraphRenderShadowsMethod(mgrType, hdCamType, rgCullType, instAny);
            if (rgRenderShadowsMethod == null) return;

            // Walk HDShadowAtlas hierarchy (HDDynamicShadowAtlas : HDShadowAtlas) for RenderShadowMaps + shared/blur metadata.
            Type atlasDeclType = FindAtlasRenderShadowMapsMethod(cascadeAtlasField.FieldType, rgCullType, out rgAtlasRenderShadowMapsMethod);
            if (atlasDeclType == null || rgAtlasRenderShadowMapsMethod == null)
                return;

            var atlasReqsField = FindFieldInHierarchy(cascadeAtlasField.FieldType, "m_ShadowRequests");
            var atlasSharedField = FindFieldInHierarchy(cascadeAtlasField.FieldType, "m_UseSharedTexture");
            var atlasBlurField = FindFieldInHierarchy(cascadeAtlasField.FieldType, "m_BlurAlgorithm");
            if (atlasReqsField == null || atlasSharedField == null || atlasSharedField.FieldType != typeof(bool) ||
                atlasBlurField == null || (!atlasBlurField.FieldType.IsEnum && atlasBlurField.FieldType != typeof(int)))
                return;
            if (atlasBlurField.FieldType.IsEnum && Enum.GetUnderlyingType(atlasBlurField.FieldType) != typeof(int))
                return;

            getAtlasShadowRequestsList = HdrpShadowPassSuppressor.CompileFieldGetter<object>(atlasReqsField.DeclaringType, atlasReqsField);
            getAtlasUseSharedTexture = HdrpShadowPassSuppressor.CompileFieldGetter<bool>(atlasSharedField.DeclaringType, atlasSharedField);
            getAtlasBlurAlgorithm = CompileIntOrEnumFieldGetter(atlasBlurField.DeclaringType, atlasBlurField);
            getAtlasWidth = BindIntPropertyOrFieldGetter(cascadeAtlasField.FieldType, "width");
            getAtlasHeight = BindIntPropertyOrFieldGetter(cascadeAtlasField.FieldType, "height");
            if (getAtlasShadowRequestsList == null || getAtlasUseSharedTexture == null ||
                getAtlasBlurAlgorithm == null || getAtlasWidth == null || getAtlasHeight == null)
                return;

            // Dynamically discover the RenderGraph RenderFunc<RenderShadowMapsPassData> lambda via IL ldftn scan.
            FieldInfo passDataShadowReqsField = null;
            rgAtlasRenderShadowMapsFuncMethod = HdrpMethodBodyScanner.FindUniqueLdftnTarget(
                rgAtlasRenderShadowMapsMethod,
                candidate =>
                {
                    if (candidate.ReturnType != typeof(void)) return false;
                    var ps = candidate.GetParameters();
                    if (ps.Length != 2) return false;
                    var dataType = ps[0].ParameterType;
                    if (dataType == null || dataType.IsValueType) return false;
                    var reqField = dataType.GetField("shadowRequests", instAny);
                    if (reqField == null || reqField.FieldType != atlasReqsField.FieldType)
                        return false;
                    passDataShadowReqsField = reqField;
                    return true;
                });

            if (rgAtlasRenderShadowMapsFuncMethod == null || passDataShadowReqsField == null)
                return;

            getPassDataShadowRequestsList = HdrpShadowPassSuppressor.CompileFieldGetter<object>(
                passDataShadowReqsField.DeclaringType, passDataShadowReqsField);
            if (getPassDataShadowRequestsList == null)
                return;

            MethodInfo afterPrepareGpu;
            if (!BindHdrpPrepareGpuHook(rgCullType, rgCullByRef, out afterPrepareGpu))
                return;

            hookBackend = hookBackendOverride ?? new HarmonySrpHookBackend("dev.ugevr.srp.hdrp.rgshadow." + Guid.NewGuid().ToString("N"));
            activeInstance = this;
            ClearStaticTransientState();

            try
            {
                var beforeRenderRg = typeof(HdrpShadowPassSuppressor).GetMethod("BeforeRenderShadowsRg", BindingFlags.Static | BindingFlags.NonPublic);
                var afterRenderRg = typeof(HdrpShadowPassSuppressor).GetMethod("AfterRenderShadowsRg", BindingFlags.Static | BindingFlags.NonPublic);
                var afterAtlasRenderMaps = typeof(HdrpShadowPassSuppressor).GetMethod("AfterAtlasRenderShadowMaps", BindingFlags.Static | BindingFlags.NonPublic);
                var beforeAtlasRenderFunc = typeof(HdrpShadowPassSuppressor).GetMethod("BeforeAtlasRenderShadowMapsFunc", BindingFlags.Static | BindingFlags.NonPublic);
                var afterAtlasRenderFunc = typeof(HdrpShadowPassSuppressor).GetMethod("AfterAtlasRenderShadowMapsFunc", BindingFlags.Static | BindingFlags.NonPublic);
                var finalizeAtlasRenderFunc = typeof(HdrpShadowPassSuppressor).GetMethod("FinalizeAtlasRenderShadowMapsFunc", BindingFlags.Static | BindingFlags.NonPublic);
                var afterExecuteRg = typeof(HdrpShadowPassSuppressor).GetMethod("AfterExecuteWithRenderGraph", BindingFlags.Static | BindingFlags.NonPublic);

                hookBackend.Patch(rgPrepareGpuShadowDatasMethod, null, afterPrepareGpu, null, null);
                rgPrepareGpuPatched = true;
                hookBackend.Patch(rgRenderShadowsMethod, beforeRenderRg, afterRenderRg, null, null);
                rgRenderShadowsPatched = true;
                hookBackend.Patch(rgAtlasRenderShadowMapsMethod, null, afterAtlasRenderMaps, null, null);
                rgAtlasRenderShadowMapsPatched = true;
                hookBackend.Patch(rgAtlasRenderShadowMapsFuncMethod, beforeAtlasRenderFunc, afterAtlasRenderFunc, null, finalizeAtlasRenderFunc);
                rgAtlasRenderFuncPatched = true;
                hookBackend.Patch(rgExecuteMethod, null, null, null, afterExecuteRg);
                rgExecutePatched = true;

                ready = true;
            }
            catch
            {
                UnpatchAllSafe();
                activeInstance = null;
                ClearStaticTransientState();
                ready = false;
            }
        }

        static void ClearStaticTransientState()
        {
            skipNextSyncDataForManager = null;
            pendingShiftSyncData = false;
            pendingShiftDelta = default(Vector3);
            ClearRgArmedState();
        }

        static void ClearRgArmedState()
        {
            rgSuppressAtlasRequestsList = null;
            rgArmedManager = null;
            rgArmedCamera = null;
            rgArmedCamRel = false;
            rgArmedDelta = default(Vector3);
            rgEye1CascadePassRecorded = false;
        }

        public void BeginLeftEyeShadowCapture(
            Camera leftEyeCamera,
            int frameCount,
            long pairGeneration,
            float[] expectedCullingMatrix,
            StereoShadowCascade[] plannedCascades,
            int plannedCascadeCount,
            int expectedLightInstanceId = 0)
        {
            InvalidateShadowCapture();
            if (!IsReady || leftEyeCamera == null || pairGeneration <= 0 ||
                expectedCullingMatrix == null || expectedCullingMatrix.Length < 16 ||
                plannedCascades == null || plannedCascadeCount <= 0 ||
                plannedCascadeCount > expectedPlannedCascades.Length ||
                plannedCascades.Length < plannedCascadeCount)
                return;
            Array.Copy(expectedCullingMatrix, 0, expectedUnionCullingMatrix, 0, 16);
            hasExpectedUnionCullingMatrix = true;
            for (int c = 0; c < plannedCascadeCount; ++c)
                expectedPlannedCascades[c] = plannedCascades[c];
            expectedPlannedCascadeCount = plannedCascadeCount;
            leftEyeCaptureCamera = leftEyeCamera;
            int unityFrame = SafeFrameCount();
            leftEyeCaptureFrame = unityFrame >= 0 ? unityFrame : frameCount;
            leftEyeCapturePairGen = pairGeneration;
            this.expectedLightInstanceId = expectedLightInstanceId;
            leftEyeCaptureActive = true;
        }

        public bool EndLeftEyeShadowCapture(long pairGeneration)
        {
            leftEyeCaptureActive = false;
            leftEyeCaptureCamera = null;
            leftEyeCaptureFrame = -1;
            leftEyeCapturePairGen = 0;
            expectedLightInstanceId = 0;
            hasExpectedUnionCullingMatrix = false;
            expectedPlannedCascadeCount = 0;
            ClearPendingRgEye0();
            return IsReady && hasEye0ShadowCapture && pairGeneration > 0 && capturedPairGen == pairGeneration;
        }

        public void InvalidateShadowCapture()
        {
            leftEyeCaptureActive = false;
            leftEyeCaptureCamera = null;
            leftEyeCaptureFrame = -1;
            leftEyeCapturePairGen = 0;
            expectedLightInstanceId = 0;
            hasExpectedUnionCullingMatrix = false;
            expectedPlannedCascadeCount = 0;
            ClearPendingRgEye0();
            capturedPairGen = 0;
            capturedFrame = -1;
            capturedDirectionalLightId = 0;
            capturedShadowManager = null;
            capturedCascadeAtlas = null;
            capturedAtlasWidth = 0;
            capturedAtlasHeight = 0;
            capturedLeftCamPos = default(Vector3);
            hasEye0ShadowCapture = false;
            if (bufferAdapter != null)
                bufferAdapter.ClearSnapshot();
        }

        void ClearPendingRgEye0()
        {
            pendingRgEye0Prepared = false;
            pendingRgEye0CascadePassRecorded = false;
            pendingRgEye0AwaitingExecution = false;
            pendingRgEye0Manager = null;
            pendingRgEye0Atlas = null;
            pendingRgEye0AtlasRequestsList = null;
            pendingRgEye0AtlasWidth = 0;
            pendingRgEye0AtlasHeight = 0;
            pendingRgEye0Requests = 0;
            pendingRgEye0Cascades = 0;
            pendingRgEye0LightId = 0;
            pendingRgEye0CamPos = default(Vector3);
            pendingRgEye0Frame = -1;
            pendingRgEye0PairGen = 0;
        }

        void InvalidateSuppressionAfterNativeRender(bool incrementFallback)
        {
            if (bufferAdapter != null && bufferAdapter.HasPendingCpuRestore)
                bufferAdapter.RestoreManagerAfterSyncData(null);
            suppressed = false;
            suppressedCamera = null;
            suppressedFrame = -1;
            ClearStaticTransientState();
            ClearPendingRgEye0();
            hasEye0ShadowCapture = false;
            capturedShadowManager = null;
            capturedCascadeAtlas = null;
            capturedAtlasWidth = 0;
            capturedAtlasHeight = 0;
            capturedPairGen = 0;
            capturedFrame = -1;
            capturedDirectionalLightId = 0;
            capturedLeftCamPos = default(Vector3);
            if (bufferAdapter != null)
                bufferAdapter.ClearSnapshot();
            if (incrementFallback)
                ++fallbackCount;
        }

        public bool SuppressRightEyeShadows(Camera rightEyeCamera)
        {
            if (!IsReady || rightEyeCamera == null) return false;
            if (!UnityPipelineAccess.IsCurrent(pipelineAsset))
            {
                RestoreRightEyeShadows();
                return false;
            }
            int frame = SafeFrameCount();
            if (!hasEye0ShadowCapture || capturedPairGen <= 0 ||
                (frame >= 0 && capturedFrame >= 0 && capturedFrame != frame))
            {
                RestoreRightEyeShadows();
                return false;
            }
            suppressedCamera = rightEyeCamera;
            suppressedFrame = frame;
            suppressed = true;
            ClearStaticTransientState();
            return true;
        }

        public void RestoreRightEyeShadows()
        {
            if (bufferAdapter != null && bufferAdapter.HasPendingCpuRestore)
                bufferAdapter.RestoreManagerAfterSyncData(null);
            suppressed = false;
            suppressedCamera = null;
            suppressedFrame = -1;
            ClearStaticTransientState();
            InvalidateShadowCapture();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ready = false;
            RestoreRightEyeShadows();
            UnpatchAllSafe();
            capturedShadowManager = null;
            capturedCascadeAtlas = null;
            hasEye0ShadowCapture = false;
            if (ReferenceEquals(activeInstance, this))
                activeInstance = null;
        }

        static int SafeFrameCount()
        {
            try { return Time.frameCount; }
            catch { return -1; }
        }

        bool IsCurrentCameraRelativeValid(out bool camRelNow)
        {
            camRelNow = getCameraRelativeRendering() != 0;
            if (camRelNow != isCameraRelative)
                return false;
            if (camRelNow && (getHdCameraWorldPos == null || bufferAdapter == null))
                return false;
            return true;
        }

        void NormalizeDirectionalSpheresToWorld(int activeCascades, bool camRel, Vector3 camPos)
        {
            if (!camRel) return;
            int count = activeCascades < scratchDirectionalSpheres.Length ? activeCascades : scratchDirectionalSpheres.Length;
            for (int c = 0; c < count; ++c)
            {
                Vector4 s = scratchDirectionalSpheres[c];
                if (s.w > 0f)
                {
                    s.x += camPos.x;
                    s.y += camPos.y;
                    s.z += camPos.z;
                    scratchDirectionalSpheres[c] = s;
                }
            }
        }

        // =========================================================================
        // HDRP 7 Non-RenderGraph hooks (world-space + camera-relative)
        // =========================================================================

        internal static bool BeforeRenderShadowsCore<TCullingResults>(
            object __instance,
            SrpVisibleLightIdentity.RefIndexedIntReader<TCullingResults> readVisibleLightId,
            ref TCullingResults cullResults,
            object __3)
        {
            skipNextSyncDataForManager = null;
            pendingShiftSyncData = false;
            pendingShiftDelta = default(Vector3);

            var inst = activeInstance;
            if (inst == null || !inst.IsReady || inst.isRenderGraphMode || __instance == null || __3 == null)
                return true;

            if (!inst.suppressed || inst.suppressedCamera == null)
                return true;
            if (!UnityPipelineAccess.IsCurrent(inst.pipelineAsset))
                return true;

            int frame = SafeFrameCount();
            if (inst.suppressedFrame >= 0 && frame >= 0 && frame != inst.suppressedFrame)
                return true;

            Camera renderingCam;
            try { renderingCam = inst.getHdCamera(__3); }
            catch
            {
                inst.InvalidateSuppressionAfterNativeRender(true);
                return true;
            }

            if (!ReferenceEquals(renderingCam, inst.suppressedCamera))
            {
                // A nested probe or foreign camera rendering HDRP shadows while suppression is
                // armed overwrites m_CascadeAtlas / m_Atlas / m_ShadowDataBuffer; disarm immediately.
                inst.InvalidateSuppressionAfterNativeRender(true);
                return true;
            }

            if (!inst.hasEye0ShadowCapture || !ReferenceEquals(__instance, inst.capturedShadowManager) ||
                inst.capturedDirectionalLightId == 0)
            {
                ++inst.fallbackCount;
                return true;
            }

            try
            {
                bool camRelNow;
                if (!inst.IsCurrentCameraRelativeValid(out camRelNow))
                {
                    ++inst.fallbackCount;
                    return true;
                }
                int curRequests = inst.getShadowRequestCount(__instance);
                int curCascades = inst.getCascadeCount(__instance);
                int activeCascades = (curCascades >= 0 && curCascades < StereoShadowCascadePlanner.MaxCascades)
                    ? (curCascades + 1)
                    : 0;
                if (curRequests <= 0 ||
                    curRequests != activeCascades ||
                    curRequests != inst.capturedShadowRequestCount ||
                    curCascades != inst.capturedCascadeCount ||
                    inst.capturedRequestIdentities == null ||
                    inst.capturedRequestIdentities.Length < curRequests * 3 ||
                    inst.getShadowDataBuffer(__instance) == null ||
                    inst.getDirectionalShadowDataBuffer(__instance) == null ||
                    inst.getCascadeAtlas(__instance) == null ||
                    inst.getPunctualAtlas(__instance) == null)
                {
                    ++inst.fallbackCount;
                    return true;
                }

                if (camRelNow && (!inst.bufferAdapter.HasEye0Snapshot || !inst.bufferAdapter.CanAccessShadowDatas(__instance, curRequests)))
                {
                    ++inst.fallbackCount;
                    return true;
                }

                // Verify directional-only cascade requests (shadowMapType == 0, sequential shadowIndex)
                // AND verify the actual selected directional light's stable VisibleLight.m_InstanceId
                // from cullResults.visibleLights[lightIndex] matches Eye 0 exactly.
                int needed = curRequests * 3;
                if (inst.scratchRequestIdentities == null || inst.scratchRequestIdentities.Length < needed)
                    inst.scratchRequestIdentities = new int[needed];
                int readCount = inst.readShadowRequestIdentities(__instance, curRequests, inst.scratchRequestIdentities);
                if (readCount != curRequests || !IsDirectionalCascadeOnlyRequests(inst.scratchRequestIdentities, curRequests))
                {
                    ++inst.fallbackCount;
                    return true;
                }
                for (int i = 0; i < needed; ++i)
                {
                    if (inst.scratchRequestIdentities[i] != inst.capturedRequestIdentities[i])
                    {
                        ++inst.fallbackCount;
                        return true;
                    }
                }
                int curStableLightId = readVisibleLightId != null
                    ? readVisibleLightId(ref cullResults, inst.scratchRequestIdentities[0])
                    : 0;
                if (curStableLightId == 0 || curStableLightId != inst.capturedDirectionalLightId)
                {
                    ++inst.fallbackCount;
                    return true;
                }

                if (camRelNow)
                {
                    Vector3 rightCamPos = inst.getHdCameraWorldPos(__3);
                    if (!IsFinite(rightCamPos) || !IsFinite(inst.capturedLeftCamPos))
                    {
                        ++inst.fallbackCount;
                        return true;
                    }
                    pendingShiftDelta = inst.capturedLeftCamPos - rightCamPos;
                    pendingShiftSyncData = true;
                }

                // Skip caster draws. On world-space HDRP 7, BeforeSyncData skips SyncData() to preserve Eye 0's GPU buffers.
                // On camera-relative HDRP 7, BeforeSyncData swaps shifted Eye 0 buffers in so SyncData() uploads Eye-1-relative
                // GPU buffers, then AfterSyncData / AfterRenderShadowMaps restores Eye 1's CPU buffers cleanly.
                skipNextSyncDataForManager = __instance;
                ++inst.shadowPassesSkipped;
                return false;
            }
            catch
            {
                skipNextSyncDataForManager = null;
                pendingShiftSyncData = false;
                pendingShiftDelta = default(Vector3);
                ++inst.fallbackCount;
                return true;
            }
        }

        internal static void AfterRenderShadowsCore<TCullingResults>(
            object __instance,
            SrpVisibleLightIdentity.RefIndexedIntReader<TCullingResults> readVisibleLightId,
            ref TCullingResults cullResults,
            object __3,
            bool __runOriginal)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || inst.isRenderGraphMode || __instance == null) return;

            int frame = SafeFrameCount();
            Camera renderingCam = null;
            if (__3 != null)
            {
                try { renderingCam = inst.getHdCamera(__3); }
                catch { renderingCam = null; }
            }

            if (inst.suppressed)
            {
                // Whenever native RenderShadows actually ran (skipNextSyncDataForManager == null),
                // whether on a foreign probe camera OR via a same-camera fallback, Eye 0's atlases
                // and buffers have been overwritten. Disarm suppression immediately.
                if (skipNextSyncDataForManager == null)
                    inst.InvalidateSuppressionAfterNativeRender(!ReferenceEquals(renderingCam, inst.suppressedCamera));
                return;
            }

            if (!__runOriginal)
            {
                // Another Harmony prefix skipped Eye 0's RenderShadows draw without throwing:
                // never authorize reuse of an unrendered/stale shadow atlas.
                bool wasCapturing = inst.leftEyeCaptureActive;
                inst.ClearCapturedStateOnly();
                if (wasCapturing)
                    ++inst.fallbackCount;
                return;
            }

            bool authorized = inst.leftEyeCaptureActive &&
                              inst.leftEyeCapturePairGen > 0 &&
                              inst.hasExpectedUnionCullingMatrix &&
                              inst.expectedPlannedCascadeCount > 0 &&
                              UnityPipelineAccess.IsCurrent(inst.pipelineAsset) &&
                              ReferenceEquals(renderingCam, inst.leftEyeCaptureCamera) &&
                              (inst.leftEyeCaptureFrame < 0 || frame < 0 || frame == inst.leftEyeCaptureFrame);
            if (!authorized)
            {
                // Any intervening desktop, reflection, or probe shadow pass invalidates prior captures.
                inst.ClearCapturedStateOnly();
                return;
            }

            try
            {
                bool camRelNow;
                if (!inst.IsCurrentCameraRelativeValid(out camRelNow))
                {
                    inst.ClearCapturedStateOnly();
                    ++inst.fallbackCount;
                    return;
                }

                Vector3 leftCamPos = default(Vector3);
                if (camRelNow)
                {
                    leftCamPos = inst.getHdCameraWorldPos(__3);
                    if (!IsFinite(leftCamPos))
                    {
                        inst.ClearCapturedStateOnly();
                        ++inst.fallbackCount;
                        return;
                    }
                }

                int requests = inst.getShadowRequestCount(__instance);
                int cascades = inst.getCascadeCount(__instance);
                int activeCascades = (cascades >= 0 && cascades < StereoShadowCascadePlanner.MaxCascades)
                    ? (cascades + 1)
                    : 0;
                bool buffersPresent = requests > 0 &&
                                      requests == activeCascades &&
                                      activeCascades >= inst.expectedPlannedCascadeCount &&
                                      inst.getShadowDataBuffer(__instance) != null &&
                                      inst.getDirectionalShadowDataBuffer(__instance) != null &&
                                      inst.getCascadeAtlas(__instance) != null &&
                                      inst.getPunctualAtlas(__instance) != null;
                bool coverageVerified = false;
                int capturedLightId = 0;
                if (buffersPresent &&
                    StereoShadowCoverageVerifier.VerifyUnionCullingMatrix(
                        inst.leftEyeCaptureCamera, inst.expectedUnionCullingMatrix))
                {
                    int needed = requests * 3;
                    if (inst.capturedRequestIdentities == null || inst.capturedRequestIdentities.Length < needed)
                        inst.capturedRequestIdentities = new int[needed];
                    int readCount = inst.readShadowRequestIdentities(__instance, requests, inst.capturedRequestIdentities);
                    if (readCount == requests && IsDirectionalCascadeOnlyRequests(inst.capturedRequestIdentities, requests))
                    {
                        capturedLightId = readVisibleLightId != null
                            ? readVisibleLightId(ref cullResults, inst.capturedRequestIdentities[0])
                            : 0;
                        bool lightIdentityMatches = capturedLightId != 0 &&
                            (inst.expectedLightInstanceId == 0 || capturedLightId == inst.expectedLightInstanceId);
                        if (lightIdentityMatches)
                        {
                            inst.readDirectionalSphereCascades(__instance, inst.scratchDirectionalSpheres);
                            inst.NormalizeDirectionalSpheresToWorld(activeCascades, camRelNow, leftCamPos);
                            coverageVerified = StereoShadowCoverageVerifier.VerifyCascadeSpheresEnclosePlanned(
                                inst.scratchDirectionalSpheres,
                                activeCascades,
                                true,
                                inst.expectedPlannedCascades,
                                inst.expectedPlannedCascadeCount);
                        }
                    }
                }

                if (coverageVerified && (!camRelNow || inst.bufferAdapter.SnapshotEye0(__instance, requests)))
                {
                    inst.capturedShadowManager = __instance;
                    inst.capturedShadowRequestCount = requests;
                    inst.capturedCascadeCount = cascades;
                    inst.capturedDirectionalLightId = capturedLightId;
                    inst.capturedLeftCamPos = leftCamPos;
                    inst.capturedPairGen = inst.leftEyeCapturePairGen;
                    inst.capturedFrame = frame;
                    inst.hasEye0ShadowCapture = true;
                }
                else
                {
                    inst.ClearCapturedStateOnly();
                    ++inst.fallbackCount;
                }
            }
            catch
            {
                inst.ClearCapturedStateOnly();
            }
        }

        static bool BeforeSyncData(object __instance)
        {
            if (skipNextSyncDataForManager == null || !ReferenceEquals(__instance, skipNextSyncDataForManager))
                return true;

            skipNextSyncDataForManager = null;
            bool doShift = pendingShiftSyncData;
            Vector3 delta = pendingShiftDelta;
            pendingShiftSyncData = false;
            pendingShiftDelta = default(Vector3);

            var inst = activeInstance;
            if (!doShift)
            {
                if (inst != null) ++inst.syncDataPreservedCount;
                // World-space HDRP 7: skip ComputeBuffer.SetData so Eye 0's GPU shadow buffers stay synced with Eye 0's atlases.
                return false;
            }

            if (inst == null || !inst.IsReady || inst.bufferAdapter == null)
                return true;

            try
            {
                if (inst.bufferAdapter.SwapEye0IntoManagerForSyncData(__instance, true, delta))
                {
                    ++inst.syncDataPreservedCount;
                    ++inst.cameraRelativeShiftsApplied;
                    // Allow HDRP 7's native SyncData() to upload the shifted Eye-1-camera-relative buffers!
                    return true;
                }
            }
            catch
            {
                inst.bufferAdapter.RestoreManagerAfterSyncData(__instance);
            }

            inst.InvalidateSuppressionAfterNativeRender(true);
            return true;
        }

        static void AfterSyncData(object __instance)
        {
            var inst = activeInstance;
            if (inst != null && inst.bufferAdapter != null && inst.bufferAdapter.HasPendingCpuRestore)
                inst.bufferAdapter.RestoreManagerAfterSyncData(__instance);
        }

        static Exception AfterRenderShadowMaps(Exception __exception)
        {
            // Never allow transient SyncData state or swapped CPU scratch to leak past RenderShadowMaps on exception.
            skipNextSyncDataForManager = null;
            pendingShiftSyncData = false;
            pendingShiftDelta = default(Vector3);
            var inst = activeInstance;
            if (inst != null)
            {
                if (inst.bufferAdapter != null && inst.bufferAdapter.HasPendingCpuRestore)
                    inst.bufferAdapter.RestoreManagerAfterSyncData(null);
                if (__exception != null && inst.suppressed)
                    inst.InvalidateSuppressionAfterNativeRender(false);
            }
            return __exception;
        }

        // =========================================================================
        // HDRP 14 RenderGraph hooks (Lethal Company HDRP 14.0.12 verified)
        // =========================================================================

        internal static void AfterPrepareGpuShadowDatasCore<TCullingResults>(
            object __instance,
            SrpVisibleLightIdentity.RefIndexedIntReader<TCullingResults> readVisibleLightId,
            ref TCullingResults cullResults,
            object __1)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || !inst.isRenderGraphMode || __instance == null || __1 == null)
                return;

            int frame = SafeFrameCount();
            Camera renderingCam;
            try { renderingCam = inst.getHdCamera(__1); }
            catch
            {
                if (inst.suppressed)
                    inst.InvalidateSuppressionAfterNativeRender(true);
                else
                    inst.ClearCapturedStateOnly();
                return;
            }

            if (inst.suppressed)
            {
                // Always reset armed RenderGraph suppression before evaluating this PrepareGPUShadowDatas call.
                ClearRgArmedState();

                if (!UnityPipelineAccess.IsCurrent(inst.pipelineAsset) ||
                    (inst.suppressedFrame >= 0 && frame >= 0 && frame != inst.suppressedFrame))
                {
                    inst.InvalidateSuppressionAfterNativeRender(false);
                    return;
                }

                if (!ReferenceEquals(renderingCam, inst.suppressedCamera))
                {
                    // Foreign/probe camera just overwrote m_ShadowDataBuffer / m_DirectionalShadowDataBuffer!
                    inst.InvalidateSuppressionAfterNativeRender(true);
                    return;
                }

                if (!inst.hasEye0ShadowCapture || !ReferenceEquals(__instance, inst.capturedShadowManager) ||
                    inst.capturedDirectionalLightId == 0 || !inst.bufferAdapter.HasEye0Snapshot)
                {
                    inst.InvalidateSuppressionAfterNativeRender(true);
                    return;
                }

                try
                {
                    bool camRelNow;
                    if (!inst.IsCurrentCameraRelativeValid(out camRelNow))
                    {
                        inst.InvalidateSuppressionAfterNativeRender(true);
                        return;
                    }

                    int curRequests = inst.getShadowRequestCount(__instance);
                    int curCascades = inst.getCascadeCount(__instance);
                    int activeCascades = (curCascades >= 0 && curCascades < StereoShadowCascadePlanner.MaxCascades)
                        ? (curCascades + 1)
                        : 0;
                    object curAtlas = inst.getCascadeAtlas(__instance);
                    object curAtlasReqs = curAtlas != null ? inst.getAtlasShadowRequestsList(curAtlas) : null;
                    if (curRequests <= 0 ||
                        curRequests != activeCascades ||
                        curRequests != inst.capturedShadowRequestCount ||
                        curCascades != inst.capturedCascadeCount ||
                        inst.capturedRequestIdentities == null ||
                        inst.capturedRequestIdentities.Length < curRequests * 3 ||
                        inst.getShadowDataBuffer(__instance) == null ||
                        inst.getDirectionalShadowDataBuffer(__instance) == null ||
                        inst.getPunctualAtlas(__instance) == null ||
                        curAtlas == null ||
                        !ReferenceEquals(curAtlas, inst.capturedCascadeAtlas) ||
                        curAtlasReqs == null ||
                        !inst.getAtlasUseSharedTexture(curAtlas) ||
                        inst.getAtlasBlurAlgorithm(curAtlas) != 0 ||
                        inst.getAtlasWidth(curAtlas) != inst.capturedAtlasWidth ||
                        inst.getAtlasHeight(curAtlas) != inst.capturedAtlasHeight)
                    {
                        inst.InvalidateSuppressionAfterNativeRender(true);
                        return;
                    }

                    int needed = curRequests * 3;
                    if (inst.scratchRequestIdentities == null || inst.scratchRequestIdentities.Length < needed)
                        inst.scratchRequestIdentities = new int[needed];
                    int readCount = inst.readShadowRequestIdentities(__instance, curRequests, inst.scratchRequestIdentities);
                    if (readCount != curRequests || !IsDirectionalCascadeOnlyRequests(inst.scratchRequestIdentities, curRequests))
                    {
                        inst.InvalidateSuppressionAfterNativeRender(true);
                        return;
                    }
                    for (int i = 0; i < needed; ++i)
                    {
                        if (inst.scratchRequestIdentities[i] != inst.capturedRequestIdentities[i])
                        {
                            inst.InvalidateSuppressionAfterNativeRender(true);
                            return;
                        }
                    }

                    int curStableLightId = readVisibleLightId != null
                        ? readVisibleLightId(ref cullResults, inst.scratchRequestIdentities[0])
                        : 0;
                    if (curStableLightId == 0 || curStableLightId != inst.capturedDirectionalLightId)
                    {
                        inst.InvalidateSuppressionAfterNativeRender(true);
                        return;
                    }

                    Vector3 delta = default(Vector3);
                    if (camRelNow)
                    {
                        Vector3 rightCamPos = inst.getHdCameraWorldPos(__1);
                        if (!IsFinite(rightCamPos) || !IsFinite(inst.capturedLeftCamPos))
                        {
                            inst.InvalidateSuppressionAfterNativeRender(true);
                            return;
                        }
                        delta = inst.capturedLeftCamPos - rightCamPos;
                    }

                    // Defer GPU shadow buffer upload until BeforeAtlasRenderShadowMapsFunc confirms
                    // that the matching cascade RenderShadowMaps callback is actually suppressed.
                    // If fallback occurs before or during RenderGraph execution, Eye 1's native GPU
                    // shadow buffers remain untouched and match the natively rendered atlas.
                    rgArmedManager = __instance;
                    rgArmedCamera = renderingCam;
                    rgSuppressAtlasRequestsList = curAtlasReqs;
                    rgArmedCamRel = camRelNow;
                    rgArmedDelta = delta;
                    rgEye1CascadePassRecorded = false;
                }
                catch
                {
                    inst.InvalidateSuppressionAfterNativeRender(true);
                }
                return;
            }

            // Left-eye capture preparation phase (promoted to hasEye0ShadowCapture only after
            // HDShadowAtlas.RenderShadowMaps + HDShadowManager.RenderShadows confirm Eye 0 rendered m_CascadeAtlas).
            inst.ClearPendingRgEye0();
            bool authorized = inst.leftEyeCaptureActive &&
                              inst.leftEyeCapturePairGen > 0 &&
                              inst.hasExpectedUnionCullingMatrix &&
                              inst.expectedPlannedCascadeCount > 0 &&
                              UnityPipelineAccess.IsCurrent(inst.pipelineAsset) &&
                              ReferenceEquals(renderingCam, inst.leftEyeCaptureCamera) &&
                              (inst.leftEyeCaptureFrame < 0 || frame < 0 || frame == inst.leftEyeCaptureFrame);
            if (!authorized)
            {
                inst.ClearCapturedStateOnly();
                return;
            }

            try
            {
                bool camRelNow;
                if (!inst.IsCurrentCameraRelativeValid(out camRelNow))
                {
                    inst.ClearCapturedStateOnly();
                    ++inst.fallbackCount;
                    return;
                }

                Vector3 leftCamPos = default(Vector3);
                if (camRelNow)
                {
                    leftCamPos = inst.getHdCameraWorldPos(__1);
                    if (!IsFinite(leftCamPos))
                    {
                        inst.ClearCapturedStateOnly();
                        ++inst.fallbackCount;
                        return;
                    }
                }

                int requests = inst.getShadowRequestCount(__instance);
                int cascades = inst.getCascadeCount(__instance);
                int activeCascades = (cascades >= 0 && cascades < StereoShadowCascadePlanner.MaxCascades)
                    ? (cascades + 1)
                    : 0;
                object cascadeAtlas = inst.getCascadeAtlas(__instance);
                int atlasW = cascadeAtlas != null ? inst.getAtlasWidth(cascadeAtlas) : 0;
                int atlasH = cascadeAtlas != null ? inst.getAtlasHeight(cascadeAtlas) : 0;
                bool buffersPresent = requests > 0 &&
                                      requests == activeCascades &&
                                      activeCascades >= inst.expectedPlannedCascadeCount &&
                                      inst.getShadowDataBuffer(__instance) != null &&
                                      inst.getDirectionalShadowDataBuffer(__instance) != null &&
                                      inst.getPunctualAtlas(__instance) != null &&
                                      cascadeAtlas != null &&
                                      inst.getAtlasShadowRequestsList(cascadeAtlas) != null &&
                                      inst.getAtlasUseSharedTexture(cascadeAtlas) &&
                                      inst.getAtlasBlurAlgorithm(cascadeAtlas) == 0 &&
                                      atlasW > 0 && atlasH > 0;

                bool coverageVerified = false;
                int capturedLightId = 0;
                if (buffersPresent &&
                    StereoShadowCoverageVerifier.VerifyUnionCullingMatrix(
                        inst.leftEyeCaptureCamera, inst.expectedUnionCullingMatrix))
                {
                    int needed = requests * 3;
                    if (inst.capturedRequestIdentities == null || inst.capturedRequestIdentities.Length < needed)
                        inst.capturedRequestIdentities = new int[needed];
                    int readCount = inst.readShadowRequestIdentities(__instance, requests, inst.capturedRequestIdentities);
                    if (readCount == requests && IsDirectionalCascadeOnlyRequests(inst.capturedRequestIdentities, requests))
                    {
                        capturedLightId = readVisibleLightId != null
                            ? readVisibleLightId(ref cullResults, inst.capturedRequestIdentities[0])
                            : 0;
                        bool lightIdentityMatches = capturedLightId != 0 &&
                            (inst.expectedLightInstanceId == 0 || capturedLightId == inst.expectedLightInstanceId);
                        if (lightIdentityMatches)
                        {
                            inst.readDirectionalSphereCascades(__instance, inst.scratchDirectionalSpheres);
                            inst.NormalizeDirectionalSpheresToWorld(activeCascades, camRelNow, leftCamPos);
                            coverageVerified = StereoShadowCoverageVerifier.VerifyCascadeSpheresEnclosePlanned(
                                inst.scratchDirectionalSpheres,
                                activeCascades,
                                true,
                                inst.expectedPlannedCascades,
                                inst.expectedPlannedCascadeCount);
                        }
                    }
                }

                if (coverageVerified && inst.bufferAdapter.SnapshotEye0(__instance, requests))
                {
                    inst.pendingRgEye0Manager = __instance;
                    inst.pendingRgEye0Atlas = cascadeAtlas;
                    inst.pendingRgEye0AtlasRequestsList = inst.getAtlasShadowRequestsList(cascadeAtlas);
                    inst.pendingRgEye0AtlasWidth = atlasW;
                    inst.pendingRgEye0AtlasHeight = atlasH;
                    inst.pendingRgEye0Requests = requests;
                    inst.pendingRgEye0Cascades = cascades;
                    inst.pendingRgEye0LightId = capturedLightId;
                    inst.pendingRgEye0CamPos = leftCamPos;
                    inst.pendingRgEye0Frame = frame;
                    inst.pendingRgEye0PairGen = inst.leftEyeCapturePairGen;
                    inst.pendingRgEye0CascadePassRecorded = false;
                    inst.pendingRgEye0AwaitingExecution = false;
                    inst.pendingRgEye0Prepared = true;
                }
                else
                {
                    inst.ClearCapturedStateOnly();
                    ++inst.fallbackCount;
                }
            }
            catch
            {
                inst.ClearCapturedStateOnly();
            }
        }

        static void BeforeRenderShadowsRg(object __instance, object __2)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || !inst.isRenderGraphMode) return;

            Camera renderingCam = null;
            if (__2 != null)
            {
                try { renderingCam = inst.getHdCamera(__2); }
                catch { renderingCam = null; }
            }

            if (inst.suppressed)
            {
                // If an armed RenderGraph shadow suppression does not match this manager/camera, disarm immediately.
                if (rgArmedManager != null &&
                    (!ReferenceEquals(__instance, rgArmedManager) || !ReferenceEquals(renderingCam, rgArmedCamera)))
                {
                    inst.InvalidateSuppressionAfterNativeRender(!ReferenceEquals(renderingCam, inst.suppressedCamera));
                }
            }
            else if (inst.pendingRgEye0Prepared)
            {
                if (!ReferenceEquals(__instance, inst.pendingRgEye0Manager) ||
                    !ReferenceEquals(renderingCam, inst.leftEyeCaptureCamera))
                {
                    inst.ClearPendingRgEye0();
                    inst.ClearCapturedStateOnly();
                }
            }
        }

        static void AfterAtlasRenderShadowMaps(object __instance)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || !inst.isRenderGraphMode || __instance == null)
                return;
            if (inst.suppressed)
            {
                if (rgArmedManager != null && ReferenceEquals(__instance, inst.capturedCascadeAtlas))
                    rgEye1CascadePassRecorded = true;
            }
            else if (inst.pendingRgEye0Prepared && ReferenceEquals(__instance, inst.pendingRgEye0Atlas))
            {
                inst.pendingRgEye0CascadePassRecorded = true;
            }
        }

        static void AfterRenderShadowsRg(object __instance, object __2)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || !inst.isRenderGraphMode) return;

            Camera renderingCam = null;
            if (__2 != null)
            {
                try { renderingCam = inst.getHdCamera(__2); }
                catch { renderingCam = null; }
            }

            if (inst.suppressed)
            {
                if (rgSuppressAtlasRequestsList == null || !rgEye1CascadePassRecorded)
                    inst.InvalidateSuppressionAfterNativeRender(!ReferenceEquals(renderingCam, inst.suppressedCamera));
                return;
            }

            if (inst.pendingRgEye0Prepared &&
                inst.pendingRgEye0CascadePassRecorded &&
                ReferenceEquals(__instance, inst.pendingRgEye0Manager) &&
                ReferenceEquals(renderingCam, inst.leftEyeCaptureCamera))
            {
                // Do not promote capture on pass recording alone; require confirmed execution
                // of Eye 0's matching RenderShadowMaps callback without exception.
                inst.pendingRgEye0AwaitingExecution = true;
            }
            else
            {
                bool hadPending = inst.pendingRgEye0Prepared;
                inst.ClearPendingRgEye0();
                inst.ClearCapturedStateOnly();
                if (hadPending)
                    ++inst.fallbackCount;
            }
        }

        static bool BeforeAtlasRenderShadowMapsFunc(object __0)
        {
            object armedList = rgSuppressAtlasRequestsList;
            if (armedList == null || __0 == null)
                return true;

            var inst = activeInstance;
            if (inst == null || !inst.IsReady || !inst.isRenderGraphMode)
            {
                ClearRgArmedState();
                return true;
            }

            try
            {
                object passRequests = inst.getPassDataShadowRequestsList(__0);
                if (ReferenceEquals(passRequests, armedList))
                {
                    object mgr = rgArmedManager;
                    bool camRel = rgArmedCamRel;
                    Vector3 delta = rgArmedDelta;
                    ClearRgArmedState();

                    if (mgr == null || !inst.suppressed || !inst.hasEye0ShadowCapture ||
                        !inst.bufferAdapter.UploadEye0ToGpuBuffers(mgr, camRel, delta))
                    {
                        inst.InvalidateSuppressionAfterNativeRender(true);
                        return true;
                    }

                    ++inst.syncDataPreservedCount;
                    if (camRel) ++inst.cameraRelativeShiftsApplied;
                    ++inst.shadowPassesSkipped;
                    // Skip SetRenderTarget + clearMaterial + DrawShadows while RenderGraph keeps Eye 0's
                    // persistent shared m_Output TextureHandle valid for all downstream lighting passes!
                    return false;
                }
            }
            catch
            {
                inst.InvalidateSuppressionAfterNativeRender(true);
            }
            return true;
        }

        // HarmonyX 2.9 injects __runOriginal into Postfixes (not Finalizers). A Postfix runs
        // only when no exception was thrown; requiring __runOriginal guarantees another prefix
        // did not skip Eye 0's cascade caster draw without throwing.
        static void AfterAtlasRenderShadowMapsFunc(object __0, bool __runOriginal)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || !inst.isRenderGraphMode || __0 == null)
                return;

            if (!inst.suppressed && inst.pendingRgEye0AwaitingExecution && inst.pendingRgEye0AtlasRequestsList != null)
            {
                try
                {
                    object passRequests = inst.getPassDataShadowRequestsList(__0);
                    if (ReferenceEquals(passRequests, inst.pendingRgEye0AtlasRequestsList))
                    {
                        if (__runOriginal)
                        {
                            inst.capturedShadowManager = inst.pendingRgEye0Manager;
                            inst.capturedCascadeAtlas = inst.pendingRgEye0Atlas;
                            inst.capturedAtlasWidth = inst.pendingRgEye0AtlasWidth;
                            inst.capturedAtlasHeight = inst.pendingRgEye0AtlasHeight;
                            inst.capturedShadowRequestCount = inst.pendingRgEye0Requests;
                            inst.capturedCascadeCount = inst.pendingRgEye0Cascades;
                            inst.capturedDirectionalLightId = inst.pendingRgEye0LightId;
                            inst.capturedLeftCamPos = inst.pendingRgEye0CamPos;
                            inst.capturedFrame = inst.pendingRgEye0Frame;
                            inst.capturedPairGen = inst.pendingRgEye0PairGen;
                            inst.hasEye0ShadowCapture = true;
                            inst.ClearPendingRgEye0();
                        }
                        else
                        {
                            // Another Harmony prefix skipped Eye 0's cascade caster callback:
                            // never authorize reuse of an unrendered shadow atlas.
                            inst.ClearPendingRgEye0();
                            inst.ClearCapturedStateOnly();
                            ++inst.fallbackCount;
                        }
                    }
                }
                catch
                {
                    inst.ClearPendingRgEye0();
                    inst.ClearCapturedStateOnly();
                    ++inst.fallbackCount;
                }
            }
        }

        static Exception FinalizeAtlasRenderShadowMapsFunc(object __0, Exception __exception)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || !inst.isRenderGraphMode || __0 == null || __exception == null)
                return __exception;

            if (!inst.suppressed && inst.pendingRgEye0AwaitingExecution && inst.pendingRgEye0AtlasRequestsList != null)
            {
                try
                {
                    object passRequests = inst.getPassDataShadowRequestsList(__0);
                    if (ReferenceEquals(passRequests, inst.pendingRgEye0AtlasRequestsList))
                    {
                        // Eye 0's cascade caster callback threw (RenderGraph may catch internally):
                        // never authorize reuse of a partially rendered or unrendered atlas.
                        inst.ClearPendingRgEye0();
                        inst.ClearCapturedStateOnly();
                        ++inst.fallbackCount;
                    }
                }
                catch
                {
                    inst.ClearPendingRgEye0();
                    inst.ClearCapturedStateOnly();
                    ++inst.fallbackCount;
                }
            }

            return __exception;
        }

        static Exception AfterExecuteWithRenderGraph(Exception __exception)
        {
            bool hadUnconsumedSuppression = rgSuppressAtlasRequestsList != null;
            // Never allow armed RenderGraph suppression state to leak past ExecuteWithRenderGraph on exception or early exit.
            ClearRgArmedState();
            var inst = activeInstance;
            if (inst != null)
            {
                bool hadUnfinishedEye0 = inst.pendingRgEye0Prepared || inst.pendingRgEye0AwaitingExecution;
                inst.ClearPendingRgEye0();
                if (hadUnfinishedEye0)
                {
                    inst.ClearCapturedStateOnly();
                    ++inst.fallbackCount;
                }
                if (hadUnconsumedSuppression && inst.suppressed)
                {
                    inst.InvalidateSuppressionAfterNativeRender(true);
                }
                else if (__exception != null)
                {
                    if (inst.suppressed)
                        inst.InvalidateSuppressionAfterNativeRender(false);
                    else if (inst.leftEyeCaptureActive)
                    {
                        inst.ClearCapturedStateOnly();
                        ++inst.fallbackCount;
                    }
                }
            }
            return __exception;
        }

        void ClearCapturedStateOnly()
        {
            hasEye0ShadowCapture = false;
            capturedShadowManager = null;
            capturedCascadeAtlas = null;
            capturedAtlasWidth = 0;
            capturedAtlasHeight = 0;
            capturedPairGen = 0;
            capturedFrame = -1;
            capturedDirectionalLightId = 0;
            capturedLeftCamPos = default(Vector3);
            if (bufferAdapter != null)
                bufferAdapter.ClearSnapshot();
        }

        void UnpatchAllSafe()
        {
            if (hookBackend == null) return;
            TryUnpatch(renderShadowsPatched, renderShadowsMethod);
            TryUnpatch(syncDataPatched, syncDataMethod);
            TryUnpatch(renderShadowMapsPatched, renderShadowMapsMethod);
            TryUnpatch(rgPrepareGpuPatched, rgPrepareGpuShadowDatasMethod);
            TryUnpatch(rgRenderShadowsPatched, rgRenderShadowsMethod);
            TryUnpatch(rgAtlasRenderShadowMapsPatched, rgAtlasRenderShadowMapsMethod);
            TryUnpatch(rgAtlasRenderFuncPatched, rgAtlasRenderShadowMapsFuncMethod);
            TryUnpatch(rgExecutePatched, rgExecuteMethod);
        }

        void TryUnpatch(bool patched, MethodInfo method)
        {
            if (!patched || method == null) return;
            try { hookBackend.Unpatch(method); }
            catch { }
        }

        static bool IsFinite(Vector3 v)
            => !float.IsNaN(v.x) && !float.IsInfinity(v.x) &&
               !float.IsNaN(v.y) && !float.IsInfinity(v.y) &&
               !float.IsNaN(v.z) && !float.IsInfinity(v.z);

        static MethodInfo FindFourArgShadowMethod(Type type, string name, Type hdCamType, BindingFlags flags)
        {
            var methods = type.GetMethods(flags);
            MethodInfo found = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != name || m.ReturnType != typeof(void)) continue;
                var ps = m.GetParameters();
                if (ps.Length == 4 && ps[3].ParameterType == hdCamType)
                {
                    if (found != null) return null;
                    found = m;
                }
            }
            return found;
        }

        static MethodInfo FindSingleArgMethod(Type type, string name, BindingFlags flags)
        {
            var methods = type.GetMethods(flags);
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name == name && m.ReturnType == typeof(void) && m.GetParameters().Length == 1)
                    return m;
            }
            return null;
        }

        static MethodInfo FindExecuteWithRenderGraphMethod(Type hdrpType, BindingFlags flags)
        {
            var methods = hdrpType.GetMethods(flags);
            MethodInfo found = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "ExecuteWithRenderGraph" || m.ReturnType != typeof(void)) continue;
                if (found != null) return null;
                found = m;
            }
            return found;
        }

        static MethodInfo FindPrepareGpuShadowDatasMethod(Type mgrType, Type hdCamType, BindingFlags flags)
        {
            var methods = mgrType.GetMethods(flags);
            MethodInfo found = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "PrepareGPUShadowDatas" || m.ReturnType != typeof(void)) continue;
                var ps = m.GetParameters();
                if (ps.Length == 2 && ps[1].ParameterType == hdCamType)
                {
                    if (found != null) return null;
                    found = m;
                }
            }
            return found;
        }

        static MethodInfo FindRenderGraphRenderShadowsMethod(Type mgrType, Type hdCamType, Type cullType, BindingFlags flags)
        {
            var methods = mgrType.GetMethods(flags);
            MethodInfo found = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "RenderShadows" || m.ReturnType != typeof(void)) continue;
                var ps = m.GetParameters();
                if (ps.Length == 5 &&
                    ps[2].ParameterType == hdCamType &&
                    (ps[3].ParameterType == cullType ||
                     (ps[3].ParameterType.IsByRef && ps[3].ParameterType.GetElementType() == cullType)) &&
                    ps[4].ParameterType.IsByRef)
                {
                    if (found != null) return null;
                    found = m;
                }
            }
            return found;
        }

        static Type FindAtlasRenderShadowMapsMethod(Type atlasType, Type cullType, out MethodInfo foundMethod)
        {
            foundMethod = null;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (Type t = atlasType; t != null && t != typeof(object); t = t.BaseType)
            {
                var methods = t.GetMethods(flags);
                MethodInfo match = null;
                for (int i = 0; i < methods.Length; ++i)
                {
                    var m = methods[i];
                    if (m.Name != "RenderShadowMaps" || m.ReturnType == typeof(void)) continue;
                    var ps = m.GetParameters();
                    if (ps.Length == 5 &&
                        (ps[1].ParameterType == cullType ||
                         (ps[1].ParameterType.IsByRef && ps[1].ParameterType.GetElementType() == cullType)))
                    {
                        if (match != null) return null;
                        match = m;
                    }
                }
                if (match != null)
                {
                    foundMethod = match;
                    return t;
                }
            }
            return null;
        }

        static FieldInfo FindFieldInHierarchy(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (Type t = type; t != null && t != typeof(object); t = t.BaseType)
            {
                var f = t.GetField(name, flags);
                if (f != null) return f;
            }
            return null;
        }

        static Func<object, int> CompileIntOrEnumFieldGetter(Type declaringType, FieldInfo field)
        {
            if (declaringType == null || field == null) return null;
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_GetIntField_" + field.Name,
                    typeof(int),
                    new[] { typeof(object) },
                    typeof(HdrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, declaringType);
                il.Emit(OpCodes.Ldfld, field);
                il.Emit(OpCodes.Ret);
                return (Func<object, int>)dm.CreateDelegate(typeof(Func<object, int>));
            }
            catch
            {
                return null;
            }
        }

        static Func<object, int> BindIntPropertyOrFieldGetter(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (Type t = type; t != null && t != typeof(object); t = t.BaseType)
            {
                var prop = t.GetProperty(name, flags);
                if (prop != null && prop.PropertyType == typeof(int))
                {
                    var getter = prop.GetGetMethod(true);
                    if (getter != null)
                    {
                        try
                        {
                            var dm = new DynamicMethod(
                                "Ugevr_GetIntProp_" + name,
                                typeof(int),
                                new[] { typeof(object) },
                                typeof(HdrpShadowPassSuppressor).Module,
                                true);
                            var il = dm.GetILGenerator();
                            il.Emit(OpCodes.Ldarg_0);
                            il.Emit(OpCodes.Castclass, t);
                            il.Emit(getter.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, getter);
                            il.Emit(OpCodes.Ret);
                            return (Func<object, int>)dm.CreateDelegate(typeof(Func<object, int>));
                        }
                        catch { return null; }
                    }
                }
                var field = t.GetField(name, flags);
                if (field != null && field.FieldType == typeof(int))
                    return HdrpShadowPassSuppressor.CompileFieldGetter<int>(t, field);
            }
            return null;
        }

        static Func<object, Vector3> CompileHdCameraWorldPosGetter(Type hdCamType)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var viewConstField = hdCamType.GetField("mainViewConstants", instAny);
            if (viewConstField != null && viewConstField.FieldType.IsValueType)
            {
                var worldPosField = viewConstField.FieldType.GetField("worldSpaceCameraPos", instAny);
                if (worldPosField == null || worldPosField.FieldType != typeof(Vector3))
                    return null;
                try
                {
                    var dm = new DynamicMethod(
                        "Ugevr_GetHdCamWorldPos",
                        typeof(Vector3),
                        new[] { typeof(object) },
                        typeof(HdrpShadowPassSuppressor).Module,
                        true);
                    var il = dm.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass, hdCamType);
                    il.Emit(OpCodes.Ldflda, viewConstField);
                    il.Emit(OpCodes.Ldfld, worldPosField);
                    il.Emit(OpCodes.Ret);
                    return (Func<object, Vector3>)dm.CreateDelegate(typeof(Func<object, Vector3>));
                }
                catch { return null; }
            }

            var viewConstProp = hdCamType.GetProperty("mainViewConstants", instAny);
            if (viewConstProp != null && viewConstProp.PropertyType.IsValueType)
            {
                var getter = viewConstProp.GetGetMethod(true);
                var worldPosField = viewConstProp.PropertyType.GetField("worldSpaceCameraPos", instAny);
                if (getter == null || worldPosField == null || worldPosField.FieldType != typeof(Vector3))
                    return null;
                try
                {
                    var dm = new DynamicMethod(
                        "Ugevr_GetHdCamWorldPosProp",
                        typeof(Vector3),
                        new[] { typeof(object) },
                        typeof(HdrpShadowPassSuppressor).Module,
                        true);
                    var il = dm.GetILGenerator();
                    var local = il.DeclareLocal(viewConstProp.PropertyType);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass, hdCamType);
                    il.Emit(getter.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, getter);
                    il.Emit(OpCodes.Stloc, local);
                    il.Emit(OpCodes.Ldloca, local);
                    il.Emit(OpCodes.Ldfld, worldPosField);
                    il.Emit(OpCodes.Ret);
                    return (Func<object, Vector3>)dm.CreateDelegate(typeof(Func<object, Vector3>));
                }
                catch { return null; }
            }
            return null;
        }

        static bool BindHdrpCullingResultsHooks(Type cullType, bool byRef, out MethodInfo beforeRender, out MethodInfo afterRender)
        {
            beforeRender = null;
            afterRender = null;
            if (cullType == null) return false;
            try
            {
                var helper = typeof(HdrpShadowPassSuppressor).GetMethod(
                    "BindHdrpCullingResultsHooksGeneric", BindingFlags.Static | BindingFlags.NonPublic);
                var methods = (MethodInfo[])helper.MakeGenericMethod(cullType).Invoke(null, new object[] { byRef });
                if (methods == null || methods.Length != 2 || methods[0] == null || methods[1] == null)
                    return false;
                beforeRender = methods[0];
                afterRender = methods[1];
                return true;
            }
            catch
            {
                return false;
            }
        }

        static MethodInfo[] BindHdrpCullingResultsHooksGeneric<TCullingResults>(bool byRef)
        {
            var reader = SrpVisibleLightIdentity.CompileCullingResultsLightIdReader<TCullingResults>();
            if (reader == null) return null;
            HdrpShadowHookHelper<TCullingResults>.ReadVisibleLightId = reader;
            var helperType = typeof(HdrpShadowHookHelper<TCullingResults>);
            return new[]
            {
                helperType.GetMethod(byRef ? "BeforeRenderShadowsByRef" : "BeforeRenderShadowsByVal", BindingFlags.Static | BindingFlags.Public),
                helperType.GetMethod(byRef ? "AfterRenderShadowsByRef" : "AfterRenderShadowsByVal", BindingFlags.Static | BindingFlags.Public)
            };
        }

        static bool BindHdrpPrepareGpuHook(Type cullType, bool byRef, out MethodInfo afterPrepareGpu)
        {
            afterPrepareGpu = null;
            if (cullType == null) return false;
            try
            {
                var helper = typeof(HdrpShadowPassSuppressor).GetMethod(
                    "BindHdrpPrepareGpuHookGeneric", BindingFlags.Static | BindingFlags.NonPublic);
                afterPrepareGpu = (MethodInfo)helper.MakeGenericMethod(cullType).Invoke(null, new object[] { byRef });
                return afterPrepareGpu != null;
            }
            catch
            {
                return false;
            }
        }

        static MethodInfo BindHdrpPrepareGpuHookGeneric<TCullingResults>(bool byRef)
        {
            var reader = SrpVisibleLightIdentity.CompileCullingResultsLightIdReader<TCullingResults>();
            if (reader == null) return null;
            HdrpShadowHookHelper<TCullingResults>.ReadVisibleLightId = reader;
            var helperType = typeof(HdrpShadowHookHelper<TCullingResults>);
            return helperType.GetMethod(
                byRef ? "AfterPrepareGpuShadowDatasByRef" : "AfterPrepareGpuShadowDatasByVal",
                BindingFlags.Static | BindingFlags.Public);
        }

        static bool IsDirectionalCascadeOnlyRequests(int[] packedIds, int count)
        {
            if (packedIds == null || count <= 0 || packedIds.Length < count * 3)
                return false;
            int expectedLight = packedIds[0];
            for (int i = 0; i < count; ++i)
            {
                int o = i * 3;
                int lightIndex = packedIds[o + 0];
                int shadowIndex = packedIds[o + 1];
                int mapType = packedIds[o + 2];
                // ShadowMapType.CascadedDirectional == 0; require single directional light and sequential cascade slots.
                if (mapType != 0 || shadowIndex != i || lightIndex != expectedLight)
                    return false;
            }
            return true;
        }

        static Type ResolveHdrpShaderConfigType(Assembly hdrpAsm)
        {
            const string fullName = "UnityEngine.Rendering.HighDefinition.ShaderConfig";
            var direct = Type.GetType(fullName + ", Unity.RenderPipelines.HighDefinition.Config.Runtime", false);
            if (direct != null) return direct;
            if (hdrpAsm != null)
            {
                var inSame = hdrpAsm.GetType(fullName, false);
                if (inSame != null) return inSame;
            }
            return UnityPipelineAccess.FindLoadedType(fullName);
        }

        static Func<int> CompileStaticIntFieldGetter(Type type, string fieldName)
        {
            if (type == null || string.IsNullOrEmpty(fieldName)) return null;
            var field = type.GetField(fieldName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (field == null || field.FieldType != typeof(int)) return null;
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_GetStaticInt_" + fieldName,
                    typeof(int),
                    Type.EmptyTypes,
                    typeof(HdrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldsfld, field);
                il.Emit(OpCodes.Ret);
                return (Func<int>)dm.CreateDelegate(typeof(Func<int>));
            }
            catch
            {
                return null;
            }
        }

        static Func<object, int, int[], int> CompileShadowRequestIdentityReader(Type mgrType, bool requireCacheFlags)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var reqsField = mgrType.GetField("m_ShadowRequests", instAny);
            if (reqsField == null || !reqsField.FieldType.IsArray)
                return null;

            var reqType = reqsField.FieldType.GetElementType();
            if (reqType == null || reqType.IsValueType)
                return null;

            var lightIdxField = reqType.GetField("lightIndex", instAny);
            var shadowIdxField = reqType.GetField("shadowIndex", instAny);
            var mapTypeField = reqType.GetField("shadowMapType", instAny);
            if (lightIdxField == null || lightIdxField.FieldType != typeof(int) ||
                shadowIdxField == null || shadowIdxField.FieldType != typeof(int) ||
                mapTypeField == null || (!mapTypeField.FieldType.IsEnum && mapTypeField.FieldType != typeof(int)))
                return null;
            if (mapTypeField.FieldType.IsEnum && Enum.GetUnderlyingType(mapTypeField.FieldType) != typeof(int))
                return null;

            var isInCachedField = reqType.GetField("isInCachedAtlas", instAny);
            var isMixedCachedField = reqType.GetField("isMixedCached", instAny);
            var shouldUseCachedField = reqType.GetField("shouldUseCachedShadowData", instAny);
            if (requireCacheFlags &&
                (isInCachedField == null || isInCachedField.FieldType != typeof(bool) ||
                 isMixedCachedField == null || isMixedCachedField.FieldType != typeof(bool) ||
                 shouldUseCachedField == null || shouldUseCachedField.FieldType != typeof(bool)))
                return null;

            try
            {
                // int Read(object mgr, int count, int[] dst) -> returns count read, or -1 if null/too short/cached.
                var dm = new DynamicMethod(
                    "Ugevr_ReadHdrpShadowRequestIds",
                    typeof(int),
                    new[] { typeof(object), typeof(int), typeof(int[]) },
                    typeof(HdrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                var arrLocal = il.DeclareLocal(reqsField.FieldType);
                var idxLocal = il.DeclareLocal(typeof(int));
                var elemLocal = il.DeclareLocal(reqType);
                var failLabel = il.DefineLabel();
                var loopCheck = il.DefineLabel();
                var loopBody = il.DefineLabel();

                // arr = ((HDShadowManager)mgr).m_ShadowRequests;
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, mgrType);
                il.Emit(OpCodes.Ldfld, reqsField);
                il.Emit(OpCodes.Stloc, arrLocal);

                // if (arr == null || dst == null || count < 0 || arr.Length < count || dst.Length < count * 3) return -1;
                il.Emit(OpCodes.Ldloc, arrLocal);
                il.Emit(OpCodes.Brfalse, failLabel);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Brfalse, failLabel);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Blt, failLabel);
                il.Emit(OpCodes.Ldloc, arrLocal);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Blt, failLabel);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldc_I4_3);
                il.Emit(OpCodes.Mul);
                il.Emit(OpCodes.Blt, failLabel);

                // for (int i = 0; i < count; ++i)
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, idxLocal);
                il.Emit(OpCodes.Br, loopCheck);

                il.MarkLabel(loopBody);
                // elem = arr[i]; if (elem == null) return -1;
                il.Emit(OpCodes.Ldloc, arrLocal);
                il.Emit(OpCodes.Ldloc, idxLocal);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Stloc, elemLocal);
                il.Emit(OpCodes.Ldloc, elemLocal);
                il.Emit(OpCodes.Brfalse, failLabel);

                // Fail closed if any active request uses cached/mixed shadow atlas data (HDRP 14).
                if (isInCachedField != null && isInCachedField.FieldType == typeof(bool))
                {
                    il.Emit(OpCodes.Ldloc, elemLocal);
                    il.Emit(OpCodes.Ldfld, isInCachedField);
                    il.Emit(OpCodes.Brtrue, failLabel);
                }
                if (isMixedCachedField != null && isMixedCachedField.FieldType == typeof(bool))
                {
                    il.Emit(OpCodes.Ldloc, elemLocal);
                    il.Emit(OpCodes.Ldfld, isMixedCachedField);
                    il.Emit(OpCodes.Brtrue, failLabel);
                }
                if (shouldUseCachedField != null && shouldUseCachedField.FieldType == typeof(bool))
                {
                    il.Emit(OpCodes.Ldloc, elemLocal);
                    il.Emit(OpCodes.Ldfld, shouldUseCachedField);
                    il.Emit(OpCodes.Brtrue, failLabel);
                }

                // dst[i*3 + 0] = elem.lightIndex;
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldloc, idxLocal);
                il.Emit(OpCodes.Ldc_I4_3);
                il.Emit(OpCodes.Mul);
                il.Emit(OpCodes.Ldloc, elemLocal);
                il.Emit(OpCodes.Ldfld, lightIdxField);
                il.Emit(OpCodes.Stelem_I4);

                // dst[i*3 + 1] = elem.shadowIndex;
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldloc, idxLocal);
                il.Emit(OpCodes.Ldc_I4_3);
                il.Emit(OpCodes.Mul);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Ldloc, elemLocal);
                il.Emit(OpCodes.Ldfld, shadowIdxField);
                il.Emit(OpCodes.Stelem_I4);

                // dst[i*3 + 2] = (int)elem.shadowMapType;
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldloc, idxLocal);
                il.Emit(OpCodes.Ldc_I4_3);
                il.Emit(OpCodes.Mul);
                il.Emit(OpCodes.Ldc_I4_2);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Ldloc, elemLocal);
                il.Emit(OpCodes.Ldfld, mapTypeField);
                il.Emit(OpCodes.Stelem_I4);

                // ++i
                il.Emit(OpCodes.Ldloc, idxLocal);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stloc, idxLocal);

                il.MarkLabel(loopCheck);
                il.Emit(OpCodes.Ldloc, idxLocal);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Blt, loopBody);

                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ret);

                il.MarkLabel(failLabel);
                il.Emit(OpCodes.Ldc_I4_M1);
                il.Emit(OpCodes.Ret);

                return (Func<object, int, int[], int>)dm.CreateDelegate(typeof(Func<object, int, int[], int>));
            }
            catch
            {
                return null;
            }
        }

        internal static FieldInfo ValidateFixedFloatBuffer(
            Type ownerType,
            string fieldName,
            int minFloatCount,
            out FieldInfo fixedElemField)
        {
            fixedElemField = null;
            if (ownerType == null || string.IsNullOrEmpty(fieldName) || minFloatCount <= 0)
                return null;
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var field = ownerType.GetField(fieldName, instAny);
            if (field == null || !field.FieldType.IsValueType)
                return null;

            var attrs = Attribute.GetCustomAttributes(field, typeof(FixedBufferAttribute), false);
            FixedBufferAttribute fb = null;
            for (int i = 0; i < attrs.Length; ++i)
            {
                fb = attrs[i] as FixedBufferAttribute;
                if (fb != null) break;
            }
            if (fb == null || fb.ElementType != typeof(float) || fb.Length < minFloatCount)
                return null;

            var elem = field.FieldType.GetField("FixedElementField", instAny);
            if (elem == null || elem.FieldType != typeof(float))
                return null;

            try
            {
                if (Marshal.SizeOf(field.FieldType) < minFloatCount * sizeof(float))
                    return null;
            }
            catch
            {
                return null;
            }

            fixedElemField = elem;
            return field;
        }

        static Action<object, Vector4[]> CompileDirectionalSphereCascadeReader(Type mgrType)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var dirDataField = mgrType.GetField("m_DirectionalShadowData", instAny);
            if (dirDataField == null || !dirDataField.FieldType.IsValueType)
                return null;

            FieldInfo fixedElemField;
            var spheresField = ValidateFixedFloatBuffer(
                dirDataField.FieldType,
                "sphereCascades",
                StereoShadowCascadePlanner.MaxCascades * 4,
                out fixedElemField);
            if (spheresField == null || fixedElemField == null)
                return null;

            var vecType = typeof(Vector4);
            var fx = vecType.GetField("x", BindingFlags.Instance | BindingFlags.Public);
            var fy = vecType.GetField("y", BindingFlags.Instance | BindingFlags.Public);
            var fz = vecType.GetField("z", BindingFlags.Instance | BindingFlags.Public);
            var fw = vecType.GetField("w", BindingFlags.Instance | BindingFlags.Public);
            if (fx == null || fy == null || fz == null || fw == null)
                return null;

            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_ReadHdrpDirectionalSpheres",
                    typeof(void),
                    new[] { typeof(object), typeof(Vector4[]) },
                    typeof(HdrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                var pinnedFloat = il.DeclareLocal(typeof(float).MakeByRefType(), true);
                var vecFields = new[] { fx, fy, fz, fw };

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, mgrType);
                il.Emit(OpCodes.Ldflda, dirDataField);
                il.Emit(OpCodes.Ldflda, spheresField);
                il.Emit(OpCodes.Ldflda, fixedElemField);
                il.Emit(OpCodes.Stloc, pinnedFloat);

                for (int c = 0; c < StereoShadowCascadePlanner.MaxCascades; ++c)
                {
                    for (int comp = 0; comp < 4; ++comp)
                    {
                        int byteOffset = (c * 4 + comp) * 4;
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldc_I4, c);
                        il.Emit(OpCodes.Ldelema, vecType);
                        il.Emit(OpCodes.Ldloc, pinnedFloat);
                        il.Emit(OpCodes.Conv_U);
                        if (byteOffset != 0)
                        {
                            il.Emit(OpCodes.Ldc_I4, byteOffset);
                            il.Emit(OpCodes.Conv_U);
                            il.Emit(OpCodes.Add);
                        }
                        il.Emit(OpCodes.Ldind_R4);
                        il.Emit(OpCodes.Stfld, vecFields[comp]);
                    }
                }

                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Conv_U);
                il.Emit(OpCodes.Stloc, pinnedFloat);
                il.Emit(OpCodes.Ret);
                return (Action<object, Vector4[]>)dm.CreateDelegate(typeof(Action<object, Vector4[]>));
            }
            catch
            {
                return null;
            }
        }

        internal static Func<object, T> CompileFieldGetter<T>(Type ownerType, FieldInfo field)
        {
            if (ownerType == null || field == null) return null;
            try { return SrpReflection.BindFieldGetter<T>(field, false); }
            catch { return null; }
        }

        internal static Func<object, Camera> BindCameraAccessor(Type hdCamType)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var field = hdCamType.GetField("camera", instAny);
            if (field != null && field.FieldType == typeof(Camera))
                return HdrpShadowPassSuppressor.CompileFieldGetter<Camera>(hdCamType, field);

            var prop = hdCamType.GetProperty("camera", instAny);
            if (prop != null && prop.PropertyType == typeof(Camera))
            {
                try { return SrpReflection.BindGetter<Camera>(hdCamType, prop); }
                catch { return null; }
            }
            return null;
        }
    }

    internal static class HdrpShadowHookHelper<TCullingResults>
    {
        public static SrpVisibleLightIdentity.RefIndexedIntReader<TCullingResults> ReadVisibleLightId;

        public static bool BeforeRenderShadowsByVal(object __instance, TCullingResults __2, object __3)
        {
            return HdrpShadowPassSuppressor.BeforeRenderShadowsCore(__instance, ReadVisibleLightId, ref __2, __3);
        }

        public static bool BeforeRenderShadowsByRef(object __instance, ref TCullingResults __2, object __3)
        {
            return HdrpShadowPassSuppressor.BeforeRenderShadowsCore(__instance, ReadVisibleLightId, ref __2, __3);
        }

        public static void AfterRenderShadowsByVal(object __instance, TCullingResults __2, object __3, bool __runOriginal)
        {
            HdrpShadowPassSuppressor.AfterRenderShadowsCore(__instance, ReadVisibleLightId, ref __2, __3, __runOriginal);
        }

        public static void AfterRenderShadowsByRef(object __instance, ref TCullingResults __2, object __3, bool __runOriginal)
        {
            HdrpShadowPassSuppressor.AfterRenderShadowsCore(__instance, ReadVisibleLightId, ref __2, __3, __runOriginal);
        }

        public static void AfterPrepareGpuShadowDatasByVal(object __instance, TCullingResults __0, object __1)
        {
            HdrpShadowPassSuppressor.AfterPrepareGpuShadowDatasCore(__instance, ReadVisibleLightId, ref __0, __1);
        }

        public static void AfterPrepareGpuShadowDatasByRef(object __instance, ref TCullingResults __0, object __1)
        {
            HdrpShadowPassSuppressor.AfterPrepareGpuShadowDatasCore(__instance, ReadVisibleLightId, ref __0, __1);
        }
    }

    // Zero-allocation generic call-site interceptor for HDRenderPipeline.TryCull
    // (inside HDRenderPipeline.Render on HDRP 7, or inside HDRenderPipeline.PrepareAndCullCamera on HDRP 14).
    // Supports BOTH value-type HDCullingResults (HDRP 7 struct) AND reference-type pooled HDCullingResults (HDRP 14 class)
    // without aliasing pooled containers or double-releasing to m_CullingResultsPool.
    internal static class HdrpTryCullInterceptor<THdCamera, TContext, TSkyManager, TCullParams, TAsset, THdCullResults>
        where TContext : struct
        where TCullParams : struct
    {
        public delegate bool TryCullDelegate(
            Camera camera,
            THdCamera hdCamera,
            TContext renderContext,
            TSkyManager skyManager,
            TCullParams cullingParams,
            TAsset hdrp,
            ref THdCullResults cullingResults);

#pragma warning disable 0649
        public static TryCullDelegate Original;
        public static SrpCullContext<THdCullResults> ActiveContext;
        public static Action<THdCullResults, THdCullResults> CopyReused;
        public static Action<TSkyManager, THdCamera> UpdateSkySettings;
#pragma warning restore 0649

        public static bool Intercept(
            Camera camera,
            THdCamera hdCamera,
            TContext renderContext,
            TSkyManager skyManager,
            TCullParams cullingParams,
            TAsset hdrp,
            ref THdCullResults cullingResults)
        {
            var capture = ActiveContext;
            if (capture != null && capture.TryReuse(out var reused))
            {
                if (CopyReused != null &&
                    !ReferenceEquals(cullingResults, null) &&
                    !ReferenceEquals(reused, null))
                {
                    CopyReused(reused, cullingResults);
                }
                else
                {
                    cullingResults = reused;
                }
                if (UpdateSkySettings != null && !ReferenceEquals(skyManager, null))
                    UpdateSkySettings(skyManager, hdCamera);
                return true;
            }

            bool ok = Original(camera, hdCamera, renderContext, skyManager, cullingParams, hdrp, ref cullingResults);
            if (ok && capture != null) capture.Record(cullingResults);
            return ok;
        }
    }

    // REA-verified HDRP shared stereo culling bridge implementing ISrpCullResultsBridge.
    // Verified against:
    //   - Unity.RenderPipelines.HighDefinition.Runtime.dll (HDRP 7, Unity 2019.4):
    //       HDRenderPipeline.Render(ctx, Camera[]) calling TryCull(..., ref struct HDCullingResults)
    //       + XRSystem.SetCustomLayout / SetupFrame
    //   - Unity.RenderPipelines.HighDefinition.Runtime.dll (HDRP 14.0.12, Lethal Company):
    //       HDRenderPipeline.Render(ctx, List<Camera>) -> PrepareAndCullCamera(...) calling TryCull(..., ref class HDCullingResults)
    //       + UnityEngine.Experimental.Rendering.XRSystem.SetLayoutOverride / XRPass
    //
    // Enforces strict single-ScriptableRenderContext lifetime (never reuses stale native CullingResults
    // across separate Camera.Render() calls), copies reference-type HDCullingResults fields safely into
    // Eye 1's own pooled container (avoiding m_CullingResultsPool double-release), and protects
    // XRSystem custom layout / layout override callbacks from external null wipes.
    public sealed class HdrpCullResultsBridge : ISrpCullResultsBridge, IDisposable
    {
        static HdrpCullResultsBridge activeInstance;

        readonly ISrpHookBackend hookBackend;
        readonly object pipelineAsset;
        readonly MethodInfo renderMethod;
        readonly SrpXrLayout layout;
        readonly MethodInfo tryCullCallerMethod;
        readonly bool renderPatched;
        readonly bool tryCullCallerPatched;
        readonly bool setCustomLayoutPatched;
        readonly SrpCullHook hook;
        readonly Type interceptorType;
        SrpCullContext capture => hook.Context;

        bool valid;
        bool disposed;

        long setupFrameWipesBlocked;

        public bool IsValid => !disposed && valid && ReferenceEquals(activeInstance, this);
        public bool IsInRenderContext => IsValid && capture.InRender;
        public bool IsRightEyeBound => IsValid && capture.RightEyeBound;
        public bool HasXrCustomLayoutSupport => layout != null;
        public bool HasActiveCustomLayout => !disposed && layout != null && layout.Active;
        public bool UsesSeparateTryCullCaller => tryCullCallerMethod != null && !ReferenceEquals(tryCullCallerMethod, renderMethod);
        public long CullCallsSkipped => capture.CullCallsSkipped;
        public long CrossContextRefusals => capture.CrossContextRefusals;
        public long SetupFrameWipesBlocked => setupFrameWipesBlocked;

        public static HdrpCullResultsBridge TryInstall(
            object pipelineAsset,
            Action<string> logWarning = null,
            Type hdRenderPipelineTypeOverride = null,
            Type hdCameraTypeOverride = null,
            Type xrSystemTypeOverride = null,
            Type xrPassTypeOverride = null)
        {
            return TryInstallInternal(
                pipelineAsset,
                logWarning,
                null,
                hdRenderPipelineTypeOverride,
                hdCameraTypeOverride,
                xrSystemTypeOverride,
                xrPassTypeOverride);
        }

        internal static HdrpCullResultsBridge TryInstallInternal(
            object pipelineAsset,
            Action<string> logWarning = null,
            ISrpHookBackend hookBackendOverride = null,
            Type hdRenderPipelineTypeOverride = null,
            Type hdCameraTypeOverride = null,
            Type xrSystemTypeOverride = null,
            Type xrPassTypeOverride = null)
        {
            if (pipelineAsset == null) return null;
            if (activeInstance != null)
            {
                if (logWarning != null)
                    logWarning("HDRP cull bridge already installed; refusing duplicate install.");
                return null;
            }

            try
            {
                var asm = pipelineAsset.GetType().Assembly;
                Type hdrpType = hdRenderPipelineTypeOverride ??
                                asm.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline", false);
                Type hdCamType = hdCameraTypeOverride ??
                                 asm.GetType("UnityEngine.Rendering.HighDefinition.HDCamera", false);
                Type xrSystemType = xrSystemTypeOverride ??
                                    asm.GetType("UnityEngine.Rendering.HighDefinition.XRSystem", false) ??
                                    UnityPipelineAccess.FindLoadedType("UnityEngine.Experimental.Rendering.XRSystem");
                Type xrPassType = xrPassTypeOverride ??
                                  asm.GetType("UnityEngine.Rendering.HighDefinition.XRPass", false) ??
                                  UnityPipelineAccess.FindLoadedType("UnityEngine.Experimental.Rendering.XRPass");

                if (hdrpType == null || hdCamType == null || xrSystemType == null || xrPassType == null)
                    return null;

                var bridge = new HdrpCullResultsBridge(pipelineAsset, hookBackendOverride, hdrpType, hdCamType, xrSystemType, xrPassType);
                if (!bridge.IsValid)
                {
                    bridge.Dispose();
                    return null;
                }
                return bridge;
            }
            catch (Exception ex)
            {
                if (logWarning != null)
                    logWarning("HDRP cull bridge failed closed during install: " + ex.Message);
                return null;
            }
        }

        HdrpCullResultsBridge(
            object pipelineAsset,
            ISrpHookBackend hookBackendOverride,
            Type hdrpType,
            Type hdCamType,
            Type xrSystemType,
            Type xrPassType)
        {
            this.pipelineAsset = pipelineAsset;

            // Verify XRPass & HDCamera compatibility (REA-verified members required for multi-pass shared culling).
            const BindingFlags instAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            const BindingFlags statAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

            var cullingParamsProp = xrPassType.GetProperty("cullingParams", instAny);
            var singlePassProp = xrPassType.GetProperty("singlePassEnabled", instAny);
            var hdCamXrProp = hdCamType.GetProperty("xr", instAny);
            var hdCamGetter = HdrpShadowPassSuppressor.BindCameraAccessor(hdCamType);

            if (cullingParamsProp == null ||
                singlePassProp == null || singlePassProp.PropertyType != typeof(bool) ||
                hdCamXrProp == null || hdCamXrProp.PropertyType != xrPassType ||
                hdCamGetter == null)
                return;

            // Verify XRSystem custom layout API (HDRP 7 SetCustomLayout + SetupFrame, or SRP Core 14+ SetLayoutOverride).
            layout = SrpXrLayout.Bind(xrSystemType, xrPassType, instAny,
                allowCustom: FindSetupFrameMethod(xrSystemType, instAny) != null);
            if (layout == null) return;

            // Locate HDRenderPipeline.TryCull (7-arg static bool method ending in ref HDCullingResults).
            var tryCullMethod = FindTryCullMethod(hdrpType, hdCamType, statAny);
            if (tryCullMethod == null) return;

            var tcParams = tryCullMethod.GetParameters();
            Type contextType = tcParams[2].ParameterType;
            Type skyMgrType = tcParams[3].ParameterType;
            Type cullParamsType = tcParams[4].ParameterType;
            Type assetType = tcParams[5].ParameterType;
            Type hdCullResultsType = tcParams[6].ParameterType.GetElementType();

            if (!contextType.IsValueType || !cullParamsType.IsValueType || hdCullResultsType == null)
                return;

            // Prefer Render(ctx, List<Camera>) on HDRP 14 (where Render(ctx, Camera[]) only wraps into a List<Camera>),
            // falling back to Render(ctx, Camera[]) on HDRP 7.
            renderMethod = FindHdrpRenderMethod(hdrpType, contextType);
            if (renderMethod == null) return;

            // Locate the exact method calling TryCull: Render on HDRP 7, or PrepareAndCullCamera on HDRP 14.
            tryCullCallerMethod = FindTryCullCallerMethod(hdrpType, renderMethod, tryCullMethod, instAny);
            if (tryCullCallerMethod == null) return;

            Delegate copyReusedDelegate = null;
            if (!hdCullResultsType.IsValueType)
            {
                copyReusedDelegate = CompileReferenceCullResultsCopier(hdCullResultsType);
                if (copyReusedDelegate == null) return;
            }
            Delegate updateSkyDelegate = CompileOptionalUpdateSkySettings(skyMgrType, hdCamType);

            // Bind closed generic interceptor for HDRenderPipeline.TryCull (0 B steady-state).
            interceptorType = typeof(HdrpTryCullInterceptor<,,,,,>).MakeGenericType(
                hdCamType, contextType, skyMgrType, cullParamsType, assetType, hdCullResultsType);
            var delegateType = interceptorType.GetNestedType("TryCullDelegate").MakeGenericType(
                hdCamType, contextType, skyMgrType, cullParamsType, assetType, hdCullResultsType);
            var originalTryCullDelegate = Delegate.CreateDelegate(delegateType, tryCullMethod, false);
            if (originalTryCullDelegate == null) return;

            hookBackend = hookBackendOverride ?? new HarmonySrpHookBackend("dev.ugevr.srp.hdrp.cull." + Guid.NewGuid().ToString("N"));
            activeInstance = this;
            try
            {
                interceptorType.GetField("CopyReused").SetValue(null, copyReusedDelegate);
                interceptorType.GetField("UpdateSkySettings").SetValue(null, updateSkyDelegate);

                hook = new SrpCullHook(interceptorType, tryCullMethod, originalTryCullDelegate);
                var renderPrefix = typeof(HdrpCullResultsBridge).GetMethod("BeforeHdrpRender", BindingFlags.Static | BindingFlags.NonPublic);
                var renderTranspiler = typeof(HdrpCullResultsBridge).GetMethod("TranspileHdrpRenderTryCull", BindingFlags.Static | BindingFlags.NonPublic);
                var renderFinalizer = typeof(HdrpCullResultsBridge).GetMethod("AfterHdrpRender", BindingFlags.Static | BindingFlags.NonPublic);

                if (ReferenceEquals(tryCullCallerMethod, renderMethod))
                {
                    hookBackend.Patch(renderMethod, renderPrefix, null, renderTranspiler, renderFinalizer);
                    renderPatched = true;
                }
                else
                {
                    hookBackend.Patch(renderMethod, renderPrefix, null, null, renderFinalizer);
                    renderPatched = true;
                    hookBackend.Patch(tryCullCallerMethod, null, null, renderTranspiler, null);
                    tryCullCallerPatched = true;
                }

                if (!hook.Matched) return;

                // Patch XRSystem.SetCustomLayout / SetLayoutOverride so HDRP's SetupFrame/Initialize
                // null reset cannot wipe an actively installed UGEVR multi-pass layout callback.
                var layoutPrefix = typeof(HdrpCullResultsBridge).GetMethod("BeforeSetCustomLayout", BindingFlags.Static | BindingFlags.NonPublic);
                hookBackend.Patch(layout.Setter, layoutPrefix, null, null, null);
                setCustomLayoutPatched = true;

                valid = true;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        // Installs a custom XRSystem multi-pass layout callback (e.g. multipassId=0/1 sharing cullingPassId=0,
        // singlePassEnabled=false) protected from HDRP's SetupFrame/Initialize null reset.
        public bool TrySetCustomXrLayout(Delegate layoutCallback) => IsValid && layout.TrySet(layoutCallback);

        public void ClearCustomXrLayout() => layout?.Clear();

        public bool TryCaptureLeftEyeCull(ulong cullToken, int cullingMask, ref object capturedHandle)
            => IsValid && UnityPipelineAccess.IsCurrent(pipelineAsset) && capture.Capture(cullToken, ref capturedHandle);

        public bool TryBindRightEyeCull(ulong cullToken, object capturedHandle)
            => IsValid && UnityPipelineAccess.IsCurrent(pipelineAsset) && capture.Bind(cullToken, capturedHandle);

        public void RestoreRightEyeCull() => capture.Restore();

        public void ReleaseCullHandle(ref object capturedHandle) => capture.Release(ref capturedHandle);

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            valid = false;
            try { hook?.Dispose(); } catch { }
            try
            {
                if (interceptorType != null)
                {
                    interceptorType.GetField("CopyReused")?.SetValue(null, null);
                    interceptorType.GetField("UpdateSkySettings")?.SetValue(null, null);
                }
            }
            catch { }
            ClearCustomXrLayout();
            UnpatchAllSafe();
            if (ReferenceEquals(activeInstance, this))
                activeInstance = null;
        }

        static bool BeforeSetCustomLayout(object __0)
        {
            var inst = activeInstance;
            if (inst == null || inst.disposed || inst.layout.Mutating)
                return true;
            // HDRP 7's XRSystem.SetupFrame / SRP Core 14's XRSystem.Initialize can pass null.
            // Protect our actively installed custom stereo layout!
            if (__0 == null && inst.layout.Active)
            {
                ++inst.setupFrameWipesBlocked;
                return false;
            }
            return true;
        }

        static void BeforeHdrpRender()
        {
            var inst = activeInstance;
            if (inst != null && inst.IsValid) inst.capture.BeginRender();
        }

        static Exception AfterHdrpRender(Exception __exception)
        {
            var inst = activeInstance;
            if (inst != null) inst.capture.EndRender();
            return __exception;
        }

        static IEnumerable<CodeInstruction> TranspileHdrpRenderTryCull(IEnumerable<CodeInstruction> instructions)
            => activeInstance?.hook.Rewrite(instructions) ?? instructions;

        void UnpatchAllSafe()
        {
            if (hookBackend == null) return;
            try
            {
                if (tryCullCallerPatched && tryCullCallerMethod != null)
                    hookBackend.Unpatch(tryCullCallerMethod);
            }
            catch { }
            try
            {
                if (renderPatched && renderMethod != null)
                    hookBackend.Unpatch(renderMethod);
            }
            catch { }
            try
            {
                if (setCustomLayoutPatched)
                    hookBackend.Unpatch(layout.Setter);
            }
            catch { }
        }

        static MethodInfo FindHdrpRenderMethod(Type hdrpType, Type contextType)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var methods = hdrpType.GetMethods(flags);
            MethodInfo arrayOverload = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "Render" || m.ReturnType != typeof(void)) continue;
                var ps = m.GetParameters();
                if (ps.Length != 2 || ps[0].ParameterType != contextType) continue;
                if (ps[1].ParameterType.IsGenericType &&
                    ps[1].ParameterType.GetGenericTypeDefinition() == typeof(List<>) &&
                    ps[1].ParameterType.GetGenericArguments()[0] == typeof(Camera))
                    return m;
                if (ps[1].ParameterType == typeof(Camera[]))
                    arrayOverload = m;
            }
            return arrayOverload;
        }

        static MethodInfo FindTryCullCallerMethod(Type hdrpType, MethodInfo renderMethod, MethodInfo tryCullMethod, BindingFlags instAny)
        {
            if (HdrpMethodBodyScanner.ContainsCallTo(renderMethod, tryCullMethod))
                return renderMethod;

            var methods = hdrpType.GetMethods(instAny);
            MethodInfo found = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "PrepareAndCullCamera") continue;
                if (HdrpMethodBodyScanner.ContainsCallTo(m, tryCullMethod))
                {
                    if (found != null) return null;
                    found = m;
                }
            }
            return found;
        }

        internal static void CopyListContents<TItem>(List<TItem> src, ref List<TItem> dst)
        {
            if (src == null)
            {
                if (dst != null) dst.Clear();
                return;
            }
            if (dst == null || ReferenceEquals(dst, src))
                dst = new List<TItem>(src.Count);
            else
                dst.Clear();
            for (int i = 0; i < src.Count; ++i)
                dst.Add(src[i]);
        }

        static bool IsUnmanagedValueType(Type type, int depth = 0)
        {
            if (type == null || depth > 8) return false;
            if (type.IsPrimitive || type.IsEnum || type == typeof(IntPtr) || type == typeof(UIntPtr))
                return true;
            if (!type.IsValueType) return false;
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var fields = type.GetFields(instAny);
            for (int i = 0; i < fields.Length; ++i)
            {
                var ft = fields[i].FieldType;
                if (ft == type) continue;
                if (!IsUnmanagedValueType(ft, depth + 1))
                    return false;
            }
            return true;
        }

        static bool TryMatchGenericList(Type type, out Type elementType)
        {
            elementType = null;
            if (type == null || !type.IsGenericType || type.GetGenericTypeDefinition() != typeof(List<>))
                return false;
            elementType = type.GetGenericArguments()[0];
            return true;
        }

        static bool TryMatchSingleListWrapper(Type type, out FieldInfo innerListField, out Type elementType)
        {
            innerListField = null;
            elementType = null;
            if (type == null) return false;
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var fields = type.GetFields(instAny);
            if (fields.Length != 1) return false;
            if (!TryMatchGenericList(fields[0].FieldType, out elementType))
                return false;
            if (!type.IsValueType && type.GetConstructor(instAny, null, Type.EmptyTypes, null) == null)
                return false;
            innerListField = fields[0];
            return true;
        }

        static Delegate CompileReferenceCullResultsCopier(Type hdCullResultsType)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var fields = hdCullResultsType.GetFields(instAny);
            Type cullingResultsFieldType = null;
            for (int i = 0; i < fields.Length; ++i)
            {
                if (fields[i].Name == "cullingResults" && fields[i].FieldType.IsValueType)
                {
                    cullingResultsFieldType = fields[i].FieldType;
                    break;
                }
            }
            if (cullingResultsFieldType == null)
                return null;

            Type nullableCullingResultsType = typeof(Nullable<>).MakeGenericType(cullingResultsFieldType);
            var valueCopyFields = new List<FieldInfo>(fields.Length);
            var directListFields = new List<KeyValuePair<FieldInfo, Type>>();
            var wrapperListFields = new List<KeyValuePair<FieldInfo, FieldInfo>>();
            var wrapperElemTypes = new List<Type>();

            for (int i = 0; i < fields.Length; ++i)
            {
                var f = fields[i];
                if (f.FieldType == cullingResultsFieldType ||
                    f.FieldType == nullableCullingResultsType ||
                    IsUnmanagedValueType(f.FieldType))
                {
                    valueCopyFields.Add(f);
                    continue;
                }

                Type listElem;
                if (TryMatchGenericList(f.FieldType, out listElem))
                {
                    directListFields.Add(new KeyValuePair<FieldInfo, Type>(f, listElem));
                    continue;
                }

                FieldInfo innerListField;
                if (TryMatchSingleListWrapper(f.FieldType, out innerListField, out listElem))
                {
                    wrapperListFields.Add(new KeyValuePair<FieldInfo, FieldInfo>(f, innerListField));
                    wrapperElemTypes.Add(listElem);
                    continue;
                }

                // Refuse any pooled reference-type HDCullingResults layout carrying uncopyable mutable
                // reference state (such as DecalSystem.CullResult) rather than dropping decals or aliasing.
                return null;
            }
            if (valueCopyFields.Count == 0)
                return null;

            var copyListOpen = typeof(HdrpCullResultsBridge).GetMethod("CopyListContents", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (copyListOpen == null) return null;

            try
            {
                var actionType = typeof(Action<,>).MakeGenericType(hdCullResultsType, hdCullResultsType);
                var dm = new DynamicMethod(
                    "Ugevr_CopyHdrpClassCullResults",
                    typeof(void),
                    new[] { hdCullResultsType, hdCullResultsType },
                    typeof(HdrpCullResultsBridge).Module,
                    true);
                var il = dm.GetILGenerator();

                for (int i = 0; i < valueCopyFields.Count; ++i)
                {
                    var f = valueCopyFields[i];
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, f);
                    il.Emit(OpCodes.Stfld, f);
                }

                for (int i = 0; i < directListFields.Count; ++i)
                {
                    var f = directListFields[i].Key;
                    var copyClosed = copyListOpen.MakeGenericMethod(directListFields[i].Value);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, f);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldflda, f);
                    il.Emit(OpCodes.Call, copyClosed);
                }

                for (int i = 0; i < wrapperListFields.Count; ++i)
                {
                    var outerField = wrapperListFields[i].Key;
                    var innerField = wrapperListFields[i].Value;
                    var copyClosed = copyListOpen.MakeGenericMethod(wrapperElemTypes[i]);

                    if (outerField.FieldType.IsValueType)
                    {
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldflda, outerField);
                        il.Emit(OpCodes.Ldfld, innerField);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldflda, outerField);
                        il.Emit(OpCodes.Ldflda, innerField);
                        il.Emit(OpCodes.Call, copyClosed);
                    }
                    else
                    {
                        var srcWrapper = il.DeclareLocal(outerField.FieldType);
                        var dstWrapper = il.DeclareLocal(outerField.FieldType);
                        var srcNullLabel = il.DefineLabel();
                        var haveDstLabel = il.DefineLabel();
                        var doneLabel = il.DefineLabel();
                        var ctor = outerField.FieldType.GetConstructor(instAny, null, Type.EmptyTypes, null);

                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, outerField);
                        il.Emit(OpCodes.Stloc, srcWrapper);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldfld, outerField);
                        il.Emit(OpCodes.Stloc, dstWrapper);

                        il.Emit(OpCodes.Ldloc, srcWrapper);
                        il.Emit(OpCodes.Brfalse, srcNullLabel);

                        // Ensure dst owns an independent wrapper instance (never aliased to src).
                        il.Emit(OpCodes.Ldloc, dstWrapper);
                        il.Emit(OpCodes.Brfalse, haveDstLabel);
                        il.Emit(OpCodes.Ldloc, dstWrapper);
                        il.Emit(OpCodes.Ldloc, srcWrapper);
                        il.Emit(OpCodes.Bne_Un, doneLabel);

                        il.MarkLabel(haveDstLabel);
                        il.Emit(OpCodes.Newobj, ctor);
                        il.Emit(OpCodes.Stloc, dstWrapper);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldloc, dstWrapper);
                        il.Emit(OpCodes.Stfld, outerField);

                        il.MarkLabel(doneLabel);
                        il.Emit(OpCodes.Ldloc, srcWrapper);
                        il.Emit(OpCodes.Ldfld, innerField);
                        il.Emit(OpCodes.Ldloc, dstWrapper);
                        il.Emit(OpCodes.Ldflda, innerField);
                        il.Emit(OpCodes.Call, copyClosed);
                        var endFieldLabel = il.DefineLabel();
                        il.Emit(OpCodes.Br, endFieldLabel);

                        il.MarkLabel(srcNullLabel);
                        il.Emit(OpCodes.Ldloc, dstWrapper);
                        il.Emit(OpCodes.Brfalse, endFieldLabel);
                        il.Emit(OpCodes.Ldnull);
                        il.Emit(OpCodes.Ldloc, dstWrapper);
                        il.Emit(OpCodes.Ldflda, innerField);
                        il.Emit(OpCodes.Call, copyClosed);

                        il.MarkLabel(endFieldLabel);
                    }
                }

                il.Emit(OpCodes.Ret);
                return dm.CreateDelegate(actionType);
            }
            catch
            {
                return null;
            }
        }

        static Delegate CompileOptionalUpdateSkySettings(Type skyMgrType, Type hdCamType)
        {
            if (skyMgrType == null || hdCamType == null) return null;
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var method = skyMgrType.GetMethod("UpdateCurrentSkySettings", instAny, null, new[] { hdCamType }, null);
            if (method == null || method.ReturnType != typeof(void))
                return null;
            try
            {
                var actionType = typeof(Action<,>).MakeGenericType(skyMgrType, hdCamType);
                var dm = new DynamicMethod(
                    "Ugevr_UpdateHdrpSkySettings",
                    typeof(void),
                    new[] { skyMgrType, hdCamType },
                    typeof(HdrpCullResultsBridge).Module,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(method.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, method);
                il.Emit(OpCodes.Ret);
                return dm.CreateDelegate(actionType);
            }
            catch
            {
                return null;
            }
        }

        static MethodInfo FindTryCullMethod(Type hdrpType, Type hdCamType, BindingFlags flags)
        {
            var methods = hdrpType.GetMethods(flags);
            MethodInfo found = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "TryCull" || m.ReturnType != typeof(bool)) continue;
                var ps = m.GetParameters();
                if (ps.Length == 7 &&
                    ps[0].ParameterType == typeof(Camera) &&
                    ps[1].ParameterType == hdCamType &&
                    ps[6].ParameterType.IsByRef)
                {
                    if (found != null) return null;
                    found = m;
                }
            }
            return found;
        }

        static MethodInfo FindSetupFrameMethod(Type xrSystemType, BindingFlags flags)
        {
            var methods = xrSystemType.GetMethods(flags);
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "SetupFrame") continue;
                var ps = m.GetParameters();
                if (ps.Length >= 1 && ps[0].ParameterType == typeof(Camera[]))
                    return m;
            }
            return null;
        }
    }
}
