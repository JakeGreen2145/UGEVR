using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Ugevr
{
    // Zero-allocation generic adapter for HDRP's private struct buffers:
    //   - List<HDShadowData> m_ShadowDatas
    //   - HDDirectionalShadowData m_DirectionalShadowData
    //   - ComputeBuffer m_ShadowDataBuffer / m_DirectionalShadowDataBuffer
    // Instantiated once per pipeline at install time via MakeGenericType(hdShadowDataType, hdDirShadowDataType).
    internal abstract class HdrpShadowBufferAdapter
    {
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

        public abstract bool HasPendingCpuRestore { get; }
        public abstract bool HasEye0Snapshot { get; }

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
            var getList = SrpReflection.TryBindFieldGetter<List<TShadowData>>(shadowDatasField);
            var readDir = CompileDirDataReader(mgrType, dirDataField);
            var writeDir = CompileDirDataWriter(mgrType, dirDataField);
            var shiftShadow = CompileShadowDataShifter();
            var shiftDir = CompileDirectionalDataShifter();
            var shadowUploader = CompileUploader<ShadowBufferUploader>(shadowBufField,
                FindGenericSetDataListMethod(shadowBufField.FieldType, typeof(TShadowData)));
            var dirUploader = CompileUploader<DirBufferUploader>(dirBufField,
                dirBufField.FieldType.GetMethod("SetData", BindingFlags.Instance | BindingFlags.Public,
                    null, new[] { typeof(Array) }, null));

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
            return SrpReflection.TryCompile<DirDataReader>("Ugevr_ReadHdrpDirData", il =>
            {
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, mgrType);
                il.Emit(OpCodes.Ldfld, dirDataField);
                il.Emit(OpCodes.Stobj, typeof(TDirectionalData));
            });
        }

        static DirDataWriter CompileDirDataWriter(Type mgrType, FieldInfo dirDataField)
        {
            return SrpReflection.TryCompile<DirDataWriter>("Ugevr_WriteHdrpDirData", il =>
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, mgrType);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldobj, typeof(TDirectionalData));
                il.Emit(OpCodes.Stfld, dirDataField);
            });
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

            var helper = typeof(HdrpShadowBufferAdapter).GetMethod(
                "ShiftShadowDataCore", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (helper == null) return null;

            return SrpReflection.TryCompile<ShadowDataShifter>("Ugevr_ShiftHdrpShadowData", il =>
            {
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
            });
        }

        static DirectionalDataShifter CompileDirectionalDataShifter()
        {
            FieldInfo fixedElemField;
            var spheresField = HdrpShadowBufferAdapter.ValidateFixedFloatBuffer(
                typeof(TDirectionalData),
                "sphereCascades",
                StereoShadowCascadePlanner.MaxCascades * 4,
                out fixedElemField);
            if (spheresField == null || fixedElemField == null)
                return null;

            var helper = typeof(HdrpShadowBufferAdapter).GetMethod(
                "ShiftFixedSphereCascadesCore", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (helper == null) return null;

            return SrpReflection.TryCompile<DirectionalDataShifter>("Ugevr_ShiftHdrpDirSpheres", il =>
            {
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
            });
        }

        static T CompileUploader<T>(FieldInfo buffer, MethodInfo setData) where T : Delegate
        {
            if (setData == null) return null;
            return SrpReflection.TryCompile<T>("Upload_" + buffer.Name, il =>
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, buffer.DeclaringType);
                il.Emit(OpCodes.Ldfld, buffer);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Callvirt, setData);
            });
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
}
