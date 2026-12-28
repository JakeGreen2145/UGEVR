// Intentionally included with different definitions of UGEVR_ICALL.
// Order is the public symbol ID and fallback table layout. Append only.
// Method, fallback, Unity resolution rule, forwarded arguments, C ABI parameters.

UGEVR_ICALL(ComponentGetTransform, componentGetTransform, ObjectResult(Component, get_transform),
    (component, outTransform), void* component, void** outTransform)
UGEVR_ICALL(ComponentGetGameObject, componentGetGameObject, ObjectResult(Component, get_gameObject),
    (component, outGameObject), void* component, void** outGameObject)

UGEVR_ICALL(BehaviourGetEnabled, behaviourGetEnabled, Member(Behaviour, get_enabled),
    (behaviour, outEnabled), void* behaviour, uint8_t* outEnabled)
UGEVR_ICALL(BehaviourSetEnabled, behaviourSetEnabled, Member(Behaviour, set_enabled),
    (behaviour, enabled), void* behaviour, uint8_t enabled)
UGEVR_ICALL(BehaviourGetIsActiveAndEnabled, behaviourGetIsActiveAndEnabled, Member(Behaviour, get_isActiveAndEnabled),
    (behaviour, outActive), void* behaviour, uint8_t* outActive)

UGEVR_ICALL(CameraGetMain, cameraGetMain, StaticObject(Camera, get_main),
    (outCamera), void** outCamera)
UGEVR_ICALL(CameraGetTargetTexture, cameraGetTargetTexture, ObjectResult(Camera, get_targetTexture),
    (camera, outTexture), void* camera, void** outTexture)
UGEVR_ICALL(CameraSetTargetTexture, cameraSetTargetTexture, Member(Camera, set_targetTexture),
    (camera, texture), void* camera, void* texture)
UGEVR_ICALL(CameraGetProjectionMatrix, cameraGetProjectionMatrix, Injected(Camera, get_projectionMatrix),
    (camera, outMatrix), void* camera, Il2CppMat4* outMatrix)
UGEVR_ICALL(CameraSetProjectionMatrix, cameraSetProjectionMatrix, Injected(Camera, set_projectionMatrix),
    (camera, matrix), void* camera, const Il2CppMat4* matrix)
UGEVR_ICALL(CameraResetProjectionMatrix, cameraResetProjectionMatrix, Member(Camera, ResetProjectionMatrix),
    (camera), void* camera)
UGEVR_ICALL(CameraGetWorldToCameraMatrix, cameraGetWorldToCameraMatrix, Injected(Camera, get_worldToCameraMatrix),
    (camera, outMatrix), void* camera, Il2CppMat4* outMatrix)
UGEVR_ICALL(CameraSetWorldToCameraMatrix, cameraSetWorldToCameraMatrix, Injected(Camera, set_worldToCameraMatrix),
    (camera, matrix), void* camera, const Il2CppMat4* matrix)
UGEVR_ICALL(CameraResetWorldToCameraMatrix, cameraResetWorldToCameraMatrix, Member(Camera, ResetWorldToCameraMatrix),
    (camera), void* camera)
UGEVR_ICALL(CameraGetCullingMatrix, cameraGetCullingMatrix, Injected(Camera, get_cullingMatrix),
    (camera, outMatrix), void* camera, Il2CppMat4* outMatrix)
UGEVR_ICALL(CameraSetCullingMatrix, cameraSetCullingMatrix, Injected(Camera, set_cullingMatrix),
    (camera, matrix), void* camera, const Il2CppMat4* matrix)
UGEVR_ICALL(CameraResetCullingMatrix, cameraResetCullingMatrix, Member(Camera, ResetCullingMatrix),
    (camera), void* camera)
UGEVR_ICALL(CameraGetRect, cameraGetRect, Injected(Camera, get_rect),
    (camera, outRect), void* camera, Il2CppRect* outRect)
UGEVR_ICALL(CameraSetRect, cameraSetRect, Injected(Camera, set_rect),
    (camera, rect), void* camera, const Il2CppRect* rect)
