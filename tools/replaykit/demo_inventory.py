"""Original stdlib metadata inventory. No decompression, game launch or client API.

Reads the audited local-file v7 / network-header v19 envelope only. Does not
validate gameplay payloads or establish native replay compatibility.
"""
# Embedded Python does not add a script directory to its isolated search path.
import sys as _sys
from pathlib import Path as _Path
_sys.path.insert(0, str(_Path(__file__).resolve().parent))

import argparse
import hashlib
import json
from pathlib import Path
import struct


class _Reader:
    def __init__(self, stream, end):
        self.stream,self.end=stream,end

    def take(self,count):
        if count<0 or self.stream.tell()+count>self.end:
            raise ValueError('truncated or oversized metadata')
        value=self.stream.read(count)
        if len(value)!=count:raise ValueError('truncated metadata')
        return value

    def number(self,fmt):
        return struct.unpack('<'+fmt,self.take(struct.calcsize('<'+fmt)))[0]

    def skip(self,count):
        if count<0 or self.stream.tell()+count>self.end:raise ValueError('invalid metadata span')
        self.stream.seek(count,1)

    def string(self,limit=65536):
        count=self.number('i');size=abs(count)*(2 if count<0 else 1)
        if size>limit:raise ValueError('oversized metadata string')
        raw=self.take(size)
        if count==0:return ''
        if not raw.endswith(b'\0\0' if count<0 else b'\0'):raise ValueError('unterminated metadata string')
        try:return raw[:-2 if count<0 else -1].decode('utf-16-le' if count<0 else 'utf-8')
        except UnicodeError as error:raise ValueError('invalid metadata string') from error

    def flag(self):
        value=self.number('I')
        if value not in (0,1):raise ValueError('invalid metadata boolean')
        return bool(value)


def compatibility(replay_branch,client_branch):
    if not client_branch:return 'unknown_client_version'
    return 'same_branch_unverified' if replay_branch==client_branch else 'branch_mismatch_unverified'


def read_metadata(path):
    path=Path(path);size=path.stat().st_size
    with path.open('rb') as stream:
        r=_Reader(stream,size)
        if r.number('I')!=0x43F4EFDD:raise ValueError('invalid replay file magic')
        if r.number('I')!=7:raise ValueError('unsupported local replay version')
        count=r.number('i')
        if count!=1:raise ValueError('unsupported custom-version container')
        # Unreal FGuid is four little-endian uint32 words, not Windows GUID byte order.
        guid=tuple(r.number('I') for _ in range(4))
        if guid!=(0x95A4F03E,0x7E0B49E4,0xBA43D356,0x94FF87D9) or r.number('i')!=7:
            raise ValueError('unsupported local replay custom version')
        duration=r.number('i')
        if duration<0:raise ValueError('negative replay duration')
        r.number('I');r.number('I');r.string(65536)
        is_live=r.flag();r.number('q');compressed=r.flag();encrypted=r.flag()
        key_size=r.number('i')
        if key_size<0 or key_size>4096:raise ValueError('invalid encryption metadata')
        r.skip(key_size)  # Do not retain or expose encryption material.
        for _ in range(256):
            chunk_type=r.number('I');chunk_size=r.number('i');start=stream.tell()
            if chunk_size<0 or start+chunk_size>size:raise ValueError('invalid chunk bounds')
            if chunk_type==1:raise ValueError('replay data before header')
            if chunk_type!=0:r.skip(chunk_size);continue
            header=_Reader(stream,start+chunk_size)
            if header.number('I')!=0x2CF5A13D or header.number('I')!=19:
                raise ValueError('unsupported network header')
            custom=header.number('i')
            if not 0<=custom<=1024:raise ValueError('invalid header custom versions')
            header.skip(custom*20);header.number('I')
            if header.number('I')!=32:raise ValueError('unsupported engine network protocol')
            protocol=header.number('I');header.skip(16)
            version='.'.join(str(header.number('H')) for _ in range(3))
            changelist=header.number('I');branch=header.string()
            header.skip(header.number('I'))
            ue4,ue5,license_version=(header.number('I') for _ in range(3))
            break
        else:raise ValueError('header not found within metadata scan limit')
        # This standalone helper inventories the envelope only. Full replay
        # support is decided by bounded decoder metadata, never an app build list.
        known=False
        stream.seek(0);digest=hashlib.sha256()
        for block in iter(lambda:stream.read(1024*1024),b''):digest.update(block)
    return dict(file_name=path.name,size_bytes=size,source_sha256=digest.hexdigest(),
                metadata_status='readable',duration_ms=duration,replay_version=version,
                branch=branch,changelist=changelist,game_protocol=protocol,ue4_version=ue4,
                ue5_version=ue5,is_live=is_live,compressed=compressed,encrypted=encrypted,
                offline_parser_known_layout=known,native_playability_verified=False,
                support_authority='bounded decoder metadata; envelope inventory is not a parse support decision')


def inventory(directory,client_branch=None):
    """Deterministic top-level scan; invalid files remain visible with an error."""
    directory=Path(directory)
    if not directory.is_dir():raise ValueError('inventory directory does not exist')
    result=[]
    for path in sorted((p for p in directory.iterdir() if p.is_file() and p.suffix.lower()=='.vrf'),key=lambda p:p.name.casefold()):
        try:
            item=read_metadata(path)
            item['client_compatibility']=compatibility(item['branch'],client_branch)
        except (ValueError,OSError) as error:
            item=dict(file_name=path.name,metadata_status='invalid_or_unsupported',
                      error=str(error),native_playability_verified=False)
        result.append(item)
    return result


if __name__=='__main__':
    parser=argparse.ArgumentParser(description='Read local VRF metadata without launching the game')
    parser.add_argument('directory');parser.add_argument('--client-branch')
    args=parser.parse_args();print(json.dumps(inventory(args.directory,args.client_branch),indent=2))
