# Nook 0.1.51 的本机截图翻译

在默认配置下，按 F1 框选后点「翻译」或按 Ctrl+T，识别、翻译、排版均在本机完成。目标语言可选中文或英文。模型和 Windows x64 运行时随安装包分发，不需要用户安装 Python、注册翻译账号或下载额外翻译模型。

## 为什么换引擎

线上接口无法访问时，即使正确读出每个词也得不到结果。本次用多语短句比较了两种本地翻译方式。测试侧重常见界面、商品描述和普通句子，不能当成标准翻译质量评测。

| 参考项目与实现 | 试用结果 |
| --- | --- |
| [Argos Translate](https://github.com/argosopentech/argos-translate) 的语言包和中转方式，试用 [OPUS 多语英译模型](https://huggingface.co/manancode/opus-mt-mul-en-ctranslate2-android) 后接英译中 | 葡语短句表现较好。所试第一段模型覆盖不全，韩语样例出现与原意无关的输出。中转还会把前一步的错误带入译文。 |
| [M2M100 418M](https://huggingface.co/facebook/m2m100_418M) 配合 [CTranslate2](https://opennmt.net/CTranslate2/guides/transformers.html) | 同一个模型可以直接译成目标语言，日、韩、英、法等测试句可用。短标题有时译得生硬。选择现成的 [INT8 量化版本](https://huggingface.co/jncraton/m2m100_418M-ct2-int8/tree/7c1b2620a4e58dacecbd8bf89cfd6da7eb9eb7b0)，用 CPU 运行。 |

代价是模型权重约 491 MB，安装包、安装目录和更新时的临时空间都会增加。模型的语言覆盖与截图能读出的文字范围不同。缺少对应识别模型时，应先核对提取的原文。专业术语、截断标题及混合语言容易误译。

## 文字如何处理

1. 复用截图窗口的识别和排版。常见菜单命令可直接给出译名。其余文字按区域编号送到本机进程，区域之间不拼接。链接、型号和名称尽量保留。
2. 根据文字系统和 [py3langid](https://github.com/adbar/py3langid) 识别语种，短拉丁字母文本优先考察常见语言。SentencePiece 分词后分批翻译，再按编号放回选区。部分设备用语同时匹配原文和译文后做规范化，例如蓝牙音箱。
3. 每次启动模型进程前，用主程序内嵌清单检查文件大小和 SHA-256。主程序通过进程标准输入输出传递文本，不启动本机网络服务。只在有需要时加载模型，连续请求复用同一进程。取消排队中的请求不影响当前任务。空闲约 45 秒释放模型。
4. 原来使用腾讯的截图改为本机处理。已选择 Google 或旧中英离线包时保留选择。「更多 → 本次翻译服务」只对当前截图和它打开的文字窗口生效。本机出错会保留选区，不自动向在线服务发文字。主动选用在线服务或此前已设置 Google 时，识别文字会发送给所选服务。输入翻译、单独看图、贴图和文档选字继续使用原设置。

## 复测范围

- 在离屏 WPF 截图窗口中触发真实按钮，使用随包 OCR 和翻译引擎，测试拒绝调用在线服务。在含中文和空格的路径启动新进程后，240 × 56 的两行葡语商品样本耗时 4.62 秒，840 × 100 的英文整句耗时 4.82 秒。两次都各识别一次、翻译一次，能切换原图、打开完整译文，未出现排不下的区域。这是本机单次计时，包含首次加载。
- 实际模型测试覆盖英、葡、西、法、德、日、韩、俄、阿拉伯、泰、意译中和中译英。首句 3.54 秒，接下来 11 句每句 107–181 毫秒，不含识别和排版。泰语样例将「天气」译为「空气」。取消排队及执行中的请求后，后续任务完成。空闲 45 秒后进程退出，再次翻译成功。
- 截图后台回归 35 组通过，另测截图翻译 217 项、选区 2,063 项、上下文 243 项、排版 142 项、更新 227 项。各套件可能重叠。数据兼容检查覆盖 26 个文件。此轮未在真实桌面操作全局快捷键或执行覆盖安装。

## 构建和复测

在仓库根目录用 PowerShell 运行以下示例。缓存目录可复用，输出目录应为新目录。脚本在构建时获取缺少的文件，按 [来源清单](../modules/translator-engine/sources.json) 逐一验证。第三方许可见[组件声明](../modules/translator-engine/THIRD-PARTY-NOTICES.md)。

```powershell
.\modules\translator-engine\Restore-Component.ps1 -CacheDirectory ..\mt-cache -OutputDirectory ..\components\translator-engine
.\build.ps1 -OcrEngineDirectory ..\components\ocr-engine -TranslatorEngineDirectory ..\components\translator-engine -OutputDirectory ..\nook-build
.\tests\local-translation-background\run.ps1 -BuildDirectory ..\nook-build -OutputDirectory ..\nook-check
```

示例假定 OCR 组件已准备好。发布构建还需原有的滚动截图、预览等组件。打包会校验翻译组件与主程序内嵌清单一致。最后一条命令将程序放在含中文和空格的测试目录中，使用合成英文样本，也可加 `-InputPng` 指定需译成中文的本机图片。输出包含译图和耗时记录，请在仓库外保存。