UGEVR_ICALL(CameraGetFieldOfView, cameraGetFieldOfView, Member(Camera, get_fieldOfView),
    (camera, outFov), void* camera, float* outFov)
UGEVR_ICALL(CameraSetFieldOfView, cameraSetFieldOfView, Member(Camera, set_fieldOfView),
    (camera, fov), void* camera, float fov)
UGEVR_ICALL(CameraGetNearClipPlane, cameraGetNearClipPlane, Member(Camera, get_nearClipPlane),
    (camera, outNear), void* camera, float* outNear)
UGEVR_ICALL(CameraGetFarClipPlane, cameraGetFarClipPlane, Member(Camera, get_farClipPlane),
    (camera, outFar), void* camera, float* outFar)
UGEVR_ICALL(CameraGetCullingMask, cameraGetCullingMask, Member(Camera, get_cullingMask),
    (camera, outMask), void* camera, int32_t* outMask)
UGEVR_ICALL(CameraSetCullingMask, cameraSetCullingMask, Member(Camera, set_cullingMask),
    (camera, mask), void* camera, int32_t mask)
UGEVR_ICALL(CameraRender, cameraRender, Member(Camera, Render),
    (camera), void* camera)

UGEVR_ICALL(TransformGetPosition, transformGetPosition, Injected(Transform, get_position),
    (transform, outPosition), void* transform, Il2CppVec3* outPosition)
UGEVR_ICALL(TransformSetPosition, transformSetPosition, Injected(Transform, set_position),
    (transform, position), void* transform, const Il2CppVec3* position)
UGEVR_ICALL(TransformGetRotation, transformGetRotation, Injected(Transform, get_rotation),
    (transform, outRotation), void* transform, Il2CppQuat* outRotation)
UGEVR_ICALL(TransformSetRotation, transformSetRotation, Injected(Transform, set_rotation),
    (transform, rotation), void* transform, const Il2CppQuat* rotation)
UGEVR_ICALL(TransformGetLocalPosition, transformGetLocalPosition, Injected(Transform, get_localPosition),
    (transform, outPosition), void* transform, Il2CppVec3* outPosition)
UGEVR_ICALL(TransformSetLocalPosition, transformSetLocalPosition, Injected(Transform, set_localPosition),
    (transform, position), void* transform, const Il2CppVec3* position)
UGEVR_ICALL(TransformGetLocalRotation, transformGetLocalRotation, Injected(Transform, get_localRotation),
    (transform, outRotation), void* transform, Il2CppQuat* outRotation)
UGEVR_ICALL(TransformSetLocalRotation, transformSetLocalRotation, Injected(Transform, set_localRotation),
    (transform, rotation), void* transform, const Il2CppQuat* rotation)

UGEVR_ICALL(RenderTextureCreate, renderTextureCreate, Member(RenderTexture, Create),
    (renderTexture, outCreated), void* renderTexture, uint8_t* outCreated)
UGEVR_ICALL(RenderTextureRelease, renderTextureRelease, Member(RenderTexture, Release),
    (renderTexture), void* renderTexture)
UGEVR_ICALL(RenderTextureIsCreated, renderTextureIsCreated, Member(RenderTexture, IsCreated),
    (renderTexture, outCreated), void* renderTexture, uint8_t* outCreated)

UGEVR_ICALL(TextureGetNativeTexturePtr, textureGetNativeTexturePtr, Alias("Texture.GetNativeTexturePtr", "UnityEngine.Texture::GetNativeTexturePtr", "UnityEngine.RenderTexture::GetNativeTexturePtr"),
    (texture, outPtr), void* texture, void** outPtr)
UGEVR_ICALL(TextureGetWidth, textureGetWidth, Alias("Texture.get_width", "UnityEngine.RenderTexture::get_width", "UnityEngine.Texture::GetDataWidth"),
    (texture, outWidth), void* texture, int32_t* outWidth)
UGEVR_ICALL(TextureGetHeight, textureGetHeight, Alias("Texture.get_height", "UnityEngine.RenderTexture::get_height", "UnityEngine.Texture::GetDataHeight"),
    (texture, outHeight), void* texture, int32_t* outHeight)
