// Intentionally included with different definitions of UGEVR_ICALL.
// Order is the public symbol ID and fallback table layout. Append only.
// Method, fallback, dispatch, Unity resolution rule, forwarded arguments, C ABI parameters.

UGEVR_ICALL(ComponentGetTransform, componentGetTransform, ReadValue, ObjectResult(Component, get_transform),
    (component, outTransform), void* component, void** outTransform)
UGEVR_ICALL(ComponentGetGameObject, componentGetGameObject, ReadValue, ObjectResult(Component, get_gameObject),
    (component, outGameObject), void* component, void** outGameObject)

UGEVR_ICALL(BehaviourGetEnabled, behaviourGetEnabled, ReadValue, Member(Behaviour, get_enabled),
    (behaviour, outEnabled), void* behaviour, uint8_t* outEnabled)
UGEVR_ICALL(BehaviourSetEnabled, behaviourSetEnabled, SetEnabled, Member(Behaviour, set_enabled),
    (behaviour, enabled), void* behaviour, uint8_t enabled)
UGEVR_ICALL(BehaviourGetIsActiveAndEnabled, behaviourGetIsActiveAndEnabled, ReadValue, Member(Behaviour, get_isActiveAndEnabled),
    (behaviour, outActive), void* behaviour, uint8_t* outActive)

UGEVR_ICALL(CameraGetMain, cameraGetMain, ReadStaticObject, StaticObject(Camera, get_main),
    (outCamera), void** outCamera)
UGEVR_ICALL(CameraGetTargetTexture, cameraGetTargetTexture, ReadValue, ObjectResult(Camera, get_targetTexture),
    (camera, outTexture), void* camera, void** outTexture)
UGEVR_ICALL(CameraSetTargetTexture, cameraSetTargetTexture, SetTarget, Member(Camera, set_targetTexture),
    (camera, texture), void* camera, void* texture)
UGEVR_ICALL(CameraGetProjectionMatrix, cameraGetProjectionMatrix, InvokeStruct, Injected(Camera, get_projectionMatrix),
    (camera, outMatrix), void* camera, Il2CppMat4* outMatrix)
UGEVR_ICALL(CameraSetProjectionMatrix, cameraSetProjectionMatrix, InvokeStruct, Injected(Camera, set_projectionMatrix),
    (camera, matrix), void* camera, const Il2CppMat4* matrix)
UGEVR_ICALL(CameraResetProjectionMatrix, cameraResetProjectionMatrix, InvokeVoid, Member(Camera, ResetProjectionMatrix),
    (camera), void* camera)
UGEVR_ICALL(CameraGetWorldToCameraMatrix, cameraGetWorldToCameraMatrix, InvokeStruct, Injected(Camera, get_worldToCameraMatrix),
    (camera, outMatrix), void* camera, Il2CppMat4* outMatrix)
UGEVR_ICALL(CameraSetWorldToCameraMatrix, cameraSetWorldToCameraMatrix, InvokeStruct, Injected(Camera, set_worldToCameraMatrix),
    (camera, matrix), void* camera, const Il2CppMat4* matrix)
UGEVR_ICALL(CameraResetWorldToCameraMatrix, cameraResetWorldToCameraMatrix, InvokeVoid, Member(Camera, ResetWorldToCameraMatrix),
    (camera), void* camera)
UGEVR_ICALL(CameraGetCullingMatrix, cameraGetCullingMatrix, InvokeStruct, Injected(Camera, get_cullingMatrix),
    (camera, outMatrix), void* camera, Il2CppMat4* outMatrix)
UGEVR_ICALL(CameraSetCullingMatrix, cameraSetCullingMatrix, InvokeStruct, Injected(Camera, set_cullingMatrix),
    (camera, matrix), void* camera, const Il2CppMat4* matrix)
UGEVR_ICALL(CameraResetCullingMatrix, cameraResetCullingMatrix, InvokeVoid, Member(Camera, ResetCullingMatrix),
    (camera), void* camera)
UGEVR_ICALL(CameraGetRect, cameraGetRect, InvokeStruct, Injected(Camera, get_rect),
    (camera, outRect), void* camera, Il2CppRect* outRect)
UGEVR_ICALL(CameraSetRect, cameraSetRect, InvokeStruct, Injected(Camera, set_rect),
    (camera, rect), void* camera, const Il2CppRect* rect)
