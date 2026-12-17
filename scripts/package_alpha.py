"""Build two private Windows test archives using only local official references.

Set CuManagedDir and BepCore to the official Managed and BepInEx/core folders.
Run python scripts/package_alpha.py --assist ../CUNeural_Assist --out build/alpha
with the .NET 8 SDK. No release or upload operations.
"""
import argparse
import hashlib
import os
from pathlib import Path
import subprocess
from zipfile import ZipFile, ZIP_DEFLATED

ROOT = Path(__file__).resolve().parents[1]
VERSION = '0.1.0-alpha'
PLUGIN = 'BepInEx/plugins/CUNeural/'


def revision(repo):
    return subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=repo, text=True).strip()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--assist', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    assist = args.assist.resolve()
    managed = Path(os.environ['CuManagedDir']).resolve()
    core = Path(os.environ['BepCore']).resolve()
    runtime_project = assist / 'src/CUNeural.Runtime/CUNeural.Runtime.csproj'
    official = assist / 'optional/OfficialPC'
    binaries = official / 'bin/Release/netstandard2.1'
    runtime = binaries / 'CUNeural.Runtime.dll'
    env = dict(os.environ, CuManagedDir=str(managed), BepCore=str(core),
               RuntimePath=str(runtime), RuntimeProject=str(runtime_project))

    def dotnet(*args):
        subprocess.run(['dotnet', *args], env=env, check=True, cwd=ROOT)

    dotnet('run', '--project', assist / 'tools/pc-check', '--', managed / 'Assembly-CSharp.dll')
    dotnet('build', official, '-c', 'Release')
    dotnet('build', 'plugin/Navigator.csproj', '-c', 'Release')
    dotnet('build', 'tools/Monitor', '-c', 'Release')
    dotnet('run', '--project', 'tools/RuntimeCheck', '-c', 'Release')
    args.out.mkdir(parents=True, exist_ok=True)
    common = {
        PLUGIN + runtime.name: runtime,
        'tools/CUNeuralMonitor.exe': ROOT / 'tools/Monitor/bin/Release/net472/CUNeuralMonitor.exe',
        'INSTALL_KO.md': ROOT / 'docs/ALPHA_INSTALL_KO.md',
    }
    projects = {
        'Navigator': {
            PLUGIN + 'CUNeuralNavigator.dll': ROOT / 'plugin/bin/Release/netstandard2.1/CUNeuralNavigator.dll',
            'examples/org.cuneural.navigator.example.cfg': ROOT / 'config/org.cuneural.navigator.example.cfg',
            'WINDOWS_VALIDATION.md': ROOT / 'docs/WINDOWS_VALIDATION.md',
        },
        'Assist': {
            PLUGIN + 'CUNeural.Assist.Core.dll': binaries / 'CUNeural.Assist.Core.dll',
            PLUGIN + 'CUNeural.Assist.OfficialPC.dll': binaries / 'CUNeural.Assist.OfficialPC.dll',
            'examples/CUNeural_Assist.example.ini': official / 'CUNeural_Assist.example.ini',
        },
    }
    for name, files in projects.items():
        path = args.out / f'CUNeural_{name}-v{VERSION}-win64.zip'
        info = (f'CUNeural {name} v{VERSION} | private test build\n'
                f'Navigator and monitor {revision(ROOT)}\nAssist and runtime {revision(assist)}\n'
                'Official PC 1.0.1 / BepInEx x64 5.4.23.6 / Windows validation pending\n')
        data = {key: src.read_bytes() for key, src in {**common, **files}.items()}
        data['VERSION.txt'] = info.encode()
        data['SHA256SUMS.txt'] = ''.join(
            f'{hashlib.sha256(content).hexdigest()}  {key}\n' for key, content in data.items()).encode()
        with ZipFile(path, 'w', ZIP_DEFLATED) as archive:
            for key, content in data.items():
                archive.writestr(key, content)
        with ZipFile(path) as archive:
            if archive.testzip() or any(archive.read(k) != v for k, v in data.items()):
                raise RuntimeError(f'Invalid package: {path}')
        print(hashlib.sha256(path.read_bytes()).hexdigest(), path.name)


if __name__ == '__main__':
    main()
