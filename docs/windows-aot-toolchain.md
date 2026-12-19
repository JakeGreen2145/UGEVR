# Windows x64 IL2CPP fixture prerequisites

Use Unity 2019.4.31f1 (bd5abf232a62) with Windows Build Support (IL2CPP). This fixture pins the non-development x64 variation, Visual Studio 2019 C++ tools and Windows SDK 10.0.16299.0. Supply the editor executable explicitly. The check reads files without launching Unity.

```powershell
.\scripts\Test-WindowsAotToolchain.ps1 -EditorPath "$env:LOCALAPPDATA\UGEVR\Tools\2019.4.31f1-AOT\Editor\Unity.exe"
```

The desktop editor had the conversion compiler but only Mono player variations. A private editor copy uses the matching windows-il2cpp module from the installed editor's modules.json. The package had a valid Unity Technologies ApS signature, matched the manifest checksum and had SHA-256 `1517C56DBCE4278886C44F1560EDDC4FF4AD43568A6E2CFCA97DFF1FFCF290BF`. All 956 module payload files matched after staging into the private WindowsStandaloneSupport directory. The original editor remains unchanged.

The read-only preflight pins six Unity files and checks compiler, linker, header and library availability. It accepted the staged copy with MSVC 14.29.30133 and refused the original editor at the missing WindowsPlayer.exe. The editor and module stay local. Only an actual AOT build and player receipt can establish retained camera access and teardown.
