# Где остановились

На «продолжаем» начинай отсюда: прочитай файл, скажи коротко, что сделано, и предложи следующий шаг. В конце работы обнови. Здесь только текущее состояние; задачи лежат в [Issues](https://github.com/IavnFGV/handy-steno/issues), выводы в [decisions.md](decisions.md).

## 18 декабря 2026 года
**Последний выпуск:** версия 0.9.0 (ночью 18 декабря, по просьбе автора). Описание — в `docs/releases/0.9.0-build.*.md`.

**Вошло в 0.9.0** — окно записей по макету `design/recording-window.html` и плану `design/recording-window-plan.md` (сверен с ядром, раздел 8а):
- Ядро: очередь из нескольких файлов, тот же файл, название и вид записи ([#53](https://github.com/IavnFGV/handy-steno/issues/53)); текст на ходу и честные этапы ([#54](https://github.com/IavnFGV/handy-steno/issues/54)); доли говорящих, громкость и кадры ([#55](https://github.com/IavnFGV/handy-steno/issues/55)); проекты ([#59](https://github.com/IavnFGV/handy-steno/issues/59)); читалка записей Video Descriptor без подключения к окну ([#51](https://github.com/IavnFGV/handy-steno/issues/51)).
- Окно: ромашка из лучей ([#56](https://github.com/IavnFGV/handy-steno/issues/56)), список записей и открытие файла ([#57](https://github.com/IavnFGV/handy-steno/issues/57)), плеер, поиск, узкое окно ([#58](https://github.com/IavnFGV/handy-steno/issues/58)), видео в отдельном окне ([#60](https://github.com/IavnFGV/handy-steno/issues/60)), проекты.
- Решено 18 декабря: готовые файлы играет Windows (MediaPlayer); FFmpeg для проигрывания — [#52](https://github.com/IavnFGV/handy-steno/issues/52), если будет время.

**Не сделано из окна записей:** полоса плеера по громкости и цветам говорящих (данные уже есть: `loudness`, `parts`), кадры над полосой, ромашки у реплик, кнопка-веер, «Сколько человек говорит», перетаскивание в «Порядке и составе».

**После 0.9.0, в ветке `vd-import`:** перенос записей Video Descriptor один раз в свой формат (#51, шаг 2; решение — в [decisions.md](decisions.md)). Предложение в списке записей при первом показе, повтор — кнопкой в настройках. Конспект и статья VD переносятся файлами рядом с записью, но в окне пока не показываются.

**Дальше:** правка слов [#35](https://github.com/IavnFGV/handy-steno/issues/35), конспект и статья [#36](https://github.com/IavnFGV/handy-steno/issues/36) — заодно показать перенесённые из VD.

## Проверить автору
- Звонок дольше часа: пропуски звука ([#17](https://github.com/IavnFGV/handy-steno/issues/17)), наушники выдернуть и вернуть ([#6](https://github.com/IavnFGV/handy-steno/issues/6)), слышны ли обе стороны.
- Протокол на настоящем звонке. Claude и ChatGPT проверены только на поддельном сервере, качество не измерено.
- Скрытие окна на настоящей демонстрации в Teams, Zoom и Meet, масштаб 125–200 % и два монитора ([#1](https://github.com/IavnFGV/handy-steno/issues/1)).
- Сверка значка на другой гарнитуре и на шуме ([#47](https://github.com/IavnFGV/handy-steno/issues/47)).
- Версия 0.9.0 на настоящих файлах: список, открытие нескольких, плеер MP4/MP3 через Windows, видео в окне, проект из трёх кусков лекции. Всё проверено только на выдуманных данных и в демо.
- Перенос из Video Descriptor на настоящих записях (#51): найдена ли папка, сколько перенесено, понятны ли причины отказов, играет ли звук, совпадают ли имена собеседников и порядок частей проектов. Проверено только на выдуманных записях.
- Настоящее видео с телефона, из Teams или Zoom ([#33](https://github.com/IavnFGV/handy-steno/issues/33)). Форматы проверены на синтезированной речи, AMR не проверен.

## Не сделано
- Если погибнет весь процесс окна, запись остановится, записанное цело ([#2](https://github.com/IavnFGV/handy-steno/issues/2)).
- Предел памяти при отставании распознавания ([#15](https://github.com/IavnFGV/handy-steno/issues/15)): простое ограничение теряло бы речь, решение описано в [architecture.md](architecture.md).
- Не измерено, мешает ли Qwen 9B расшифровке живого звонка. Для протокола на ходу она не годится, поэтому [#24](https://github.com/IavnFGV/handy-steno/issues/24) закрыта без этого.
- Компьютер без NPU ([#7](https://github.com/IavnFGV/handy-steno/issues/7)), модель собеседников по ключу Hugging Face из настроек.
- Свой Google Colab ([#10](https://github.com/IavnFGV/handy-steno/issues/10)): сначала решить с автором, можно ли отправлять туда текст.
