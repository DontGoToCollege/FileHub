# Makes the quick preview tests' files in the folder given: python preview-files.py <folder>
import os, subprocess, sys, zipfile
os.makedirs(sys.argv[1] + '/sub', exist_ok=True); os.chdir(sys.argv[1])
def ff(*a): subprocess.run(['ffmpeg', '-v', 'error', '-y', '-f', 'lavfi', '-i', *a], check=True)
ff('testsrc2=s=2400x1600', '-frames:v', '1', '01.jpg'); ff('testsrc=s=1200x900', '-frames:v', '1', '02.png')
ff('testsrc2=s=1280x720:r=30:d=30', '-f', 'lavfi', '-i', 'sine=d=30', '-c:v', 'libx264', '-preset', 'ultrafast', '-c:a', 'aac', '03.mp4')
open('03b.mp4', 'wb').write(open('03.mp4', 'rb').read())
ff('sine=d=20', '04.mp3'); ff('testsrc=s=200x200:d=2:r=10', '12.gif')
objs = [b'<</Type/Catalog/Pages 2 0 R>>', b'<</Type/Pages/Kids[3 0 R]/Count 1>>', b'<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>>>',
        b'<</Length 44>>stream\nBT /F1 40 Tf 72 700 Td (Preview test) Tj ET  \nendstream', b'<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>']
o, off = b'%PDF-1.4\n', []
for i, b in enumerate(objs): off.append(len(o)); o += b'%d 0 obj' % (i + 1) + b + b'endobj\n'
x = len(o); o += b'xref\n0 6\n0000000000 65535 f \n' + b''.join(b'%010d 00000 n \n' % a for a in off) + b'trailer<</Size 6/Root 1 0 R>>\nstartxref\n%d\n%%%%EOF' % x
open('05.pdf', 'wb').write(o)
open('06.cs', 'w', encoding='utf-8').write(''.join(f'    var line{i} = "hello é {i}"; // some code here\n' for i in range(20000)))
open('07.txt', 'w', encoding='utf-16').write('UTF-16 text ü\nsecond line')
open('08noext', 'w').write('plain text without a type\n'); open('09.empty.txt', 'w').close(); open('10.bin', 'wb').write(bytes(range(256)) * 20)
open('13min.js', 'w').write('a=1;' * 60000); open('14bad.zip', 'wb').write(b'not a zip at all')
with zipfile.ZipFile('11.zip', 'w') as z:
    for i in range(3): z.writestr(f'2024/f{i}.txt', 'x' * 1000)
for n in 'xy': open(f'sub/{n}.txt', 'w').write(n)
