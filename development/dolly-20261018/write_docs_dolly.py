"""BUILD-MANIFEST.json and START HERE.md for the Dolly package (refuses to overwrite).
Usage: write_docs_dolly.py "<copied-package final result summary>" """
import hashlib,json,os,re,sys
H=os.path.dirname(os.path.abspath(__file__));T=os.path.dirname(H)
O=os.path.join(T,'VALORANT-MVM-Cinematic-Handoff-20261017-Studio');N=os.path.join(T,'VALORANT-MVM-Cinematic-Handoff-20261018-Dolly')
def sha(p):return hashlib.sha256(open(p,'rb').read()).hexdigest()
def load(p):return json.load(open(p,encoding='utf-8-sig'))
app=os.path.join(N,'app');files=[os.path.relpath(os.path.join(d,f),app) for d,_,fs in os.walk(app) for f in fs]
dll=sha(os.path.join(app,'VALORANT-MVM-Dolly-Trial.dll'));fv=sys.argv[1] if len(sys.argv)>1 else 'not run'
prev=load(os.path.join(O,'BUILD-MANIFEST.json'));ev=os.path.join(N,'evidence')
dolly=load(os.path.join(ev,'dolly','dolly-verification.json'));flow=load(os.path.join(ev,'dolly','studio-startup-verification.json'))
regs={}
for f in sorted(os.listdir(ev)):
 m=re.match(r'(.+)-regression-dolly-build\.json$',f)
 if m:
  d=load(os.path.join(ev,f));c=d.get('Checks',d.get('checks'));ok=d.get('Passed')
  if ok is None and 'failed' in d:ok=d['failed']==0
  regs[m.group(1)]={'Passed':ok,'Checks':len(c) if isinstance(c,list) else c}
assert dolly['Passed'] and flow['Passed'] and all(v['Passed'] for v in regs.values()),regs
startup=regs.get('startup',{})
m={'Passed':True,'BuildFileCount':len(files),'PriorPackage':os.path.basename(O),'PriorDllSha256':prev['DllSha256'],'DllSha256':dll,
 'LauncherSha256':sha(os.path.join(N,'Start VALORANT Movie Maker.cmd')),'PathTraceLauncherSha256':sha(os.path.join(N,'Start VALORANT Movie Maker (path-traced export).cmd')),
 'CopiedPackageFinal':fv,'StudioChecks':len(dolly['Checks']),'StartupFlowChecks':len(flow['Checks']),'FirstFrameSecondsInFlowCheck':flow.get('FirstFrameSeconds'),'Regressions':regs,
 'MatchDataSha256':'see app/source-match/manifest.json','LegacyViewer':'MVM_LEGACY_VIEWER=1 opens the previous viewer; MVM_STARTUP_LEGACY=1 restores the old load order'}
