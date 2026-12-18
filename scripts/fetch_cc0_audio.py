#!/usr/bin/env python3
"""
Fetch verified CC0 / Public-Domain naval audio clips listed in manifest.json
or synthesize rich, multi-layered 16-bit 44100 Hz mono PCM .wav fallbacks
when offline or when a remote source is unreachable/non-PCM.

Usage:
    python3 scripts/fetch_cc0_audio.py --output src/SubSim.Android/Assets/Audio
"""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import math
import random
import struct
import sys
import urllib.error
import urllib.request
import wave
from pathlib import Path
from typing import Any

SAMPLE_RATE = 44100
CHANNELS = 1
SAMPLE_WIDTH = 2  # 16-bit PCM
TWO_PI = 2.0 * math.pi


class OnePoleFilter:
    """Simple, fast one-pole IIR low-pass / high-pass filter."""

    def __init__(self, cutoff_hz: float, sample_rate: int = SAMPLE_RATE) -> None:
        cutoff = max(10.0, min(cutoff_hz, sample_rate * 0.45))
        x = math.exp(-TWO_PI * cutoff / sample_rate)
        self.a0 = 1.0 - x
        self.b1 = x
        self.z1 = 0.0

    def lowpass(self, sample: float) -> float:
        self.z1 = self.a0 * sample + self.b1 * self.z1
        return self.z1

    def highpass(self, sample: float) -> float:
        lp = self.lowpass(sample)
        return sample - lp


class BandPassFilter:
    """Two-stage one-pole band-pass approximation (low-pass + high-pass)."""

    def __init__(self, low_hz: float, high_hz: float, sample_rate: int = SAMPLE_RATE) -> None:
        self.hp = OnePoleFilter(low_hz, sample_rate)
        self.lp = OnePoleFilter(high_hz, sample_rate)

    def process(self, sample: float) -> float:
        return self.lp.lowpass(self.hp.highpass(sample))


def soft_clip(x: float) -> float:
    return math.tanh(x)


