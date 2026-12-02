#!/usr/bin/env python3
"""Match local radio host WAVs to songs and tag catalog recordings with forSong.

The tool is fully offline: it uses faster-whisper locally, never uploads audio,
and only edits the supplied radio_catalog.json. Unmatched host clips keep
"forSong" absent/null and remain in the generic host pool.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import sys
from dataclasses import dataclass
from difflib import SequenceMatcher
from pathlib import Path
from typing import Any, Iterable


DEFAULT_CATALOG = (
    Path(os.environ.get("LOCALAPPDATA", Path.home() / "AppData" / "Local"))
    / "RageForge"
    / "radio_catalog.json"
)
DEFAULT_WAV_DIR = Path("host_wavs")
DEFAULT_MODEL = "small"
DEFAULT_MIN_SCORE = 0.86


@dataclass(frozen=True)
class SongCandidate:
    title: str
    artist: str


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Offline host-WAV to song matcher for radio_catalog.json"
    )
    parser.add_argument(
        "--catalog",
        type=Path,
        default=DEFAULT_CATALOG,
        help="Path to radio_catalog.json",
    )
    parser.add_argument(
        "--wav-dir",
        type=Path,
        default=DEFAULT_WAV_DIR,
        help="Folder containing exported host/chatter WAV files",
    )
    parser.add_argument(
        "--model",
        default=DEFAULT_MODEL,
        help="faster-whisper model name or local model path (default: small; cached/local only)",
    )
    parser.add_argument(
        "--device",
        choices=("auto", "cuda", "cpu"),
        default="auto",
        help="Inference device (default: auto)",
    )
    parser.add_argument(
        "--min-score",
        type=float,
        default=DEFAULT_MIN_SCORE,
        help="Minimum fuzzy match score (default: 0.86)",
    )
    parser.add_argument(
        "--dry-run",
        action="store_true",
        help="Transcribe and report without writing the catalog or backup",
    )
    return parser.parse_args(argv)


def load_catalog(path: Path) -> dict[str, Any]:
    with path.open("r", encoding="utf-8") as handle:
        data = json.load(handle)
    if not isinstance(data, dict):
        raise ValueError("catalog root must be a JSON object")
    for key in ("stations", "recordings", "names"):
        if not isinstance(data.get(key), list):
            raise ValueError(f"catalog is missing list '{key}'")
    return data


def parse_hash(value: Any) -> int | None:
    if isinstance(value, int):
        return value
    if not isinstance(value, str):
        return None
    text = value.strip()
    if not text:
        return None
    try:
        return int(text, 16) if text.lower().startswith("0x") else int(text)
    except ValueError:
        return None


def normalize(text: Any) -> str:
    if not isinstance(text, str):
        return ""
    value = text.casefold()
    value = re.sub(r"\[[^\]]*\]|\([^)]*\)", " ", value)
    value = re.sub(r"[^a-z0-9]+", " ", value)
    return " ".join(value.split())


def recordings_by_offset(recordings: Iterable[dict[str, Any]]) -> dict[int, list[dict[str, Any]]]:
    result: dict[int, list[dict[str, Any]]] = {}
    for row in recordings:
        try:
            offset = int(row.get("offset"))
        except (TypeError, ValueError):
            continue
        result.setdefault(offset, []).append(row)
    return result


def station_songs(
    station: dict[str, Any],
    names_by_hash: dict[int, dict[str, Any]],
    by_offset: dict[int, list[dict[str, Any]]],
) -> list[SongCandidate]:
    songs: list[SongCandidate] = []
    seen: set[tuple[str, str]] = set()
    for member in station.get("members", []):
        try:
            offset = int(member)
        except (TypeError, ValueError):
            continue
        for recording in by_offset.get(offset, []):
            if str(recording.get("role", "")).casefold() != "music":
                continue
            name_hash = parse_hash(recording.get("hash_b"))
            if name_hash is None:
                continue
            name = names_by_hash.get(name_hash)
            if not name:
                continue
            title = str(name.get("title") or name.get("text") or "").strip()
            artist = str(name.get("artist") or "").strip()
            if not title:
                continue
            key = (normalize(title), normalize(artist))
            if key in seen:
                continue
            seen.add(key)
            songs.append(SongCandidate(title=title, artist=artist))
    return songs


def station_host_rows(
    station: dict[str, Any],
    by_offset: dict[int, list[dict[str, Any]]],
) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    seen: set[int] = set()
    for member in station.get("members", []):
        try:
            offset = int(member)
        except (TypeError, ValueError):
            continue
        for recording in by_offset.get(offset, []):
            role = str(recording.get("role", "")).casefold()
            if role == "music":
                continue
            if id(recording) in seen:
                continue
            seen.add(id(recording))
            rows.append(recording)
    rows.sort(key=lambda row: (str(row.get("archive", "")), int(row.get("offset", 0))))
    return rows


def wav_sort_key(path: Path) -> tuple[int, str]:
    match = re.search(r"_(\d+)$", path.stem)
    if match:
        return (int(match.group(1)), path.name.casefold())
    return (10**9, path.name.casefold())


def wav_files(wav_dir: Path) -> list[Path]:
    if not wav_dir.is_dir():
        return []
    return sorted(
        (path for path in wav_dir.rglob("*.wav") if path.is_file()),
        key=wav_sort_key,
    )


def match_wavs_to_rows(
    station: dict[str, Any],
    host_rows: list[dict[str, Any]],
    wavs: list[Path],
) -> list[tuple[Path, dict[str, Any]]]:
    if not host_rows or not wavs:
        return []

    station_key = normalize(station.get("name"))
    host_rows_sorted = sorted(host_rows, key=lambda row: int(row.get("offset", 0)))

    direct: dict[Path, dict[str, Any]] = {}
    remaining: list[Path] = []
    for wav in wavs:
        stem = normalize(wav.stem)
        native_matches = [
            row
            for row in host_rows_sorted
            if len(normalize(row.get("native_name"))) >= 4
            and normalize(row.get("native_name")) in stem
        ]
        offset_matches = [
            row
            for row in host_rows_sorted
            if any(
                token in stem
                for token in (
                    str(int(row.get("offset", 0))),
                    f"{int(row.get('offset', 0)):x}",
                    f"{int(row.get('offset', 0)):08x}",
                )
            )
        ]
        if len(native_matches) == 1:
            direct[wav] = native_matches[0]
        elif len(offset_matches) == 1:
            direct[wav] = offset_matches[0]
        else:
            remaining.append(wav)

    if remaining:
        station_wavs = [
            wav for wav in remaining if station_key and station_key in normalize(wav.stem)
        ]
        candidates = station_wavs or remaining
        if len(candidates) == len(host_rows_sorted):
            for wav, row in zip(candidates, host_rows_sorted):
                direct.setdefault(wav, row)
        else:
            # Last resort: use the numeric _NN suffix as a 1-based row index.
            for wav in candidates:
                match = re.search(r"_(\d+)$", wav.stem)
                if not match:
                    continue
                index = int(match.group(1)) - 1
                if 0 <= index < len(host_rows_sorted):
                    direct.setdefault(wav, host_rows_sorted[index])

    return sorted(direct.items(), key=lambda item: wav_sort_key(item[0]))


def score_text(transcript: str, candidate: str) -> float:
    text = normalize(candidate)
    if len(text) < 6:
        return 0.0
    words = text.split()
    if len(words) < 2 and len(text) < 8:
        return 0.0
    if text in transcript:
        return 1.0

    text_words = set(words)
    transcript_words = set(transcript.split())
    if not text_words:
        return 0.0
    overlap = len(text_words & transcript_words) / len(text_words)

    matcher = SequenceMatcher(None, text, transcript)
    ratio = matcher.ratio()
    match = matcher.find_longest_match(0, len(text), 0, len(transcript))
    substring = match.size / len(text)
    return max(overlap * 0.92, substring * 0.92, ratio * 0.70)


def best_song(
    transcript: str,
    songs: list[SongCandidate],
    min_score: float,
) -> SongCandidate | None:
    best: SongCandidate | None = None
    best_score = 0.0
    second_score = 0.0
    for song in songs:
        for candidate in (song.title, song.artist):
            score = score_text(transcript, candidate)
            if score > best_score:
                second_score = best_score
                best_score = score
                best = song
            elif score > second_score:
                second_score = score

    if best is None or best_score < min_score:
        return None
    if best_score < 0.99 and best_score - second_score < 0.04:
        return None
    return best


def resolve_device(requested: str) -> tuple[str, str]:
    if requested == "cpu":
        return "cpu", "int8"
    try:
        import ctranslate2  # type: ignore

        has_cuda = ctranslate2.get_cuda_device_count() > 0
    except Exception:
        has_cuda = False
    if requested == "cuda" and not has_cuda:
        print("warning: CUDA requested but unavailable; falling back to CPU", file=sys.stderr)
    return ("cuda" if has_cuda else "cpu", "float16" if has_cuda else "int8")


def transcribe(
    model: Any,
    wav: Path,
    cache: dict[Path, str],
) -> str:
    if wav in cache:
        return cache[wav]
    segments, _info = model.transcribe(str(wav), beam_size=5, vad_filter=True)
    text = " ".join(segment.text.strip() for segment in segments if segment.text.strip())
    cache[wav] = text
    return text


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    catalog_path: Path = args.catalog
    wav_dir: Path = args.wav_dir

    if not catalog_path.is_file():
        print(f"catalog not found: {catalog_path}", file=sys.stderr)
        return 2
    if not wav_dir.is_dir():
        print(f"WAV folder not found: {wav_dir}", file=sys.stderr)
        return 2

    data = load_catalog(catalog_path)
    recordings: list[dict[str, Any]] = data["recordings"]
    names: list[dict[str, Any]] = data["names"]
    stations: list[dict[str, Any]] = data["stations"]

    names_by_hash: dict[int, dict[str, Any]] = {}
    for row in names:
        value = parse_hash(row.get("hash32"))
        if value is not None:
            names_by_hash[value] = row

    by_offset = recordings_by_offset(recordings)
    wavs = wav_files(wav_dir)
    if not wavs:
        print(f"no WAV files under: {wav_dir}", file=sys.stderr)
        return 2

    try:
        from faster_whisper import WhisperModel  # type: ignore
    except ImportError:
        print(
            "faster-whisper is not installed. Install it with: "
            "python -m pip install faster-whisper",
            file=sys.stderr,
        )
        return 2

    device, compute_type = resolve_device(args.device)
    model = WhisperModel(
        args.model,
        device=device,
        compute_type=compute_type,
        local_files_only=True,
    )
    transcript_cache: dict[Path, str] = {}

    changes = 0
    matched_total = 0
    processed_total = 0

    for station in stations:
        songs = station_songs(station, names_by_hash, by_offset)
        host_rows = station_host_rows(station, by_offset)
        if not songs or not host_rows:
            continue

        pairs = match_wavs_to_rows(station, host_rows, wavs)
        if not pairs:
            name = str(station.get("name") or station.get("key") or "station")
            print(f"{name}: matched 0 / 0 host clips (no WAV mapping)")
            continue

        matched = 0
        for wav, row in pairs:
            processed_total += 1
            try:
                text = transcribe(model, wav, transcript_cache)
            except Exception as exc:
                print(f"warning: failed to transcribe {wav.name}: {exc}", file=sys.stderr)
                continue

            song = best_song(text, songs, args.min_score)
            if song is None:
                continue

            matched += 1
            matched_total += 1
            if row.get("forSong") != song.title:
                changes += 1
                if args.dry_run:
                    print(f"would tag {wav.name} -> {song.title}")
                row["forSong"] = song.title

        name = str(station.get("name") or station.get("key") or "station")
        print(f"{name}: matched {matched} / {len(pairs)} host clips")

    if args.dry_run:
        print(f"dry run: {changes} catalog change(s), no files written")
        return 0

    if changes == 0:
        print("no catalog changes")
        return 0

    backup = catalog_path.with_name(catalog_path.name + ".bak")
    shutil.copy2(catalog_path, backup)
    with catalog_path.open("w", encoding="utf-8") as handle:
        json.dump(data, handle, ensure_ascii=False, indent=2)
        handle.write("\n")
    print(f"wrote {catalog_path} ({changes} change(s), backup: {backup.name})")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
