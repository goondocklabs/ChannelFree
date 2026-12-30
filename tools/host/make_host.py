#!/usr/bin/env python3
"""Draws the late night host (Host/host.jpg) and plays his theme (Host/host-theme.mp3). Original art and music, made from scratch.
Needs rsvg-convert, ImageMagick, ffmpeg and numpy. Run from the repo folder."""
import math, random, subprocess, wave
import numpy as np
random.seed(13)
W, H = 1280, 720
o = []
a = o.append
a(f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {W} {H}" width="1920" height="1080"><defs>'
  '<linearGradient id="sky" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#04070f"/><stop offset=".55" stop-color="#0d2630"/><stop offset="1" stop-color="#1c4a48"/></linearGradient>'
  '<radialGradient id="moon"><stop offset="0" stop-color="#dfeed6"/><stop offset=".35" stop-color="#b9d8bd" stop-opacity=".5"/><stop offset="1" stop-color="#7fb8a4" stop-opacity="0"/></radialGradient>'
  '<radialGradient id="lamp"><stop offset="0" stop-color="#fff3b8"/><stop offset=".18" stop-color="#ffc55a" stop-opacity=".85"/><stop offset=".5" stop-color="#e07a22" stop-opacity=".28"/><stop offset="1" stop-color="#e07a22" stop-opacity="0"/></radialGradient>'
  '<radialGradient id="eye"><stop offset="0" stop-color="#f4ffe8"/><stop offset=".3" stop-color="#a5f5b8"/><stop offset="1" stop-color="#3fae7a" stop-opacity="0"/></radialGradient>'
  '<linearGradient id="skin" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="#d9b98a"/><stop offset=".45" stop-color="#8fae98"/><stop offset="1" stop-color="#33544f"/></linearGradient>'
  '<linearGradient id="coat" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="#5a4a2c"/><stop offset=".35" stop-color="#1f3338"/><stop offset="1" stop-color="#0a1418"/></linearGradient>'
  '<linearGradient id="beard" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="#efd9ae"/><stop offset=".45" stop-color="#a9c0b2"/><stop offset="1" stop-color="#4b6b66"/></linearGradient>'
  '<filter id="b2"><feGaussianBlur stdDeviation="2"/></filter><filter id="b18" x="-30%" y="-80%" width="160%" height="260%"><feGaussianBlur stdDeviation="22"/></filter></defs>')
a(f'<rect width="{W}" height="{H}" fill="url(#sky)"/>')
for _ in range(110):
    a(f'<circle cx="{random.uniform(0,W):.0f}" cy="{random.uniform(0,300):.0f}" r="{random.uniform(.5,1.5):.1f}" fill="#d9efe6" opacity="{random.uniform(.2,.8):.2f}"/>')
a('<circle cx="480" cy="130" r="150" fill="url(#moon)"/><circle cx="480" cy="130" r="44" fill="#e3efd8"/><circle cx="466" cy="120" r="8" fill="#c3d6bf"/><circle cx="493" cy="141" r="11" fill="#c9dbc4"/>')
# headland and the dead lighthouse
a('<path d="M0 560 L0 470 Q90 440 160 446 Q230 452 300 500 Q360 535 470 548 L470 600 L0 600Z" fill="#060d10"/>')
a('<path d="M130 452 L147 236 L195 236 L212 452Z" fill="#101d21"/><path d="M137 366 L143 300 L199 300 L205 366Z" fill="#1b2e33"/>')
a('<rect x="138" y="226" width="66" height="11" fill="#0a1316"/><rect x="150" y="190" width="42" height="37" fill="#16262a"/><path d="M144 190 L171 160 L198 190Z" fill="#0a1316"/><path d="M160 190V227M171 190V227M182 190V227" stroke="#0a1316" stroke-width="3"/><path d="M153 196l12 13-7 8" stroke="#3d5a58" fill="none"/>')
a(f'<rect y="545" width="{W}" height="175" fill="#071317"/>')
for i in range(46):
    y = random.uniform(556, 715); x = random.uniform(-40, W); l = random.uniform(40, 190)
    a(f'<path d="M{x:.0f} {y:.0f} q{l/4:.0f} -5 {l/2:.0f} 0 t{l/2:.0f} 0" stroke="#4f8a80" stroke-width="1.6" fill="none" opacity="{random.uniform(.12,.45):.2f}"/>')
for x, y, w, p in ((200, 520, 420, .30), (620, 560, 520, .28), (1050, 505, 420, .24), (350, 660, 640, .22)):
    a(f'<ellipse cx="{x}" cy="{y}" rx="{w/2}" ry="34" fill="#a8cfc2" opacity="{p}" filter="url(#b18)"/>')