def make_loop_seamless(samples: list[float], fade_samples: int = 1024) -> list[float]:
    """Crossfade tail into head so looping WAVs have zero click at the seam."""
    n = len(samples)
    fade = min(fade_samples, n // 8)
    if fade <= 1:
        return samples
    out = list(samples)
    for i in range(fade):
        w = i / fade
        # Blend last `fade` samples into the first `fade` samples using equal-power fade
        head = samples[i]
        tail = samples[n - fade + i]
        out[i] = head * w + tail * (1.0 - w)
    return out


def normalize_peak(samples: list[float], target_peak: float = 0.88) -> list[float]:
    peak = max((abs(s) for s in samples), default=0.0)
    if peak < 1e-6:
        return samples
    scale = target_peak / peak
    return [max(-1.0, min(1.0, s * scale)) for s in samples]


def samples_to_wav_bytes(samples: list[float], sample_rate: int = SAMPLE_RATE) -> bytes:
    pcm = bytearray(len(samples) * 2)
    pack_into = struct.pack_into
    for i, s in enumerate(samples):
        clamped = -1.0 if s < -1.0 else (1.0 if s > 1.0 else s)
        val = int(round(clamped * 32767.0))
        if val < -32768:
            val = -32768
        elif val > 32767:
            val = 32767
        pack_into("<h", pcm, i * 2, val)

    buf = io.BytesIO()
    with wave.open(buf, "wb") as wf:
        wf.setnchannels(CHANNELS)
        wf.setsampwidth(SAMPLE_WIDTH)
        wf.setframerate(sample_rate)
        wf.writeframes(pcm)
    return buf.getvalue()


def validate_and_normalize_downloaded_wav(raw: bytes) -> bytes | None:
    """Validate RIFF/WAVE PCM bytes; convert to 16-bit 44100 Hz mono if valid PCM."""
    if len(raw) < 44 or raw[:4] != b"RIFF" or raw[8:12] != b"WAVE":
        return None
    try:
        with wave.open(io.BytesIO(raw), "rb") as wf:
            ch = wf.getnchannels()
            sw = wf.getsampwidth()
            sr = wf.getframerate()
            nframes = wf.getnframes()
            if ch < 1 or sw != 2 or sr < 8000 or nframes < 100:
                return None
            frames = wf.readframes(nframes)
    except (wave.Error, EOFError, struct.error):
        return None

    # Already target format
    if ch == CHANNELS and sw == SAMPLE_WIDTH and sr == SAMPLE_RATE:
        return raw

    # Downmix to mono floats
    total_samples = len(frames) // (2 * ch)
    mono: list[float] = []
    for i in range(total_samples):
        acc = 0.0
        base = i * ch * 2
        for c in range(ch):
            acc += struct.unpack_from("<h", frames, base + c * 2)[0] / 32768.0
        mono.append(acc / ch)

    # Linear resample to 44100 Hz if needed
    if sr != SAMPLE_RATE and len(mono) > 1:
        out_len = max(1, int(round(len(mono) * SAMPLE_RATE / sr)))
        resampled = [0.0] * out_len
        ratio = (len(mono) - 1) / max(1, out_len - 1)
        for i in range(out_len):
            pos = i * ratio
            idx = int(pos)
            frac = pos - idx
            s0 = mono[idx]
            s1 = mono[min(idx + 1, len(mono) - 1)]
            resampled[i] = s0 + (s1 - s0) * frac
        mono = resampled

    return samples_to_wav_bytes(mono, SAMPLE_RATE)


# ---------------------------------------------------------------------------
# Multi-layered naval procedural synthesizers (16-bit 44100 Hz mono)
# ---------------------------------------------------------------------------


def synth_screw_merchant(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    n = int(round(duration * SAMPLE_RATE))
    # Snap blade rate to integer cycles over duration for clean looping
    blade_hz = max(1.0, round(cfg.get("blade_rate_hz", 2.5) * duration) / duration)
    fund_hz = max(20.0, round(cfg.get("fundamental_hz", 58.0) * duration) / duration)
    cav_level = float(cfg.get("cavitation_level", 0.45))

    lp_cav = BandPassFilter(110.0, 720.0)
    lp_rumble = OnePoleFilter(140.0)
    samples = [0.0] * n

    for i in range(n):
        t = i / SAMPLE_RATE
        # Rhythmic 3-blade merchant chug envelope
        blade_phase = TWO_PI * blade_hz * t
        pulse = 0.55 + 0.45 * (0.5 + 0.5 * math.sin(blade_phase)) ** 1.6
        # Heavy diesel / hull harmonic thrum
        thrum = (
            0.55 * math.sin(TWO_PI * fund_hz * t)
            + 0.28 * math.sin(TWO_PI * fund_hz * 2.0 * t + 0.4)
            + 0.14 * math.sin(TWO_PI * fund_hz * 0.5 * t)
        )
        # Modulated cavitation & water wake noise
        white = rng.uniform(-1.0, 1.0)
        cav = lp_cav.process(white) * (0.35 + 0.95 * pulse) * cav_level * 2.4
        rumble = lp_rumble.lowpass(rng.uniform(-1.0, 1.0)) * 0.8
        samples[i] = soft_clip((thrum * pulse * 0.65 + cav + rumble) * 1.1)

    return normalize_peak(make_loop_seamless(samples), 0.85)


def synth_screw_destroyer(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    n = int(round(duration * SAMPLE_RATE))
    blade_hz = max(4.0, round(cfg.get("blade_rate_hz", 11.5) * duration) / duration)
    blade2_hz = max(4.0, round((blade_hz * 1.045) * duration) / duration)  # Twin-screw beat
    fund_hz = max(40.0, round(cfg.get("fundamental_hz", 124.0) * duration) / duration)
    cav_level = float(cfg.get("cavitation_level", 0.72))

    bp_cav = BandPassFilter(220.0, 1850.0)
    lp_sub = OnePoleFilter(190.0)
    samples = [0.0] * n

    for i in range(n):
        t = i / SAMPLE_RATE
        # Twin high-RPM cavitating screws beating against each other
        p1 = (0.5 + 0.5 * math.sin(TWO_PI * blade_hz * t)) ** 2.0
        p2 = (0.5 + 0.5 * math.sin(TWO_PI * blade2_hz * t + 1.1)) ** 2.0
        pulse = 0.35 + 0.65 * (0.55 * p1 + 0.45 * p2)

        # Steam turbine + high-speed propeller shaft harmonics
        turbine = (
            0.40 * math.sin(TWO_PI * fund_hz * t)
            + 0.25 * math.sin(TWO_PI * fund_hz * 2.0 * t)
            + 0.12 * math.sin(TWO_PI * fund_hz * 3.0 * t + 0.7)
            + 0.08 * math.sin(TWO_PI * 420.0 * t)
        )
        cav = bp_cav.process(rng.uniform(-1.0, 1.0)) * pulse * cav_level * 3.2
        sub = lp_sub.lowpass(rng.uniform(-1.0, 1.0)) * 0.65 * pulse
        samples[i] = soft_clip((turbine * pulse * 0.55 + cav + sub) * 1.15)

    return normalize_peak(make_loop_seamless(samples), 0.88)


def synth_asdic_ping(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    n = int(round(duration * SAMPLE_RATE))
    carrier = float(cfg.get("carrier_hz", 1410.0))
    overtone = float(cfg.get("overtone_hz", 2825.0))
    decay = float(cfg.get("decay_sec", 0.34))

    bp_tail = BandPassFilter(900.0, 2100.0)
    samples = [0.0] * n

    # Delay buffer for simple underwater multipath shimmer
    delay1 = int(0.068 * SAMPLE_RATE)
    delay2 = int(0.145 * SAMPLE_RATE)

    for i in range(n):
        t = i / SAMPLE_RATE
        attack = min(1.0, t / 0.004)
        # Main crisp ping pulse (~120 ms core + exponential ring tail)
        core_env = attack * math.exp(-t / decay)
        # Slight metallic FM shimmer at impact
        fm = 12.0 * math.exp(-t / 0.04) * math.sin(TWO_PI * 185.0 * t)
        tone = (
            0.78 * math.sin(TWO_PI * carrier * t + fm * 0.05)
            + 0.16 * math.sin(TWO_PI * overtone * t) * math.exp(-t / 0.14)
            + 0.12 * math.sin(TWO_PI * (carrier * 1.0045) * t) * math.exp(-t / 0.42)
        )
        # Underwater acoustic reverberation noise bed
        reverb_noise = bp_tail.process(rng.uniform(-1.0, 1.0)) * 0.12 * math.exp(-t / 0.45)
        sig = tone * core_env + reverb_noise
        if i >= delay1:
            sig += samples[i - delay1] * 0.28
        if i >= delay2:
            sig += samples[i - delay2] * 0.16
        # Gentle fade-out at end
        end_fade = min(1.0, (n - 1 - i) / 800.0)
        samples[i] = soft_clip(sig * end_fade)

    return normalize_peak(samples, 0.90)


def synth_torpedo_flood(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    n = int(round(duration * SAMPLE_RATE))
    f0 = float(cfg.get("cavity_start_hz", 220.0))
    f1 = float(cfg.get("cavity_end_hz", 680.0))

    bp_rush = BandPassFilter(320.0, 2600.0)
    lp_gurgle = OnePoleFilter(480.0)
    samples = [0.0] * n
    phase = 0.0

    for i in range(n):
        t = i / SAMPLE_RATE
        u = t / duration
        # Initial brass flood-valve clank at t = 0..0.09s
        clank = (
            math.sin(TWO_PI * 520.0 * t) * 0.5 + math.sin(TWO_PI * 1180.0 * t) * 0.35
        ) * math.exp(-t / 0.025)
        # Rising water-fill envelope
        env = min(1.0, t / 0.15) * (1.0 - max(0.0, (u - 0.80) / 0.20))
        # Cavity resonance rises as the tube fills with seawater
        cavity_hz = f0 + (f1 - f0) * (u ** 1.35)
        phase += TWO_PI * cavity_hz / SAMPLE_RATE
        cavity = math.sin(phase) * 0.22 * env

        rush = bp_rush.process(rng.uniform(-1.0, 1.0)) * 2.2 * env
        gurgle_mod = 0.65 + 0.35 * math.sin(TWO_PI * (7.0 + 9.0 * u) * t)
        gurgle = lp_gurgle.lowpass(rng.uniform(-1.0, 1.0)) * 1.4 * gurgle_mod * env

        samples[i] = soft_clip(clank * 0.65 + rush + gurgle + cavity)

    return normalize_peak(samples, 0.86)


def synth_torpedo_launch(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    n = int(round(duration * SAMPLE_RATE))
    impulse_hz = float(cfg.get("impulse_hz", 74.0))
    spinup_end = float(cfg.get("spinup_end_hz", 440.0))

    bp_air = BandPassFilter(500.0, 3800.0)
    lp_thump = OnePoleFilter(180.0)
    samples = [0.0] * n
    spin_phase = 0.0

    for i in range(n):
        t = i / SAMPLE_RATE
        # Compressed air impulse thump (0..0.28s)
        thump_env = min(1.0, t / 0.005) * math.exp(-t / 0.11)
        thump_freq = impulse_hz * (1.0 + 0.6 * math.exp(-t / 0.04))
        thump = math.sin(TWO_PI * thump_freq * t) * thump_env * 0.95
        sub_burst = lp_thump.lowpass(rng.uniform(-1.0, 1.0)) * thump_env * 1.3

        # Pneumatic air-slug whoosh
        air_env = min(1.0, t / 0.015) * math.exp(-t / 0.26)
        air_blast = bp_air.process(rng.uniform(-1.0, 1.0)) * air_env * 2.8

        # Torpedo propeller spin-up whine starting at t = 0.12s
        spin = 0.0
        if t > 0.10:
            ts = t - 0.10
            spin_hz = 110.0 + (spinup_end - 110.0) * (1.0 - math.exp(-ts / 0.35))
            spin_phase += TWO_PI * spin_hz / SAMPLE_RATE
            spin_env = min(1.0, ts / 0.12) * math.exp(-ts / 0.75)
            spin = (0.45 * math.sin(spin_phase) + 0.20 * math.sin(spin_phase * 2.0)) * spin_env

        end_fade = min(1.0, (n - 1 - i) / 900.0)
        samples[i] = soft_clip((thump + sub_burst + air_blast + spin) * end_fade)

    return normalize_peak(samples, 0.92)


def synth_dc_splash(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    n = int(round(duration * SAMPLE_RATE))
    impact_hz = float(cfg.get("impact_hz", 145.0))
    bp_spray = BandPassFilter(450.0, 3400.0)
    lp_plunge = OnePoleFilter(240.0)
    samples = [0.0] * n

    for i in range(n):
        t = i / SAMPLE_RATE
        # Heavy steel drum kerplunk on ocean surface
        plunk_env = min(1.0, t / 0.004) * math.exp(-t / 0.075)
        plunk_hz = impact_hz * (0.65 + 0.55 * math.exp(-t / 0.03))
        plunk = math.sin(TWO_PI * plunk_hz * t) * plunk_env * 0.85

        # Splash column + aerated bubbles
        splash_env = min(1.0, t / 0.025) * math.exp(-t / 0.32)
        spray = bp_spray.process(rng.uniform(-1.0, 1.0)) * splash_env * 2.6
        # Secondary water-slap wave at 0.18s
        wave2_env = math.exp(-((t - 0.18) ** 2) / (2.0 * 0.08 ** 2))
        plunge = lp_plunge.lowpass(rng.uniform(-1.0, 1.0)) * (splash_env + 0.6 * wave2_env) * 1.4

        end_fade = min(1.0, (n - 1 - i) / 800.0)
        samples[i] = soft_clip((plunk + spray + plunge) * end_fade)

    return normalize_peak(samples, 0.88)


def synth_dc_blast_distant(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    n = int(round(duration * SAMPLE_RATE))
    sub_hz = float(cfg.get("sub_hz", 42.0))
    cutoff = float(cfg.get("cutoff_hz", 260.0))
    lp_boom = OnePoleFilter(cutoff)
    lp_rumble = OnePoleFilter(125.0)
    samples = [0.0] * n
    phase = 0.0

    for i in range(n):
        t = i / SAMPLE_RATE
        # Rounded underwater shock arrival (low-passed by distance)
        attack = min(1.0, t / 0.028)
        env = attack * math.exp(-t / 0.62)
        freq = sub_hz * (1.25 - 0.35 * min(1.0, t / 0.8))
        phase += TWO_PI * freq / SAMPLE_RATE
        sub_wave = math.sin(phase) * env * 0.85

        # Rolling muffled underwater reverberation + bubble pulse at 0.42s
        bubble2 = 0.42 * math.exp(-((t - 0.42) ** 2) / (2.0 * 0.14 ** 2))
        boom = lp_boom.lowpass(rng.uniform(-1.0, 1.0)) * (env + bubble2) * 2.5
        rumble = lp_rumble.lowpass(rng.uniform(-1.0, 1.0)) * math.exp(-t / 0.95) * 1.8

        end_fade = min(1.0, (n - 1 - i) / 1500.0)
        samples[i] = soft_clip((sub_wave + boom + rumble) * end_fade)

    return normalize_peak(samples, 0.90)


def synth_dc_blast_close(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    n = int(round(duration * SAMPLE_RATE))
    sub_hz = float(cfg.get("sub_hz", 34.0))
    hull_ring_hz = float(cfg.get("hull_ring_hz", 310.0))

    lp_shock = OnePoleFilter(420.0)
    bp_hull = BandPassFilter(240.0, 1400.0)
    lp_bubble = OnePoleFilter(160.0)
    samples = [0.0] * n
    sub_phase = 0.0

    for i in range(n):
        t = i / SAMPLE_RATE
        # Razor-sharp shockwave arrival hitting the pressure hull
        crack_env = min(1.0, t / 0.002) * math.exp(-t / 0.055)
        crack = bp_hull.process(rng.uniform(-1.0, 1.0)) * crack_env * 3.8

        # Metallic steel hull slap & resonant ring
        ring_env = min(1.0, t / 0.003) * math.exp(-t / 0.24)
        hull_ring = (
            0.55 * math.sin(TWO_PI * hull_ring_hz * t)
            + 0.35 * math.sin(TWO_PI * (hull_ring_hz * 1.49) * t)
            + 0.20 * math.sin(TWO_PI * (hull_ring_hz * 2.31) * t)
        ) * ring_env

        # Massive sub-bass chest-thump + secondary gas-bubble collapse at t=0.46s
        sub_env = min(1.0, t / 0.008) * math.exp(-t / 0.58)
        bubble2_env = 0.65 * math.exp(-((t - 0.46) ** 2) / (2.0 * 0.11 ** 2))
        freq = sub_hz * (1.5 * math.exp(-t / 0.14) + 0.85)
        sub_phase += TWO_PI * freq / SAMPLE_RATE
        sub = math.sin(sub_phase) * (sub_env + bubble2_env) * 1.15

        shock_roar = lp_shock.lowpass(rng.uniform(-1.0, 1.0)) * (sub_env + 0.7 * bubble2_env) * 2.6
        debris_rumble = lp_bubble.lowpass(rng.uniform(-1.0, 1.0)) * math.exp(-t / 1.05) * 1.5

        end_fade = min(1.0, (n - 1 - i) / 1800.0)
        samples[i] = soft_clip((crack + hull_ring * 0.75 + sub + shock_roar + debris_rumble) * end_fade)

    return normalize_peak(samples, 0.96)


def synth_hull_creak(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    n = int(round(duration * SAMPLE_RATE))
    base_hz = float(cfg.get("base_hz", 86.0))
    ratio = float(cfg.get("modal_ratio", 1.618))
    bp_metal = BandPassFilter(75.0, 620.0)
    samples = [0.0] * n
    p1 = 0.0
    p2 = 0.0
    p3 = 0.0

    for i in range(n):
        t = i / SAMPLE_RATE
        u = t / duration
        # Slow stick-slip groan envelope swelling in the middle
        env = max(0.0, math.sin(math.pi * u)) ** 1.4
        # Stick-slip micro-chatter modulation
        chatter = 0.75 + 0.25 * math.sin(TWO_PI * (4.5 + 3.0 * u) * t)
        bend = 1.0 - 0.18 * u + 0.05 * math.sin(TWO_PI * 1.8 * t)
        f1 = base_hz * bend
        f2 = f1 * ratio
        f3 = f1 * 2.73
        p1 += TWO_PI * f1 / SAMPLE_RATE
        p2 += TWO_PI * f2 / SAMPLE_RATE
        p3 += TWO_PI * f3 / SAMPLE_RATE

        # Nonlinear steel-plate groan
        groan = (
            0.55 * math.sin(p1 + 0.6 * math.sin(p2))
            + 0.32 * math.sin(p2)
            + 0.18 * math.sin(p3)
        ) * env * chatter

        # Sharp steel rivet pop around 58% through the groan
        pop = 0.0
        dt_pop = t - duration * 0.58
        if dt_pop >= 0.0:
            pop = (
                (math.sin(TWO_PI * 410.0 * dt_pop) + 0.6 * math.sin(TWO_PI * 980.0 * dt_pop))
                * math.exp(-dt_pop / 0.032)
                * 0.55
            )

        scrape = bp_metal.process(rng.uniform(-1.0, 1.0)) * env * 0.65
        samples[i] = soft_clip((groan + pop + scrape) * 1.1)

    return normalize_peak(samples, 0.84)


def synth_pipe_spray(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    n = int(round(duration * SAMPLE_RATE))
    turb_hz = max(1.0, round(cfg.get("turbulence_hz", 6.5) * duration) / duration)
    bp_hiss = BandPassFilter(1100.0, 6800.0)
    bp_jet = BandPassFilter(380.0, 1400.0)
    samples = [0.0] * n

    for i in range(n):
        t = i / SAMPLE_RATE
        turb = 0.82 + 0.18 * math.sin(TWO_PI * turb_hz * t) + 0.08 * math.sin(TWO_PI * turb_hz * 2.0 * t + 0.9)
        white = rng.uniform(-1.0, 1.0)
        hiss = bp_hiss.process(white) * 2.2 * turb
        jet = bp_jet.process(rng.uniform(-1.0, 1.0)) * 1.15 * turb
        samples[i] = soft_clip(hiss + jet)

    return normalize_peak(make_loop_seamless(samples), 0.78)


def synth_electric_spark(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    n = int(round(duration * SAMPLE_RATE))
    hum_hz = max(50.0, round(cfg.get("hum_hz", 120.0) * duration) / duration)
    bp_arc = BandPassFilter(1400.0, 7500.0)
    samples = [0.0] * n

    # Pre-plan deterministic spark burst windows inside the loop
    bursts = [
        (0.14, 0.07),
        (0.48, 0.11),
        (0.89, 0.05),
        (1.26, 0.13),
        (1.68, 0.08),
    ]

    for i in range(n):
        t = i / SAMPLE_RATE
        # Low background 120 Hz electrical conduit buzz
        hum = (
            0.16 * math.sin(TWO_PI * hum_hz * t)
            + 0.09 * math.sin(TWO_PI * hum_hz * 3.0 * t)
        )
        # Check active arc-flash bursts
        burst_env = 0.0
        for start, length in bursts:
            if start <= t <= start + length:
                u = (t - start) / length
                burst_env = max(burst_env, max(0.0, math.sin(math.pi * u)) ** 0.5)

        arc = 0.0
        if burst_env > 0.0:
            # High-voltage snap + 120 Hz sawtooth-like arc buzz
            buzz = 0.45 * math.sin(TWO_PI * 120.0 * t) + 0.35 * math.sin(TWO_PI * 360.0 * t)
            crackle = bp_arc.process(rng.uniform(-1.0, 1.0)) * 3.2
            # Sharp random micro-snaps
            snap = (rng.uniform(-1.0, 1.0) * 1.4) if rng.random() < 0.035 else 0.0
            arc = (buzz + crackle + snap) * burst_env

        samples[i] = soft_clip(hum + arc)

    return normalize_peak(make_loop_seamless(samples), 0.86)


def synth_deck_gun(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    n = int(round(duration * SAMPLE_RATE))
    boom_hz = float(cfg.get("boom_hz", 68.0))
    breech_hz = float(cfg.get("breech_hz", 780.0))

    bp_crack = BandPassFilter(600.0, 5200.0)
    lp_boom = OnePoleFilter(280.0)
    samples = [0.0] * n

    for i in range(n):
        t = i / SAMPLE_RATE
        # Supersonic muzzle crack (0..0.05s)
        crack_env = min(1.0, t / 0.0015) * math.exp(-t / 0.045)
        crack = bp_crack.process(rng.uniform(-1.0, 1.0)) * crack_env * 3.5

        # Cannon barrel concussion thump
        boom_env = min(1.0, t / 0.004) * math.exp(-t / 0.24)
        boom_tone = math.sin(TWO_PI * boom_hz * (1.0 + 0.4 * math.exp(-t / 0.05)) * t) * boom_env * 0.9
        boom_roar = lp_boom.lowpass(rng.uniform(-1.0, 1.0)) * math.exp(-t / 0.55) * 2.1

        # Metallic steel breech ring
        breech = math.sin(TWO_PI * breech_hz * t) * math.exp(-t / 0.09) * 0.28

        # Rolling over-water echo tail
        echo_env = 0.35 * math.exp(-((t - 0.52) ** 2) / (2.0 * 0.26 ** 2))
        echo = lp_boom.lowpass(rng.uniform(-1.0, 1.0)) * echo_env * 1.4

        end_fade = min(1.0, (n - 1 - i) / 1200.0)
        samples[i] = soft_clip((crack + boom_tone + boom_roar + breech + echo) * end_fade)

    return normalize_peak(samples, 0.95)


def synth_dive_klaxon(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    """Authentic WWII submarine twin-pulse 'AHOOGA' electro-mechanical horn."""
    n = int(round(duration * SAMPLE_RATE))
    low_hz = float(cfg.get("low_hz", 270.0))
    peak_hz = float(cfg.get("peak_hz", 560.0))
    bp_horn = BandPassFilter(220.0, 2600.0)
    samples = [0.0] * n
    phase = 0.0

    # Two distinct "AH-OO-GA" blasts inside 1.8s
    pulses = [(0.04, 0.72), (0.94, 0.76)]

    for i in range(n):
        t = i / SAMPLE_RATE
        sig = 0.0
        for start, length in pulses:
            if start <= t <= start + length:
                u = (t - start) / length
                # Electro-mechanical motor spin-up ("AH-OO") then spin-down ("-GA")
                if u < 0.28:
                    freq = low_hz + (peak_hz - low_hz) * (u / 0.28) ** 0.75
                elif u < 0.68:
                    freq = peak_hz + 14.0 * math.sin(TWO_PI * 18.0 * t)
                else:
                    freq = peak_hz - (peak_hz - low_hz * 0.88) * ((u - 0.68) / 0.32) ** 1.3

                phase += TWO_PI * freq / SAMPLE_RATE
                env = min(1.0, u / 0.06) * min(1.0, (1.0 - u) / 0.09)
                # Brassy reedy diaphragm harmonics
                horn = (
                    0.55 * math.sin(phase)
                    + 0.38 * math.sin(phase * 2.0 + 0.3)
                    + 0.24 * math.sin(phase * 3.0)
                    + 0.14 * math.sin(phase * 4.0)
                    + 0.08 * math.sin(phase * 5.0)
                )
                # Slight mechanical motor rattle
                rattle = bp_horn.process(rng.uniform(-1.0, 1.0)) * 0.18
                sig += soft_clip((horn + rattle) * 1.45) * env

        samples[i] = sig

    return normalize_peak(samples, 0.90)


def synth_decoy_blow(duration: float, cfg: dict[str, Any], rng: random.Random) -> list[float]:
    n = int(round(duration * SAMPLE_RATE))
    valve_hz = float(cfg.get("valve_hz", 320.0))
    bp_air = BandPassFilter(800.0, 5200.0)
    bp_bubble = BandPassFilter(260.0, 1500.0)
    samples = [0.0] * n

    for i in range(n):
        t = i / SAMPLE_RATE
        # Initial canister ejection pop + valve hiss
        valve_env = min(1.0, t / 0.006) * math.exp(-t / 0.08)
        valve = math.sin(TWO_PI * valve_hz * (1.0 + 0.35 * math.exp(-t / 0.03)) * t) * valve_env * 0.7

        # High-pressure compressed-air blow (0..0.65s)
        air_env = min(1.0, t / 0.02) * math.exp(-t / 0.38)
        air = bp_air.process(rng.uniform(-1.0, 1.0)) * air_env * 2.6

        # Effervescent chemical bubble screen roar swelling from 0.15s onward
        bubble_env = min(1.0, max(0.0, (t - 0.10) / 0.22)) * math.exp(-max(0.0, t - 0.30) / 0.85)
        fizz = 0.72 + 0.28 * math.sin(TWO_PI * 19.0 * t)
        bubbles = bp_bubble.process(rng.uniform(-1.0, 1.0)) * bubble_env * fizz * 2.2

        end_fade = min(1.0, (n - 1 - i) / 1000.0)
        samples[i] = soft_clip((valve + air + bubbles) * end_fade)

    return normalize_peak(samples, 0.88)


SYNTH_REGISTRY = {
    "screw_merchant": synth_screw_merchant,
    "screw_destroyer": synth_screw_destroyer,
    "asdic_ping": synth_asdic_ping,
    "torpedo_flood": synth_torpedo_flood,
    "torpedo_launch": synth_torpedo_launch,
    "dc_splash": synth_dc_splash,
    "dc_blast_distant": synth_dc_blast_distant,
    "dc_blast_close": synth_dc_blast_close,
    "hull_creak": synth_hull_creak,
    "pipe_spray": synth_pipe_spray,
    "electric_spark": synth_electric_spark,
    "deck_gun": synth_deck_gun,
    "dive_klaxon": synth_dive_klaxon,
    "decoy_blow": synth_decoy_blow,
}


def try_fetch_remote(sources: list[dict[str, Any]], timeout_sec: float) -> tuple[bytes | None, str]:
    headers = {"User-Agent": "IronDepthSubSimAudioFetcher/1.0 (CC0/PD Asset Pipeline)"}
    last_reason = "no sources configured"
    for src in sources:
        url = src.get("url", "")
        if not url:
            continue
        req = urllib.request.Request(url, headers=headers)
        try:
            with urllib.request.urlopen(req, timeout=timeout_sec) as resp:
                if resp.status != 200:
                    last_reason = f"HTTP {resp.status} ({url})"
                    continue
                raw = resp.read(12 * 1024 * 1024)  # Cap at 12 MB
                normalized = validate_and_normalize_downloaded_wav(raw)
                if normalized is not None:
                    lic = src.get("license", "CC0-1.0")
                    return normalized, f"downloaded [{lic}] {url}"
                last_reason = f"non-PCM or invalid WAV ({url})"
        except (urllib.error.URLError, TimeoutError, OSError) as exc:
            last_reason = f"unreachable ({exc.__class__.__name__}: {exc})"
    return None, last_reason


def verify_wav_file(path: Path) -> tuple[int, int, int, float, float]:
    """Verify RIFF/WAVE 16-bit 44100 Hz mono PCM and compute duration + RMS."""
    with wave.open(str(path), "rb") as wf:
        ch = wf.getnchannels()
        sw = wf.getsampwidth()
        sr = wf.getframerate()
        nf = wf.getnframes()
        raw = wf.readframes(nf)
    if ch != CHANNELS or sw != SAMPLE_WIDTH or sr != SAMPLE_RATE or nf <= 0:
        raise ValueError(f"{path.name}: unexpected format ch={ch} sw={sw} sr={sr} frames={nf}")

    # Compute RMS amplitude
    step = max(1, nf // 4000)
    sq_sum = 0.0
    count = 0
    for i in range(0, nf, step):
        val = struct.unpack_from("<h", raw, i * 2)[0] / 32768.0
        sq_sum += val * val
        count += 1
    rms = math.sqrt(sq_sum / max(1, count))
    return ch, sw * 8, sr, nf / sr, rms


def main() -> int:
    parser = argparse.ArgumentParser(description="Fetch CC0/PD naval WAVs or synthesize realistic fallbacks.")
    parser.add_argument(
        "--output",
        type=Path,
        default=Path("src/SubSim.Android/Assets/Audio"),
        help="Output directory for .wav assets",
    )
    parser.add_argument(
        "--manifest",
        type=Path,
        default=None,
        help="Path to manifest.json (defaults to <output>/manifest.json)",
    )
    parser.add_argument("--timeout", type=float, default=5.0, help="Per-URL HTTP timeout in seconds")
    parser.add_argument("--offline", action="store_true", help="Skip network downloads and synthesize immediately")
    args = parser.parse_args()

    output_dir: Path = args.output
    output_dir.mkdir(parents=True, exist_ok=True)
    manifest_path: Path = args.manifest or (output_dir / "manifest.json")

    if not manifest_path.is_file():
        print(f"ERROR: manifest not found at {manifest_path}", file=sys.stderr)
        return 1

    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    assets: list[dict[str, Any]] = manifest.get("assets", [])
    if not assets:
        print("ERROR: manifest contains no assets", file=sys.stderr)
        return 1

    provenance_lines: list[str] = [
        "# Iron Depth Naval Audio Provenance Log",
        f"# Manifest: {manifest_path}",
        f"# Format: RIFF/WAVE PCM {SAMPLE_RATE} Hz, {SAMPLE_WIDTH * 8}-bit, {CHANNELS}ch",
        "",
    ]

    total_bytes = 0
    downloaded_count = 0
    synthesized_count = 0

    for idx, asset in enumerate(assets, start=1):
        filename = asset["filename"]
        preset = asset.get("fallback_synth", {}).get("preset", asset["id"])
        duration = float(asset.get("duration_sec", 1.8))
        out_path = output_dir / filename

        wav_bytes: bytes | None = None
        provenance = ""

        if not args.offline:
            wav_bytes, reason = try_fetch_remote(asset.get("sources", []), timeout_sec=args.timeout)
            if wav_bytes is not None:
                downloaded_count += 1
                provenance = reason
            else:
                provenance = f"synthesized [CC0-1.0 Procedural Fallback; remote {reason}]"
        else:
            provenance = "synthesized [CC0-1.0 Procedural Fallback; --offline]"

        if wav_bytes is None:
            synth_fn = SYNTH_REGISTRY.get(preset)
            if synth_fn is None:
                print(f"ERROR: unknown synth preset '{preset}' for {filename}", file=sys.stderr)
                return 1
            seed = int.from_bytes(hashlib.sha256(filename.encode("utf-8")).digest()[:4], "little")
            rng = random.Random(seed)
            samples = synth_fn(duration, asset.get("fallback_synth", {}), rng)
            wav_bytes = samples_to_wav_bytes(samples, SAMPLE_RATE)
            synthesized_count += 1

        out_path.write_bytes(wav_bytes)
        ch, bits, sr, dur, rms = verify_wav_file(out_path)
        size = out_path.stat().st_size
        total_bytes += size
        sha12 = hashlib.sha256(wav_bytes).hexdigest()[:12]

        line = (
            f"[{idx:02d}/{len(assets):02d}] {filename:<22s} "
            f"{size / 1024.0:6.1f} KB | {sr} Hz {bits}-bit {ch}ch | {dur:4.2f}s | "
            f"RMS={rms:.3f} | sha256={sha12} | {provenance}"
        )
        print(line)
        provenance_lines.append(line)

    summary = (
        f"Total: {len(assets)} WAV files ({total_bytes / (1024.0 * 1024.0):.2f} MB) — "
        f"{downloaded_count} downloaded, {synthesized_count} synthesized."
    )
    print(summary)
    provenance_lines.append("")
    provenance_lines.append(summary)

    (output_dir / "PROVENANCE.txt").write_text("\n".join(provenance_lines) + "\n", encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
