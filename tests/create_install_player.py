"""Build a data-only Mono candidate for the extracted distribution test."""
from pathlib import Path
import sys
import tempfile

from test_inspect_cli import WRAPPERS, build_managed, native, write


def create(game):
    game.mkdir()
    with tempfile.TemporaryDirectory(prefix='ugevr-install-core-') as directory:
        core = build_managed(Path(directory)/'core', 'UnityEngine.CoreModule',
                             '2021.3.12.0', '2021.3.12f1', WRAPPERS)
        write(game/'Example_Data/Managed'/core.name, core.read_bytes())
    write(game/'Example.exe', native())
    write(game/'MonoBleedingEdge/EmbedRuntime/mono-2.0-bdwgc.dll',
          native(exports=['mono_get_root_domain', 'mono_runtime_invoke'], dll=True))


if __name__ == '__main__':
    create(Path(sys.argv[1]))
