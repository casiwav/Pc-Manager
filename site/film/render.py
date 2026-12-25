"""Renders the looping liquid metal films of the site (needs Chrome, ffmpeg and the websockets package).

    python render.py still  <scene> <w> <h> <frames> <spp> <out.jpg> <frame,frame>
    python render.py film   <scene> <w> <h> <frames> <spp> <out folder/name>

Scenes: lake (hero), zero ("0 B"). The page film.html draws the frames; ffmpeg packs them.
"""
import asyncio, base64, json, random, shutil, subprocess, sys, tempfile, time, urllib.request
from pathlib import Path
import websockets

CHROME = "C:/Program Files/Google/Chrome/Application/chrome.exe"
HERE = Path(__file__).resolve().parent
SCENES = {"lake": (0, None), "zero": (1, "0 B")}


async def main(mode, scene, w, h, frames, spp, out, pick="0"):
    w, h, frames, spp = map(int, (w, h, frames, spp))
    profile, port = tempfile.mkdtemp(), random.randint(9300, 9900)
    chrome = subprocess.Popen([CHROME, "--headless=new", f"--remote-debugging-port={port}", f"--user-data-dir={profile}", "--no-first-run",
                               "--use-angle=d3d11", "--ignore-gpu-blocklist", "about:blank"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        page = None
        while not page:
            await asyncio.sleep(.2)
            try: page = next((t for t in json.load(urllib.request.urlopen(f"http://127.0.0.1:{port}/json")) if t["type"] == "page"), None)
            except OSError: pass
        async with websockets.connect(page["webSocketDebuggerUrl"], max_size=None) as ws:
            n = 0
            async def call(method, **params):
                nonlocal n
                n += 1
                await ws.send(json.dumps({"id": n, "method": method, "params": params}))
                while True:
                    r = json.loads(await ws.recv())
                    if r.get("id") == n: return r["result"]
            async def run(js):
                r = await call("Runtime.evaluate", expression=js, awaitPromise=True, returnByValue=True)
                if "exceptionDetails" in r: raise RuntimeError(r["exceptionDetails"]["exception"].get("description"))
                return r["result"].get("value")
            await call("Page.navigate", url=(HERE / "film.html").as_uri())
            await asyncio.sleep(1)
            number, text = SCENES[scene]
            await run(f"setup({w},{h},{number},{frames},{json.dumps(text)})")
            start = time.time()
            if mode == "still":
                for i in pick.split(","):
                    Path(out).with_stem(Path(out).stem + "-" + i).write_bytes(base64.b64decode(await run(f"frame({i},{spp})")))
                print(f"{time.time() - start:.1f} s")
                return
            master = Path(tempfile.gettempdir()) / f"{Path(out).name}-master.mkv"
            pack = subprocess.Popen(["ffmpeg", "-y", "-loglevel", "error", "-f", "image2pipe", "-c:v", "mjpeg", "-r", "30", "-i", "-", "-c:v", "libx264", "-qp", "8", "-preset", "veryfast", str(master)], stdin=subprocess.PIPE)
            for i in range(frames):
                pack.stdin.write(base64.b64decode(await run(f"frame({i},{spp})")))
                if i % 30 == 0: print(i, f"{time.time() - start:.0f} s", flush=True)
            pack.stdin.close(); pack.wait()
            print("master", master)
    finally:
        chrome.terminate(); chrome.wait(); await asyncio.sleep(.5); shutil.rmtree(profile, ignore_errors=True)


if __name__ == "__main__":
    asyncio.run(main(*sys.argv[1:]))
