# Чужие модели и библиотеки

В репозитории их нет. Python, библиотеки и .NET (MIT) лежат внутри установщика без изменений, модели программа скачивает с сайтов авторов.

| Что | Зачем | Лицензия |
| --- | --- | --- |
| [NVIDIA Parakeet TDT 0.6B v3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3), [вариант ONNX](https://huggingface.co/istupakov/parakeet-tdt-0.6b-v3-onnx) | Распознавание речи. При подготовке сжимается до INT8 | CC-BY-4.0 |
| [GigaAM v4](https://huggingface.co/ai-sage/GigaAM-v4) | Только детектор речи | MIT |
| [pyannote Community-1](https://huggingface.co/pyannote/speaker-diarization-community-1) | Различает собеседников. По желанию | CC-BY-4.0 |
| Python | | PSF |
| OpenVINO, NNCF, Transformers, SentencePiece, safetensors | | Apache-2.0 |
| ONNX Runtime, PyAudioWPatch, OmegaConf и SoundFile | | MIT, BSD |
| PyTorch, NumPy, SciPy, psutil | | BSD |

Полные тексты лежат рядом с каждой библиотекой в `runtime/python/Lib/site-packages`.
