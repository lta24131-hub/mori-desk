# Third-party software in the offline translator

The Windows x64 package runs locally on the CPU. See [sources.json](sources.json) for the original download URLs, exact byte counts and SHA-256 digests. Model and runtime archives are downloaded at build time. The packaged component does not depend on the previous bilingual model pack.

| Component | Upstream and version | License included in this component |
| --- | --- | --- |
| M2M100 418M | [Facebook AI model](https://huggingface.co/facebook/m2m100_418M), [paper](https://arxiv.org/abs/2010.11125), [fairseq](https://github.com/facebookresearch/fairseq/tree/v0.12.2/examples/m2m_100). [CTranslate2 INT8 conversion by jncraton](https://huggingface.co/jncraton/m2m100_418M-ct2-int8/tree/7c1b2620a4e58dacecbd8bf89cfd6da7eb9eb7b0) | MIT. [fairseq license](licenses/M2M100.txt) and original [model card](models/m2m/README.md). The model, vocabulary and tokenizer are unmodified. |
| CPython | [3.13.12 embeddable Windows x64](https://www.python.org/downloads/release/python-31312/) | PSF license and included dependency notices in runtime/LICENSE.txt. The embedded search path includes the local packages directory. |
| CTranslate2 | [OpenNMT 4.8.2](https://github.com/OpenNMT/CTranslate2/tree/v4.8.2) | [MIT](licenses/CTranslate2.txt). The CPU runtime omits the optional NVIDIA cuDNN DLL. |
| Intel OpenMP | [Intel 2025.3.0](https://pypi.org/project/intel-openmp/2025.3.0/) | The libiomp5md.dll bundled in CTranslate2 matches the Intel Windows wheel byte for byte. See the [Intel agreement](licenses/Intel-LICENSE.txt) and [third-party programs](licenses/Intel-third-party-programs.txt). |
| SentencePiece | [Google 0.2.2](https://github.com/google/sentencepiece) | [Apache License 2.0](licenses/SentencePiece.txt) |
| NumPy | [2.5.3](https://pypi.org/project/numpy/2.5.3/) | BSD-3-Clause and bundled dependency notices including OpenBLAS in [licenses/numpy](licenses/numpy/). Nested notice filenames use dashes to keep Windows paths short. |
| PyYAML | [6.0.3](https://pypi.org/project/PyYAML/6.0.3/) | MIT in runtime/packages/pyyaml-6.0.3.dist-info/licenses/LICENSE |
| py3langid | [0.4.0](https://github.com/adbar/py3langid), a fork of [langid.py](https://github.com/saffsd/langid.py) | BSD-3-Clause with the original copyright notice in runtime/packages/py3langid-0.4.0.dist-info/licenses/LICENSE |

The distribution omits build headers, tests and development files. Runtime code and license notices are retained. Intel notice files are encoded as UTF-8.