# lantern glow behind him
a('<circle cx="742" cy="500" r="260" fill="url(#lamp)" opacity=".8"/>')
# coat, collar, arm
a('<path d="M770 720 Q776 560 850 500 Q900 468 965 462 L1040 462 Q1120 476 1170 530 Q1225 600 1240 720Z" fill="url(#coat)"/>')
a('<path d="M868 505 Q900 420 948 424 L985 560 L930 640Z" fill="#2c4044"/><path d="M1105 500 Q1085 420 1046 424 L1000 560 L1050 650Z" fill="#13232a"/>')
a('<path d="M985 560 L975 720" stroke="#091215" stroke-width="4"/>')
for y in (610, 665): a(f'<circle cx="1002" cy="{y}" r="8" fill="#b08a45"/><circle cx="1000" cy="{y-2}" r="3" fill="#ecd08a"/>')
a('<path d="M850 520 Q790 560 760 640 Q745 668 772 684 Q806 690 826 654 Q850 604 900 590Z" fill="#4a4230"/><path d="M850 520 Q790 560 760 640" stroke="#8b7143" stroke-width="4" fill="none"/>')
# beard, head
a('<path d="M900 330 Q880 420 905 480 Q930 560 978 602 Q1002 566 1040 520 Q1090 450 1082 330Z" fill="url(#beard)"/>')
a('<path d="M898 260 Q884 320 904 372 Q926 418 984 424 Q1044 420 1070 372 Q1092 318 1080 258 Q1040 200 985 200 Q930 204 898 260Z" fill="url(#skin)"/>')
a('<path d="M884 308 q-16 -8 -14 18 q4 32 26 34Z" fill="#c9ab80"/><path d="M1088 304 q17 -8 14 18 q-4 32 -26 34Z" fill="#2b4844"/>')
# sunken cheeks and eye sockets
a('<path d="M912 344 Q930 372 938 408 Q912 392 905 362Z M1068 344 Q1050 372 1040 408 Q1068 392 1077 362Z" fill="#1f3a37" opacity=".55"/>')
a('<ellipse cx="944" cy="304" rx="31" ry="25" fill="#0b1816"/><ellipse cx="1034" cy="304" rx="31" ry="25" fill="#081211"/>')
for x in (944, 1034): a(f'<circle cx="{x}" cy="306" r="30" fill="url(#eye)" opacity=".9"/><circle cx="{x}" cy="306" r="5.5" fill="#f6ffec"/>')
a('<path d="M908 284 Q936 262 976 288 L974 276 Q936 246 904 270Z" fill="#e6d3a9"/><path d="M1072 282 Q1042 260 1002 288 L1004 276 Q1042 244 1077 268Z" fill="#6f8d85"/>')
a('<path d="M984 300 Q972 340 964 354 Q978 370 1004 362 Q1010 350 996 340Z" fill="#a7bba0" opacity=".85"/><path d="M966 355 q8 8 14 3 M992 360 q8 3 11 -5" stroke="#1f3a37" stroke-width="3" fill="none"/>')
# moustache, crooked smile
a('<path d="M984 372 Q944 362 914 398 Q944 404 984 390 Q1024 406 1062 394 Q1030 360 984 372Z" fill="#dccfab"/><path d="M944 408 Q984 432 1030 402" stroke="#122321" stroke-width="7" fill="none" stroke-linecap="round"/><path d="M960 414v7M978 418v8M998 416v8M1014 410v7" stroke="#e9e2c4" stroke-width="5"/>')
for i in range(34):
    x = 912 + i * 5; y = 420 + 30 * math.sin(i); e = 978 + (x - 985) * .28
    a(f'<path d="M{x} {y:.0f} Q{x+random.uniform(-14,14):.0f} {y+60:.0f} {e:.0f} {random.uniform(500,585):.0f}" stroke="{random.choice(["#f6e6c0","#6d8a82","#3c5a55"])}" stroke-width="2.2" fill="none" opacity=".45"/>')
# knit cap
a('<path d="M888 270 Q880 160 984 146 Q1094 156 1094 268 Q1040 232 985 234 Q934 236 888 270Z" fill="#20353c"/><path d="M880 276 Q930 224 986 222 Q1046 222 1100 272 L1097 242 Q1046 194 986 194 Q928 196 884 246Z" fill="#33505a"/>')
for i in range(14):
    x = 893 + i * 15; a(f'<path d="M{x} {262-34*math.sin((i+.5)/14*math.pi):.0f} v-24" stroke="#17272d" stroke-width="3"/>')
