import struct
b = open("/w/out/0020.arcc", "rb").read()
n, fps = struct.unpack_from("<if", b, 8)
d = struct.unpack_from("<%df" % (n * 8), b, 16)
cuts = []
for i in range(1, n):
    p0 = d[(i-1)*8:(i-1)*8+3]; p1 = d[i*8:i*8+3]
    if sum((a-c)**2 for a, c in zip(p0, p1)) ** .5 > 0.3: cuts.append(i)
print(n, fps, len(cuts)); print(cuts)
ev = [1311, 1446, 1936, 2232, 2920, 3005, 3096, 3511, 3586, 5614, 5751, 6942, 7051]
for off in (0, 210, 865):
    print(off, [min((abs(e + off - c), c - off) for c in cuts) for e in ev])
