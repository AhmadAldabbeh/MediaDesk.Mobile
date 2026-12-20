import json
import re
from pathlib import Path
from urllib.parse import urlsplit

from yt_dlp import YoutubeDL
from yt_dlp.extractor.common import InfoExtractor
from yt_dlp.networking.exceptions import HTTPError
from yt_dlp.utils import DownloadCancelled, ExtractorError


class HdupIE(InfoExtractor):
    _VALID_URL = r"https?://(?:www\.)?hdup1\.com/(?:embed-)?(?P<id>[a-zA-Z0-9]+)\.html(?:[?#]|$)"
    _PACKER = re.compile(
        r"\}\('((?:\\.|[^'\\])*)',\s*(\d+),\s*(\d+),\s*'((?:\\.|[^'\\])*)'\.split\('\|'\)",
    )
    _SOURCE = re.compile(
        r'\bfile\s*:\s*["\'](https://[^"\'\s]+\.(?:m3u8|mp4)(?:\?[^"\'\s]*)?)["\']',
        re.IGNORECASE,
    )

    def _real_extract(self, url):
        video_id = self._match_id(url)
        watch = f"https://hdup1.com/{video_id}.html"
        embed = f"https://hdup1.com/embed-{video_id}.html"
        attempted = set()
        forbidden = False
        for page_url in (url, embed if "/embed-" not in urlsplit(url).path else watch):
            page, handle = self._download_webpage_handle(
                page_url, video_id, fatal=False, headers={"Cache-Control": "no-cache"},
            )
            if not page:
                continue
            referer = handle.url
            origin = urlsplit(referer)
            headers = {"Referer": referer, "Origin": f"{origin.scheme}://{origin.netloc}"}
            for source in self._player_sources(page):
                context = (source, referer)
                if context in attempted:
                    continue
                attempted.add(context)
                if urlsplit(source).path.lower().endswith(".mp4"):
                    formats = [{"url": source, "ext": "mp4"}]
                else:
                    try:
                        formats = self._extract_m3u8_formats(source, video_id, ext="mp4", headers=headers)
                    except ExtractorError as error:
                        if isinstance(error.cause, HTTPError) and error.cause.status == 403:
                            forbidden = True
                            continue
                        raise
                if formats:
                    return {
                        "id": video_id,
                        "title": self._html_extract_title(page, default=video_id),
                        "formats": formats,
                        "http_headers": headers,
                    }
        if forbidden:
            raise ExtractorError("hdup1 exposed the video, but its streaming server refused access (HTTP 403).", expected=True)
        raise ExtractorError("This page did not expose a downloadable video.", expected=True)

    @classmethod
    def _player_sources(cls, page):
        yield from (match[1] for match in cls._SOURCE.finditer(page))
        for packed in cls._PACKER.finditer(page):
            body, radix, _, dictionary = packed.groups()
            if radix != "36":
                continue
            words = dictionary.split("|")

            def expand(match):
                index = int(match[0], 36)
                return words[index] if index < len(words) and words[index] else match[0]

            decoded = re.sub(r"\b[0-9a-z]{1,6}\b", expand, body)
            yield from (match[1] for match in cls._SOURCE.finditer(decoded))


def download(request):
    settings = json.loads(request)
    directory = Path(settings["directory"])
    cancelled = directory / "cancel"
    progress = directory / "progress.json"
    temporary_progress = directory / "progress.tmp"

    def report(event):
        if cancelled.exists():
            raise DownloadCancelled("Download paused.")
        if event.get("status") != "downloading":
            return
        temporary_progress.write_text(json.dumps({
            "downloaded": event.get("downloaded_bytes") or 0,
            "total": event.get("total_bytes") or event.get("total_bytes_estimate"),
        }), encoding="utf-8")
        temporary_progress.replace(progress)

    options = {
        "format": "best[ext=mp4][protocol^=http]/best[protocol^=http]/best[protocol=m3u8_native]",
        "paths": {"home": str(directory)},
        "outtmpl": "%(title).80B [%(id).32B].%(ext)s",
        "windowsfilenames": True,
        "noplaylist": True,
        "playlist_items": "1",
        "continuedl": True,
        "overwrites": False,
        "quiet": True,
        "socket_timeout": 15,
        "retries": 1,
        "extractor_retries": 0,
        "progress_hooks": [report],
    }
    try:
        report({})
        with YoutubeDL(options) as downloader:
            url = settings["url"]
            if HdupIE.suitable(url):
                downloader.add_info_extractor(HdupIE())
                result = downloader.extract_info(url, download=True, ie_key=HdupIE.ie_key())
            else:
                result = downloader.extract_info(url, download=True)
            if "entries" in result:
                result = next(entry for entry in result["entries"] if entry)
            report({})
            return json.dumps({"filename": Path(downloader.prepare_filename(result)).name})
    except Exception as error:
        return json.dumps({"error": str(error)})
