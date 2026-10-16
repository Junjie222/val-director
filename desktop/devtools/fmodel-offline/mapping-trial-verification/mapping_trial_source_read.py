from pathlib import Path
import concurrent.futures,hashlib,json,urllib.request
root=Path(__file__).resolve().parent/'mapping-trial'
cue='https://raw.githubusercontent.com/FabianFG/CUE4Parse/7afcbb323c9fd9445d5452856b18b1d732d2dccd/'
main='https://raw.githubusercontent.com/FabianFG/CUE4Parse/master/'
urls={
'current-usmap-version':main+'CUE4Parse/MappingsProvider/Usmap/EUsmapVersion.cs',
'current-usmap-parser':main+'CUE4Parse/MappingsProvider/Usmap/UsmapParser.cs',
'current-usmap-properties':main+'CUE4Parse/MappingsProvider/Usmap/UsmapProperties.cs',
'pinned-usmap-properties':cue+'CUE4Parse/MappingsProvider/Usmap/UsmapProperties.cs',
'pinned-usmap-reader':cue+'CUE4Parse/MappingsProvider/Usmap/FUsmapReader.cs',
'pinned-farchive':cue+'CUE4Parse/UE4/Readers/FArchive.cs',
'pinned-global-data':cue+'CUE4Parse/UE4/IO/IoGlobalData.cs',
'pinned-vfs-provider':cue+'CUE4Parse/FileProvider/Vfs/AbstractVfsFileProvider.cs',
'pinned-base-package':cue+'CUE4Parse/UE4/Assets/AbstractUePackage.cs',
}
def get(item):
 name,url=item
 try:
  with urllib.request.urlopen(urllib.request.Request(url,headers={'User-Agent':'Valorant-MVM-private-schema-trial'}),timeout=20) as r:
   b=r.read(1024*1024+1);assert len(b)<=1024*1024;b.decode('utf-8')
  path=root/(name+'.txt');assert not path.exists();path.write_bytes(b)
  return dict(name=name,url=url,bytes=len(b),sha256=hashlib.sha256(b).hexdigest())
 except Exception as e:return dict(name=name,url=url,error=str(e))
with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:rows=list(pool.map(get,urls.items()))
(root/'source-read.json').write_text(json.dumps(rows,indent=2));print(json.dumps(rows))
