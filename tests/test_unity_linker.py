"""Synthetic managed references for the source-build linker utility."""
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET
from xml.sax.saxutils import escape


ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / 'scripts/UnityLinker'
CORE = '''
namespace UnityEngine {
    public class Unused {}
    public class Log { public static void Write() {} }
    public struct Matrix4x4 {}
    public class Texture { public System.IntPtr GetNativeTexturePtr() => default; }
    public class RenderTexture : Texture {}
    public class Camera {
        public void Render() {}
        public void CopyFrom(Camera source) {}
        public RenderTexture targetTexture { set {} }
        public Matrix4x4 projectionMatrix { set {} }
    }
    public static class GL { public static void IssuePluginEvent(System.IntPtr fn, int id) {} }
}
'''
INJECTOR = '''
using UnityEngine;
public class Renderer {
    public void Eye(Camera camera, Camera source, RenderTexture eye) {
        camera.CopyFrom(source);
        camera.targetTexture = eye;
        camera.projectionMatrix = default;
        camera.Render();
        GL.IssuePluginEvent(eye.GetNativeTexturePtr(), 1);
    }
}
'''


def build(folder, name, code, reference=None):
    folder.mkdir()
    dependency = ''
    if reference:
        dependency = (f'<ItemGroup><Reference Include="{reference.stem}">'
                      f'<HintPath>{escape(reference.as_posix())}</HintPath></Reference></ItemGroup>')
    (folder / 'Fixture.csproj').write_text(f'''<Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>{name}</AssemblyName>
      </PropertyGroup>{dependency}</Project>''', encoding='utf-8')
    (folder / 'Source.cs').write_text(code, encoding='utf-8')
    subprocess.run(['dotnet', 'build', '-c', 'Release', '--nologo', '-v:q'], cwd=folder,
                   check=True, timeout=60)
    return folder / 'bin/Release/net10.0' / (name + '.dll')


class UnityLinker(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        if not (ROOT / 'vendor/BepInEx/BepInEx/core/Mono.Cecil.dll').exists():
            raise unittest.SkipTest('Run scripts/Fetch-Dependencies.ps1 to restore Mono.Cecil')
        temp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(temp.cleanup)
        root = Path(temp.name)
        subprocess.run(['dotnet', 'build', str(PROJECT), '-c', 'Release', '--artifacts-path',
                        str(root / 'tool'), '-v:q'], check=True, timeout=60)
        cls.tool = root / 'tool/bin/UnityLinker/release/UnityLinker.dll'
        cls.loader = root / 'loader'
        cls.loader.mkdir()
        cls.full = root / 'full'
        cls.stripped = root / 'stripped'
        module = 'UnityEngine.CoreModule'
        core = build(root / 'core', module, CORE)
        cls.injector = build(root / 'injector', 'UnityVRInjector', INJECTOR, core)
        # The loader was compiled against a monolithic UnityEngine.dll.
        original = build(root / 'old', 'UnityEngine', CORE)
        loader = build(root / 'bep', 'BepInEx', 'public class Loader { public void Run() => UnityEngine.Log.Write(); }',
                       original)
        shutil.copy(loader, cls.loader)
        for name in ['BepInEx.Preloader', '0Harmony']:
            shutil.copy(build(root / name, name, 'public class Placeholder {}'), cls.loader)
        facade = build(root / 'forward', 'UnityEngine',
                       '[assembly:System.Runtime.CompilerServices.TypeForwardedTo(typeof(UnityEngine.Log))]', core)
        stripped = build(root / 'partial', module, CORE
                         .replace('void Render()', 'void Render(int mode)')
                         .replace('System.IntPtr fn, ', '')
                         .replace('public System.IntPtr', 'public static System.IntPtr')
                         .replace('public static void Write()', 'private static void Write()'))
        for directory, assembly in [(cls.full, core), (cls.stripped, stripped)]:
            directory.mkdir()
            shutil.copy(assembly, directory)
            shutil.copy(facade, directory)

    def run_tool(self, managed, output=None, expected=0):
        args = ['dotnet', self.tool, 'generate' if output else 'check', managed,
                self.injector, self.loader]
        result = subprocess.run(args + ([output] if output else []), capture_output=True,
                                text=True, timeout=20)
        self.assertEqual(result.returncode, expected, result.stderr + result.stdout)
        return json.loads(result.stdout) if expected != 1 else None

    def test_manifest_uses_defining_assembly_and_preserves_loader_dependencies(self):
        self.assertEqual(self.run_tool(self.full)['missing'], [])
        output = self.full.parent / 'link.xml'
        result = self.run_tool(self.full, output)
        self.assertGreater(result['references']['BepInEx'], 0)
        root = ET.parse(output).getroot()
        self.assertEqual(root.tag, 'linker')
        self.assertEqual([a.get('fullname') for a in root], ['UnityEngine.CoreModule'])
        types = root.findall('assembly/type')
        self.assertEqual([t.get('fullname') for t in types], [
            'UnityEngine.' + t for t in ['Camera', 'GL', 'Log', 'Matrix4x4', 'RenderTexture', 'Texture']])
        self.assertTrue(all(t.get('preserve') == 'all' for t in types))
        output.write_text('existing project rules')
        self.run_tool(self.full, output, expected=1)
        self.assertEqual(output.read_text(), 'existing project rules')

    def test_wrong_signatures_and_inaccessible_loader_call_block_generation(self):
        missing = self.run_tool(self.stripped, expected=2)['missing']
        self.assertEqual(len(missing), 4)
        for signature in ['Camera::Render()', 'GL::IssuePluginEvent(System.IntPtr,System.Int32)',
                          'Texture::GetNativeTexturePtr()', 'Log::Write()']:
            self.assertTrue(any(signature in entry for entry in missing), signature)
        output = self.stripped.parent / 'blocked.xml'
        self.assertEqual(self.run_tool(self.stripped, output, expected=2)['missing'], missing)
        self.assertFalse(output.exists())
