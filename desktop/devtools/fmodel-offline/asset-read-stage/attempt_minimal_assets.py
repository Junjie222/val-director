from pathlib import Path
import json,sys
from cooked_io import Toc
work=Path(__file__).resolve().parents[1]
output=work/(sys.argv[1] if len(sys.argv)>1 else 'actual-cooked-assets-attempt');output.mkdir(exist_ok=False)
decoder=Path(sys.argv[2]).resolve() if len(sys.argv)>2 else work/'CookedBlockDecode/bin/Release/net10.0/CookedBlockDecode.dll'
root=Path(r'E:\Riot Games\VALORANT\live\ShooterGame\Content\Paks')
targets=[('pakchunk0-WindowsClient.utoc','../../../ShooterGame/Content/Equippables/Guns/Sidearms/Compact/S0/1P/Models/GN_Compact_S0_Skelmesh.uasset','compact-first-person'),('pakchunk0-WindowsClient.utoc','../../../ShooterGame/Content/Characters/AggroBot/S0/1P/Models/FP_AggroBot_S0_Skelmesh.uasset','aggrobot-first-person'),('pakchunk1-WindowsClient.utoc','../../../ShooterGame/Content/Maps/Pitt/Pitt.umap','pitt-root'),('pakchunk1-WindowsClient.utoc','../../../ShooterGame/Content/Maps/Pitt/Pitt_Art_DefPathA.umap','pitt-art-patch')]
opened={};results=[]
for container,path,label in targets:
    try:
        if container not in opened:opened[container]=Toc(root/container)
        toc=opened[container];value=toc.read_chunk(path,output/label,decoder)
        results.append(dict(target=label,status='actual cooked package bytes extracted',**value))
        print(json.dumps(dict(target=label,bytes=value['chunk_bytes'],first_u32=value['first_u32'],mesh_converted=False)),flush=True)
    except Exception as error:
        results.append(dict(target=label,status='format/decompression barrier',reason=str(error),mesh_converted=False))
        print(json.dumps(dict(target=label,error=str(error)[-400:])),flush=True)
(output/'attempt.json').write_text(json.dumps(dict(results=results,scope='Actual unencrypted selected cooked packages only; no encryption/decryption, native decoder or game executed; no claim of usable triangle/material/pose yet'),indent=2),encoding='utf-8')