a('<path d="M884 246 Q900 212 930 206" stroke="#d29a4e" stroke-width="4" fill="none" opacity=".7"/>')
# hand and lantern
a('<path d="M742 392 Q742 352 742 392" stroke="none"/><path d="M700 446 Q742 372 784 446" stroke="#1a1713" stroke-width="7" fill="none"/>')
a('<path d="M706 446 h72 l8 16 h-88Z" fill="#241d15"/><rect x="704" y="462" width="76" height="92" rx="6" fill="#ffd77a" opacity=".55"/><path d="M698 554 h88 l8 20 h-104Z" fill="#241d15"/>')
a('<path d="M704 462v92M742 462v92M780 462v92" stroke="#241d15" stroke-width="5"/><path d="M742 490 q18 24 0 50 q-18 -24 0 -50Z" fill="#fffbe0"/><circle cx="742" cy="510" r="110" fill="url(#lamp)" opacity=".75"/>')
a('<path d="M722 402 q-4 -20 16 -24 q24 -2 30 16 q10 26 0 46 q-10 14 -22 4 q-20 -16 -24 -42Z" fill="#9fb49a"/><path d="M728 398 q18 -8 36 0 M727 410 q18 -6 40 2 M732 422 q16 -4 34 4" stroke="#33504a" stroke-width="3" fill="none"/><path d="M764 420 Q800 470 812 560 L770 640 Q790 520 748 440Z" fill="#4a4230"/>')
# dark on the left so the words read
a('<defs><linearGradient id="d" x1="0" x2="1" y1="0" y2="0"><stop offset="0" stop-color="#02060a" stop-opacity=".72"/><stop offset=".5" stop-color="#02060a" stop-opacity=".38"/><stop offset=".68" stop-color="#02060a" stop-opacity="0"/></linearGradient></defs>'
  f'<rect width="{W}" height="{H}" fill="url(#d)"/></svg>')
open('/tmp/host.svg', 'w').write('\n'.join(o))
subprocess.run(['rsvg-convert', '/tmp/host.svg', '-o', '/tmp/host.png'], check=True)
subprocess.run(['convert', '/tmp/host.png', '-quality', '88', 'Host/host.jpg'], check=True)

# ---- theme: a low foghorn, wind, and a slow music box in a minor key
R = 48000; N = R * 14; t = np.arange(N) / R; rng = np.random.default_rng(13)
L = np.zeros(N); Rr = np.zeros(N)
def add(x, start, pan=.5):
    i = int(start * R); x = x[:max(0, N - i)]
    L[i:i+len(x)] += x * math.cos(pan * math.pi / 2); Rr[i:i+len(x)] += x * math.sin(pan * math.pi / 2)
def env(n, at, rel): e = np.minimum(1, np.arange(n) / (at * R)); return e * np.minimum(1, np.arange(n)[::-1] / (rel * R))
for f, p in ((55, .4), (55.4, .6), (82.4, .5), (65.4, .5)):  # drone
    add(.075 * np.sin(2*np.pi*f*t + .6*np.sin(2*np.pi*.11*t)) * env(N, 2, 2), 0, p)
noise = np.fft.rfft(rng.standard_normal(N)); fr = np.fft.rfftfreq(N, 1/R)
wind = np.fft.irfft(noise * np.exp(-((fr - 420) / 260) ** 2), N); wind /= np.abs(wind).max()
add(.10 * wind * (0.55 + .45*np.sin(2*np.pi*.17*t)), 0, .5)
for s in (.5, 7.6):  # foghorn
    n = int(2.6*R); x = np.arange(n)/R
    add(.20 * sum(np.sin(2*np.pi*73.4*k*x)/k**1.5 for k in range(1, 7)) * env(n, .35, 1.1), s, .35)
notes = [(1.6,440),(2.2,523.25),(2.8,659.25),(3.4,622.25),(4.6,523.25),(5.2,440),(5.8,415.3),(8.4,440),(8.9,523.25),(9.4,698.46),(9.9,659.25),(10.9,622.25),(11.5,440)]
for k, (s, f) in enumerate(notes):  # music box
    n = int(2.4*R); x = np.arange(n)/R
    add(.13 * (np.sin(2*np.pi*f*2*x) + .35*np.sin(2*np.pi*f*5.4*x)*np.exp(-x*9)) * np.exp(-x*2.6), s, .3 + .4*(k % 2))
m = np.stack([L, Rr], 1); d = int(.31*R); m[d:] += .28*m[:-d]; m = np.tanh(m*1.5) ; m *= .8/np.abs(m).max()
with wave.open('/tmp/theme.wav', 'wb') as w:
    w.setnchannels(2); w.setsampwidth(2); w.setframerate(R); w.writeframes((m*32767).astype('<i2').tobytes())
subprocess.run(['ffmpeg','-y','-loglevel','error','-i','/tmp/theme.wav','-b:a','160k','Host/host-theme.mp3'], check=True)