UGEVR_ICALL(CameraGetFieldOfView, cameraGetFieldOfView, ReadValue, Member(Camera, get_fieldOfView),
    (camera, outFov), void* camera, float* outFov)
UGEVR_ICALL(CameraSetFieldOfView, cameraSetFieldOfView, SetFov, Member(Camera, set_fieldOfView),
    (camera, fov), void* camera, float fov)
UGEVR_ICALL(CameraGetNearClipPlane, cameraGetNearClipPlane, ReadValue, Member(Camera, get_nearClipPlane),
    (camera, outNear), void* camera, float* outNear)
UGEVR_ICALL(CameraGetFarClipPlane, cameraGetFarClipPlane, ReadValue, Member(Camera, get_farClipPlane),
    (camera, outFar), void* camera, float* outFar)
UGEVR_ICALL(CameraGetCullingMask, cameraGetCullingMask, ReadValue, Member(Camera, get_cullingMask),
    (camera, outMask), void* camera, int32_t* outMask)
UGEVR_ICALL(CameraSetCullingMask, cameraSetCullingMask, InvokeVoid, Member(Camera, set_cullingMask),
    (camera, mask), void* camera, int32_t mask)
UGEVR_ICALL(CameraRender, cameraRender, InvokeVoid, Member(Camera, Render),
    (camera), void* camera)

UGEVR_ICALL(TransformGetPosition, transformGetPosition, InvokeStruct, Injected(Transform, get_position),
    (transform, outPosition), void* transform, Il2CppVec3* outPosition)
UGEVR_ICALL(TransformSetPosition, transformSetPosition, InvokeStruct, Injected(Transform, set_position),
    (transform, position), void* transform, const Il2CppVec3* position)
UGEVR_ICALL(TransformGetRotation, transformGetRotation, InvokeStruct, Injected(Transform, get_rotation),
    (transform, outRotation), void* transform, Il2CppQuat* outRotation)
UGEVR_ICALL(TransformSetRotation, transformSetRotation, InvokeStruct, Injected(Transform, set_rotation),
    (transform, rotation), void* transform, const Il2CppQuat* rotation)
UGEVR_ICALL(TransformGetLocalPosition, transformGetLocalPosition, InvokeStruct, Injected(Transform, get_localPosition),
    (transform, outPosition), void* transform, Il2CppVec3* outPosition)
UGEVR_ICALL(TransformSetLocalPosition, transformSetLocalPosition, InvokeStruct, Injected(Transform, set_localPosition),
    (transform, position), void* transform, const Il2CppVec3* position)
UGEVR_ICALL(TransformGetLocalRotation, transformGetLocalRotation, InvokeStruct, Injected(Transform, get_localRotation),
    (transform, outRotation), void* transform, Il2CppQuat* outRotation)
UGEVR_ICALL(TransformSetLocalRotation, transformSetLocalRotation, InvokeStruct, Injected(Transform, set_localRotation),
    (transform, rotation), void* transform, const Il2CppQuat* rotation)

UGEVR_ICALL(RenderTextureCreate, renderTextureCreate, ReadValue, Member(RenderTexture, Create),
    (renderTexture, outCreated), void* renderTexture, uint8_t* outCreated)
UGEVR_ICALL(RenderTextureRelease, renderTextureRelease, InvokeVoid, Member(RenderTexture, Release),
    (renderTexture), void* renderTexture)
UGEVR_ICALL(RenderTextureIsCreated, renderTextureIsCreated, ReadValue, Member(RenderTexture, IsCreated),
    (renderTexture, outCreated), void* renderTexture, uint8_t* outCreated)

UGEVR_ICALL(TextureGetNativeTexturePtr, textureGetNativeTexturePtr, ReadValue, Alias("Texture.GetNativeTexturePtr", "UnityEngine.Texture::GetNativeTexturePtr", "UnityEngine.RenderTexture::GetNativeTexturePtr"),
    (texture, outPtr), void* texture, void** outPtr)
UGEVR_ICALL(TextureGetWidth, textureGetWidth, ReadValue, Alias("Texture.get_width", "UnityEngine.RenderTexture::get_width", "UnityEngine.Texture::GetDataWidth"),
    (texture, outWidth), void* texture, int32_t* outWidth)
UGEVR_ICALL(TextureGetHeight, textureGetHeight, ReadValue, Alias("Texture.get_height", "UnityEngine.RenderTexture::get_height", "UnityEngine.Texture::GetDataHeight"),
    (texture, outHeight), void* texture, int32_t* outHeight)
