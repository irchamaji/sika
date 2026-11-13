import sys,re
data=open(sys.argv[1],'rb').read()
for m in re.finditer(rb'[\x20-\x7e\t]{4,}',data):
    print(m.group().decode('ascii'))
# utf-8 runs with non-ascii (CJK)
for m in re.finditer(rb'(?:[\x20-\x7e]|[\xc2-\xf4][\x80-\xbf]+){4,}',data):
    s=m.group()
    if any(b>127 for b in s):
        try: print(s.decode('utf-8'))
        except: pass
