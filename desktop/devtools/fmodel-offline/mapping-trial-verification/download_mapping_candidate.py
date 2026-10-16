from pathlib import Path
import datetime,hashlib,json,urllib.request
root=Path(__file__).resolve().parent/'mapping-trial';root.mkdir(exist_ok=True)
url='https://data.uedb.dev/mappings/68c7964faa9ff725d91c8302/VALORANT_13.06_zs.usmap'
target=root/'VALORANT_13.06_zs.usmap';assert not target.exists()
request=urllib.request.Request(url,headers={'User-Agent':'Valorant-MVM-private-schema-compatibility-trial','Accept':'application/octet-stream'})
with urllib.request.urlopen(request,timeout=30) as response:
    assert response.status==200 and response.url==url and response.headers.get('Content-Type','').split(';')[0]=='application/octet-stream'
    assert response.headers.get('Content-Length')=='800856'
    blob=response.read(900001);assert len(blob)==800856 and blob[:2]==bytes.fromhex('c430')
    headers=dict(response.headers.items())
target.write_bytes(blob)
record=dict(downloaded_at_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),source_url=url,bytes=len(blob),sha256=hashlib.sha256(blob).hexdigest(),headers=headers,magic='0x30c4',format_version_byte=blob[2],first_64_bytes_hex=blob[:64].hex(),published_sha256=None,published_integrity_information='Endpoint JSON has no file digest; HEAD/GET ETag is an opaque validator, not authenticated SHA-256',private=True,new_terms_or_access_prompts=False,new_executable_downloads=0)
(root/'candidate-download.json').write_text(json.dumps(record,indent=2),encoding='utf-8')
print(json.dumps(record))
