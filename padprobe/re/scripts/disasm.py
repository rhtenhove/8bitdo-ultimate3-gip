import sys, pefile, capstone
pe = pefile.PE(sys.argv[1], fast_load=True); base = pe.OPTIONAL_HEADER.ImageBase; img = pe.get_memory_mapped_image()
md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64)
for a in sys.argv[2:]:
    r = int(a, 16); n = 0
    print(f'=== {r:#x}')
    for ins in md.disasm(bytes(img[r:r + 400]), base + r):
        print(f'  {ins.address - base:#x}: {ins.mnemonic} {ins.op_str}'); n += 1
        if ins.mnemonic == 'ret' or ins.mnemonic == 'int3' or n > 60: break
