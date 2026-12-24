# Third-party notices / 第三方组件声明

语译（Yuyi）源代码以 GPLv3 发布。本项目在运行或构建时使用以下第三方组件；各组件的版权归其作者所有，并遵循各自的许可证。

## Included with the application / 随程序分发的组件

| Component | Copyright / project | License |
|---|---|---|
| .NET 10 runtime, WPF and BCL libraries | Copyright (c) .NET Foundation and Contributors — https://github.com/dotnet/runtime | MIT |
| NAudio | Copyright (c) Mark Heath — https://github.com/naudio/NAudio | MIT |
| System.Security.Cryptography.ProtectedData | Copyright (c) .NET Foundation and Contributors — https://github.com/dotnet/runtime | MIT |
| System.Speech | Copyright (c) .NET Foundation and Contributors — https://github.com/dotnet/runtime | MIT |
| Microsoft.ML.OnnxRuntime | Copyright (c) Microsoft Corporation — https://github.com/microsoft/onnxruntime | MIT |
| Silero VAD (ONNX model) | Copyright (c) Silero Team — https://github.com/snakers4/silero-vad | MIT |

The MIT License (MIT):

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notices and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## Optional components downloaded separately / 另行下载的可选组件

这些文件不包含在 Yuyi 的源代码仓库或默认发布 ZIP 中，由用户在应用内按需下载或自行导入：

| Component | Copyright / project | License |
|---|---|---|
| whisper.cpp (v1.9.1 win-x64 runtime) | Copyright (c) 2023-2024 The ggml authors — https://github.com/ggml-org/whisper.cpp | MIT |
| llama.cpp (b13559 win-cpu-x64 runtime) | Copyright (c) 2023-2024 The ggml authors — https://github.com/ggml-org/llama.cpp | MIT |
| Whisper ggml model weights | ggml-org/whisper.cpp model releases — https://huggingface.co/ggerganov/whisper.cpp | MIT (as published by the upstream project) |
| Qwen3 1.7B / 4B GGUF models | Unsloth — https://huggingface.co/unsloth/Qwen3-1.7B-GGUF | Apache-2.0 |
| Qwen3-ASR 0.6B / 1.7B GGUF models | Qwen3-ASR-GGUF — https://github.com/HaujetZhao/Qwen3-ASR-GGUF | Apache-2.0 (model weights; as published by upstream) |
| Qwen3-ASR-GGUF runtime bundle (Python 3.10, qwen_asr_gguf, ONNX Runtime, llama.cpp and dependencies) | HaujetZhao/Qwen3-ASR-GGUF — https://github.com/HaujetZhao/Qwen3-ASR-GGUF | Upstream component licenses apply; see the upstream project and bundled package metadata |

## Services and system components / 服务和系统组件

- Windows 实时字幕是 Windows 11 自带的系统辅助功能。语译只读取其显示的文字，不包含 Windows 的识别模型。
- VB-CABLE、VoiceMeeter 属于 VB-Audio 的独立软件；语译不捆绑、不静默安装这些驱动。
- Voicebox（https://github.com/jamiepine/voicebox）是可选的本地 TTS 外部软件：源码 MIT，发布二进制内含 GPL-3.0 组件；其 TTS 声音模型由 Voicebox 自己下载管理。语译只下载官方安装包并调用其本地接口，不会把 Voicebox 本体或模型打进语译发布包。
- DeepSeek、百度翻译、有道翻译、Google Cloud Translation、OpenAI/OpenRouter、Ollama、DeepL、LibreTranslate、MTranServer 等只通过各自接口或本地服务调用，受各自的服务条款和计费规则约束。本软件不包含它们的账号、密钥或服务端代码。
- “Google 翻译（免密钥）/ 备用免密钥”使用非官方网页接口，可能被限流或失效，使用时请自行评估风险。
