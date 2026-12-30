"""Real offline inspection CLI. Fixtures are generated PE/metadata, never games."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile
import time
import unittest
import zipfile

ROOT=Path(__file__).resolve().parents[1]
CLI=ROOT/'controller/UGEVR.Controller/bin/Release/net10.0/UGEVR.Controller.dll'
POWERSHELL=Path(os.environ.get('UGEVR_TEST_PWSH') or shutil.which('pwsh') or
                Path.home()/'.cache/codex-runtimes/codex-primary-runtime/dependencies/native/powershell/pwsh.exe')

def native(machine=0x8664,exports=(),version=None,dll=False):
    """Minimal valid data-only PE fixture, with export names and optional RT_VERSION.
    Export addresses are backed bytes, not callable game implementations.
    """
    b=bytearray(0x2200);b[:2]=b'MZ';struct.pack_into('<I',b,60,0x80);b[0x80:0x84]=b'PE\0\0'
    plus=machine!=0x14c;optional=240 if plus else 224
    struct.pack_into('<HHIIIHH',b,0x84,machine,1,0,0,0,optional,0x22|(0x2000 if dll else 0))
    o=0x98;struct.pack_into('<H',b,o,0x20b if plus else 0x10b)
    struct.pack_into('<I',b,o+16,0x1000);struct.pack_into('<II',b,o+32,0x1000,0x200)
    struct.pack_into('<II',b,o+56,0x4000,0x200);struct.pack_into('<H',b,o+68,3)
    struct.pack_into('<I',b,o+(108 if plus else 92),16);directories=o+(112 if plus else 96)
    section=o+optional;b[section:section+8]=b'.rdata\0\0'
    struct.pack_into('<IIII',b,section+8,0x2000,0x1000,0x2000,0x200);struct.pack_into('<I',b,section+36,0x60000040)
    def at(rva):return rva-0x1000+0x200
    if exports:
        struct.pack_into('<II',b,directories,0x1100,0x700)
        struct.pack_into('<IIIIII',b,at(0x1100)+16,1,len(exports),len(exports),0x1180,0x1200,0x1280)
        cursor=0x1300
        for i,name in enumerate(exports):
            struct.pack_into('<I',b,at(0x1180)+4*i,0x1000+i)
            struct.pack_into('<I',b,at(0x1200)+4*i,cursor);struct.pack_into('<H',b,at(0x1280)+2*i,i)
            data=name.encode()+b'\0';b[at(cursor):at(cursor)+len(data)]=data;cursor+=len(data)
    if version:
        struct.pack_into('<II',b,directories+16,0x1800,0x200)
        for offset,name,next_offset in [(0,16,0x20),(0x20,1,0x40)]:
            struct.pack_into('<H',b,at(0x1800)+offset+14,1)
            struct.pack_into('<II',b,at(0x1800)+offset+16,name,0x80000000|next_offset)
        struct.pack_into('<H',b,at(0x1840)+14,1);struct.pack_into('<II',b,at(0x1840)+16,0x409,0x60)
        struct.pack_into('<IIII',b,at(0x1860),0x1900,92,0,0)
        v=at(0x1900);struct.pack_into('<HHH',b,v,92,52,0);key='VS_VERSION_INFO\0'.encode('utf-16le');b[v+6:v+6+len(key)]=key
        major,minor,patch,revision=version;ms=major<<16|minor;ls=patch<<16|revision
        struct.pack_into('<13I',b,v+40,0xfeef04bd,0x10000,ms,ls,ms,ls,0,0,0,0,0,0,0)
    return bytes(b)

def write(path,data):path.parent.mkdir(parents=True,exist_ok=True);path.write_bytes(data)

def dual_runtime_player_pe(*, dll=False, version=(2021, 3, 12, 0), pdb=None,
                           with_import=True, truncated_debug_pointer=False, exports=('UnityMain', 'UnityMain2')):
    """Data-only x64 fixture with RSDS, and an EXE import or DLL exports."""
    image = bytearray(native(exports=exports if dll else (), version=version, dll=dll))
    directories = 0x98 + 112

    def raw(rva):
        return rva - 0x1000 + 0x200

    if not dll and with_import:
        struct.pack_into('<II', image, directories + 8, 0x1600, 40)
        struct.pack_into('<IIIII', image, raw(0x1600), 0x1640, 0, 0, 0x1680, 0x1660)
        struct.pack_into('<QQ', image, raw(0x1640), 0x16a0, 0)
        struct.pack_into('<QQ', image, raw(0x1660), 0x16a0, 0)
        module = b'UnityPlayer.dll\0'
        symbol = b'\0\0UnityMain2\0'
        image[raw(0x1680):raw(0x1680) + len(module)] = module
        image[raw(0x16a0):raw(0x16a0) + len(symbol)] = symbol
        struct.pack_into('<II', image, directories + 12 * 8, 0x1660, 16)

    if pdb is None:
        pdb = 'UnityPlayer_Win64_player_il2cpp_x64.pdb' if dll else 'WindowsPlayer_player_Master_il2cpp_x64.pdb'
    codeview = b'RSDS' + bytes(range(1, 17)) + struct.pack('<I', 1) + pdb.encode('ascii') + b'\0'
    struct.pack_into('<II', image, directories + 6 * 8, 0x1a00, 28)
    debug_pointer = len(image) - 4 if truncated_debug_pointer else raw(0x1b00)
    struct.pack_into('<IIHHIIII', image, raw(0x1a00), 0, 0, 0, 0, 2, len(codeview), 0x1b00, debug_pointer)
    image[raw(0x1b00):raw(0x1b00) + len(codeview)] = codeview
    return image

WRAPPERS = """
namespace UnityEngine {
    public class Camera {
        public void Render() {}
        public static Camera main { get { return null; } }
        public RenderTexture targetTexture { set {} }
        public Matrix4x4 projectionMatrix { set {} }
    }
    public class RenderTexture {}
    public struct Matrix4x4 {}
    public class Object {
        public static bool operator ==(Object left, Object right) { return ReferenceEquals(left, right); }
        public static bool operator !=(Object left, Object right) { return !ReferenceEquals(left, right); }
        public override bool Equals(object other) { return ReferenceEquals(this, other); }
        public override int GetHashCode() { return base.GetHashCode(); }
    }
}
"""
SCHEDULER = """
namespace UnityEngine {
    public static class Graphics {
        public static void ExecuteCommandBuffer(Rendering.CommandBuffer buffer) {}
    }
    namespace Rendering {
        public class CommandBuffer {
            public void IssuePluginEventAndData(System.IntPtr callback, int id, System.IntPtr data) {}
        }
    }
}
"""
WRONG_SIGNATURES = (WRAPPERS.replace('void Render()', 'void Render(int mode)')
                   .replace('static Camera main', 'static Object main')
                   .replace('Object left, Object right', 'Object left, int right')
                   .replace('class RenderTexture', 'struct RenderTexture')
                   .replace('struct Matrix4x4', 'class Matrix4x4'))
WRAPPER_KEYS = ('camera_render', 'camera_main', 'object_equality')
SETTER_KEYS = ('camera_set_target_texture', 'camera_set_projection_matrix')
CAMERA_WITHOUT_RENDER = WRAPPERS.replace('public void Render() {}', '''public void CopyFrom(Camera other) {}
        public void RenderWithShader(Shader shader, string replacementTag) {}''').replace(
    'public struct Matrix4x4 {}', 'public struct Matrix4x4 {}\n    public class Shader {}')
CAMERA_WITHOUT_TARGET_SETTER = WRAPPERS.replace('public RenderTexture targetTexture { set {} }',
                                               'public RenderTexture targetTexture { get { return null; } }')

LEGACY_RENDER_BRIDGE = '''
namespace UnityEngine {
    public class GL {
        public static void IssuePluginEvent(int id) {}
        public static void IssuePluginEvent(System.IntPtr callback, int id) {}
    }
    public class Texture {
        public System.IntPtr GetNativeTexturePtr() { return System.IntPtr.Zero; }
    }
}
'''

def build_managed(directory,name,version,info,code):
    directory.mkdir()
    (directory/'fixture.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>{name}</AssemblyName><FileVersion>{version}</FileVersion><InformationalVersion>{info}</InformationalVersion><IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion></PropertyGroup></Project>')
    (directory/'Fixture.cs').write_text(code)
    p=subprocess.run(['dotnet','build',str(directory/'fixture.csproj'),'-c','Release','--nologo'],capture_output=True,text=True,timeout=40)
    if p.returncode:raise AssertionError(p.stdout+p.stderr)
    return directory/'bin/Release/net10.0'/f'{name}.dll'

class Inspect(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.generated=tempfile.TemporaryDirectory(prefix='ugevr-inspect-metadata-');base=Path(cls.generated.name)
        cls.managed={}
        definitions=[('core','UnityEngine.CoreModule','2021.3.12.0','2021.3.12f1','public class EngineMarker {}'),
                     ('wrappers','UnityEngine.CoreModule','2021.3.12.0','2021.3.12f1',WRAPPERS + SCHEDULER),
                     ('no-render','UnityEngine.CoreModule','2021.3.12.0','2021.3.12f1',CAMERA_WITHOUT_RENDER),
                     ('no-target-setter','UnityEngine.CoreModule','2021.3.12.0','2021.3.12f1',CAMERA_WITHOUT_TARGET_SETTER),
                     ('wrong-projection-setter','UnityEngine.CoreModule','2021.3.12.0','2021.3.12f1',
                      WRAPPERS.replace('struct Matrix4x4', 'class Matrix4x4')),
                     ('old-mono','UnityEngine','5.1.0.0','5.1.0f1',CAMERA_WITHOUT_TARGET_SETTER),
                     ('mono53-no-target-setter','UnityEngine','5.3.0.0','5.3.0f1',CAMERA_WITHOUT_TARGET_SETTER),
                     ('wrong-camera','UnityEngine.CoreModule','2021.3.12.0','2021.3.12f1',CAMERA_WITHOUT_RENDER
                        .replace('Camera other', 'Object other').replace('class RenderTexture', 'struct RenderTexture')
                        .replace('struct Matrix4x4', 'class Matrix4x4')),
                     ('wrong-signatures','UnityEngine.CoreModule','2021.3.12.0','2021.3.12f1',WRONG_SIGNATURES + SCHEDULER
                        .replace('Rendering.CommandBuffer buffer', 'Object buffer').replace('int id', 'long id')),
                     ('legacy','UnityEngine.CoreModule','2021.3.12.0','2021.3.12f1',WRAPPERS),
                     ('conflict','UnityEngine','2022.3.1.0','2022.3.1f1','public class OtherEngineMarker {}'),
                     ('pipeline','Unity.RenderPipelines.Universal.Runtime','12.1.0.0','12.1.0','public class PipelineMarker {}'),
                     ('v6','BepInEx.Unity.IL2CPP','6.0.0.0','6.0.0','public class LoaderMarker {}'),
                     ('unhollower','BepInEx.IL2CPP','6.0.0.0','6.0.0','public class LoaderMarker {}'),
                     ('bep','BepInEx','5.4.0.0','5.4.0','public class LoaderMarker {}'),
                     ('injector','UnityVRInjector','1.0.0.0','1.0.0','public class InjectorMarker {}'),
                     ('melon','MelonLoader','1.0.0.0','1.0.0','public class OtherLoaderMarker {}')]
        for folder,name,version,info,code in definitions:
            cls.managed[folder]=build_managed(base/folder,name,version,info,code)
        directory=base/'reference';directory.mkdir()
        hint=cls.managed['pipeline'].as_posix()
        (directory/'fixture.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>RetainedReference</AssemblyName></PropertyGroup><ItemGroup><Reference Include="Unity.RenderPipelines.Universal.Runtime"><HintPath>{hint}</HintPath></Reference></ItemGroup></Project>')
        (directory/'Fixture.cs').write_text('public class Consumer { public PipelineMarker Value = new PipelineMarker(); }')
        result=subprocess.run(['dotnet','build',str(directory/'fixture.csproj'),'-c','Release','--nologo'],capture_output=True,text=True,timeout=40)
        if result.returncode:raise AssertionError(result.stdout+result.stderr)
        cls.managed['reference']=directory/'bin/Release/net10.0/RetainedReference.dll'
    @classmethod
    def tearDownClass(cls):cls.generated.cleanup()
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory(prefix='ugevr-inspect-check-');self.scope=Path(self.temp.name)
        self.root=self.scope/'install';self.root.mkdir();self.exe=self.root/'Game.exe';self.data=self.root/'Game_Data';self.data.mkdir();write(self.exe,native())
    def tearDown(self):self.temp.cleanup()
    def cli(self,*args,expected=0,exe=None,env=None):
        p=subprocess.run(['dotnet',str(CLI),'inspect','--game-exe',str(exe or self.exe),'--format','json',*map(str,args)],capture_output=True,text=True,timeout=15,env=env)
        self.assertEqual(p.stderr,'');self.assertEqual(p.returncode,expected,p.stdout)
        report=json.loads(p.stdout);self.assertEqual(report['schema_version'],1)
        self.assertIs(report['runtime_support_established'],False);self.assertIs(report['tested_compatibility_established'],False);self.assertIs(report['writes_performed'],False)
        self.assertLessEqual(len(p.stdout.encode()),524289)
        adapter = report.get('engine_adapter')
        if adapter:
            self.assertEqual(adapter['launch_supported'], report['loader']['intended_product'] != 'unavailable')
            if adapter.get('il2_cpp'):
                self.assertEqual(adapter['il2_cpp']['launch_supported'],
                                 adapter['launch_supported'] and adapter['route'] == 'il2cpp_candidate')
        return report
    def artifact(self,report,name):return next(a for a in report['artifacts'] if a['path']==name)
    def core(self,variant='core',filename=None):
        source=self.managed[variant];write(self.data/'Managed'/(filename or source.name),source.read_bytes())
    def mono(self,machine=0x8664):write(self.root/'MonoBleedingEdge/EmbedRuntime/mono-2.0-bdwgc.dll',native(machine,exports=['mono_get_root_domain','mono_runtime_invoke'],dll=True))
    def il2cpp(self, *, direct=False, machine=0x8664, metadata=24):
        exports = ['il2cpp_domain_get', 'il2cpp_runtime_invoke']
        if direct:
            exports.extend(['il2cpp_resolve_icall', 'il2cpp_object_new', 'il2cpp_gchandle_new', 'il2cpp_gchandle_free'])
        write(self.root/'GameAssembly.dll', native(machine, exports=exports, dll=True))
        write(self.data/'il2cpp_data/Metadata/global-metadata.dat',struct.pack('<II',0xfab11baf,metadata))
    def adapter(self, route, *, mono=False, interop=False):
        adapter = self.cli()['engine_adapter']
        self.assertEqual(adapter['route'], route)
        self.assertRegex(adapter['inputs_sha256'], r'^[0-9a-f]{64}$')
        self.assertEqual(adapter['aot_implementations'], 'unobserved')
        for key, present, required in (('mono_wrappers', mono, WRAPPER_KEYS + SETTER_KEYS),
                                       ('interop_wrappers', interop, WRAPPER_KEYS)):
            self.assertCountEqual(adapter[key]['observed'], required if present else [])
            self.assertCountEqual(adapter[key]['missing'], [] if present else required)
        return adapter['inputs_sha256']
    def assert_launch_refused(self, route, action=None, *, il2cpp=False, pin=None, prepared=False):
        session = self.scope/'uncreated session'
        distribution = self.scope/'dummy payload'
        distribution.mkdir(exist_ok=True)
        script = self.scope/'never-deploy.ps1'
        script.write_text("throw 'Synthetic inspection fixture must never reach deployment.'")
        args = ['dotnet', str(CLI), 'launch', '--exe', str(self.exe),
                '--session-dir', str(session), '--timeout-seconds', '1']
        args.extend(['--prepared', 'true'] if prepared else
                    ['--game-root', str(self.root), '--distribution-root', str(distribution), '--deployment-script', str(script)])
        if il2cpp:
            args.extend(['--il2cpp-opt-in', 'true'])
        if pin is not None:
            args.extend(['--expected-adapter-sha256', pin])
        result = subprocess.run(args, capture_output=True, text=True, timeout=10)
        self.assertEqual(result.returncode, 2, result.stdout + result.stderr)
        self.assertIn('error:', result.stdout)
        self.assertIn(route, result.stdout)
        if action:
            self.assertIn(action, result.stdout)
        self.assertFalse(session.exists(), 'Refusal must precede session creation')
    def test_slow_library_budget_preserves_inventory_limits(self):
        self.mono()
        self.core()
        scope = self.cli()['scope']
        self.assertEqual(scope['elapsed_budget_seconds'], 45)
        self.assertEqual(scope['maximum_artifacts'], 512)
        self.assertEqual(scope['maximum_total_read_bytes'], 536870912)

    def test_hash_buffer_boundary_and_truncated_next_artifact(self):
        image = native(exports=['UnityMain'], dll=True)
        for length in (65536, 65537):
            with self.subTest(length=length):
                module = image.ljust(length, b'\xff')
                write(self.root/'UnityPlayer.dll', module)
                write(self.root/'GameAssembly.dll', image[:64])
                report = self.cli()
                player = self.artifact(report, 'UnityPlayer.dll')
                self.assertEqual(player['sha256'], hashlib.sha256(module).hexdigest())
                self.assertEqual(player['pe']['retained_export_names'], ['UnityMain'])
                truncated = self.artifact(report, 'GameAssembly.dll')
                self.assertEqual(truncated['reason_code'], 'truncated_or_invalid_offset')
                self.assertFalse(report['evidence_complete'])
                self.assertIsNone(report['engine_adapter']['inputs_sha256'])

    def test_pe_exports_respect_virtual_section_extents(self):
        marker = 'mono_get_root_domain'
        image = bytearray(native(dll=True, exports=[marker]))
        image.extend(bytes(0x200))
        section_table = 0x98 + 240
        second_section = section_table + 40
        struct.pack_into('<H', image, 0x86, 2)
        # Section one has raw padding covering the second section's RVA range.
        struct.pack_into('<I', image, section_table + 8, 0x1000)
        struct.pack_into('<8sIIII', image, second_section, b'.names', 0x100, 0x2000, 0x200, 0x2200)
        struct.pack_into('<I', image, 0x400, 0x2000)
        name = marker.encode() + b'\0'
        image[0x2200:0x2200 + len(name)] = name
        module = self.root / 'GameAssembly.dll'
        write(module, image)
        artifact = self.artifact(self.cli(), module.name)
        self.assertEqual(artifact['pe']['retained_export_names'], [marker])

        unmapped = bytearray(image)
        struct.pack_into('<I', unmapped, second_section + 12, 0x3000)
        write(module, unmapped)
        self.assertEqual(self.artifact(self.cli(), module.name)['reason_code'], 'rva_outside_backed_section')

        struct.pack_into('<I', image, 0x400, 0x1fff)
        image[0x11ff:0x1201] = b'X\0'
        write(module, image)
        self.assertEqual(self.artifact(self.cli(), module.name)['reason_code'], 'export_name_bound_or_encoding')

        struct.pack_into('<I', unmapped, 0x400, 0x1300)
        struct.pack_into('<I', unmapped, 0x380, 0x2000)
        write(module, unmapped)
        self.assertEqual(self.artifact(self.cli(), module.name)['reason_code'], 'export_address_outside_image')

    def test_engine_adapter_mono_signatures_and_preflight(self):
        self.mono()
        self.core()
        self.adapter('mono_wrapper_gap')
        self.assert_launch_refused('mono_wrapper_gap')
        self.core('wrong-signatures')
        self.adapter('mono_wrapper_gap')
        self.core('wrappers')
        self.adapter('mono_candidate', mono=True)
    def test_mono_camera_gap_details_do_not_grant_launch(self):
        self.mono()
        for variant, observed in [('no-render', ['camera_copy_from', 'camera_set_target_texture', 'camera_set_projection_matrix']),
                                  ('wrong-camera', [])]:
            with self.subTest(variant=variant):
                self.core(variant)
                adapter = self.cli()['engine_adapter']
                self.assertEqual(adapter['route'], 'mono_wrapper_gap')
                self.assertFalse(adapter['launch_supported'])
                missing = ['camera_render'] if variant == 'no-render' else ['camera_render', *SETTER_KEYS]
                self.assertEqual(adapter['mono_wrappers']['missing'], missing,
                                 'Camera.RenderWithShader does not satisfy the Camera.Render requirement')
                profile = adapter['mono_stereo_camera']
                self.assertEqual(profile['sources'], adapter['mono_wrappers']['sources'])
                self.assertCountEqual(profile['observed'], observed)
                self.assertIn('camera_render', profile['missing'])
                bridge = adapter['mono_openvr_bridge']
                self.assertEqual(bridge['sources'], profile['sources'])
                self.assertEqual(bridge['observed'], [])
                self.assertEqual(bridge['missing'], ['gl_issue_plugin_event', 'texture_get_native_texture_ptr'])
                self.assertNotIn('legacy_render_bridge', adapter)
        self.core('wrappers')
        self.assertNotIn('mono_stereo_camera', self.cli()['engine_adapter'])

    def test_mono_requires_both_camera_setters_even_with_render(self):
        self.mono()
        for variant, missing in zip(('no-target-setter', 'wrong-projection-setter'), SETTER_KEYS):
            with self.subTest(variant=variant):
                self.core(variant)
                adapter = self.cli()['engine_adapter']
                self.assertEqual(adapter['route'], 'mono_wrapper_gap')
                self.assertFalse(adapter['launch_supported'])
                self.assertIn('camera_render', adapter['mono_wrappers']['observed'])
                self.assertEqual(adapter['mono_wrappers']['missing'], [missing])
                self.assert_launch_refused('mono_wrapper_gap', missing)

    def test_unsupported_monolithic_mono_keeps_legacy_refusal(self):
        self.mono()
        self.core('old-mono')
        adapter = self.cli()['engine_adapter']
        self.assertEqual(adapter['route'], 'mono_legacy_api_gap')
        self.assertCountEqual(adapter['mono_wrappers']['missing'], ['camera_set_target_texture'])

    def test_unity53_mono_requires_camera_setters(self):
        self.mono()
        self.core('mono53-no-target-setter')
        adapter = self.cli()['engine_adapter']
        self.assertEqual(adapter['route'], 'mono_wrapper_gap')
        self.assertFalse(adapter['launch_supported'])
        self.assertEqual(adapter['mono_wrappers']['missing'], ['camera_set_target_texture'])
        self.assert_launch_refused('mono_wrapper_gap', 'camera_set_target_texture')

    def test_managed_native_render_signatures(self):
        wrong_types = (LEGACY_RENDER_BRIDGE.replace('System.IntPtr callback', 'long callback')
                      .replace('System.IntPtr GetNativeTexturePtr() { return System.IntPtr.Zero; }',
                               'int GetNativeTexturePtr() { return 0; }'))
        keys = ['gl_issue_plugin_event', 'texture_get_native_texture_ptr']
        self.mono()
        for name, code, expected in [('exact', LEGACY_RENDER_BRIDGE, keys), ('wrong', wrong_types, [])]:
            with self.subTest(fixture=name):
                source = build_managed(self.scope / name, 'UnityEngine.CoreModule', '2021.3.12.0', '2021.3.12f1',
                                       WRAPPERS + code)
                write(self.data / 'Managed' / source.name, source.read_bytes())
                report = self.cli()
                artifact = self.artifact(report, 'Game_Data/Managed/UnityEngine.CoreModule.dll')
                observed = artifact['pe']['managed']['engine_methods']
                self.assertCountEqual(observed, [*WRAPPER_KEYS, *SETTER_KEYS, *expected])
                self.assertEqual(report['engine_adapter']['route'], 'mono_candidate')
                self.assertNotIn('mono_openvr_bridge', report['engine_adapter'])

    def test_modular_mono_bridge_evidence_cannot_replace_camera_render(self):
        self.mono()
        gl, texture = 'gl_issue_plugin_event', 'texture_get_native_texture_ptr'
        for name, code, observed, missing in [
                ('exact', LEGACY_RENDER_BRIDGE, [gl, texture], []),
                ('wrong-callback', LEGACY_RENDER_BRIDGE.replace('System.IntPtr callback', 'long callback'),
                 [texture], [gl]),
                ('wrong-texture', LEGACY_RENDER_BRIDGE.replace('public System.IntPtr GetNativeTexturePtr',
                                                               'public static System.IntPtr GetNativeTexturePtr'),
                 [gl], [texture])]:
            with self.subTest(fixture=name):
                source = build_managed(self.scope / name, 'UnityEngine.CoreModule', '2021.3.12.0', '2021.3.12f1',
                                       CAMERA_WITHOUT_RENDER + code + SCHEDULER)
                write(self.data / 'Managed' / source.name, source.read_bytes())
                adapter = self.cli()['engine_adapter']
                self.assertEqual(adapter['route'], 'mono_wrapper_gap')
                self.assertFalse(adapter['launch_supported'])
                self.assertEqual(adapter['mono_wrappers']['missing'], ['camera_render'])
                self.assertEqual(adapter['openxr_scheduler']['missing'], [])
                self.assertEqual(adapter['mono_openvr_bridge'], {
                    'sources': adapter['mono_wrappers']['sources'], 'observed': observed, 'missing': missing})

    def test_unity52_mono_requires_legacy_render_bridge(self):
        write(self.data / 'Mono/mono.dll', native(0x14c, dll=True,
              exports=['mono_get_root_domain', 'mono_runtime_invoke']))
        gl = 'gl_issue_plugin_event'
        texture = 'texture_get_native_texture_ptr'
        legacy_gl_only = LEGACY_RENDER_BRIDGE.replace(
            'public static void IssuePluginEvent(System.IntPtr callback, int id) {}', '')
        no_texture_method = LEGACY_RENDER_BRIDGE.replace(
            'public System.IntPtr GetNativeTexturePtr() { return System.IntPtr.Zero; }', '')
        with_copy = WRAPPERS.replace('public void Render()', 'public void CopyFrom(Camera source) {} public void Render()')
        cases = [
            ('exact', 2, WRAPPERS, LEGACY_RENDER_BRIDGE, 'mono_candidate', []),
            ('legacy-gl', 2, WRAPPERS, legacy_gl_only, 'mono_legacy_api_gap', [gl]),
            ('no-texture-method', 2, WRAPPERS, no_texture_method, 'mono_legacy_api_gap', [texture]),
            ('old-player', 1, WRAPPERS, LEGACY_RENDER_BRIDGE, 'mono_legacy_api_gap', []),
            ('old-legacy-gl', 1, WRAPPERS, legacy_gl_only, 'mono_legacy_api_gap', [gl]),
            ('offline-profile', 1, with_copy, legacy_gl_only, 'mono_legacy_api_gap', [gl]),
            ('no-native-ptr', 1, with_copy, legacy_gl_only.replace('GetNativeTexturePtr', 'Missing'), 'mono_legacy_api_gap', [gl, texture]),
            ('old-wrong-gl', 1, WRAPPERS, legacy_gl_only.replace('int id', 'long id'), 'mono_legacy_api_gap', [gl]),
            ('no-camera-setter', 2, CAMERA_WITHOUT_TARGET_SETTER, legacy_gl_only, 'mono_wrapper_gap', [gl]),
        ]
        for name, minor, wrappers, bridge, route, missing in cases:
            with self.subTest(fixture=name):
                write(self.exe, native(0x14c, version=(5, minor, 0, 1)))
                assembly = build_managed(self.scope / name, 'UnityEngine', f'5.{minor}.0.0', f'5.{minor}.0f1',
                                         wrappers + bridge)
                write(self.data / 'Managed' / assembly.name, assembly.read_bytes())
                report = self.cli()
                adapter = report['engine_adapter']
                self.assertEqual(adapter['route'], route)
                self.assertEqual(adapter['launch_supported'], route == 'mono_candidate')
                evidence = adapter['legacy_render_bridge']
                self.assertCountEqual(evidence['missing'], missing)
                observed = set((gl, texture)) - set(missing)
                if name in ('old-player', 'old-legacy-gl', 'offline-profile', 'no-native-ptr'):
                    observed.add('gl_issue_plugin_event_legacy')
                self.assertCountEqual(evidence['observed'], observed)
                self.assertEqual(evidence['sources'], ['Game_Data/Managed/UnityEngine.dll'])
                self.assertEqual('experimental native bridge' in adapter['next_step'],
                                 name in ('old-legacy-gl', 'offline-profile', 'no-native-ptr'))
                if name == 'offline-profile':
                    self.assertEqual(adapter['experimental_mono_profile'], 'Unity51')
                    self.assertIsNone(report['runtime_selection']['injector'])
                    self.assertIn('offline reference checks only', adapter['next_step'])
                else:
                    self.assertNotIn('experimental_mono_profile', adapter)
                if name == 'old-legacy-gl':
                    self.assertIn('Ownership is unverified', adapter['next_step'])
                if route == 'mono_candidate':
                    self.assertEqual(report['runtime_selection']['injector'], 'UnityVRInjector.V5.dll')
                    self.assertIn('UnityLegacyMono=true and Unity52=true', adapter['next_step'])
                elif route == 'mono_legacy_api_gap':
                    for signature in missing:
                        self.assertIn(signature, adapter['next_step'])
                else:
                    self.assertEqual(adapter['mono_wrappers']['missing'], ['camera_set_target_texture'])

    def test_engine_adapter_optional_scheduler(self):
        self.mono()
        keys = ['execute_command_buffer', 'issue_plugin_event_and_data']
        for fixture, route, present in [('legacy', 'mono_candidate', False),
                                        ('wrong-signatures', 'mono_wrapper_gap', False),
                                        ('wrappers', 'mono_candidate', True)]:
            with self.subTest(fixture=fixture):
                self.core(fixture)
                adapter = self.cli()['engine_adapter']
                self.assertEqual(adapter['route'], route)
                facts = adapter['openxr_scheduler']
                self.assertCountEqual(facts['observed'], keys if present else [])
                self.assertCountEqual(facts['missing'], [] if present else keys)
    def test_persistent_install_and_update_guard(self):
        manager = ROOT/'scripts/Manage-Installation.ps1'
        store = self.scope/'installation'
        payload = self.scope/'payload'
        plugin = Path('BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll')
        write(payload/plugin, self.managed['reference'].read_bytes())
        def manage(operation, refusal=None):
            args = [str(POWERSHELL), '-NoProfile', '-NonInteractive', '-File', str(manager),
                    '-Operation', operation, '-GameExecutable', str(self.exe), '-InstallDirectory', str(store)]
            if operation != 'Remove':
                args.extend(['-DistributionRoot', str(payload)])
            result = subprocess.run(args, capture_output=True, text=True, timeout=25)
            if refusal:
                self.assertNotEqual(result.returncode, 0)
                self.assertIn(refusal, result.stderr)
            else:
                self.assertEqual(result.returncode, 0, result.stderr)
        journal = store/'installation.yaml'
        self.data.rmdir()
        manage('Install', 'Adapter preflight refused')
        self.assertFalse(journal.exists() or (self.root/'BepInEx').exists())
        self.il2cpp()
        manage('Install', 'il2cpp_host_unavailable')
        self.assertFalse(journal.exists() or (self.root/'BepInEx').exists())
        (self.root/'GameAssembly.dll').unlink()
        (self.data/'il2cpp_data/Metadata/global-metadata.dat').unlink()
        self.mono()
        self.core('wrappers')
        manage('Install')
        manage('Update')
        before = journal.read_bytes()
        self.core('wrong-signatures')
        write(payload/plugin, self.managed['core'].read_bytes())
        manage('Update', 'mono_wrapper_gap')
        self.assertEqual(before, journal.read_bytes())
        self.assertEqual((self.root/plugin).read_bytes(), self.managed['reference'].read_bytes())
        manage('Remove')
        self.assertFalse((self.root/plugin).exists())
    def test_loader_product_requires_native_backend_and_consistent_core(self):
        self.core('wrappers')
        self.assertEqual(self.cli()['loader']['intended_product'], 'unavailable')
        write(self.root/'Mono/mono.dll', native(exports=['mono_get_root_domain', 'mono_runtime_invoke']))
        self.assertEqual(self.cli()['loader']['intended_product'], 'unavailable')
        (self.root/'Mono/mono.dll').unlink()
        self.mono()
        self.assertEqual(self.cli()['loader']['intended_product'], 'BepInEx_win_x64_5.4.23.5')
        core = self.root/'BepInEx/core'
        write(core/'BepInEx.dll', self.managed['bep'].read_bytes())
        loader = self.cli()['loader']
        self.assertEqual(loader['product']['state'], 'partial_or_unknown')
        self.assertIn('winhttp.dll', loader['product']['missing'])
        self.assertIn('BepInEx/core/BepInEx.dll', loader['product']['mismatched'])
        write(core/'BepInEx.Core.dll', self.managed['reference'].read_bytes())
        self.assertEqual(self.cli()['loader']['product']['state'], 'mixed_or_foreign')
        self.assert_launch_refused('Loader preflight refused', 'mixed_or_foreign')

    def test_loader_product_il2cpp_never_selects_mono(self):
        self.il2cpp()
        report = self.cli()
        self.assertEqual(report['loader']['intended_product'], 'unavailable')
        self.assertIn('missing_direct_icall_exports', report['engine_adapter']['next_step'])
        write(self.root/'BepInEx/core/BepInEx.dll', self.managed['bep'].read_bytes())
        self.assertEqual(self.cli()['loader']['intended_product'], 'unavailable')
        self.assert_launch_refused('il2cpp_host_unavailable')

    def test_unhollower_is_separate_from_chart_interop_and_mono(self):
        self.il2cpp()
        host = 'BepInEx/core/BepInEx.IL2CPP.dll'
        legacy = 'BepInEx/unhollowed/UnityEngine.CoreModule.dll'
        write(self.root/host, self.managed['bep'].read_bytes())
        write(self.root/legacy, self.managed['wrappers'].read_bytes())
        report = self.cli()
        adapter = report['engine_adapter']
        self.assertCountEqual(adapter['il2_cpp']['unhollower_files'], [host, legacy])
        self.assertEqual(adapter['interop_wrappers']['sources'], [])
        self.assertFalse(adapter['il2_cpp']['launch_supported'])
        self.assertEqual(report['loader']['product']['state'], 'partial_or_unknown')
        self.assertIsNone(report['loader']['product']['product'])
        self.assertEqual(report['loader']['intended_product'], 'unavailable')
        self.assert_launch_refused('il2cpp_host_unavailable', 'Unhollower')
        write(self.root/'BepInEx/interop/UnityEngine.CoreModule.dll', self.managed['wrappers'].read_bytes())
        self.assertEqual(self.cli()['loader']['product']['state'], 'mixed_or_foreign')

    def test_partial_unhollower_blocks_mono_even_without_core_loader(self):
        self.mono()
        self.core('wrappers')
        for path in ['BepInEx/unhollowed/UnityEngine.CoreModule.dll', 'BepInEx/unhollowed/Il2Cppmscorlib.dll',
                     'BepInEx/core/UnhollowerBaseLib.dll', 'BepInEx/core/UnhollowerRuntimeLib.dll',
                     'BepInEx/interop/Il2Cppmscorlib.dll']:
            with self.subTest(path=path):
                write(self.root/path, self.managed['wrappers'].read_bytes())
                report = self.cli()
                self.assertEqual(report['engine_adapter']['route'], 'loader_conflict')
                self.assertEqual(report['loader']['intended_product'], 'unavailable')
                (self.root/path).unlink()
        write(self.root/'BepInEx/unhollowed/UnityEngine.CoreModule.dll', b'unknown')
        self.assert_launch_refused('loader_conflict')

    def test_il2cpp_export_names_on_executable_do_not_establish_backend(self):
        self.il2cpp()
        write(self.root/'GameAssembly.dll', native(exports=['il2cpp_domain_get', 'il2cpp_runtime_invoke']))
        report = self.cli()
        self.assertFalse(report['engine_adapter']['il2_cpp']['export_pair_observed'])
        self.assertEqual(report['backend']['interpretation'], 'unknown')
        self.assert_launch_refused('il2cpp_exports_unavailable')

    def test_loader_product_foreign_payload_before_session(self):
        self.mono()
        self.core('wrappers')
        dist = self.scope/'dist'
        script = self.scope/'never.ps1'
        script.write_text("throw 'must not deploy'")
        session = self.scope/'refused'
        for relative in ('BepInEx/core/BepInEx.Unity.IL2CPP.dll', 'BepInEx/patchers/Unknown.dll',
                         'BepInEx/unhollowed/UnityEngine.CoreModule.dll',
                         'GameAssembly.dll', 'UnityPlayer.dll', 'Game_Data/Managed/UnityEngine.dll',
                         'BepInEx/core/Other.dll', 'winhttp.dll', 'doorstop_config.ini'):
            path = dist/relative
            write(path, b'untrusted')
            result = subprocess.run(['dotnet', str(CLI), 'launch', '--exe', str(self.exe),
                                     '--session-dir', str(session), '--game-root', str(self.root),
                                     '--distribution-root', str(dist), '--deployment-script', str(script),
                                     '--replace-path', relative], capture_output=True, text=True, timeout=10)
            self.assertEqual(result.returncode, 2, result.stdout)
            self.assertIn('Loader preflight refused', result.stdout)
            self.assertFalse(session.exists())
            self.assertFalse((self.root/relative).exists())
            self.assertEqual(path.read_bytes(), b'untrusted')
            shutil.rmtree(dist)

    @unittest.skipUnless((ROOT/'downloads/BepInEx_win_x64_5.4.23.5.zip').is_file(), 'pinned offline release required')
    def test_loader_product_official_archive(self):
        archive = ROOT/'downloads/BepInEx_win_x64_5.4.23.5.zip'
        self.assertEqual(hashlib.sha256(archive.read_bytes()).hexdigest(),
                         '82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4')
        self.mono()
        self.core('wrappers')
        with zipfile.ZipFile(archive) as z:
            z.extractall(self.root)
        self.assertEqual(self.cli()['loader']['product']['state'], 'mono_pinned')
        for name in ('doorstop_config.ini', 'BepInEx/core/MonoMod.Utils.dll', '.doorstop_version'):
            original = (self.root/name).read_bytes()
            (self.root/name).write_bytes(original + b'changed')
            self.assertEqual(self.cli()['loader']['product']['mismatched'], [name])
            (self.root/name).write_bytes(original)
        write(self.root/'BepInEx/plugins/Unapproved.dll', self.managed['reference'].read_bytes())
        self.assertEqual(self.cli()['loader']['product']['state'], 'mixed_or_foreign')

    def test_large_clr_metadata_cap_applies_only_to_managed_inventory(self):
        source = self.managed['reference'].read_bytes()
        metadata = source[source.index(b'BSJB'):]
        limit = 40 << 20

        def fixture(path, metadata_size):
            # Embed a compiled assembly's metadata root in a data-only PE with a padded directory.
            image = bytearray(native(dll=True))
            optional = 0x98
            section = optional + 240
            virtual_size = 0x200 + metadata_size
            raw_size = (virtual_size + 0x1ff) & ~0x1ff
            image_size = (0x1000 + virtual_size + 0xfff) & ~0xfff
            struct.pack_into('<I', image, optional + 56, image_size)
            struct.pack_into('<II', image, optional + 112 + 14 * 8, 0x1100, 72)
            struct.pack_into('<III', image, section + 8, virtual_size, 0x1000, raw_size)
            struct.pack_into('<IHHIII', image, 0x300, 72, 2, 5, 0x1200, metadata_size, 1)
            image[0x400:0x400 + len(metadata)] = metadata
            write(path, image)
            with path.open('r+b') as stream:
                stream.truncate(0x200 + raw_size)

        self.mono()
        self.core('wrappers')
        inventory = self.data / 'Managed/Large.dll'
        fixture(inventory, limit)
        report = self.cli()
        artifact = self.artifact(report, 'Game_Data/Managed/Large.dll')
        self.assertEqual(artifact['state'], 'observed')
        self.assertEqual(artifact['pe']['managed']['assembly_name'], 'RetainedReference')
        with inventory.open('rb') as stream:
            self.assertEqual(artifact['sha256'], hashlib.file_digest(stream, 'sha256').hexdigest())
        self.assertTrue(report['engine_adapter']['launch_supported'])

        fixture(inventory, limit + 1)
        report = self.cli()
        self.assertEqual(self.artifact(report, 'Game_Data/Managed/Large.dll')['reason_code'],
                         'managed_metadata_size_bound')
        self.assertFalse(report['evidence_complete'])
        self.assertFalse(report['engine_adapter']['launch_supported'])
        self.assertIsNone(report['engine_adapter']['inputs_sha256'])

        inventory.unlink()
        fixture(self.root / 'BepInEx/interop/UnityEngine.CoreModule.dll', (16 << 20) + 1)
        report = self.cli()
        self.assertEqual(self.artifact(report, 'BepInEx/interop/UnityEngine.CoreModule.dll')['reason_code'],
                         'managed_metadata_size_bound')

    def test_il2cpp_large_game_assembly_hashed_to_limit_and_refused_above_it(self):
        self.il2cpp(direct=True)
        assembly = self.root/'GameAssembly.dll'
        limit = 384 << 20
        with assembly.open('r+b') as stream:
            stream.seek(limit - 1)
            stream.write(b'X')
        report = self.cli()
        scope = report['scope']
        self.assertEqual(scope['maximum_artifact_bytes'], 128 << 20)
        self.assertEqual(scope['maximum_game_assembly_bytes'], limit)
        self.assertEqual(scope['maximum_total_read_bytes'], 512 << 20)
        self.assertGreater(scope['bytes_charged'], limit)
        self.assertEqual(report['engine_adapter']['route'], 'il2cpp_candidate')
        self.assertTrue(report['engine_adapter']['launch_supported'])
        with assembly.open('rb') as stream:
            digest = hashlib.file_digest(stream, 'sha256').hexdigest()
        self.assertEqual(self.artifact(report, 'GameAssembly.dll')['sha256'], digest)

        with assembly.open('ab') as stream:
            stream.write(b'X')
        refused = self.cli()
        artifact = self.artifact(refused, 'GameAssembly.dll')
        self.assertEqual(artifact['reason_code'], 'artifact_size_exceeded')
        self.assertIsNone(artifact['sha256'])
        self.assertFalse(refused['evidence_complete'])
        self.assertFalse(refused['engine_adapter']['launch_supported'])
        self.assertIsNone(refused['engine_adapter']['inputs_sha256'])

    def test_il2cpp_metadata_gap(self):
        self.il2cpp()
        metadata = self.data/'il2cpp_data/Metadata/global-metadata.dat'
        metadata.unlink()
        adapter = self.cli()['engine_adapter']
        self.assertEqual(adapter['route'], 'il2cpp_metadata_unavailable')
        self.assertTrue(adapter['il2_cpp']['export_pair_observed'])
        self.assertEqual(adapter['il2_cpp']['metadata_state'], 'absent')
        self.assert_launch_refused(adapter['route'], 'global-metadata.dat')
        write(metadata, b'invalid header')
        adapter = self.cli()['engine_adapter']
        self.assertEqual(adapter['route'], 'il2cpp_metadata_unavailable')
        self.assertEqual(adapter['il2_cpp']['metadata_state'], 'refused')
        self.assertIsNone(adapter['inputs_sha256'])

    def test_il2cpp_header_without_exports_never_falls_back_to_mono(self):
        self.il2cpp()
        (self.root/'GameAssembly.dll').unlink()
        adapter = self.cli()['engine_adapter']
        self.assertEqual(adapter['route'], 'il2cpp_exports_unavailable')
        self.assertIn('GameAssembly.dll', adapter['next_step'])
        self.mono()
        self.core('wrappers')
        self.assert_launch_refused('backend_conflict')

    def test_il2cpp_missing_direct_icall_exports_refuses_launch(self):
        self.il2cpp()
        host = 'BepInEx/core/BepInEx.Unity.IL2CPP.dll'
        facts = self.cli()['engine_adapter']['il2_cpp']
        self.assertEqual(facts['metadata_header_version'], 24)
        self.assertFalse(facts['launch_supported'])
        self.assertIn('2019.4.31f1', facts['diagnostic_player'])
        self.assertIn('6.0.0-be.794+54792c7', facts['diagnostic_loader'])
        self.assertIn(host, facts['missing_loader_files'])
        self.assertIn('dotnet/coreclr.dll', facts['missing_loader_files'])
        write(self.root/host, self.managed['bep'].read_bytes())
        after = self.cli()['engine_adapter']['il2_cpp']
        self.assertNotIn(host, after['missing_loader_files'])
        self.assertIn(host, after['unverified_loader_files'])
        self.assertFalse(after['launch_supported'])
        self.assert_launch_refused('il2cpp_host_unavailable', 'missing_direct_icall_exports')

    def test_il2cpp_native_runtime_readiness_and_shipped_xr_advisory(self):
        self.il2cpp()
        readiness = self.cli()['engine_adapter']['il2_cpp']['native_runtime_readiness']
        self.assertEqual(readiness['state'], 'missing_direct_icall_exports')
        self.assertFalse(readiness['direct_icall_export_observed'])
        self.assertEqual(readiness['missing_native_exports'], [
            'il2cpp_resolve_icall', 'il2cpp_object_new', 'il2cpp_gchandle_new', 'il2cpp_gchandle_free',
        ])
        self.assertFalse(readiness['live_retail_confirmation_required'])

        self.il2cpp(direct=True)
        clean_report = self.cli()
        readiness = clean_report['engine_adapter']['il2_cpp']['native_runtime_readiness']
        self.assertEqual(readiness['state'], 'missing_native_runtime')
        self.assertTrue(readiness['direct_icall_export_observed'])
        self.assertEqual(readiness['missing_native_exports'], [])
        self.assertFalse(readiness['stereo_runtime_dll_observed'])
        self.assertEqual(clean_report['engine_adapter']['route'], 'il2cpp_candidate')
        self.assertTrue(clean_report['engine_adapter']['il2_cpp']['launch_supported'])
        self.assertEqual(clean_report['loader']['intended_product'], 'UGEVR_IL2CPP_native_x64')

        openxr = self.data/'Plugins/x86_64/UnityOpenXR.dll'
        loader = self.data/'Plugins/x86_64/openxr_loader.dll'
        write(openxr, native(dll=True))
        write(loader, native(dll=True))
        conflict_adapter = self.cli()['engine_adapter']
        readiness = conflict_adapter['il2_cpp']['native_runtime_readiness']
        self.assertEqual(readiness['state'], 'missing_native_runtime')
        self.assertIn('active Unity XR', readiness['next_step'])
        self.assertEqual(conflict_adapter['route'], 'il2cpp_candidate')
        self.assertTrue(conflict_adapter['il2_cpp']['launch_supported'])
        self.assertCountEqual(
            readiness['shipped_xr_plugins'],
            ['Game_Data/Plugins/x86_64/UnityOpenXR.dll', 'Game_Data/Plugins/x86_64/openxr_loader.dll'],
        )
        openxr.unlink()
        loader.unlink()

        stereo_dll = self.root/'BepInEx/plugins/UnityVRInjector/UgevrIl2CppStereoRuntime.dll'
        write(stereo_dll, native(0x14c, dll=True))
        conflict = self.cli()['engine_adapter']
        self.assertEqual(conflict['route'], 'architecture_conflict')
        self.assertFalse(conflict['il2_cpp']['launch_supported'])

        write(stereo_dll, native(0x8664, dll=True))
        report = self.cli()
        adapter = report['engine_adapter']
        readiness = adapter['il2_cpp']['native_runtime_readiness']
        self.assertEqual(readiness['state'], 'ready')
        self.assertTrue(readiness['stereo_runtime_dll_observed'])
        self.assertFalse(readiness['live_retail_confirmation_required'])
        self.assertTrue(adapter['il2_cpp']['launch_supported'])
        self.assertEqual(report['loader']['intended_product'], 'UGEVR_IL2CPP_native_x64')
        self.assertEqual(adapter['route'], 'il2cpp_candidate')

    def test_backend_launch_admission_matches_inspection(self):
        for route in ('mono_candidate', 'il2cpp_candidate'):
            with self.subTest(route=route):
                self.root = self.scope/route
                self.exe, self.data = self.root/'Game.exe', self.root/'Game_Data'
                write(self.exe, native())
                if route == 'mono_candidate':
                    self.mono()
                    self.core('wrappers')
                else:
                    self.il2cpp(direct=True)
                adapter = self.cli()['engine_adapter']
                self.assertEqual(adapter['route'], route)
                self.assertTrue(adapter['launch_supported'])
                write(self.root/'winhttp.dll', native(dll=True))
                adapter = self.cli()['engine_adapter']
                self.assertEqual(adapter['route'], route)
                self.assertFalse(adapter['launch_supported'])
                self.assert_launch_refused('preflight refused', 'partial_or_unknown')

    def test_il2cpp_opt_in_launch_preflight_chain_remains_fail_closed(self):
        self.il2cpp()

        def refused(reason, pin=None):
            self.assert_launch_refused(reason, il2cpp=True, pin=pin)

        def inspect_pin():
            return self.cli()['engine_adapter']['inputs_sha256']

        refused('missing_adapter_pin')
        original = inspect_pin()
        refused('missing_direct_icall_exports', original)

        self.il2cpp(direct=True)
        refused('Adapter inputs changed', original)
        openxr = self.data/'Plugins/x86_64/UnityOpenXR.dll'
        write(openxr, native(dll=True))
        refused('missing_native_runtime', inspect_pin())
        openxr.unlink()
        refused('IL2CPP loader preflight refused', inspect_pin())

    def test_native_il2cpp_payload_and_side_by_side_loaders(self):
        self.il2cpp(direct=True)
        write(self.data/'Plugins/x86_64/openvr_api.dll', native(dll=True))
        for variant in ('v6', 'unhollower'):
            host = self.managed[variant]
            path = self.root/'BepInEx/core'/host.name
            write(path, host.read_bytes())
            write(self.root/'winhttp.dll', native(dll=True))
            report = self.cli()
            self.assertEqual(report['loader']['product']['state'], 'il2cpp_candidate')
            self.assertEqual(report['engine_adapter']['route'], 'il2cpp_candidate')
            self.assert_launch_refused('missing_native_runtime')
            path.unlink()
        (self.root/'winhttp.dll').unlink()
        proxy = self.root/'version.dll'
        write(proxy, native(dll=True))
        self.assert_launch_refused('mixed_or_foreign')
        write(proxy, native(exports=['UgevrIl2CppProxy'], dll=True))
        self.assertEqual(self.cli()['loader']['product']['state'], 'il2cpp_native')
        write(self.root/'UGEVR/UgevrIl2CppPlayer.dll', native(dll=True))
        self.assert_launch_refused('invalid_native_runtime', prepared=True)
        write(self.root/'UGEVR/UgevrIl2CppPlayer.dll', native(exports=['UgevrIl2CppTick'], dll=True))
        write(self.root/'UGEVR/UgevrIl2CppStereoRuntime.dll', native(exports=['UgevrIl2Cpp_RenderStereoFrame'], dll=True))
        self.assert_launch_refused('missing_native_runtime', 'openvr_api.dll', prepared=True)

    def test_x86_native_il2cpp_and_shipped_xr(self):
        write(self.exe, native(0x14c))
        write(self.root/'UnityPlayer.dll', native(0x14c, ['UnityMain'], (6000, 0, 1, 0), dll=True))
        self.il2cpp(direct=True, machine=0x14c, metadata=31)
        plugins = ['UnityOpenXR.dll', 'openxr_loader.dll', 'openvr_api.dll']
        for name in plugins:
            write(self.data/'Plugins/x86'/name, native(0x14c, dll=True))
        write(self.data/'Plugins/x86_64/openvr_api.dll', native(dll=True))
        report = self.cli()
        adapter = report['engine_adapter']
        self.assertEqual(adapter['player_architecture'], 'x86')
        self.assertEqual(adapter['route'], 'il2cpp_candidate')
        self.assertTrue(adapter['launch_supported'])
        self.assertEqual(report['loader']['intended_product'], 'UGEVR_IL2CPP_native_x86')
        self.assertEqual(report['startup_route'], 'unvalidated_x86_file_candidate')
        readiness = adapter['il2_cpp']['native_runtime_readiness']
        self.assertCountEqual(readiness['shipped_xr_plugins'], ['Game_Data/Plugins/x86/' + name for name in plugins])
        self.assertIn('Deploy x86', readiness['next_step'])
        write(self.root/'UGEVR/UgevrIl2CppStereoRuntime.dll', native(0x14c, dll=True))
        self.assertTrue(self.cli()['engine_adapter']['il2_cpp']['native_runtime_readiness']['stereo_runtime_dll_observed'])

    def test_x86_mono_requires_distinct_loader_and_matching_runtime(self):
        write(self.exe, native(0x14c))
        self.mono(0x14c)
        self.core('wrappers')
        report = self.cli()
        self.assertEqual(report['engine_adapter']['route'], 'mono_candidate')
        self.assertTrue(report['engine_adapter']['launch_supported'])
        self.assertEqual(report['loader']['intended_product'], 'BepInEx_win_x86_5.4.23.5')
        self.assertEqual(report['startup_route'], 'unvalidated_x86_file_candidate')
        write(self.root/'winhttp.dll', native(0x8664, dll=True))
        self.assertFalse(self.cli()['engine_adapter']['launch_supported'])
        (self.root/'winhttp.dll').unlink()
        self.mono(0x8664)
        self.assertEqual(self.cli()['engine_adapter']['route'], 'architecture_conflict')

    def test_il2cpp_mixed_player_architectures(self):
        for machine, other in ((0x14c, 0x8664), (0x8664, 0x14c)):
            write(self.exe, native(machine))
            self.il2cpp(direct=True, machine=machine)
            write(self.root/'UnityPlayer.dll', native(other, ['UnityMain'], dll=True))
            self.assert_launch_refused('architecture_conflict')
            write(self.root/'UnityPlayer.dll', native(machine, ['UnityMain'], dll=True))
            self.il2cpp(direct=True, machine=other)
            self.assert_launch_refused('architecture_conflict')

    def test_native_payload_requires_matching_architecture_for_every_component(self):
        files = {
            'version.dll': 'UgevrIl2CppProxy',
            'UGEVR/UgevrIl2CppPlayer.dll': 'UgevrIl2CppTick',
            'UGEVR/UgevrIl2CppStereoRuntime.dll': 'UgevrIl2Cpp_RenderStereoFrame',
            'UGEVR/openvr_api.dll': 'VR_InitInternal',
            'UGEVR/UGEVR.OpenXR.dll': 'UgevrXr11Create',
            'UgevrUnityD3D12.dll': 'UgevrD3D12Status',
        }
        for machine, other, arch in ((0x14c, 0x8664, 'x86'), (0x8664, 0x14c, 'x64')):
            write(self.exe, native(machine))
            self.il2cpp(direct=True, machine=machine)
            for name, marker in files.items():
                write(self.scope/'dummy payload'/name, native(machine, [marker], dll=True))
            for name, marker in files.items():
                with self.subTest(arch=arch, name=name):
                    path = self.scope/'dummy payload'/name
                    write(path, native(other, [marker], dll=True))
                    self.assert_launch_refused('invalid_native_runtime', f'expected {arch} native {name}')
                    write(path, native(machine, [marker], dll=True))

    def test_partial_interop_refuses_mono_before_session(self):
        self.mono()
        self.core('wrappers')
        core = self.root/'BepInEx/core'
        write(core/'BepInEx.dll', self.managed['bep'].read_bytes())
        self.adapter('mono_candidate', mono=True)
        for path in (self.root/'winhttp.dll', self.root/'dotnet/coreclr.dll'):
            write(path, native(dll=True))
        for name in ('0Harmony.dll', 'BepInEx.Core.dll'):
            write(core/name, self.managed['reference'].read_bytes())
        self.adapter('mono_candidate', mono=True)
        write(self.root/'BepInEx/interop/UnityEngine.CoreModule.dll', self.managed['wrappers'].read_bytes())
        for name in ('Runtime', 'Common', 'Generator'):
            write(core/f'Il2CppInterop.{name}.dll', self.managed['reference'].read_bytes())
        adapter = self.cli()['engine_adapter']
        self.assertEqual(adapter['route'], 'loader_conflict')
        self.assertTrue(adapter['il2_cpp']['partial_interop'])
        self.assert_launch_refused('loader_conflict', 'Partial IL2CPP interop installation')

    def test_engine_adapter_interop_cannot_supply_a_native_host(self):
        self.il2cpp()
        self.adapter('il2cpp_host_unavailable')
        candidate = self.root/'BepInEx/interop/UnityEngine.CoreModule.dll'
        write(candidate, self.managed['wrong-signatures'].read_bytes())
        self.adapter('il2cpp_host_unavailable')
        write(candidate, self.managed['wrappers'].read_bytes())
        original = self.adapter('il2cpp_host_unavailable', interop=True)
        self.assert_launch_refused('il2cpp_host_unavailable')
        metadata = self.data/'il2cpp_data/Metadata/global-metadata.dat'
        write(metadata, metadata.read_bytes() + b'new build')
        changed = self.adapter('il2cpp_host_unavailable', interop=True)
        self.assertNotEqual(original, changed)
        self.assertEqual(changed, self.adapter('il2cpp_host_unavailable', interop=True))
    def test_engine_adapter_conflicting_backends(self):
        self.il2cpp(direct=True)
        self.assertEqual(self.cli()['loader']['product']['state'], 'il2cpp_candidate')
        self.mono()
        self.core('wrappers')
        report = self.cli()
        adapter = report['engine_adapter']
        self.assertEqual(report['backend']['interpretation'], 'ambiguous_mono_and_il2cpp_content')
        self.assertEqual(adapter['route'], 'backend_conflict')
        self.assertIn('which scripting backend matches', adapter['next_step'])
        self.assertFalse(adapter['launch_supported'])
        self.assertEqual(report['loader']['product']['state'], 'backend_conflict')
        self.assertIsNone(report['loader']['product']['product'])
        self.assertEqual(report['loader']['intended_product'], 'unavailable')
        self.assertIsNone(report['runtime_selection']['injector'])
        self.assert_launch_refused('backend_conflict')
    def test_dual_runtime_selects_verified_il2cpp_player(self):
        self.mono()
        self.core('wrappers')
        self.il2cpp(direct=True)
        write(self.exe, dual_runtime_player_pe())
        write(self.root / 'UnityPlayer.dll', dual_runtime_player_pe(dll=True))

        report = self.cli()
        self.assertEqual(report['engine_adapter']['route'], 'il2cpp_candidate')
        self.assertTrue(report['engine_adapter']['launch_supported'])
        self.assertEqual(report['backend']['interpretation'], 'il2cpp_content_candidate')
        self.assertIn('dual_runtime_il2cpp_player', report['issues'])
        self.assertTrue(report['backend']['mono_export_evidence'])
        self.assertTrue(report['backend']['il2_cpp_export_and_header_evidence'])

    def test_dual_runtime_refuses_incomplete_il2cpp_player_evidence(self):
        self.mono()
        self.core('wrappers')
        module = self.root / 'UnityPlayer.dll'
        cases = [
            ('mismatched-mono-pdb', {}, {'pdb': 'UnityPlayer_Win64_player_mono_x64.pdb'}),
            ('missing-exe-import', {'with_import': False}, {}),
            ('truncated-codeview', {'truncated_debug_pointer': True}, {}),
            ('mismatched-version', {'version': (2021, 3, 12, 1)}, {}),
            ('missing-imported-symbol', {}, {'exports': ('UnityMain',)}),
            ('wrong-executable-backend', {'pdb': 'WindowsPlayer_player_Master_mono_x64.pdb'}, {}),
            ('unrecognized-debug-name', {}, {'pdb': 'Custom_il2cpp_x64.pdb'}),
            ('missing-direct-export', {}, {}),
        ]
        for name, exe_options, module_options in cases:
            with self.subTest(fixture=name):
                write(self.exe, dual_runtime_player_pe(**exe_options))
                write(module, dual_runtime_player_pe(dll=True, **module_options))
                self.il2cpp(direct=True)
                if name == 'missing-direct-export':
                    exports = ['il2cpp_domain_get', 'il2cpp_runtime_invoke',
                               'il2cpp_object_new', 'il2cpp_gchandle_new', 'il2cpp_gchandle_free']
                    write(self.root / 'GameAssembly.dll', native(dll=True, exports=exports))

                report = self.cli()
                self.assertEqual(report['engine_adapter']['route'], 'backend_conflict')
                self.assertFalse(report['engine_adapter']['launch_supported'])
                self.assertNotIn('dual_runtime_il2cpp_player', report['issues'])

    def test_duplicate_core_assemblies_do_not_supply_combined_wrappers(self):
        self.mono()
        self.core('wrappers')
        self.core('wrong-signatures', 'SecondCore.dll')
        self.adapter('ambiguous_core')
        self.assert_launch_refused('ambiguous_core')
    @unittest.skipUnless(os.name == 'nt', 'Windows apphost fixture')
    def test_pin_survives_launch_and_rejects_dependency_change(self):
        # Only the local controller help command runs. No loader or game is deployed.
        for suffix in ('.dll', '.runtimeconfig.json', '.deps.json'):
            shutil.copy2(CLI.with_suffix(suffix), self.root)
        shutil.copy2(CLI.with_suffix('.exe'), self.exe)
        self.mono()
        self.core('wrappers')
        fingerprint = self.adapter('mono_candidate', mono=True)
        def launch(directory, *options, expected=fingerprint):
            pin = ['--expected-adapter-sha256', expected] if expected else []
            return subprocess.run(['dotnet', str(CLI), 'launch', '--exe', str(self.exe),
                                   '--game-arg', 'help', '--prepared', 'true', '--session-dir', str(directory),
                                   *pin, *options, '--timeout-seconds', '5'],
                                  capture_output=True, text=True, timeout=15)
        session = self.scope/'accepted'
        result = launch(session)
        # Help exits without an injector. Reaching readiness would be a false positive.
        self.assertEqual(result.returncode, 3, result.stdout)
        self.assertIn('state: "stopped"', result.stdout)
        self.assertIn('adapter_inputs_sha256: "' + fingerprint + '"', result.stdout)
        self.assertIn('UGEVR launch', (session/'process-stdout.log').read_text())
        run = json.loads(next(line[8:] for line in result.stdout.splitlines() if line.startswith('run_id: ')))
        retry = ['--retry-session-dir', str(session), '--retry-run-id', run]
        same = launch(self.scope/'same-build', *retry, expected=None)
        self.assertEqual(same.returncode, 3, same.stdout)
        self.assertIn('retry_of_run_id: "' + run + '"', same.stdout)
        self.assertIn('adapter_inputs_sha256: "' + fingerprint + '"', same.stdout)
        self.core('pipeline')
        changed = self.adapter('mono_candidate', mono=True)
        self.assertNotEqual(changed, fingerprint)
        for expected, message in [(None, 'Adapter inputs changed'), (changed, 'previous adapter inputs')]:
            directory = self.scope/'retry-rejected'
            attempt = launch(directory, *retry, expected=expected)
            self.assertEqual(attempt.returncode, 2, attempt.stdout)
            self.assertIn(message, attempt.stdout)
            self.assertFalse(directory.exists())
        refused = self.scope/'rejected'
        result = launch(refused)
        self.assertEqual(result.returncode, 2, result.stdout)
        self.assertIn('Adapter inputs changed', result.stdout)
        self.assertFalse(refused.exists())
    @unittest.skipUnless(os.name == 'nt', 'Windows deployment fixture')
    def test_pin_rechecks_direct_executable_after_deployment(self):
        self.mono()
        self.core('wrappers')
        shutil.copy2(CLI.with_suffix('.exe'), self.exe)
        original = self.exe.read_bytes()
        payload = self.scope/'payload'
        write(payload/self.exe.name, b'changed executable fixture')
        session = self.scope/'changed-player'
        env = dict(os.environ, PATH=str(POWERSHELL.parent) + os.pathsep + os.environ['PATH'])
        result = subprocess.run(['dotnet', str(CLI), 'launch', '--exe', str(self.exe),
                                 '--session-dir', str(session), '--game-root', str(self.root),
                                 '--distribution-root', str(payload), '--replace-path', self.exe.name,
                                 '--deployment-script', str(ROOT/'scripts/Deploy-Session.ps1'),
                                 '--timeout-seconds', '15'], env=env, capture_output=True, text=True, timeout=25)
        self.assertEqual(result.returncode, 3, result.stdout)
        self.assertIn('Executable changed after preflight', result.stdout)
        self.assertIn('process_id: "0"', result.stdout.splitlines())
        # launch reports the first failure while the supervisor still owns restoration.
        deadline = time.monotonic() + 15
        while True:
            status = subprocess.run(['dotnet', str(CLI), 'status', '--session-dir', str(session)],
                                    capture_output=True, text=True, timeout=5)
            if 'cleanup_complete: "true"' in status.stdout:
                break
            if time.monotonic() >= deadline:
                self.fail(status.stdout)
            time.sleep(.1)
        self.assertIn('deployment_restored: "true"', status.stdout)
        self.assertEqual(self.exe.read_bytes(), original)

    @unittest.skipUnless(os.name == 'nt' and (ROOT/'downloads/BepInEx_win_x64_5.4.23.5.zip').is_file(),
                         'Windows pinned offline release required')
    def test_loader_product_clean_deployment_and_restore(self):
        self.deployment_refusal(False)

    @unittest.skipUnless(os.name == 'nt' and (ROOT/'downloads/BepInEx_win_x64_5.4.23.5.zip').is_file(),
                         'Windows pinned offline release required')
    def test_loader_product_deployment_backend_swap(self):
        self.deployment_refusal(True)

    def deployment_refusal(self, mixed):
        self.mono()
        self.core('wrappers')
        write(self.root/'UnityPlayer.dll', native(dll=True, exports=['UnityMain']))
        archive = ROOT/'downloads/BepInEx_win_x64_5.4.23.5.zip'
        self.assertEqual(hashlib.sha256(archive.read_bytes()).hexdigest(),
                         '82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4')
        payload = self.scope/'pinned payload'
        with zipfile.ZipFile(archive) as z:
            z.extractall(payload)
        write(payload/'BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll', self.managed['injector'].read_bytes())
        script = ROOT/'scripts/Deploy-Session.ps1'
        if mixed:
            # Introduce the competing backend after preflight but before the
            # real deployer records the payload, so restoration covers it too.
            write(self.scope/'swap/GameAssembly.dll', native(exports=['il2cpp_domain_get','il2cpp_runtime_invoke'], dll=True))
            write(self.scope/'swap'/self.data.name/'il2cpp_data/Metadata/global-metadata.dat', struct.pack('<II',0xfab11baf,24))
            actual = str(script).replace("'", "''")
            script = self.scope/'swap.ps1'
            script.write_text(
                "param($Operation,$GameRoot,$DistributionRoot,$SessionDirectory,$ReplaceRelativePath)\n"
                "if ($Operation -eq 'Deploy') { Copy-Item -Recurse -Path \"$PSScriptRoot/swap/*\" -Destination $DistributionRoot }\n"
                f"& '{actual}' @PSBoundParameters\n")
        else:
            write(payload/self.exe.name, b'non-executable refusal fixture')
        def inventory():
            return {p.relative_to(self.root): p.read_bytes() for p in self.root.rglob('*') if p.is_file()}
        before = inventory()
        session = self.scope/'pinned session'
        env = dict(os.environ, PATH=str(POWERSHELL.parent) + os.pathsep + os.environ['PATH'])
        result = subprocess.run(['dotnet', str(CLI), 'launch', '--exe', str(self.exe),
                                 '--session-dir', str(session), '--game-root', str(self.root),
                                 '--distribution-root', str(payload), '--replace-path', self.exe.name,
                                 '--deployment-script', str(script),
                                 '--timeout-seconds', '20'], env=env, capture_output=True, text=True, timeout=35)
        self.assertEqual(result.returncode, 3, result.stdout)
        self.assertIn('loader_product: "BepInEx_win_x64_5.4.23.5"', result.stdout)
        self.assertIn('backend_conflict' if mixed else 'Executable changed after preflight', result.stdout)
        self.assertIn('process_id: "0"', result.stdout.splitlines())
        deadline = time.monotonic() + 20
        while True:
            status = subprocess.run(['dotnet', str(CLI), 'status', '--session-dir', str(session)],
                                    capture_output=True, text=True, timeout=10)
            if 'cleanup_complete: "true"' in status.stdout:
                break
            if time.monotonic() >= deadline:
                self.fail(status.stdout)
            time.sleep(.1)
        self.assertIn('deployment_restored: "true"', status.stdout)
        self.assertEqual(inventory(), before)
    def test_pe_architectures_are_file_facts_never_support(self):
        for machine,name in [(0x8664,'x64'),(0x14c,'x86'),(0xaa64,'arm64'),(0x9999,'other_or_unknown')]:
            with self.subTest(machine=machine):
                write(self.exe,native(machine));r=self.cli();self.assertEqual(r['selected_executable']['pe']['machine'],name)
                self.assertEqual(r['unity']['interpretation'],'unconfirmed');self.assertEqual(r['active_graphics_api'],'unknown')
    def test_non_pe_truncation_offsets_and_size_refuse_bounded(self):
        cases=[b'not Unity',b'MZ'+b'\0'*62,native()[:150]]
        corrupt=bytearray(native());struct.pack_into('<I',corrupt,60,0xffffffff);cases.append(corrupt)
        for content in cases:
            write(self.exe,content);r=self.cli(expected=2);self.assertIn(r['selected_executable']['state'],['refused','malformed'])
        with self.exe.open('wb') as stream:stream.truncate(134217729)
        r=self.cli(expected=2);self.assertEqual(r['selected_executable']['reason_code'],'artifact_size_exceeded')
    def test_filename_only_backend_decoys_remain_unknown(self):
        write(self.root/'GameAssembly.dll',native(dll=True));write(self.root/'UnityPlayer.dll',native(version=(2021,3,12,0),dll=True))
        write(self.data/'il2cpp_data/Metadata/global-metadata.dat',b'not metadata');self.core(filename='Renamed.dll')
        write(self.root/'MonoBleedingEdge/EmbedRuntime/mono-2.0-bdwgc.dll',native(dll=True))
        r=self.cli();self.assertEqual(r['backend']['interpretation'],'unknown')
        self.assertFalse(r['backend']['mono_export_evidence']);self.assertFalse(r['backend']['il2_cpp_export_and_header_evidence'])
        self.assertFalse(any(v['artifact']=='UnityPlayer.dll' for v in r['unity']['version_evidence']))
    def test_content_backed_mono_and_exact_metadata_identity(self):
        self.core(filename='ArbitraryName.dll');self.mono();r=self.cli()
        self.assertEqual(r['backend']['interpretation'],'mono_content_candidate');self.assertEqual(r['unity']['interpretation'],'unity_content_candidate')
        a=self.artifact(r,'Game_Data/Managed/ArbitraryName.dll');self.assertEqual(a['pe']['managed']['assembly_name'],'UnityEngine.CoreModule');self.assertEqual(len(a['sha256']),64)
    def test_content_backed_il2cpp_and_mixed_backend_ambiguity(self):
        self.il2cpp();r=self.cli();self.assertEqual(r['backend']['interpretation'],'il2cpp_content_candidate')
        self.assertEqual(self.artifact(r,'Game_Data/il2cpp_data/Metadata/global-metadata.dat')['il2_cpp_metadata_version'],24)
        self.mono();r=self.cli();self.assertEqual(r['backend']['interpretation'],'ambiguous_mono_and_il2cpp_content')
    def test_architecture_disagreement_remains_ambiguous(self):
        self.mono(0x14c);r=self.cli();self.assertEqual(r['backend']['interpretation'],'ambiguous_architecture_evidence')
    def test_managed_and_native_version_sources_disagreement(self):
        self.core();write(self.root/'UnityPlayer.dll',native(exports=['UnityMain'],version=(2021,3,12,0),dll=True))
        r=self.cli();self.assertEqual(r['unity']['version_family'],'2021.3.12')
        self.assertEqual({v['source'] for v in r['unity']['version_evidence']},{'managed_version_attribute','pe_fixed_product_version'})
        self.core('conflict');r=self.cli();self.assertEqual(r['unity']['version_state'],'conflicting_version_evidence');self.assertIsNone(r['unity']['version_family'])
    def test_pipeline_artifact_is_not_active_pipeline(self):
        self.core('pipeline');r=self.cli();self.assertEqual(r['pipeline']['active_pipeline'],'unknown')
        self.assertEqual(r['pipeline']['retained_artifacts'][0]['identity'],'Unity.RenderPipelines.Universal.Runtime');self.assertFalse(r['pipeline']['absence_proves_built_in'])
    def test_pipeline_reference_without_package_does_not_prove_active_pipeline(self):
        self.core('reference');r=self.cli()
        retained=r['pipeline']['retained_artifacts'];self.assertEqual(len(retained),1)
        self.assertEqual(retained[0]['identity'],'RetainedReference')
        self.assertEqual(retained[0]['references'],['Unity.RenderPipelines.Universal.Runtime, Version=1.0.0.0'])
        self.assertEqual(r['pipeline']['active_pipeline'],'unknown')
    def test_loader_content_conflict_has_no_automatic_remedy(self):
        write(self.root/'BepInEx/core/BepInEx.dll',self.managed['bep'].read_bytes());write(self.root/'MelonLoader/MelonLoader.dll',self.managed['melon'].read_bytes())
        r=self.cli();self.assertEqual(r['loader']['interpretation'],'potential_loader_conflict');self.assertEqual(r['loader']['compatibility'],'unknown')
    def test_export_ordinal_and_resource_offsets_refuse(self):
        b=bytearray(native(exports=['mono_get_root_domain'],dll=True));struct.pack_into('<H',b,0x480,12)
        write(self.root/'MonoBleedingEdge/EmbedRuntime/mono-2.0-bdwgc.dll',b);r=self.cli()
        self.assertEqual(self.artifact(r,'MonoBleedingEdge/EmbedRuntime/mono-2.0-bdwgc.dll')['reason_code'],'export_ordinal_out_of_range');self.assertEqual(r['backend']['interpretation'],'unknown')
        b=bytearray(native(version=(2021,3,12,0),dll=True));struct.pack_into('<I',b,0xa14,0x8000ffff)
        write(self.root/'UnityPlayer.dll',b);r=self.cli();self.assertEqual(self.artifact(r,'UnityPlayer.dll')['reason_code'],'resource_offset_out_of_range')
    def test_native_managed_inventory_retains_malformed_version_diagnostic(self):
        self.mono()
        self.core('wrappers')
        inventory = self.data / 'Managed/Utility.dll'
        relative = 'Game_Data/Managed/Utility.dll'
        valid = native(exports=['UnityMain'], version=(2021, 3, 12, 0), dll=True)
        write(inventory, valid)
        artifact = self.artifact(self.cli(), relative)
        self.assertEqual(artifact['pe']['fixed_product_versions'], ['2021.3.12.0'])
        self.assertNotIn('version_resource_issue', artifact['pe'])

        bad = bytearray(valid)
        struct.pack_into('<H', bad, 0xb00, 0)
        # A second valid leaf cannot contribute version evidence after the first fails.
        struct.pack_into('<H', bad, 0xa4e, 2)
        struct.pack_into('<II', bad, 0xa58, 0x40a, 0x70)
        struct.pack_into('<IIII', bad, 0xa70, 0x1a00, 92, 0, 0)
        bad[0xc00:0xc00 + 92] = valid[0xb00:0xb00 + 92]
        write(inventory, bad)
        report = self.cli()
        artifact = self.artifact(report, relative)
        self.assertEqual(artifact['state'], 'observed')
        self.assertEqual(artifact['sha256'], hashlib.sha256(bad).hexdigest())
        self.assertEqual(artifact['pe']['version_resource_issue'], 'version_block_invalid')
        self.assertEqual(artifact['pe']['fixed_product_versions'], [])
        self.assertTrue(report['evidence_complete'])
        self.assertEqual(report['engine_adapter']['route'], 'mono_candidate')

        module = self.root / 'UnityPlayer.dll'
        write(module, bad)
        report = self.cli()
        self.assertEqual(self.artifact(report, module.name)['reason_code'], 'version_block_invalid')
        self.assertFalse(report['evidence_complete'])
        module.unlink()

        # The second leaf must still be checked for backing after the first fails.
        struct.pack_into('<I', bad, 0xa70, 0x4000)
        write(inventory, bad)
        report = self.cli()
        self.assertEqual(self.artifact(report, relative)['reason_code'], 'rva_outside_backed_section')
        self.assertFalse(report['evidence_complete'])

        # The inventory role alone is insufficient. A CLR-bearing assembly
        # with the same invalid version block must still be refused.
        managed = bytearray(self.managed['wrappers'].read_bytes())
        key = managed.index('VS_VERSION_INFO'.encode('utf-16le'))
        struct.pack_into('<H', managed, key - 6, 0)
        write(inventory, managed)
        report = self.cli()
        self.assertEqual(self.artifact(report, relative)['reason_code'], 'version_block_invalid')
        self.assertFalse(report['evidence_complete'])
        self.assertFalse(report['engine_adapter']['launch_supported'])

    def test_zero_fill_exported_data_and_placeholder_version(self):
        # Valid native export tables can contain unrelated data in virtual-only BSS.
        b=bytearray(native(exports=['mono_get_root_domain','mono_runtime_invoke','mono_data'],dll=True))
        struct.pack_into('<I',b,0x200+0x180+8,0x3500)
        section=0x98+240;struct.pack_into('<I',b,section+8,0x3000)
        write(self.root/'MonoBleedingEdge/EmbedRuntime/mono-2.0-bdwgc.dll',b)
        write(self.root/'UnityPlayer.dll',native(exports=['UnityMain'],version=(0,0,0,0),dll=True))
        self.core();r=self.cli();self.assertEqual(r['backend']['interpretation'],'mono_content_candidate')
        self.assertEqual(r['unity']['version_family'],'2021.3.12');self.assertEqual(r['unity']['version_state'],'version_family_evidence')
        zero=next(v for v in r['unity']['version_evidence'] if v['value']=='0.0.0.0');self.assertIsNone(zero['family'])
        struct.pack_into('<I',b,0x200+0x180,0x3500)
        write(self.root/'MonoBleedingEdge/EmbedRuntime/mono-2.0-bdwgc.dll',b)
        r=self.cli();self.assertEqual(r['backend']['interpretation'],'unknown')
    def test_data_adjacent_embedded_mono_location(self):
        write(self.data/'Mono/EmbedRuntime/mono.dll',native(exports=['mono_get_root_domain','mono_runtime_invoke'],dll=True))
        self.assertEqual(self.cli()['backend']['interpretation'],'mono_content_candidate')
    def test_mono_inventory_capacity_with_fixed_loader_probes(self):
        self.mono()
        self.core('wrappers')
        assembly = self.managed['bep'].read_bytes()
        for i in range(463):
            write(self.data/'Managed'/f'a{i:03}.dll', assembly)
        report=self.cli()
        self.assertTrue(report['discovery_complete'])
        self.assertEqual(report['engine_adapter']['route'],'mono_candidate')
        self.assertEqual(report['scope']['files_attempted'], 512)
        self.assertEqual(report['scope']['maximum_output_bytes'], 524288)
        self.assertTrue(report['engine_adapter']['launch_supported'])
        self.assertEqual(self.artifact(report, 'Game_Data/Managed/a462.dll')['sha256'], hashlib.sha256(assembly).hexdigest())
        write(self.data/'Managed'/'overflow.dll', assembly)
        refused = self.cli(expected=2)
        self.assertIn('artifact_count_exceeded', refused['issues'])
        self.assertFalse(refused['engine_adapter']['launch_supported'])
        self.assertIsNone(refused['engine_adapter']['inputs_sha256'])
    def test_bounded_artifact_inventory_is_never_complete_subset(self):
        for i in range(513):write(self.data/'Managed'/f'a{i:03}.dll',native(dll=True))
        r=self.cli(expected=2);self.assertFalse(r['discovery_complete']);self.assertIn('artifact_count_exceeded',r['issues']);self.assertEqual(r['scope']['files_attempted'],512)
        self.assertEqual(r['backend']['interpretation'],'unknown_incomplete_inventory')
    def test_directory_count_bound_and_no_implicit_other_data_selection(self):
        self.data.rmdir();(self.root/'Other_Data').mkdir();r=self.cli();self.assertIsNone(r['scope']['data_directory']);self.assertIn('Other_Data',r['scope']['adjacent_data_candidates'])
        for i in range(1025):write(self.root/f'entry{i:04}.txt',b'')
        r=self.cli(expected=2);self.assertIn('directory_entry_count_exceeded',r['issues']);self.assertFalse(r['discovery_complete'])
    def test_output_read_only_hashes_and_no_target_execution(self):
        self.core();self.mono();before={str(p.relative_to(self.root)):hashlib.sha256(p.read_bytes()).hexdigest() for p in self.root.rglob('*') if p.is_file()}
        r=self.cli();after={str(p.relative_to(self.root)):hashlib.sha256(p.read_bytes()).hexdigest() for p in self.root.rglob('*') if p.is_file()};self.assertEqual(before,after)
        self.assertEqual(r['vr_runtime_state'],'unobserved');self.assertEqual(r['backend']['callable_implementations'],'unobserved')
        source=(ROOT/'controller/UGEVR.Controller/PlayerInspection.cs').read_text();self.assertNotRegex(source,r'(Assembly\.(Load|LoadFrom|LoadFile)|Process\.Start|NativeLibrary\.Load)\s*\(')
    def test_default_yaml_matches_json_structure(self):
        try:import yaml
        except ImportError:self.skipTest('PyYAML is only a development check dependency; shipping has none')
        expected=self.cli();p=subprocess.run(['dotnet',str(CLI),'inspect','--game-exe',str(self.exe)],capture_output=True,text=True,timeout=15)
        self.assertEqual(p.returncode,0);self.assertEqual(yaml.safe_load(p.stdout),expected)
    def test_invalid_arguments_are_versioned_structured_refusal(self):
        r=self.cli(exe=Path('relative.exe'),expected=2);self.assertEqual(r['reason_code'],'absolute_game_executable_required')
        p=subprocess.run(['dotnet',str(CLI),'inspect','--game-exe',str(self.exe),'--format','bad'],capture_output=True,text=True,timeout=15)
        self.assertEqual(p.returncode,2);self.assertIn('unsupported_output_format',p.stdout)
    @unittest.skipUnless(os.name=='nt','actual NTFS ACL failure')
    def test_actual_file_and_directory_access_denial(self):
        self.core();target=self.data/'Managed/UnityEngine.CoreModule.dll'
        helper=ROOT/'tests/inspect_acl.ps1';sddl=self.scope/'original.sddl'
        for path in (target,target.parent):
            p=subprocess.run([str(POWERSHELL),'-NoProfile','-NonInteractive','-File',str(helper),'deny',str(self.scope),str(path),str(sddl)],capture_output=True,text=True,timeout=10);self.assertEqual(p.returncode,0,p.stderr)
            try:
                r=self.cli(expected=0 if path==target else 2)
                if path==target:self.assertEqual(self.artifact(r,'Game_Data/Managed/UnityEngine.CoreModule.dll')['state'],'inaccessible');self.assertFalse(r['evidence_complete'])
                else:self.assertFalse(r['discovery_complete']);self.assertIn('directory_access_denied',r['issues'])
            finally:
                p=subprocess.run([str(POWERSHELL),'-NoProfile','-NonInteractive','-File',str(helper),'restore',str(self.scope),str(path),str(sddl)],capture_output=True,text=True,timeout=10);self.assertEqual(p.returncode,0,p.stderr)
        self.assertEqual(target.read_bytes(),self.managed['core'].read_bytes())
    @unittest.skipUnless(os.name=='nt','Windows junction refusal')
    def test_reparse_directory_not_followed(self):
        self.data.rmdir();outside=self.scope/'outside';outside.mkdir();write(outside/'Managed/UnityEngine.CoreModule.dll',self.managed['core'].read_bytes())
        p=subprocess.run(['cmd','/c','mklink','/J',str(self.data),str(outside)],capture_output=True,text=True,timeout=5);self.assertEqual(p.returncode,0,p.stderr)
        try:
            r=self.cli(expected=2);self.assertIn('reparse_path_refused',r['issues']);self.assertFalse(r['discovery_complete']);self.assertFalse(any(a['role']=='managed_inventory' for a in r['artifacts']))
        finally:os.rmdir(self.data)
        self.assertEqual((outside/'Managed/UnityEngine.CoreModule.dll').read_bytes(),self.managed['core'].read_bytes())

if __name__=='__main__':unittest.main(verbosity=2)
