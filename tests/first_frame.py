"""Whether a window opens with its picture in it: python -X utf8 tests/first_frame.py <BusySunflower.exe> [folder for pictures]

Starts --demo with its own folder of data and looks at the real screen as often as it can, with animation and without it, the first time and later.
A window of one colour is an empty one, and nobody may see it. It covers the screen for some seconds, so it is for a disposable Windows. Windows only.
"""
import ctypes, json, os, pathlib, struct, subprocess, sys, tempfile, time, zlib
from ctypes import wintypes as w

USER, GDI, KERNEL, DWM = (ctypes.WinDLL(name) for name in ('user32', 'gdi32', 'kernel32', 'dwmapi'))
P = ctypes.c_void_p
for call in (USER.GetDC, GDI.CreateCompatibleDC, GDI.CreateCompatibleBitmap, GDI.SelectObject, KERNEL.OpenEventW): call.restype = P
WIDE, HIGH = 160, 100


class Screen:
    """Small pictures of a part of the screen."""
    def __init__(self):
        self.screen = P(USER.GetDC(None))
        self.memory, self.bitmap = P(GDI.CreateCompatibleDC(self.screen)), P(GDI.CreateCompatibleBitmap(self.screen, WIDE, HIGH))
        GDI.SelectObject(self.memory, self.bitmap)
        GDI.SetStretchBltMode(self.memory, 3)

    def look(self, r):
        GDI.StretchBlt(self.memory, 0, 0, WIDE, HIGH, self.screen, r.left + 12, r.top + 4, r.right - r.left - 24, r.bottom - r.top - 16, 0xCC0020)
        head, dots = (ctypes.c_uint32 * 10)(40, WIDE, -HIGH & 0xFFFFFFFF, 1 | 32 << 16), ctypes.create_string_buffer(WIDE * HIGH * 4)
        GDI.GetDIBits(self.memory, self.bitmap, 0, HIGH, dots, head, 0)
        return dots.raw


def window(process):
    """The large window of the process, once Windows shows it: (handle, place) or None."""
    found = []
    def one(handle, _):
        owner, place, cloaked = w.DWORD(), w.RECT(), w.DWORD()
        USER.GetWindowThreadProcessId(w.HWND(handle), ctypes.byref(owner))
        if owner.value != process.pid or not USER.IsWindowVisible(w.HWND(handle)): return True
        USER.GetWindowRect(w.HWND(handle), ctypes.byref(place))
        DWM.DwmGetWindowAttribute(w.HWND(handle), 14, ctypes.byref(cloaked), 4)
        if place.right - place.left > 600 and not cloaked.value and place.top < USER.GetSystemMetrics(1): found.append((handle, place))
        return True
    USER.EnumWindows(ctypes.WINFUNCTYPE(ctypes.c_bool, P, P)(one), 0)
    return found[0] if found else None


def plain(dots):
    colours = {}
    for i in range(0, len(dots), 4 * 7): colours[dots[i:i + 3]] = colours.get(dots[i:i + 3], 0) + 1
    return max(colours.values()) / sum(colours.values()) > .97


def picture(file, dots):
    rows = b''.join(b'\0' + b''.join(bytes((dots[i + 2], dots[i + 1], dots[i])) for i in range(y * WIDE * 4, (y + 1) * WIDE * 4, 4)) for y in range(HIGH))
    part = lambda name, data: struct.pack('>I', len(data)) + name + data + struct.pack('>I', zlib.crc32(name + data))
    file.write_bytes(b'\x89PNG\r\n\x1a\n' + part(b'IHDR', struct.pack('>IIBBBBB', WIDE, HIGH, 8, 2, 0, 0, 0)) + part(b'IDAT', zlib.compress(rows)) + part(b'IEND', b''))


def opening(process, screen, name, folder):
    """The pictures of the first second after the window is seen."""
    seen, since, limit = [], None, time.perf_counter() + 30
    while time.perf_counter() < limit and (since is None or time.perf_counter() - since < 1):
        at = window(process)
        if at is None: continue
        since = since or time.perf_counter()
        dots = screen.look(at[1])
        if not seen or dots != seen[-1][1]: seen.append((round((time.perf_counter() - since) * 1000), dots))
    if not seen: raise SystemExit(f'FAILED: {name}: no window')
    if folder:
        for i, (_, dots) in enumerate(seen[:8]): picture(folder / f'{name}-{i}.png', dots)
    empty = [ms for ms, dots in seen if plain(dots)]
    print(f'{"FAILED" if empty else "ok"}  {name}: {len(seen)} pictures, empty at ms: {empty}', flush=True)
    return not empty


def main():
    USER.SetProcessDPIAware()
    exe, folder = str(pathlib.Path(sys.argv[1]).resolve()), pathlib.Path(sys.argv[2]) if len(sys.argv) > 2 else None
    if folder: folder.mkdir(parents=True, exist_ok=True)
    screen, fine = Screen(), True
    for theme in ('Light', 'Dark'):
        for animation in (False, True):
            with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as data:
                own = pathlib.Path(data, 'DiskSpaceMonitor', 'demo')
                own.mkdir(parents=True)
                (own / 'settings.json').write_text(json.dumps({'Theme': theme, 'Animation': animation, 'Hints': False, 'CheckUpdates': False}))
                start = lambda: subprocess.Popen([exe, '--demo'], env={**os.environ, 'LOCALAPPDATA': data})
                process, name = start(), f'{theme}{"-animation" if animation else ""}'
                try:
                    fine &= opening(process, screen, f'{name}-first', folder)
                    for again in range(1 if animation else 10):
                        USER.PostMessageW(w.HWND(window(process)[0]), 0x10, 0, 0)  # The cross only hides it.
                        limit = time.perf_counter() + 10
                        while window(process) and time.perf_counter() < limit: time.sleep(.05)
                        time.sleep(1)
                        start()
                        fine &= opening(process, screen, f'{name}-again-{again}', folder)
                finally:
                    if leave := KERNEL.OpenEventW(2, False, f'Local\\BusySunflower.Exit.{process.pid}'): KERNEL.SetEvent(P(leave))
                    try: process.wait(15)
                    except subprocess.TimeoutExpired: process.kill()
    if not fine: raise SystemExit('FAILED: an empty window is seen')


if __name__ == '__main__': main()
