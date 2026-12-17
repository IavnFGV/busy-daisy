# Где остановились

На «продолжаем» начинай отсюда: прочитай файл, скажи коротко, что сделано, и предложи следующий шаг. В конце работы обнови. Здесь только текущее состояние; задачи лежат в [Issues](https://github.com/IavnFGV/handy-steno/issues), выводы в [decisions.md](decisions.md).

## 17 декабря 2026 года
**Последний выпуск:** [версия 0.7.0, сборка 0010](https://github.com/IavnFGV/handy-steno/releases/tag/v0.7.0-build.0010). Следующий запускается только по просьбе автора, для него нужен новый `docs/releases/next-build.md`.

**Вошло в 0.7.0:** журнал гарнитуры и сверка значка с микрофоном ([#47](https://github.com/IavnFGV/handy-steno/issues/47)). Проверено на Blackwire 3220. Гарнитуры без известного состояния и порог громкости на шуме вживую не проверены.

**В работе:** обновление в один клик и анимация скачивания ([#45](https://github.com/IavnFGV/handy-steno/issues/45)).

**Вошло в 0.6.1:** значок микрофона берёт состояние из самой гарнитуры ([#23](https://github.com/IavnFGV/handy-steno/issues/23)). Пока только Blackwire 3220.

**Вошло в 0.6.0:** все готовые записи читает FFmpeg ([#43](https://github.com/IavnFGV/handy-steno/issues/43)), форматов стало 20.

**Вошло в 0.5.0:**
- Копирование звонка для Claude и ChatGPT, срок хранения звука ([#11](https://github.com/IavnFGV/handy-steno/issues/11) закрыт).
- Надёжность записи ([#38](https://github.com/IavnFGV/handy-steno/pull/38)): полный диск, зависшая модель, счётчики пропусков.
- Окно ([#39](https://github.com/IavnFGV/handy-steno/pull/39)): значок у часов, скрытие от демонстрации экрана, сбой окна не обрывает запись.
- Протокол ([#40](https://github.com/IavnFGV/handy-steno/pull/40)): Claude, ChatGPT и свой сервер, проверка подключения, частота, подробность, потолок расходов.
- Открыть готовую запись ([#41](https://github.com/IavnFGV/handy-steno/pull/41)): аудио и видео с диска. Задача [#33](https://github.com/IavnFGV/handy-steno/issues/33) ждёт проверки на настоящем видео.

Автор ставит 0.7.0 и проверяет. Сработает — закрыть #33, #17, #1.

**Решено 17 декабря:** развивается только «Стенограф», нужное из Video Descriptor переносится сюда ([#37](https://github.com/IavnFGV/handy-steno/issues/37)). Порядок: #33, плеер [#34](https://github.com/IavnFGV/handy-steno/issues/34), правка слов [#35](https://github.com/IavnFGV/handy-steno/issues/35), конспект [#36](https://github.com/IavnFGV/handy-steno/issues/36).

**Дальше:** плеер #34. Без него звук MP4, M4A и MP3 в программе не послушать: «Послушать» понимает только WAV 16 кГц моно.

## Проверить автору
- Звонок дольше часа: пропуски звука ([#17](https://github.com/IavnFGV/handy-steno/issues/17)), наушники выдернуть и вернуть ([#6](https://github.com/IavnFGV/handy-steno/issues/6)), слышны ли обе стороны.
- Протокол на настоящем звонке. Claude и ChatGPT проверены только на поддельном сервере, качество не измерено.
- Скрытие окна на настоящей демонстрации в Teams, Zoom и Meet, масштаб 125–200 % и два монитора ([#1](https://github.com/IavnFGV/handy-steno/issues/1)).
- Сверка значка на другой гарнитуре и на шуме ([#47](https://github.com/IavnFGV/handy-steno/issues/47)).
- Настоящее видео с телефона, из Teams или Zoom ([#33](https://github.com/IavnFGV/handy-steno/issues/33)). Форматы проверены на синтезированной речи, AMR не проверен.

## Не сделано
- Если погибнет весь процесс окна, запись остановится, записанное цело ([#2](https://github.com/IavnFGV/handy-steno/issues/2)).
- Предел памяти при отставании распознавания ([#15](https://github.com/IavnFGV/handy-steno/issues/15)): простое ограничение теряло бы речь, решение описано в [architecture.md](architecture.md).
- Не измерено, мешает ли Qwen 9B расшифровке живого звонка. Для протокола на ходу она не годится, поэтому [#24](https://github.com/IavnFGV/handy-steno/issues/24) закрыта без этого.
- Компьютер без NPU ([#7](https://github.com/IavnFGV/handy-steno/issues/7)), модель собеседников по ключу Hugging Face из настроек.
- Свой Google Colab ([#10](https://github.com/IavnFGV/handy-steno/issues/10)): сначала решить с автором, можно ли отправлять туда текст.
