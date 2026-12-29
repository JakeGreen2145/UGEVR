"""First-launch confirmation with a temporary player whose only command is controller help."""
import os
import shutil
import struct
import subprocess
import tempfile
import threading
import unittest
from pathlib import Path

from test_inspect_cli import CLI, ROOT, WRAPPERS, build_managed, native, write

UI = ROOT / 'frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.exe'


@unittest.skipUnless(os.name == "nt", "Fixture requires a runnable Windows PE apphost")
class Launch(unittest.TestCase):
    def test_inspect_confirm_and_revalidate(self):
        with tempfile.TemporaryDirectory(prefix='UGEVR launch ') as folder:
            scope = Path(folder)
            game = scope / 'game'
            game.mkdir()
            exe = game / 'Player.exe'
            for suffix in ('.dll', '.runtimeconfig.json', '.deps.json'):
                shutil.copy2(CLI.with_suffix(suffix), game)
            shutil.copy2(CLI.with_suffix('.exe'), exe)
            session = scope / 'fresh'
            env = dict(os.environ, UGEVR_FRONTEND_HOME=str(scope / 'preferences'))
            args = [str(UI), 'launch', '--exe', str(exe), '--prepared', 'true', '--game-arg', 'help',
                    '--timeout-seconds', '5', '--session-dir', str(session)]

            def run(answer, code, *extra):
                result = subprocess.run([*args, *extra], input=answer+'\n', text=True, capture_output=True,
                                        env=env, timeout=20)
                self.assertEqual(result.returncode, code, result.stdout + result.stderr)
                if code == 2:
                    self.assertFalse(session.exists(), result.stdout)
                return result.stdout

            confirm = 'LAUNCH Player.exe'
            self.assertNotIn('Type LAUNCH', run(confirm, 2))
            module = game/'GameAssembly.dll'
            metadata = game/'Player_Data/il2cpp_data/Metadata/global-metadata.dat'
            write(module, native(exports=['il2cpp_domain_get', 'il2cpp_runtime_invoke'], dll=True))
            write(metadata, struct.pack('<II', 0xfab11baf, 24))
            refusal = run(confirm, 2)
            self.assertIn('Adapter preflight refused (il2cpp_host_unavailable)', refusal)
            self.assertIn('missing_direct_icall_exports', refusal)
            self.assertNotIn('Type LAUNCH', refusal)
            module.unlink()
            metadata.unlink()
            core = build_managed(scope/'core', 'UnityEngine.CoreModule', '2021.3.12.0', '2021.3.12f1', WRAPPERS)
            write(game/'Player_Data/Managed'/core.name, core.read_bytes())
            mono = game/'MonoBleedingEdge/EmbedRuntime/mono-2.0-bdwgc.dll'
            write(mono, native(exports=['mono_get_root_domain', 'mono_runtime_invoke'], dll=True))
            proxy = game/'winhttp.dll'
            write(proxy, native(dll=True))
            refusal = run(confirm, 2)
            self.assertIn('Loader preflight refused (partial_or_unknown)', refusal)
            self.assertNotIn('Type LAUNCH', refusal)
            proxy.unlink()
            self.assertIn('Cancelled', run('LAUNCH Other.exe', 2))
            self.assertIn('retry-launch', run(confirm, 2, '--retry-session-dir', str(scope/'old')))
            self.assertIn('Adapter inputs changed', run(confirm, 2, '--expected-adapter-sha256', '0'*64))
            # Change a valid inspected binary after the prompt, before confirmation.
            with subprocess.Popen(args, text=True, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                  stderr=subprocess.STDOUT, env=env) as child:
                deadline = threading.Timer(20, child.kill)
                deadline.start()
                try:
                    for line in child.stdout:
                        if line.startswith('Type LAUNCH '):
                            break
                    else:
                        self.fail('Missing confirmation prompt')
                    with mono.open('ab') as stream:
                        stream.write(b'changed')
                    output, _ = child.communicate(confirm+'\n', timeout=20)
                    self.assertEqual(child.returncode, 2, output)
                    self.assertIn('Adapter inputs changed', output)
                    self.assertFalse(session.exists())
                finally:
                    deadline.cancel()
                    if child.poll() is None:
                        child.kill()
            result = run(confirm, 3)
            self.assertIn('New launch result', result)
            self.assertIn('adapter_inputs_sha256:', (session/'session.yaml').read_text())
            self.assertIn('UGEVR launch', (session/'process-stdout.log').read_text())


if __name__ == '__main__':
    unittest.main()
