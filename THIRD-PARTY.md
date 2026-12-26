# Чужие модели и библиотеки

В репозитории их нет. Python, библиотеки и .NET (MIT) лежат внутри установщика без изменений, модели программа скачивает с сайтов авторов.

| Что | Зачем | Лицензия |
| --- | --- | --- |
| [NVIDIA Parakeet TDT 0.6B v3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3), [вариант ONNX](https://huggingface.co/istupakov/parakeet-tdt-0.6b-v3-onnx) | Распознавание речи. При подготовке сжимается до INT8 | CC-BY-4.0 |
| [GigaAM v4](https://huggingface.co/ai-sage/GigaAM-v4) | Распознавание речи и детектор речи | MIT |
| [pyannote Community-1](https://huggingface.co/pyannote/speaker-diarization-community-1) | Различает собеседников. По желанию | CC-BY-4.0 |
| Python | | PSF |
| OpenVINO, NNCF, Transformers, SentencePiece, safetensors | | Apache-2.0 |
| ONNX Runtime, PyAudioWPatch, OmegaConf и SoundFile | | MIT, BSD |
| [Onest](https://github.com/googlefonts/onest) | Шрифт программы. Текст лицензии — `app/licenses/Onest-OFL.txt` | OFL-1.1 |
| Busy Garden Petal | Шрифт названия: Onest со срезанными углами, из Делового сада. Та же лицензия, что у Onest | OFL-1.1 |
| [FFmpeg 9.1](https://ffmpeg.org) | Читает аудио и видео | LGPL-3.0 или новее |
| [PyAV](https://github.com/PyAV-Org/PyAV) | Подключает FFmpeg к программе | BSD |
| x264, x265 | Входят в сборку FFmpeg, программа ими не пользуется | GPL-2.0 или новее |
| PyTorch, NumPy, SciPy, psutil | | BSD |

Полные тексты лежат рядом с каждой библиотекой в `runtime/python/Lib/site-packages`.

## FFmpeg
«Ромашка» использует библиотеки проекта [FFmpeg](https://ffmpeg.org) по лицензии LGPL-3.0 или новее. Они взяты без изменений из PyAV 19.1.0 и лежат отдельными файлами в `runtime/python/Lib/site-packages/av.libs`, их можно заменить своими. Тексты LGPL-3.0 и GPL-3.0 — в папке [licenses](licenses).

Исходный код и сценарии этой сборки, вместе с остальными библиотеками внутри неё: [pyav-ffmpeg 9.1-2](https://github.com/PyAV-Org/pyav-ffmpeg/tree/9.1-2), исходный код самого FFmpeg — [ffmpeg.org](https://ffmpeg.org/download.html).