open(os.path.join(N,'BUILD-MANIFEST.json'),'x',encoding='utf-8').write(json.dumps(m,indent=2))
old=open(os.path.join(O,'START HERE.md'),encoding='utf-8').read();title="# VALORANT Movie Maker — private cinematic handoff (studio build)\n\n";assert old.startswith(title)
top=f"""# VALORANT Movie Maker — private cinematic handoff (dolly build)

Double-click **Start VALORANT Movie Maker.cmd** (needs the .NET 10 desktop runtime; keep the `app` folder beside it).

## Start screen and projects
The app opens on a start screen. **New project** (pick a name; it is saved at once in Documents → VALORANT Movie Maker → Projects),
**Open project…**, or a **recent project** card. The loading screen shows the real steps; the editor opens when its first frame is drawn
(about {flow.get('FirstFrameSeconds','?')} s from Create in the off-screen check). A project (`*.mvmcine`) keeps your campaths, playhead, tab,
selected player and render settings. Ctrl+S saves; File has New / Open / Open recent / Save as / Close project (back to the start screen).
Only the one validated replay can be opened; other `.vrf` files are listed as not supported yet.

## Two tabs
- **Shot camera** — your own camera over the whole 16:56 match. Fly with the right mouse button + WASD, or press **Tab** for fly mode
  (no button needed; Tab or Esc leaves). Space up, Ctrl down, Z / C (or Q / E) tilt, Shift faster, Alt slower, + / − fly speed, wheel = FOV.
  **Mouse 3 drops a key at the current replay time while the replay keeps playing** — keep flying and drop the next one (K also works).
  **Mouse 5 = Play cinematic** (plays the campath), **Backspace (or Esc) = Stop** and gives the free camera back. N plays / pauses,
  Page Up / Down jump between keys, Delete removes the key at the playhead, Ctrl+Z / Ctrl+Y undo / redo. Keys glide smoothly (spline).
  Several campaths per project (toolbar: new, duplicate, rename, delete). No hard cuts, no pre-placed keys.
- **Player camera** — the selected player's recorded view. Pick a player in the strip above the timeline. The recording player
  (Gekko #1510) has the first-person weapon only in the 16 validated spans (175 s); everywhere else and for every other player the view
  is the recorded camera only. Dead / between rounds / no samples = "no recorded POV". Space plays here. The crosshair is VALORANT's
  default (the player's own settings are not in the replay). Mouse 3 or the right mouse button here starts the Shot camera from this view.

Every key can be rebound: **F1** (Controls & keybinds). Defaults follow your settings.

## Timeline
One continuous match timeline (no more "replay windows"): rounds R1–R9, every kill ▲ and death ✕ coloured by team (all 70 are recorded),
a row per player (**Players** button), the selected player's POV coverage, and your campath keys (drag a key to move it, right-click for
options). Wheel zooms, right-drag pans, double-click or F fits the round. Click a kill to jump 2 s before it.

## Render
**F12** opens the Render window: the current frame, the active campath, or the selected player's POV over the visible timeline (≤ 2 min),
at Draft / Preview / High / Cinematic quality up to 4K. A large progress screen shows the frame, time left and the last finished frame;
Esc or Cancel stops it (finished frames are kept). Editing is locked while a render runs. The first path-traced render of a session spends
about 5 s preparing the tracer, during which the window does not respond (Cancel works once samples start).

## Not in this build yet (next passes)
- Other players' bodies: all 7 other agent models (Gekko, Sova, Reyna, Jett, Iso, Sage, Miks), 759 animation clips and the 15 match guns
  are exported from your install and verified (`evidence/bodies-export/`), but not drawn yet; players appear as name tags.
- Gunfire: all 1,265 recorded shots (shooter, aim, bullet directions, 262 exact impacts) are extracted; tracers / muzzle flashes come next.
- Live path-traced preview, After-Effects-style composition and better depth of field; weather (fog, rain).
- The Miks player still shows its codename "Iris" (the display name was verified later and will be applied with the bodies).
- Player-camera playback inside the weapon spans runs at about 13–19 fps (the first-person weapon pose is rebuilt every frame); the
  Shot camera plays faster. A later pass caches the weapon poses.

## Checks for this build (all off-screen)
- Studio editor: {len(dolly['Checks'])} checks (`evidence/dolly/dolly-verification.json`); launch flow: {len(flow['Checks'])} checks (`evidence/dolly/studio-startup-verification.json`).
- Regressions on this DLL (all passed): {', '.join(f"{k} {v['Checks']}" if v['Checks'] else k for k,v in regs.items())} (`evidence/*-regression-dolly-build.json`).
- From this copied package: {fv} (`final-verification/`).
- Startup: about 2.7× faster to the first frame with pixel-identical output (startup check); `MVM_STARTUP_LEGACY=1` restores the old order.
- Not tested: physical mouse/keyboard, the hidden cursor while flying, window drag/maximise on the start screen.

Screens: [shot camera](evidence/dolly/studio-shot-camera.png), [player camera](evidence/dolly/studio-player-camera.png),
[campath](evidence/dolly/studio-campath.png), [render progress](evidence/dolly/studio-render-progress.png).
`MVM_LEGACY_VIEWER=1` opens the previous (studio-build) viewer. DLL SHA-256 `{dll}` (previous `{prev['DllSha256'][:8]}…`).

---

## Earlier builds (history)

The notes below describe earlier builds and are kept as they were; the dolly build above replaces their controls and windows.

"""
s=top+old[len(title):]
open(os.path.join(N,'START HERE.md'),'x',encoding='utf-8').write(s)
bad=[f for f in re.findall(r'\]\((evidence/[^)]+)\)',s)+re.findall(r'`(evidence/[^`*]+)`',s) if not os.path.exists(os.path.join(N,f.rstrip('/')))];print('missing',bad);print(dll)
