"""Step 1 of re-making demo/vc-translate-showcase.mp4: runs the demo commands for real against the local platform
(demo/Setup-Demo.ps1 must have run once) and stores their output and workbooks in demo/video/capture (git-ignored).
Resets the demo catalog before, during and after. Then run render.py."""
import json, os, shutil, subprocess, sys, time

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
WORK = os.path.join(REPO, 'demo', 'work')
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'capture')

def ps(command):
    script = ("$OutputEncoding=[Console]::OutputEncoding=[Text.Encoding]::UTF8; "
              f". '{REPO}\\demo\\Connect-Demo.ps1' -Quiet; Set-Location '{WORK}'; {command}; exit $LASTEXITCODE")
    t = time.time()
    p = subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-Command', script],
                       capture_output=True, encoding='utf-8', errors='replace')
    text = (p.stdout + p.stderr).replace('\r', '').rstrip('\n')
    return {'cmd': command, 'out': text, 'code': p.returncode, 'secs': round(time.time() - t, 1)}

def reset():
    p = subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', os.path.join(REPO, 'demo', 'Setup-Demo.ps1'), '-SkipStart'],
                       capture_output=True, encoding='utf-8', errors='replace')
    if p.returncode: sys.exit('reset failed:\n' + p.stdout + p.stderr)

def keep(name):
    os.makedirs(OUT, exist_ok=True)
    shutil.copy(os.path.join(WORK, name), os.path.join(OUT, name))

steps = []
def run(key, command):
    r = ps(command); r['key'] = key; steps.append(r)
    print(f"--- {key} ({r['code']}, {r['secs']} s)\n{r['out']}\n", flush=True)

reset()
run('catalogs', 'vc-translate catalogs')
run('export', 'vc-translate export --catalog "VCST-6666 Translation Test" --include-variations -o my-export.xlsx')
keep('my-export.xlsx'); keep('2-translated.xlsx')
run('dryrun', 'vc-translate import 2-translated.xlsx --dry-run')
keep('2-translated.results.xlsx'); os.replace(os.path.join(OUT, '2-translated.results.xlsx'), os.path.join(OUT, 'dryrun.results.xlsx'))
run('import', 'vc-translate import 2-translated.xlsx')
run('store1', '..\\Show-Storefront.ps1 -Sku SKU-1043 -Culture de-DE')
run('fixed', 'vc-translate import 3-translated-fixed.xlsx')
time.sleep(5)  # let event-based indexing pick up the save
run('store2', '..\\Show-Storefront.ps1 -Sku SKU-1043 -Culture de-DE')
run('again', 'vc-translate import 3-translated-fixed.xlsx')
reset()
run('edit', '..\\Edit-Source.ps1')
run('stale', 'vc-translate import 2-translated.xlsx --dry-run')
keep('2-translated.results.xlsx'); os.replace(os.path.join(OUT, '2-translated.results.xlsx'), os.path.join(OUT, 'stale.results.xlsx'))
run('accept', 'vc-translate import 2-translated.xlsx --dry-run --accept-stale')
reset()  # leave the demo in its starting state

with open(os.path.join(OUT, 'capture.json'), 'w', encoding='utf-8') as f:
    json.dump(steps, f, ensure_ascii=False, indent=1)
