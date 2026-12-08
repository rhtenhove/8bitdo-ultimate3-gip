import sys, struct, pefile, capstone
path, pat = sys.argv[1], sys.argv[2]
ndis = int(sys.argv[3]) if len(sys.argv) > 3 else 0
pe = pefile.PE(path, fast_load=True); base = pe.OPTIONAL_HEADER.ImageBase
img = pe.get_memory_mapped_image()
def rva_of_off(o): return pe.get_rva_from_offset(o)
md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64)
# type descriptors: name string at TD+0x10
i = 0
while True:
    i = img.find(b'.?A', i)
    if i < 0: break
    end = img.find(b'\0', i); name = img[i:end].decode('latin1')
    td = i - 0x10
    if pat in name:
        # COL: sig(1) off cdOff tdRVA chdRVA selfRVA
        j = 0
        while True:
            j = img.find(struct.pack('<I', td), j)
            if j < 0: break
            col = j - 12
            if col >= 0 and struct.unpack_from('<I', img, col)[0] == 1 and struct.unpack_from('<I', img, col + 20)[0] == col:
                off = struct.unpack_from('<I', img, col + 4)[0]
                k = 0
                colva = struct.pack('<Q', base + col)
                while True:
                    k = img.find(colva, k)
                    if k < 0: break
                    vt = k + 8; fns = []
                    while True:
                        p = struct.unpack_from('<Q', img, vt + 8 * len(fns))[0]
                        if not (base < p < base + len(img)) or len(fns) > 40: break
                        sec = pe.get_section_by_rva(p - base)
                        if not sec or not (sec.Characteristics & 0x20000000): break
                        fns.append(p - base)
                    print(f'{name[:110]}\n   off={off:#x} vtable rva={vt:#x} n={len(fns)}: ' + ' '.join(f'{f:#x}' for f in fns))
                    for f in fns[:ndis]:
                        print(f'    --- fn {f:#x}')
                        for ins in md.disasm(bytes(img[f:f + 120]), base + f):
                            print(f'      {ins.address - base:#x}: {ins.mnemonic} {ins.op_str}')
                            if ins.mnemonic in ('ret', 'jmp', 'int3'): break
                    k += 1
            j += 1
    i = end
