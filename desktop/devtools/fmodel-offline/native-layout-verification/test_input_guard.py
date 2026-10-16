"""Explicitly synthetic mutation of a copied asset; original assets untouched."""
from pathlib import Path
import json,shutil,struct,subprocess,sys
root=Path(__file__).resolve().parent;work=root.parent
fixture=root/'synthetic-mutated-copies'
if not fixture.exists():
    shutil.copytree(work/'fidelity-pass/copied-io',fixture)
    manifest=json.loads((fixture/'manifest.json').read_text())
    target=next(p for p in manifest['packages'] if p['path'].endswith('/BasePlayerCharacter.uasset'))
    package=fixture/target['folder']/'package.zen';data=bytearray(package.read_bytes())
    struct.pack_into('<f',data,59688,.6);package.write_bytes(data)
    (fixture/'SYNTHETIC_MUTATION.json').write_text(json.dumps(dict(synthetic=True,changed_offset=59688,original_float=.7,mutated_float=.6,purpose='candidate reader must reject content inconsistent with its authorized package hash')))
output=root/sys.argv[1]
result=subprocess.run(['dotnet',str(root/'runtime/NativeLayoutProbe.dll'),str(work/'approved-fmodel/bundle'),str(fixture),str(work/'mapping-trial/VALORANT_13.06_format4_no_version_metadata.usmap'),'observed-overlay',str(output),str(work/'fidelity-defaults-pass/three-character-requests.json')],capture_output=True,text=True)
(root/(sys.argv[1]+'.log')).write_text(result.stdout+result.stderr)
assert result.returncode!=0,'Reader accepted a synthetic altered package despite its original manifest hash'
assert not(output/'native-layout-audit.json').exists(),'Altered package published an audit as trusted input'
print(json.dumps(dict(passed=True,synthetic_modified_package_rejected=True,exit_code=result.returncode)))
