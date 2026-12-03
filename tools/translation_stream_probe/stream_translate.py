"""Stream a single ClipboardTranslator advanced-mode request and report throughput."""

import argparse
import base64
from collections.abc import Iterable
from dataclasses import dataclass, field
import ctypes
from http.client import HTTPException
import json
import math
import os
from pathlib import Path
import re
import sys
from time import perf_counter
from urllib.error import HTTPError, URLError
from urllib.parse import urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener


# PyCharm 运行参数。编辑后直接运行本文件。
DEFAULT_SOURCE = "实际上还要有权限读出引导、系统分区和可写持久层，并确认目标板的板型、DDR 配置和启动存储兼容。"
THINKING = None  # None = 服务默认，"disabled" = 关闭，"enabled" = 开启
REASONING_EFFORT = None  # None = 默认档，DeepSeek 示例档位："low"、"high"、"max"
REQUEST_TIMEOUT_SECONDS = 120

PROMPT_FILE = (
    Path(__file__).resolve().parents[2]
    / "src/ClipboardTranslator/Translation/TranslationPromptBuilder.cs"
)
DEFAULT_TERM_HIGHLIGHT_LEVEL = 2
TERM_LEVEL_RULES = {
    1: "PrimarySchoolSelectionRules",
    2: "MiddleSchoolSelectionRules",
    3: "UniversitySelectionRules",
    4: "ProfessionalSelectionRules",
}
DOTNET_WHITESPACE = (
    "\t\n\v\f\r \u0085\u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006"
    "\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000"
)
CS_PROMPT_ITEM = r'"(?:[^"\\\r\n]|\\.)*"|[A-Za-z_]\w*'
CS_PROMPT_DEFINITION = re.compile(
    rf"\bconst\s+string\s+(?P<name>\w+)\s*=\s*"
    rf"(?P<expression>(?:{CS_PROMPT_ITEM})(?:\s*\+\s*(?:{CS_PROMPT_ITEM}))*)\s*;"
)


class ProbeError(Exception):
    """Diagnostic safe to display without printing credentials or upstream data."""


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def load_config(path: Path | None) -> dict:
    if path is None:
        local_app_data = os.environ.get("LOCALAPPDATA")
        if not local_app_data:
            raise ProbeError("找不到 LOCALAPPDATA，请用 --config 指定桌面程序的配置文件。")
        path = Path(local_app_data) / "ClipboardTranslator" / "config.json"
    try:
        settings = json.loads(path.read_text(encoding="utf-8-sig"))
    except (OSError, ValueError) as exc:
        raise ProbeError(f"无法读取有效的配置文件 {path}。请先在桌面程序中保存设置。") from exc
    if not isinstance(settings, dict):
        raise ProbeError("配置文件应为 JSON 对象。")
    return {key.lower(): value for key, value in settings.items()}


def decrypt_dpapi(encoded: str) -> str:
    if os.name != "nt":
        raise ProbeError("解密已保存的 API Key 需要原来保存设置的 Windows 用户。")
    from ctypes import wintypes

    class Blob(ctypes.Structure):
        _fields_ = [("size", wintypes.DWORD), ("data", ctypes.POINTER(ctypes.c_ubyte))]

    try:
        encrypted = base64.b64decode("".join(encoded.split()), validate=True)
    except ValueError as exc:
        raise ProbeError("配置中的 API Key 加密数据无效。") from exc

    buffer = (ctypes.c_ubyte * len(encrypted)).from_buffer_copy(encrypted)
    protected = Blob(len(buffer), buffer)
    unprotected = Blob()
    unprotect = ctypes.WinDLL("crypt32.dll", use_last_error=True).CryptUnprotectData
    unprotect.argtypes = [
        ctypes.POINTER(Blob), ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p,
        ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(Blob),
    ]
    unprotect.restype = wintypes.BOOL
    free = ctypes.WinDLL("kernel32.dll").LocalFree
    free.argtypes = [ctypes.c_void_p]
    free.restype = ctypes.c_void_p

    if not unprotect(ctypes.byref(protected), None, None, None, None, 1, ctypes.byref(unprotected)):
        raise ProbeError(f"DPAPI 解密失败（Win32 {ctypes.get_last_error()}）。请使用保存设置的 Windows 用户运行。")
    try:
        return ctypes.string_at(unprotected.data, unprotected.size).decode("utf-8")
    finally:
        free(unprotected.data)


