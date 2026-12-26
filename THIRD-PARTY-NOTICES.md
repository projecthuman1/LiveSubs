# Third-party notices

LiveSubs itself is under the MIT License, see `LICENSE`. It is built on the work below. Thank you to everyone involved.
The licence texts are at the end and in the folder `licenses`, which is also installed with LiveSubs.

## Inside the installer

| Component | Version | Licence | Copyright |
|---|---|---|---|
| [.NET Runtime and Windows Desktop Runtime (WPF)](https://github.com/dotnet/core/blob/main/license-information.md) | 10.0 | MIT; some Windows files under the Microsoft .NET Library License | .NET Foundation and Contributors, Microsoft Corporation. Third-party notices: `licenses\dotnet.txt` |
| [Windows SDK projections, C#/WinRT](https://github.com/microsoft/CsWinRT) (`Microsoft.Windows.SDK.NET.dll`, `WinRT.Runtime.dll`) | 10.0.19041 | MIT for C#/WinRT; Microsoft Windows SDK licence for the projections | Microsoft Corporation |
| [Microsoft Visual C++ Runtime](https://learn.microsoft.com/visualstudio/releases/2022/redistribution) (`msvcp140.dll`, `vcruntime140*.dll`, `vcomp140.dll`) | 14 | Microsoft software licence, redistributable files | Microsoft Corporation |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | 8.4.2 | MIT | .NET Foundation and Contributors |
| [H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon), [H.GeneratedIcons](https://github.com/HavenDV/H.NotifyIcon) | 2.4.1 | MIT | 2020 havendv |
| [System.Drawing.Common](https://github.com/dotnet/winforms), [Microsoft.Win32.SystemEvents](https://github.com/dotnet/runtime) | 10.0 | MIT | .NET Foundation and Contributors |
| [NAudio](https://github.com/naudio/NAudio) (Core, Wasapi) | 3.4.0 | MIT | Mark Heath |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | 10.0.16 | MIT | Microsoft Corporation |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) | 2.1.14 | Apache-2.0 | 2014-2024 SourceGear, LLC |
| [SQLite](https://www.sqlite.org/copyright.html) (inside `e_sqlite3.dll`) | | Public domain | |
| [Microsoft.Extensions.AI.Abstractions](https://github.com/dotnet/extensions), [System.Numerics.Tensors](https://github.com/dotnet/runtime) | 11.1.0, 9.0.0 | MIT | Microsoft Corporation |
| [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) | 2.0.4 | Apache-2.0 | 2019-2023 Xiaomi Corporation |
| Inside `sherpa-onnx-c-api.dll`: [kaldi-native-fbank](https://github.com/csukuangfj/kaldi-native-fbank), [kaldi_native_io](https://github.com/csukuangfj/kaldi_native_io), [kaldifst](https://github.com/k2-fsa/kaldifst), [kaldi-decoder](https://github.com/k2-fsa/kaldi-decoder), [kaldi-hmm-gmm](https://github.com/csukuangfj/kaldi-hmm-gmm), [OpenFst](https://www.openfst.org), [simple-sentencepiece](https://github.com/pkufool/simple-sentencepiece) | | Apache-2.0 | see `licenses\sherpa-onnx.txt` |
| Inside `sherpa-onnx-c-api.dll`: [Eigen](https://gitlab.com/libeigen/eigen) | 5.0.1 | MPL-2.0 | the Eigen authors |
| Inside `sherpa-onnx-c-api.dll`: [KISS FFT](https://github.com/mborgerding/kissfft), [hclust-cpp](https://github.com/csukuangfj/hclust-cpp), [Darts-clone](https://github.com/s-yata/darts-clone), [JSON for Modern C++](https://github.com/nlohmann/json), [utf8proc](https://github.com/JuliaStrings/utf8proc) | | BSD-3-Clause, BSD-2-Clause, BSD-3-Clause, MIT, MIT | see `licenses\sherpa-onnx.txt` |
| [ONNX Runtime](https://github.com/microsoft/onnxruntime) (`onnxruntime.dll`, comes with sherpa-onnx) | 1.28.2 | MIT | Microsoft Corporation. The libraries inside it (Protocol Buffers, Abseil, Eigen, RE2 and more): `licenses\onnxruntime.txt` |
| [Silero VAD](https://github.com/snakers4/silero-vad) (`silero_vad.onnx`) | | MIT | 2020-present Silero Team |
| [WeSpeaker CAM++](https://github.com/wenet-e2e/wespeaker) (`voice-prints.onnx`), trained on [VoxCeleb](https://mm.kaist.ac.kr/datasets/voxceleb/), converted to ONNX for sherpa-onnx, used unchanged | | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) | The WeSpeaker authors |
| [Whisper.net](https://github.com/sandrohanea/whisper.net) | 1.9.6 | MIT | 2024 sandrohanea |
| [whisper.cpp](https://github.com/ggml-org/whisper.cpp) (comes with Whisper.net) | | MIT | 2023-2026 The ggml authors |
| [llama.cpp](https://github.com/ggml-org/llama.cpp) (folder `llama`) | b13368 | MIT | 2023-2026 The ggml authors |
| Inside the files of `llama`: [BoringSSL](https://boringssl.googlesource.com/boringssl), [cpp-httplib](https://github.com/yhirose/cpp-httplib), [JSON for Modern C++](https://github.com/nlohmann/json), [xxHash](https://github.com/Cyan4973/xxHash), rotate-bits, [Wuffs](https://github.com/google/wuffs), [miniaudio](https://github.com/mackron/miniaudio), [Shaderc and SPIRV-Tools](https://github.com/google/shaderc), [subprocess.h](https://github.com/sheredom/subprocess.h) | | Apache-2.0, MIT, BSD-2-Clause, public domain | see `licenses\llama.txt` |
| The chat page inside `llama\llama-server-impl.dll`, not used by LiveSubs | | mostly MIT | see `licenses\llama-web-page.txt` |
| [LLVM OpenMP runtime](https://openmp.llvm.org) (`llama\libomp.dll`) | | Apache-2.0 with LLVM exceptions, text in `llama\LICENSE-LLVM-OpenMP` | LLVM contributors |
| [BergamotTranslatorSharp](https://github.com/Freeesia/BergamotTranslatorSharp) | 0.7.0 | MPL-2.0 | Freeesia |
| [bergamot-translator](https://github.com/browsermt/bergamot-translator) (inside `bergamot.dll`) | | MPL-2.0 | The Bergamot project authors |
| [Marian NMT](https://github.com/marian-nmt/marian-dev) (inside `bergamot.dll`) | | MIT | 2016 Marcin Junczys-Dowmunt, the University of Edinburgh, Adam Mickiewicz University |
| [SentencePiece](https://github.com/google/sentencepiece) (inside `bergamot.dll`) | | Apache-2.0 | Google Inc. |
| [intgemm](https://github.com/kpu/intgemm) (inside `bergamot.dll`) | | MIT | 2017-2019 University of Edinburgh, Nikolay Bogoychev, Mateusz Chudyk, Kenneth Heafield, Microsoft Corporation |
| [Intel oneAPI Math Kernel Library](https://www.intel.com/content/www/us/en/developer/tools/oneapi/onemkl.html) (inside `bergamot.dll`) | 2025.2.0 | Intel Simplified Software License | Intel Corporation, see `licenses\intel-onemkl.txt` |
| [PCRE2](https://github.com/PCRE2Project/pcre2) (inside `bergamot.dll`) | 10.47 | BSD-3-Clause with exception | University of Cambridge and others, see `licenses\bergamot.txt` |
| [ssplit-cpp](https://github.com/browsermt/ssplit-cpp), [Abseil](https://github.com/abseil/abseil-cpp) (inside `bergamot.dll`) | | Apache-2.0 | 2019 University of Edinburgh; 2017 The Abseil Authors |
| Also inside `bergamot.dll`: [Protocol Buffers](https://github.com/protocolbuffers/protobuf), [Darts-clone](https://github.com/s-yata/darts-clone), esaxx, [faiss](https://github.com/facebookresearch/faiss), [yaml-cpp](https://github.com/jbeder/yaml-cpp), pathie-cpp, phf, [spdlog](https://github.com/gabime/spdlog), [{fmt}](https://github.com/fmtlib/fmt), [CLI11](https://github.com/CLIUtils/CLI11), [cnpy](https://github.com/rogersce/cnpy), [mio](https://github.com/mandreyel/mio), zstr, [zlib](https://zlib.net), umHalf, sse_mathfun, avx_mathfun, threadpool, [ONNX](https://github.com/onnx/onnx) | | BSD, MIT and zlib licences | see `licenses\bergamot.txt` |

**Source code of the MPL-2.0 parts:** LiveSubs uses them unchanged. The source is at the links above; BergamotTranslatorSharp 0.7.0 was
built from commit `e084db279f0d4314b31c7730cfc61ab03f235604`, which also names the exact bergamot-translator version.

The installer is made with [Inno Setup](https://jrsoftware.org/isinfo.php), copyright Jordan Russell and Martijn Laan.

## Downloaded by the app when needed

These files are not part of the installer. LiveSubs downloads them unchanged from the places named here.

| Files | Licence | Credit |
|---|---|---|
| Speech, 25 European languages: [Parakeet TDT 0.6b "Ultra"](https://huggingface.co/moondream/parakeet-ultra), as [ONNX int8 export](https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-ultra-int8) | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) | Trained by Moondream, based on [NVIDIA parakeet-tdt-0.6b-v3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3); converted by the sherpa-onnx project. Neither NVIDIA nor Moondream endorses LiveSubs. |
| Speech, more languages: [Whisper large-v3-turbo](https://github.com/openai/whisper), as [ggml file](https://huggingface.co/ggerganov/whisper.cpp) | MIT | 2022 OpenAI; converted by the whisper.cpp project |
| Translation on the graphics card: [Hy-MT3-1.8B](https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF) | Apache-2.0 | 2026 Tencent |
| Translation on the processor: [Firefox translation models](https://github.com/mozilla/translations) | [MPL-2.0](https://www.mozilla.org/MPL/2.0/) | Mozilla |

## Idea

[VRCT](https://github.com/misyaguziya/VRCT) by misyaguziya (MIT) showed how well this can work. LiveSubs contains none of its code.

## Licence texts

### MIT License

Applies to every component marked MIT above, with the copyright given there.

> Permission is hereby granted, free of charge, to any person obtaining a copy
> of this software and associated documentation files (the "Software"), to deal
> in the Software without restriction, including without limitation the rights
> to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
> copies of the Software, and to permit persons to whom the Software is
> furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all
> copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
> IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
> FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
> AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
> LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
> OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
> SOFTWARE.

### Apache License 2.0

Full text: `licenses\Apache-2.0.txt`, also at <https://www.apache.org/licenses/LICENSE-2.0>.

### Mozilla Public License 2.0

Full text: `licenses\MPL-2.0.txt`, also at <https://www.mozilla.org/MPL/2.0/>
