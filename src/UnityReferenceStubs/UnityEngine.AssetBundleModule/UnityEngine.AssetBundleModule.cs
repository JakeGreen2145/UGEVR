// SPDX-License-Identifier: MIT
// Compile-time Unity API declarations used by UnityVRInjector.
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace UnityEngine
{
    public class AssetBundle : Object
    {
        public T LoadAsset<T>(string name) where T : Object => throw null;
        public static AssetBundle LoadFromMemory(byte[] binary) => throw null;
        public void Unload(bool unloadAllLoadedObjects) => throw null;
    }

}