def get_api_key(settings: dict) -> str:
    encrypted = settings.get("apikeyencrypted")
    if isinstance(encrypted, str) and encrypted.strip():
        key = decrypt_dpapi(encrypted)
    else:
        key = settings.get("apikey")
    if not isinstance(key, str) or not key.strip():
        raise ProbeError("配置中没有 API Key。请先在桌面程序中保存它。")
    if not key.isascii() or any(ord(char) < 32 or ord(char) == 127 for char in key):
        raise ProbeError("配置中的 API Key 含有无法放入认证头的字符。")
    return key


def utf16_length(text: str) -> int:
    return len(text.encode("utf-16-le", errors="surrogatepass")) // 2


def advanced_prompt(source: str, threshold: float, highlight_level: int) -> tuple[str, str]:
    chinese = sum("\u4e00" <= c <= "\u9fff" or "\u3400" <= c <= "\u4dbf" for c in source)
    english = sum("A" <= c <= "Z" or "a" <= c <= "z" for c in source)
    if not chinese + english:
        raise ProbeError("未检测到可翻译的中文或英文。")

    if chinese / (chinese + english) >= threshold:
        name = "SystemPromptChineseToEnglish"
        direction = "中 → 英"
    else:
        if (utf16_length(source) <= 200 and
                not any(c in DOTNET_WHITESPACE for c in source) and
                any(marker in source for marker in ("\\", "/", ":", "@", "http"))):
            raise ProbeError("按桌面程序的语言判断规则，该输入属于路径或 URL。")
        name = "SystemPromptEnglishToChinese"
        direction = "英 → 中"

    definitions = {
        match["name"]: match["expression"]
        for match in CS_PROMPT_DEFINITION.finditer(PROMPT_FILE.read_text(encoding="utf-8-sig"))
    }

    def resolve(constant: str) -> str:
        return "".join(
            json.loads(item) if item.startswith('"') else resolve(item)
            for item in re.findall(CS_PROMPT_ITEM, definitions[constant])
        )

    try:
        prompt = resolve(name)
        if highlight_level == 0:
            return direction, prompt
        level_rule = TERM_LEVEL_RULES.get(highlight_level, TERM_LEVEL_RULES[DEFAULT_TERM_HIGHLIGHT_LEVEL])
        selection_rules = resolve("SelectiveTermsRules") + resolve(level_rule)
        return direction, prompt.replace(resolve("AllAlignedSelectionRules"), selection_rules, 1)
    except (KeyError, ValueError, RecursionError) as exc:
        raise ProbeError("提示词常量的结构已变化，请检查 TranslationPromptBuilder.cs。") from exc


def build_request(
    settings: dict,
    source: str,
    include_usage: bool,
    *,
    thinking: str | None = None,
    reasoning_effort: str | None = None,
) -> tuple[str, str, dict]:
    source = source.strip(DOTNET_WHITESPACE)
    limit = settings.get("maxcharacters", 8000)
    threshold = settings.get("chinesedetectionthreshold", 0.1)
    if type(limit) is not int or type(threshold) not in (int, float):
        raise ProbeError("配置中的字符上限或中文阈值格式不正确。")
    if utf16_length(source) > limit:
        raise ProbeError(f"原文超过桌面程序的字符上限（{limit}）。")
    highlight_level = settings.get("termhighlightlevel", DEFAULT_TERM_HIGHLIGHT_LEVEL)
    if type(highlight_level) is not int:
        highlight_level = DEFAULT_TERM_HIGHLIGHT_LEVEL
    direction, prompt = advanced_prompt(source, threshold, highlight_level)
    base_url = settings.get("baseurl", "https://api.deepseek.com")
    model = settings.get("model", "deepseek-flash")
    if not isinstance(base_url, str) or not isinstance(model, str) or not model.strip():
        raise ProbeError("请在配置中填写 LLM 服务地址和模型名称。")
    endpoint = base_url.strip().rstrip("/") + "/chat/completions"
    url = urlsplit(endpoint)
    if not url.hostname or url.scheme not in ("http", "https") or url.username or url.password or url.query or url.fragment:
        raise ProbeError("Base URL 应为 HTTP(S) 服务地址，凭据由独立的认证头提供。")
    payload = {
        "model": model,
        "messages": [
            {"role": "system", "content": prompt},
            {"role": "user", "content": source},
        ],
        "temperature": 0,
        "response_format": {"type": "json_object"},
        "stream": True,
    }
    if include_usage:
        payload["stream_options"] = {"include_usage": True}
    if thinking not in (None, "enabled", "disabled"):
        raise ProbeError('THINKING 请填 None、"enabled" 或 "disabled"。')
    if thinking is not None:
        payload["thinking"] = {"type": thinking}
    if thinking != "disabled" and reasoning_effort is not None:
        if not isinstance(reasoning_effort, str) or not reasoning_effort.strip():
            raise ProbeError("REASONING_EFFORT 请填写模型支持的档位，或设为 None。")
        payload["reasoning_effort"] = reasoning_effort.strip()
    return endpoint, direction, payload


