import sys
sys.path.insert(0, sys.argv[1])
import pefile
pe = pefile.PE(sys.argv[2]); pe.parse_data_directories()
keys = sys.argv[3].split(',')
for attr in ('DIRECTORY_ENTRY_IMPORT', 'DIRECTORY_ENTRY_DELAY_IMPORT'):
    for e in getattr(pe, attr, []):
        names = [i.name.decode() for i in e.imports if i.name]
        hits = [n for n in names if any(k.lower() in n.lower() for k in keys)]
        if hits: print(attr[16:], e.dll.decode(), hits)
