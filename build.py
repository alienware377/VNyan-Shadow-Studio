"""Builds ShadowStudio.dll, and with --bundle also ShadowStudio.vnobj.

Usage: python build.py "<your VNyan folder>" [--bundle] [--out <build folder>]
The build folder (default: build/ next to this script) holds the Unity project and dist output.
"""
import os, shutil, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
VNYAN = sys.argv[1]
OUT = sys.argv[sys.argv.index('--out') + 1] if '--out' in sys.argv else os.path.join(HERE, 'build')
MGD = os.path.join(VNYAN, 'VNyan_Data', 'Managed')
UNITY = os.environ.get('UNITY', r'C:\Program Files\Unity\Hub\Editor\2022.3.22f1\Editor\Unity.exe')
DATA = os.path.join(os.path.dirname(UNITY), 'Data')
PROJ = os.path.join(OUT, '_unitybuild')
PLUG = os.path.join(PROJ, 'Assets', 'Plugins')
EDITOR = os.path.join(PROJ, 'Assets', 'Editor')
DIST = os.path.join(OUT, 'dist')
REFS = ['mscorlib', 'netstandard', 'System', 'System.Core', 'UnityEngine', 'UnityEngine.CoreModule', 'UnityEngine.UI',
        'UnityEngine.UIModule', 'UnityEngine.TextRenderingModule', 'UnityEngine.InputLegacyModule', 'UnityEngine.IMGUIModule',
        'UnityEngine.UnityWebRequestModule', 'UnityEngine.PhysicsModule', 'UnityEngine.AnimationModule', 'UnityEngine.ImageConversionModule', 'Newtonsoft.Json', 'VNyanInterface']
SRC = ['Config.cs', 'ShadowStudioPlugin.cs', 'Diag.cs', 'Overlay.cs', 'Paint.cs', 'Parts.cs', 'Presets.cs', 'ShadowWindow.cs', 'PluginChrome.cs']

for d in (PLUG, EDITOR, DIST):
    os.makedirs(d, exist_ok=True)
dll = os.path.join(DIST, 'ShadowStudio.dll')
args = [os.path.join(DATA, 'NetCoreRuntime', 'dotnet.exe'), os.path.join(DATA, 'DotNetSdkRoslyn', 'csc.dll'),
        '-noconfig', '-nologo', '-target:library', '-nostdlib+', '-optimize+', '-deterministic', '-out:' + dll]
args += ['-reference:' + os.path.join(MGD, r + '.dll') for r in REFS]
args += [os.path.join(HERE, s) for s in SRC]
r = subprocess.run(args)
if r.returncode:
    sys.exit(r.returncode)
print('built', dll)

if '--bundle' in sys.argv:
    shutil.copy2(dll, PLUG)
    for n in ('VNyanInterface.dll', 'Newtonsoft.Json.dll'):
        shutil.copy2(os.path.join(MGD, n), PLUG)
    shutil.copy2(os.path.join(HERE, 'unity', 'ShadowStudioBuild.cs'), EDITOR)
    shutil.copy2(os.path.join(HERE, 'unity', 'ShadowOverlay.shader'), os.path.join(PROJ, 'Assets'))
    out = os.path.join(PROJ, 'AssetBundles', 'ShadowStudio.vnobj')
    if os.path.exists(out):
        os.remove(out)
    subprocess.run([UNITY, '-batchmode', '-quit', '-nographics', '-projectPath', PROJ, '-executeMethod', 'ShadowStudioBuild.Build',
                    '-logFile', os.path.join(PROJ, 'build.log')])
    if not os.path.exists(out):
        sys.exit('bundle failed, see ' + os.path.join(PROJ, 'build.log'))
    shutil.copy2(out, DIST)
    print('built', out)
