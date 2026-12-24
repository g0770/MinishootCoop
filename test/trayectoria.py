# Compara la trayectoria del jefe en las dos copias (lineas JEFE de los registros de la prueba).
import re, bisect, statistics as st
def load(f):
    return [tuple(map(float, m.groups())) for m in re.finditer(r'^JEFE (\S+) (\S+) (\S+)', open(f, encoding='utf-8', errors='replace').read(), re.M)]
h, g = load('test/out/host.log'), load('test/out/guest.log')
T = [x[0] for x in h]
def at(t):
    i = min(max(bisect.bisect(T, t), 1), len(h) - 1); a, b = h[i-1], h[i]; k = (t - a[0]) / ((b[0] - a[0]) or 1)
    return a[1] + (b[1] - a[1]) * k, a[2] + (b[2] - a[2]) * k
g = [x for x in g if T[0] + .4 < x[0] < T[-1]]
for lag in (-.2, -.15, -.12, -.1, -.05, 0, .05, .1, .12, .15, .2):  # negativo: el invitado es el dueno
    e = [((x - at(t - lag)[0])**2 + (y - at(t - lag)[1])**2)**.5 for t, x, y in g]
    print('atraso', lag, 'error medio %.3f max %.3f' % (st.mean(e), max(e)))
for n, s in (('host', h), ('invitado', g)):
    d = [((b[1] - a[1])**2 + (b[2] - a[2])**2)**.5 for a, b in zip(s, s[1:])]
    print(n, 'paso por cuadro max %.3f' % max(d), 'recorrido %.1f' % sum(d))
