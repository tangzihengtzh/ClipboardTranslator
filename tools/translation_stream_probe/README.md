# ClipboardTranslator 高级模式流式探针

在 Windows 上使用 Python 3.10 或更新版本运行。脚本只用标准库，直接读取同一 Windows 用户保存的 ClipboardTranslator 配置。API Key 在内存中通过 DPAPI 解密，由认证头发送给配置中的服务。

从项目根目录运行。默认使用之前测试的 DDR 句子。

```powershell
python .\tools\translation_stream_probe\stream_translate.py
```

换一条原文，或从 UTF-8 文件读取多行文本。

```powershell
python .\tools\translation_stream_probe\stream_translate.py "The small model checks each result."
python .\tools\translation_stream_probe\stream_translate.py --text-file .\sample.txt
```

只预览请求。这个模式可以核对方向、模型和提示词，然后退出。

```powershell
python .\tools\translation_stream_probe\stream_translate.py --dry-run
```

脚本按桌面端的规则判断翻译方向，从 `TranslationPromptBuilder.cs` 读取高级模式提示词，并使用桌面端保存的「标色词汇水平」。它发送相同的模型、`temperature: 0` 和 `response_format: json_object`，额外发送 `stream: true` 和 `stream_options.include_usage: true`，只发一次请求。模型是否公开推理由服务配置决定。

## 在 PyCharm 中对比思考档位

打开 `stream_translate.py`，在文件顶部修改 `DEFAULT_SOURCE`、`THINKING` 和 `REASONING_EFFORT`，然后直接运行。每轮保持原文和模型一致，比较答案首片时间、推理 token 数和总耗时。

| 对照组 | `THINKING` | `REASONING_EFFORT` |
|---|---|---|
| 服务默认 | `None` | `None` |
| 关闭思考 | `"disabled"` | 任意，发送时自动省略 |
| 开启默认档 | `"enabled"` | `None` |
| 开启指定档 | `"enabled"` | 依次试 `"low"`、`"high"`、`"max"` |

可用档位取决于你配置的模型和服务。上述档位见 [DeepSeek 思考模式文档](https://api-docs.deepseek.com/guides/thinking_mode)。文件顶部的 `REQUEST_TIMEOUT_SECONDS` 是连接及单次读取的等待时间。请求预览会打印本次发送的 `thinking` 和 `reasoning_effort`。

- `--config PATH` 指定配置文件。默认是 `%LOCALAPPDATA%\ClipboardTranslator\config.json`。
- `--timeout 120` 设置连接及单次读取超时。该值仅供本次诊断，允许慢于桌面端超时上限的响应跑完。
- `--no-usage` 适用于拒绝 `stream_options` 的兼容接口。如果服务仍报告 token 数，探针照常计算 TPS。

## 怎么看输出

先打印请求体，再按到达时刻打印返回的推理分片和最终 JSON 分片。统计中会显示 HTTP 响应头、推理首末片、答案首末片和结束原因。

- **端到端 TPS** = 服务端报告的 `completion_tokens` ÷ 本机从发起请求到流结束的时间。
- **输出流 TPS** = `completion_tokens` ÷ 本机收到首末输出分片之间的时间。
- 服务返回 `reasoning_tokens` 时，还会分别估算推理段和答案段的 TPS。分片太少或服务未报告 token 数时，输出会标明原因。

这些值反映本机看到的吞吐量。首片前等待、网络延迟和网关缓冲都会影响读数，分片数本身也可能与 token 数相差很多。
