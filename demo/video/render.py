"""Step 2: renders demo/video/capture (from capture.py) to demo/vc-translate-showcase.mp4, or to the path given as the
first argument. Needs Pillow, openpyxl, ffmpeg on PATH and the Windows fonts Cascadia Code and Segoe UI."""
import json, os, subprocess, sys, textwrap
import openpyxl
from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
CAP = os.path.join(HERE, 'capture')
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(HERE), 'vc-translate-showcase.mp4')
W, H, FPS = 1280, 720, 30

F = r'C:\Windows\Fonts'
mono = ImageFont.truetype(os.path.join(F, 'CascadiaCode.ttf'), 17)
ui = lambda s, b=False: ImageFont.truetype(os.path.join(F, 'segoeuib.ttf' if b else 'segoeui.ttf'), s)
UI13, UI14, UI14B, UI18, UI22B, UI30B, UI56B = ui(13), ui(14), ui(14, True), ui(18), ui(22, True), ui(30, True), ui(56, True)

BG, FG, DIM, GREEN, BLUE, YEL, RED, ORANGE, ACCENT = (13, 17, 23), (230, 237, 243), (139, 148, 158), (86, 211, 100), (88, 166, 255), (227, 179, 65), (248, 81, 73), (255, 160, 80), (88, 166, 255)
CHAR = mono.getlength('M'); LINE = 25; TOP = 118; LEFT = 36
COLS = int((W - 2 * LEFT) // CHAR)

steps = {s['key']: s for s in json.load(open(os.path.join(CAP, 'capture.json'), encoding='utf-8'))}

ff = subprocess.Popen(['ffmpeg', '-y', '-loglevel', 'error', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-s', f'{W}x{H}', '-r', str(FPS),
                       '-i', '-', '-c:v', 'libx264', '-pix_fmt', 'yuv420p', '-crf', '20', '-preset', 'medium', '-movflags', '+faststart', OUT],
                      stdin=subprocess.PIPE)
frames = 0
last = None

def emit(img, n=1):
    global frames, last
    b = img.tobytes()
    for _ in range(n): ff.stdin.write(b)
    frames += n; last = img

def fade(img, n=8, out=False):
    black = Image.new('RGB', (W, H), (0, 0, 0))
    for i in range(n):
        a = (i + 1) / n if out else i / n
        emit(Image.blend(img, black, a) if out else Image.blend(black, img, a))

def caption(d, step, title, sub):
    d.rectangle([0, 0, W, 96], fill=(22, 27, 34))
    d.line([0, 96, W, 96], fill=(48, 54, 61), width=1)
    if step: d.text((LEFT, 16), step, font=UI14B, fill=ACCENT)
    d.text((LEFT, 34), title, font=UI22B, fill=FG)
    d.text((LEFT, 66), sub, font=UI14, fill=DIM)

def color_for(line):
    if line.startswith('note:'): return YEL
    if 'Error' in line or 'Stale' in line: return FG
    return FG

ACTION = {'Applied': GREEN, 'Deleted': ORANGE, 'Error': RED, 'Stale': YEL, 'Unchanged': DIM}

def draw_line(d, x, y, text, col):
    # colour the action words in summary lines
    if text.lstrip().startswith(('de-DE:', 'fr-FR:')):
        cx = x
        for part in text.split(' '):
            word = part.strip(',')
            c = next((v for k, v in ACTION.items() if k == word), col)
            d.text((cx, y), part, font=mono, fill=c); cx += mono.getlength(part + ' ')
        return
    d.text((x, y), text, font=mono, fill=col)

def wrap(text):
    out = []
    for l in text.split('\n'):
        out.extend(textwrap.wrap(l, COLS, subsequent_indent='    ', drop_whitespace=False) or [''])
    return out

class Term:
    def __init__(self, step, title, sub):
        self.hdr = (step, title, sub); self.lines = []  # (text, colour, kind)
    def frame(self, typing=None, cursor=True):
        img = Image.new('RGB', (W, H), BG); d = ImageDraw.Draw(img); caption(d, *self.hdr)
        y = TOP
        rows = list(self.lines)
        if typing is not None: rows.append((typing, FG, 'cmd'))
        for text, col, kind in rows:
            if kind == 'cmd':
                d.text((LEFT, y), 'PS demo\\work>', font=mono, fill=GREEN)
                d.text((LEFT + CHAR * 14, y), text, font=mono, fill=FG)
            else:
                draw_line(d, LEFT, y, text, col)
            y += LINE
        if cursor and typing is not None:
            cx = LEFT + CHAR * (14 + len(typing)); d.rectangle([cx, y - LINE + 3, cx + CHAR - 2, y - 3], fill=FG)
        return img
    def run(self, key, hold=2.4):
        s = steps[key]; cmd = s['cmd']
        emit(self.frame('', True), 8)
        for i in range(0, len(cmd) + 1, 2):
            emit(self.frame(cmd[:i]))
        emit(self.frame(cmd), 8)
        self.lines.append((cmd, FG, 'cmd'))
        emit(self.frame(cursor=False), int(FPS * min(1.2, 0.3 + s['secs'] / 8)))
        for l in wrap(s['out']):
            self.lines.append((l, color_for(l), 'out')); emit(self.frame(cursor=False), 3)
        self.lines.append(('', FG, 'out'))
        emit(self.frame(cursor=False), int(FPS * hold))
        return self

def scene_term(step, title, sub, keys, holds=None):
    t = Term(step, title, sub)
    fade(t.frame('', True))
    for i, k in enumerate(keys): t.run(k, (holds or {}).get(k, 2.4))
    fade(last, out=True)

# ---------- spreadsheet scenes ----------
def sheet(path, name):
    ws = openpyxl.load_workbook(os.path.join(CAP, path))[name]
    rows = list(ws.iter_rows(values_only=True)); hdr = rows[0]
    return [dict(zip(hdr, r)) for r in rows[1:]]

def table(step, title, sub, cols, rows, styles, secs=6.5, note=None):
    """cols: [(header, key, width)], styles(row, key) -> (fill, text colour, bold) or None"""
    img = Image.new('RGB', (W, H), (243, 244, 246)); d = ImageDraw.Draw(img)
    caption(d, step, title, sub)
    x0, y0, rh = LEFT, TOP + 4, 34
    d.rectangle([x0, y0, x0 + sum(c[2] for c in cols), y0 + rh], fill=(33, 115, 70))
    x = x0
    for h, k, w in cols:
        d.text((x + 8, y0 + 8), h, font=UI14B, fill=(255, 255, 255)); x += w
    y = y0 + rh
    for r in rows:
        x = x0
        for h, k, w in cols:
            st = styles(r, k)
            fill, col, bold = st if st else ((255, 255, 255), (36, 41, 47), False)
            d.rectangle([x, y, x + w, y + rh], fill=fill, outline=(208, 215, 222))
            v = '' if r.get(k) is None else str(r.get(k))
            f = UI14B if bold else UI14
            while v and f.getlength(v) > w - 14: v = v[:-2] + '…' if len(v) > 2 else ''
            d.text((x + 7, y + 8), v, font=f, fill=col); x += w
        y += rh
    if note:
        d.text((LEFT, y + 18), note, font=UI14, fill=(87, 96, 106))
    fade(img); emit(img, int(FPS * secs)); fade(img, out=True)

LOCKED = ((234, 238, 242), (87, 96, 106), False)

def card(lines, secs):
    img = Image.new('RGB', (W, H), BG); d = ImageDraw.Draw(img)
    for text, font, col, y in lines:
        d.text(((W - font.getlength(text)) / 2, y), text, font=font, fill=col)
    fade(img, 12); emit(img, int(FPS * secs)); fade(img, 12, out=True)

# ================= storyboard =================
card([('vc-translate', UI56B, FG, 250),
      ('Translate a Virto Commerce catalog in Excel: export, translate, check, import', UI18, DIM, 330),
      ('Recorded live against a local platform 3.1096 · demo catalog "VCST-6666 Translation Test"', UI14, DIM, 380)], 3.5)

scene_term('1 / 7', 'The catalog and its languages', 'The default language (en-US) is the source and is never overwritten; de-DE and fr-FR are targets.', ['catalogs'])

scene_term('2 / 7', 'Export to a workbook', 'One row per product and text, a column per target language. Variations are included on request.', ['export'])

exp = sheet('my-export.xlsx', 'Translations')
cols = [('Product Code', 'Product Code', 120), ('Field', 'Field', 210), ('Source Value (en-US)', 'Source Value', 316),
        ('Translation: de-DE', 'Translation: de-DE', 250), ('Translation: fr-FR', 'Translation: fr-FR', 210), ('Status: de-DE', 'Status: de-DE', 104)]
def exp_style(r, k):
    if k in ('Product Code', 'Field', 'Source Value'): return LOCKED
    if k.startswith('Status'): return ((234, 238, 242), (26, 127, 55) if r[k] == 'Translated' else (154, 103, 0), False)
    return None
table('2 / 7', 'my-export.xlsx: the Translations sheet', 'Grey columns are locked. Translators type only in the white columns; existing translations are pre-filled.',
      cols, exp, exp_style, 6.5, 'Also in the file: an Instructions sheet for the translator and Export Info (catalog, URL, languages), which import checks.')

tr = sheet('2-translated.xlsx', 'Translations')
before = {(r['Product Code'], r['Field']): r for r in exp}
def tr_style(r, k):
    if k.startswith('Translation'):
        v, old = r.get(k), before[(r['Product Code'], r['Field'])].get(k)
        if v != old:
            if v and 'onclick' in str(v): return ((255, 235, 233), (207, 34, 46), True)
            return ((255, 248, 197), (36, 41, 47), True)
    return exp_style(r, k)
table('3 / 7', 'The translator fills the white columns', 'Yellow: new texts, including [DELETE] for one language and text starting with "=". Red: a mistake, an onclick attribute.',
      cols[:5], tr, tr_style, 8)

scene_term('4 / 7', 'Dry run: check the file, write nothing', 'Every row gets an action per language. Exit code 2 tells a script that some rows were rejected.', ['dryrun'], {'dryrun': 3})

res = [r for r in sheet('dryrun.results.xlsx', 'Results') if r['Action: de-DE'] != 'Unchanged' or r['Action: fr-FR'] != 'Unchanged']
rcols = [('Product Code', 'Product Code', 120), ('Field', 'Field', 200), ('Translation: de-DE', 'Translation: de-DE', 250),
         ('Action: de-DE', 'Action: de-DE', 110), ('Message: de-DE', 'Message: de-DE', 330), ('Action: fr-FR', 'Action: fr-FR', 110)]
TINT = {'Applied': (218, 251, 225), 'Deleted': (255, 236, 214), 'Error': (255, 235, 233), 'Stale': (255, 248, 197), 'Unchanged': (246, 248, 250)}
TXT = {'Applied': (26, 127, 55), 'Deleted': (188, 76, 0), 'Error': (207, 34, 46), 'Stale': (154, 103, 0), 'Unchanged': (110, 119, 129)}
def res_style(r, k):
    if k.startswith('Action'): return (TINT.get(r[k], (255, 255, 255)), TXT.get(r[k], (36, 41, 47)), True)
    if k.startswith('Message') and r.get('Action: de-DE') in ('Error', 'Stale'): return ((255, 255, 255), TXT[r['Action: de-DE']], False)
    if k.startswith('Message'): return ((255, 255, 255), (110, 119, 129), False)
    if k in ('Product Code', 'Field'): return LOCKED
    return None
table('4 / 7', 'The results workbook', 'Rows that would change. Unsafe HTML is rejected for that row only; the rest of the file still goes in.',
      rcols, res, res_style, 7.5, 'A Summary sheet has the counts per language and says "Dry run: nothing was written to the catalog".')

scene_term('5 / 7', 'Import, then check the storefront', 'Saved products are re-indexed at once, so the storefront API shows the new German name within seconds.', ['import', 'store1'])

scene_term('6 / 7', 'Fix the mistake and import again', 'Only the corrected row is applied. Running the same file a second time saves nothing: re-imports are safe.', ['fixed', 'store2'])
scene_term('6 / 7', 'The same file again', 'Unchanged rows are skipped, so a re-run never overwrites later edits by accident.', ['again'])

scene_term('7 / 7', 'The English changed while the file was at the translator', 'Each row carries a digest of the source text it was translated from.', ['edit', 'stale'], {'stale': 3})
st = [r for r in sheet('stale.results.xlsx', 'Results') if r['Action: de-DE'] == 'Stale']
table('7 / 7', 'Stale rows are not applied silently', 'The German was written for the old English text, so the row is held back for review.',
      rcols[:5], st, res_style, 5.5)
scene_term('7 / 7', 'Still right? Accept it explicitly', '--accept-stale applies it and lists every override on screen and in the --verbose log.', ['accept'], {'accept': 4})

card([('vc-translate', UI30B, FG, 150),
      ('Locked source columns and source digests  ·  per-row HTML and value checks', UI18, FG, 230),
      ('Dry run with a results workbook  ·  safe re-imports  ·  stale-source detection', UI18, FG, 270),
      ('Resume after an interruption  ·  progress with ETA  ·  --verbose run log', UI18, FG, 310),
      ('XLSX or CSV, one file or one per language  ·  10,000 products × 3 languages in 21 s', UI18, FG, 350),
      ('login keeps the API key in the OS credential store  ·  .NET tool or Docker', UI18, FG, 390),
      ('Story VCST-6666', UI14, DIM, 470)], 6)

ff.stdin.close(); ff.wait()
print(f'{frames} frames, {frames / FPS:.1f} s -> {OUT}')
