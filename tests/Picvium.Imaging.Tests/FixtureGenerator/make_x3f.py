"""Independent X3F 2.0 bytes, derived from LibRaw's BSD X3F layout (not an engine round-trip).
https://github.com/LibRaw/LibRaw/blob/0.22.2/src/x3f/x3f_utils_patched.cpp
Uses the row-stride form of the 10-bit difference-index image encoding and UTF16 properties.
This artificial camera has no sensor calibration; the fixture verifies structure, pixels and orientation.
"""
from pathlib import Path
import struct
import sys

def make(path, rotation=0):
    u32=lambda *v:struct.pack('<'+'I'*len(v),*v)
    width,height=64,48
    pairs=[('CAMMANUF','SIGMA'),('CAMMODEL','Independent fixture'),('ISO','200'),('APERTURE','4'),('SHUTTER','0.01')]
    strings=bytearray(); table=bytearray()
    for name,value in pairs:
        offsets=[]
        for text in (name,value):
            offsets.append(len(strings)//2)
            strings+=(text+'\0').encode('utf-16le')
        table+=u32(*offsets)
    properties=b'SECp'+u32(0x20000,len(pairs),0,0,len(strings))+table+strings
    palette=[(800,200,100),(200,800,200),(100,200,800),(800,800,800)]
    diffs=[0]; packed=bytearray()
    for y in range(height):
        previous=(0,0,0)
        for x in range(width):
            color=palette[(0 if y<height//2 else 2)+(0 if x<width//2 else 1)]
            indexes=[]
            for now,old in zip(color,previous):
                diff=now-old
                if diff not in diffs:diffs.append(diff)
                indexes.append(diffs.index(diff))
            packed+=u32(indexes[0] | indexes[1]<<10 | indexes[2]<<20)
            previous=color
    mapping=struct.pack('<1024H',*[v&65535 for v in diffs],*([0]*(1024-len(diffs))))
    image=b'SECi'+u32(0x20000,3,6,width,height,width*4)+mapping+packed
    header=b'FOVb'+u32(0x20000)+bytes(16)+u32(0,width,height,rotation)
    directory_offset=len(header)+len(properties)+len(image)
    directory=b'SECd'+u32(0x20000,2)+u32(len(header),len(properties))+b'PROP'+u32(len(header)+len(properties),len(image))+b'IMAG'
    Path(path).write_bytes(header+properties+image+directory+u32(directory_offset))

if __name__=='__main__':
    out=Path(sys.argv[1]);out.mkdir(parents=True,exist_ok=True)
    for rotation in (0,90,270):make(out/f'hand-x3f-{rotation}.x3f',rotation)