@dataclass
class ChunkTiming:
    first: float | None = None
    last: float | None = None

    def observe(self, now: float) -> None:
        if self.first is None:
            self.first = now
        self.last = now


@dataclass
class StreamResult:
    reasoning: ChunkTiming = field(default_factory=ChunkTiming)
    answer: ChunkTiming = field(default_factory=ChunkTiming)
    answer_parts: list[str] = field(default_factory=list)
    usage: dict = field(default_factory=dict)
    finish_reason: str | None = None
    done: bool = False
    stream_error: bool = False


def sse_events(lines: Iterable[bytes]) -> Iterable[bytes]:
    data: list[bytes] = []
    for raw in lines:
        line = raw.rstrip(b"\r\n")
        if line.startswith(b"data:"):
            data.append(line[5:].removeprefix(b" "))
        elif not line and data:
            yield b"\n".join(data)
            data.clear()
    if data:
        yield b"\n".join(data)


def read_stream(lines: Iterable[bytes], started: float, key: str) -> StreamResult:
    result = StreamResult()
    phase = ""
    for event in sse_events(lines):
        now = perf_counter()
        if event.strip() == b"[DONE]":
            result.done = True
            break
        try:
            chunk = json.loads(event)
        except ValueError:
            result.stream_error = True
            break
        if not isinstance(chunk, dict) or "error" in chunk:
            result.stream_error = True
            break
        if isinstance(chunk.get("usage"), dict) and chunk["usage"]:
            result.usage = chunk["usage"]

        choices = chunk.get("choices")
        if not isinstance(choices, list) or not choices:
            continue
        choice = choices[0]
        if not isinstance(choice, dict):
            continue
        if isinstance(finish_reason := choice.get("finish_reason"), str):
            result.finish_reason = finish_reason.replace(key, "[已隐藏]") if key else finish_reason
        delta = choice.get("delta") or {}
        if not isinstance(delta, dict):
            continue
        reasoning = delta.get("reasoning_content") or delta.get("reasoning")
        for label, text, timing in (
            ("推理 (reasoning)", reasoning, result.reasoning),
            ("答案 (content)", delta.get("content"), result.answer),
        ):
            if not isinstance(text, str) or not text:
                continue
            timing.observe(now)
            if label != phase:
                print(f"\n\n=== {label} | +{now - started:.3f}s ===", flush=True)
                phase = label
            if timing is result.answer:
                result.answer_parts.append(text)
            # Escape terminal control codes while retaining newlines and tabs.
            display = re.sub(r"[\x00-\x08\x0b-\x1f\x7f-\x9f]", lambda m: repr(m[0])[1:-1], text)
            print(display.replace(key, "[已隐藏]") if key else display, end="", flush=True)
    return result


def token_count(usage: dict, name: str) -> int | None:
    value = usage.get(name)
    return value if type(value) is int and value >= 0 else None


def rate(tokens: int, elapsed: float) -> str:
    return f"{tokens / elapsed:.2f} token/s" if elapsed > 0 else "分片不足以估算"


def show_statistics(result: StreamResult, started: float, finished: float) -> None:
    print("\n\n=== 本机观测 ===")
    print(f"请求总耗时 {finished - started:.3f}s")
    for label, timing in (("推理", result.reasoning), ("答案", result.answer)):
        if timing.first is not None and timing.last is not None:
            print(f"{label}首片 +{timing.first - started:.3f}s，末片 +{timing.last - started:.3f}s")
        else:
            print(f"{label}分片：未收到")
    status = result.finish_reason or ("[DONE]" if result.done else "连接结束")
    print(f"结束原因 {status!r}")

    total = token_count(result.usage, "completion_tokens")
    if total is None:
        print("服务端未返回 completion_tokens，无法计算基于 token 的 TPS。")
        return

    prompt = token_count(result.usage, "prompt_tokens")
    print(f"服务端统计：输入 {prompt if prompt is not None else '未报告'} token，输出 {total} token")
    print(f"端到端 TPS {rate(total, finished - started)}")
    observed = [t for t in (result.reasoning, result.answer) if t.first is not None and t.last is not None]
    if observed:
        duration = max(t.last for t in observed) - min(t.first for t in observed)
        print(f"输出流 TPS（首片到末片）{rate(total, duration)}")

    details = result.usage.get("completion_tokens_details")
    thinking = token_count(details, "reasoning_tokens") if isinstance(details, dict) else None
    if thinking is not None and thinking <= total:
        print(f"推理 token {thinking}，其余输出 token {total - thinking}")
        for label, timing, count in (
            ("推理", result.reasoning, thinking), ("答案", result.answer, total - thinking),
        ):
            if timing.first is not None and timing.last is not None:
                print(f"{label}阶段 TPS {rate(count, timing.last - timing.first)}")


