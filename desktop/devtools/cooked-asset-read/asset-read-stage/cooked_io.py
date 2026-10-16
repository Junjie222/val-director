"""Original bounded v5 unencrypted IoStore reader. No decryption or game API.

Reads selected raw package chunks, not meshes/poses. Every output is private.
"""
from pathlib import Path
import hashlib,io,struct,subprocess,zlib
ROOT=Path(r'E:\Riot Games\VALORANT\live').resolve()
INVALID=0xffffffff
def require(value,message):
    if not value:raise ValueError(message)
def exact(stream,size):
    value=stream.read(size);require(len(value)==size,'truncated input');return value
def number(stream):return struct.unpack('<I',exact(stream,4))[0]
def count(stream):
    value=struct.unpack('<i',exact(stream,4))[0];require(0<=value<=500000,'index count budget');return value
def string(stream):
    n=struct.unpack('<i',exact(stream,4))[0];require(-4096<=n<=4096,'string budget')
    if n==0:return ''
    width=2 if n<0 else 1;data=exact(stream,abs(n)*width)
    require(data[-width:]==bytes(width),'string termination')
    return data[:-width].decode('utf-16-le' if n<0 else 'utf-8')
def offset_length(data):
    require(len(data)==10,'offset/length span');return int.from_bytes(data[:5],'big'),int.from_bytes(data[5:],'big')
def block_info(data):
    require(len(data)==12,'compression block span');a,b=struct.unpack('<QI',data)
    return a&((1<<40)-1),a>>40,b&0xffffff,b>>24
def paths(mount,dirs,files,names):
    todo=[(0,mount)];seen=set();used=set()
    while todo:
        slot,parent=todo.pop();require(0<=slot<len(dirs) and slot not in seen,'directory cycle/bounds');seen.add(slot)
        name,child,sibling,file=dirs[slot]
        current=parent if name==INVALID else parent.rstrip('/')+'/'+names[name]+'/'
        require(len(current)<=4096,'path budget')
        if sibling!=INVALID:todo.append((sibling,parent))
        if child!=INVALID:todo.append((child,current))
        while file!=INVALID:
            require(file<len(files) and file not in used,'file cycle/bounds');used.add(file)
            name,next_file,chunk=files[file];yield current.rstrip('/')+'/'+names[name],chunk;file=next_file
    require(len(used)==len(files),'unreachable files')

