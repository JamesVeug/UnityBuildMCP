"""Cuts the time in which the game only waited for a move out of a video made with video_start / video_stop.

usage: python Core/scripts/cut_video.py <the video's folder> [--keep 2.5]
For a game whose plugin marks when it waits (Video.Waits in Core/Control/Video.cs). Reads video.mkv, audio.wav and moves.txt there and writes run_cut.mp4. After each move the game stays on screen for --keep
seconds, then the video goes on with the next comment or move. The sound fades over each cut. Needs ffmpeg and numpy.
"""
import argparse, pathlib, subprocess, wave
import numpy as np

ap = argparse.ArgumentParser()
ap.add_argument("folder", type=pathlib.Path)
ap.add_argument("--keep", type=float, default=2.5)
ap.add_argument("--fps", type=int, default=30)
a = ap.parse_args()

with wave.open(str(a.folder / "audio.wav")) as w:
    rate, channels = w.getframerate(), w.getnchannels()
    sound = np.frombuffer(w.readframes(w.getnframes()), dtype="<i2").reshape(-1, channels)
length = len(sound) / rate
# louder by one factor for the whole video, up to where nothing clips, as video_stop does
gain = min(16, max(1, 0.9 * 32768 / max(1, int(sound.max()), -int(sound.min()))))

if not (a.folder / "moves.txt").read_text().strip():
    raise SystemExit("moves.txt is empty: this game's plugin does not mark when it waits, so there is nothing to cut")

# the parts to keep, in whole frames of the picture
parts, start, waits = [], 0.0, None
for line in (a.folder / "moves.txt").read_text().splitlines():
    at, what = line.split()
    at = float(at)
    if what == "waits":
        waits = at
    elif waits is not None:
        if at - waits > a.keep + 0.5:
            parts.append((start, waits + a.keep))
            start = at
        waits = None
parts.append((start, length))
frames = [(round(s * a.fps), round(e * a.fps)) for s, e in parts if e > s]
kept = sum(e - s for s, e in frames) / a.fps
print(f"{length / 60:.1f} min, {len(frames) - 1} cuts, {kept / 60:.1f} min left")

fade = int(rate * 0.12)
cut_sound = a.folder / "audio_cut.wav"
with wave.open(str(cut_sound), "wb") as w:
    w.setnchannels(channels), w.setsampwidth(2), w.setframerate(rate)
    for s, e in frames:
        n = round(e * rate / a.fps) - round(s * rate / a.fps)
        first = round(s * rate / a.fps)
        piece = np.zeros((n, channels), np.float32)
        there = sound[first:first + n]
        piece[:len(there)] = there * np.float32(gain)
        ramp = np.linspace(0, 1, min(fade, n // 2), dtype=np.float32)[:, None]
        if len(ramp):
            piece[:len(ramp)] *= ramp
            piece[-len(ramp):] *= ramp[::-1]
        w.writeframes(piece.astype("<i2").tobytes())

chosen = a.folder / "cut.txt"
chosen.write_text("select='" + "+".join(f"between(n,{s},{e - 1})" for s, e in frames) + f"',setpts=N/{a.fps}/TB")
subprocess.run(["ffmpeg", "-hide_banner", "-loglevel", "error", "-y", "-i", str(a.folder / "video.mkv"), "-i", str(cut_sound),
                "-filter_script:v", str(chosen), "-map", "0:v", "-map", "1:a", "-r", str(a.fps), "-c:v", "libx264", "-preset", "veryfast", "-crf", "21",
                "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", str(a.folder / "run_cut.mp4")], check=True)
cut_sound.unlink()
chosen.unlink()
print(a.folder / "run_cut.mp4")