def main() -> int:
    parser = argparse.ArgumentParser(description="流式诊断一次 ClipboardTranslator 高级模式请求")
    source_args = parser.add_mutually_exclusive_group()
    source_args.add_argument("text", nargs="?", help="待翻译文本，默认使用一条 RK3588 相关示例")
    source_args.add_argument("--text-file", type=Path, help="从 UTF-8 文件读取原文")
    parser.add_argument("--config", type=Path, help="配置路径，默认使用当前 Windows 用户的桌面程序设置")
    parser.add_argument("--timeout", type=float, default=REQUEST_TIMEOUT_SECONDS, help="连接及单次读取超时（秒）")
    parser.add_argument("--no-usage", action="store_true", help="不发送 stream_options，适用于拒绝该参数的服务")
    parser.add_argument("--dry-run", action="store_true", help="只查看请求体，无需解密 API Key")
    args = parser.parse_args()
    if not math.isfinite(args.timeout) or args.timeout <= 0:
        parser.error("--timeout 必须是正数")

    try:
        settings = load_config(args.config)
        source = args.text_file.read_bytes().decode("utf-8-sig") if args.text_file else args.text
        endpoint, direction, payload = build_request(
            settings, source if source is not None else DEFAULT_SOURCE, not args.no_usage,
            thinking=THINKING, reasoning_effort=REASONING_EFFORT,
        )
        key = "" if args.dry_run else get_api_key(settings)
        request_preview = f"POST {endpoint}\n方向 {direction} · 高级模式\n" + json.dumps(payload, indent=2, ensure_ascii=False)
        print("=== 请求体（认证头已隐藏）===")
        print(request_preview.replace(key, "[已隐藏]") if key else request_preview, flush=True)
        if args.dry_run:
            return 0

        request = Request(
            endpoint,
            data=json.dumps(payload, ensure_ascii=False, separators=(",", ":")).encode("utf-8"),
            headers={"Content-Type": "application/json; charset=utf-8", "Accept": "text/event-stream"},
            method="POST",
        )
        request.add_unredirected_header("Authorization", f"Bearer {key}")
        client = build_opener(NoRedirect())
        started = perf_counter()
        with client.open(request, timeout=args.timeout) as response:
            print(f"\nHTTP {response.status} | 响应头 +{perf_counter() - started:.3f}s", flush=True)
            result = read_stream(response, started, key)
        show_statistics(result, started, perf_counter())

        if result.stream_error:
            raise ProbeError("服务返回了错误事件或无效的流式 JSON。")
        if not result.done and result.finish_reason is None:
            raise ProbeError("流在发出结束信号前已关闭。")
        try:
            translation = json.loads("".join(result.answer_parts))
        except ValueError as exc:
            raise ProbeError("最终 content 未组成完整的翻译 JSON。") from exc
        if not isinstance(translation, dict) or not isinstance(translation.get("text"), str) or not translation["text"].strip():
            raise ProbeError("最终 JSON 缺少非空译文 text。")
        return 0
    except HTTPError as exc:
        exc.close()
        tip = "。兼容接口若拒绝 stream_options，可用 --no-usage" if exc.code == 400 and not args.no_usage else ""
        print(f"HTTP 错误 {exc.code}{tip}。", file=sys.stderr)
    except ProbeError as exc:
        print(str(exc), file=sys.stderr)
    except TimeoutError:
        print("连接或读取超时，可用 --timeout 延长。", file=sys.stderr)
    except URLError as exc:
        print(f"连接失败（{type(exc.reason).__name__}）。请检查地址、网络和代理。", file=sys.stderr)
    except (OSError, ValueError, HTTPException) as exc:
        print(f"探针错误（{type(exc).__name__}）。请检查输入文件、配置或网络。", file=sys.stderr)
    except KeyboardInterrupt:
        return 130
    return 1


if __name__ == "__main__":
    for output in (sys.stdout, sys.stderr):
        if hasattr(output, "reconfigure"):
            output.reconfigure(encoding="utf-8", errors="backslashreplace")
    sys.exit(main())