class Toc:
    def __init__(self,path):
        self.path=Path(path).resolve();require(self.path.is_relative_to(ROOT),'outside named installation')
        self.before=self.path.stat();self.sha256=hashlib.sha256(self.path.read_bytes()).hexdigest()
        with self.path.open('rb') as f:
            require(exact(f,16)==b'-==--==--==--==-','toc magic');require(exact(f,1)==b'\x05','only observed v5')
            f.seek(20);self.header,self.entries,self.blocks,blocksize,methodcount,methodsize,self.blocksize,self.indexsize,self.partitions=struct.unpack('<9I',exact(f,36))
            f.seek(80);self.flags=exact(f,1)[0]
            require(not self.flags&2,'encrypted container refused')
            require(self.header==144 and blocksize==12 and 0<self.blocksize<=1024*1024 and self.indexsize<=16*1024*1024,'layout budget')
            f.seek(84);seeds=number(f);self.partition_size=struct.unpack('<Q',exact(f,8))[0];overflow=number(f)
            require(self.partition_size>0,'partition size')
            self.block_table=self.header+self.entries*22+(seeds+overflow)*4
            methods_at=self.block_table+self.blocks*12
            require(methodcount<=16 and methodsize<=256,'method table budget')
            f.seek(methods_at);self.methods=['None']+[exact(f,methodsize).split(b'\0',1)[0].decode('ascii') for _ in range(methodcount)]
            self.block_hash_table=None
            if self.flags&4:
                hashsize=number(f);require(0<hashsize<=4096,'signature size')
                f.seek(hashsize*2,1);self.block_hash_table=f.tell();f.seek(self.blocks*20,1)
            self.index_at=f.tell();require(self.index_at+self.indexsize<=self.before.st_size,'index bounds')
            require(self.flags&8 and self.indexsize>0,'directory index required');index=io.BytesIO(exact(f,self.indexsize))
        mount=string(index);dirs=[struct.unpack('<4I',exact(index,16)) for _ in range(count(index))]
        files=[struct.unpack('<3I',exact(index,12)) for _ in range(count(index))];names=[string(index) for _ in range(count(index))]
        require(index.tell()==self.indexsize,'index tail')
        self.names={name:chunk for name,chunk in paths(mount,dirs,files,names)}
        require(all(slot<self.entries for slot in self.names.values()),'chunk index bounds')
    def unchanged(self):
        current=self.path.stat();require(current.st_size==self.before.st_size and current.st_mtime_ns==self.before.st_mtime_ns,'container changed during read')
        require(hashlib.sha256(self.path.read_bytes()).hexdigest()==self.sha256,'toc hash changed')
    def chunk_span(self,index):
        require(type(index) is int and 0<=index<self.entries,'chunk slot')
        with self.path.open('rb') as f:
            f.seek(self.header+index*12);identifier=exact(f,12)
            f.seek(self.header+self.entries*12+index*10);offset,size=offset_length(exact(f,10))
        require(0<size<=16*1024*1024,'selected chunk budget')
        return offset,size,identifier
    def read_chunk(self,name,output,decoder):
        require(name in self.names,'exact package path absent');index=self.names[name];start,length,identifier=self.chunk_span(index)
        folder=Path(output);require(not folder.exists(),'preserve output');folder.mkdir(parents=True)
        raw=bytearray();audit=[]
        first=start//self.blocksize;last=(start+length-1)//self.blocksize
        with self.path.open('rb') as f:
            for block in range(first,last+1):
                require(block<self.blocks,'block bounds');f.seek(self.block_table+block*12);offset,compressed_size,size,method=block_info(exact(f,12))
                require(0<compressed_size<=1024*1024 and 0<size<=self.blocksize and method<len(self.methods),'block budget')
                partition=offset//self.partition_size;require(partition<self.partitions,'partition bounds')
                base=self.path.with_suffix('');ucas=Path(str(base)+(f'_s{partition}' if partition else '')+'.ucas')
                require(ucas.resolve().is_relative_to(ROOT),'partition escaped root');physical=offset%self.partition_size
                before=ucas.stat();require(physical+compressed_size<=before.st_size,'UCAS bounds')
                padded_size=(compressed_size+15)//16*16;require(physical+padded_size<=before.st_size,'padded UCAS bounds')
                with ucas.open('rb') as data:data.seek(physical);padded=exact(data,padded_size)
                compressed=padded[:compressed_size];stored=None
                if self.block_hash_table is not None:
                    f.seek(self.block_hash_table+block*20);stored=exact(f,20).hex()
                    require(hashlib.sha1(padded).hexdigest()==stored,'compression block checksum mismatch')
                after=ucas.stat();require((before.st_size,before.st_mtime_ns)==(after.st_size,after.st_mtime_ns),'UCAS changed during read')
                method_name=self.methods[method]
                block_evidence=dict(block=block,source_toc=str(self.path),source_toc_sha256=self.sha256,logical_path=name,chunk_index=index,chunk_type=identifier[11],logical_offset=start,logical_chunk_bytes=length,physical_offset=physical,compressed_bytes=compressed_size,declared_decoded_bytes=size,method=method_name,header_hex=compressed[:8].hex(),compressed_sha256=hashlib.sha256(compressed).hexdigest(),stored_padded_sha1=stored,padded_sha1=hashlib.sha1(padded).hexdigest(),padded_checksum_matches=stored==hashlib.sha1(padded).hexdigest() if stored else None,encrypted=False)
                if method_name=='None':decoded=compressed;require(len(decoded)==size,'uncompressed size mismatch')
                elif method_name=='Zlib':decoded=zlib.decompress(compressed);require(len(decoded)==size,'zlib size mismatch')
                elif method_name=='Oodle':
                    input=folder/f'block-{block}.compressed';result=folder/f'block-{block}.raw'
                    input.write_bytes(compressed)
                    run=subprocess.run(['dotnet',str(decoder),str(input),str(result),str(size)],capture_output=True,text=True,timeout=15)
                    if run.returncode!=0:
                        self.unchanged();block_evidence.update(decoder='Existing OozSharp 3.0.1, source-built bounded helper',exit_code=run.returncode,error=run.stderr.strip(),source_toc_unchanged=True)
                        (folder/'barrier.json').write_text(__import__('json').dumps(block_evidence,indent=2),encoding='utf-8')
                    require(run.returncode==0,'existing OozSharp rejected block: '+run.stderr[-800:])
                    decoded=result.read_bytes();require(len(decoded)==size,'oodle size mismatch')
                else:raise ValueError('unsupported compression method: '+method_name)
                left=max(start-block*self.blocksize,0);right=min(start+length-block*self.blocksize,size)
                require(0<=left<right<=size,'chunk slice bounds');raw.extend(decoded[left:right])
                audit.append(dict(block=block,physical_offset=physical,compressed_bytes=compressed_size,decoded_bytes=size,method=method_name,compressed_sha256=hashlib.sha256(compressed).hexdigest(),decoded_sha256=hashlib.sha256(decoded).hexdigest()))
        require(len(raw)==length,'chunk length mismatch');self.unchanged()
        result=folder/'package.zen';result.write_bytes(raw)
        evidence=dict(source_toc=str(self.path),source_toc_sha256=self.sha256,logical_path=name,chunk_index=index,chunk_type=identifier[11],logical_offset=start,chunk_bytes=length,sha256=hashlib.sha256(raw).hexdigest(),first_u32=struct.unpack('<I',raw[:4])[0],blocks=audit,originals_unchanged=True,unencrypted_only=True,converted_mesh=False)
        (folder/'extraction.json').write_text(__import__('json').dumps(evidence,indent=2),encoding='utf-8')
        return evidence
