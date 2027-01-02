window.MOTION = {
 "heroes": [
  {
   "id": "HM",
   "name": "Ромашка грядки",
   "group": "Грядка",
   "job": null,
   "home": "кнопка героя в плеере: «Слушать» (тракторист), «Текст» (агроном), «Кто говорит» (садовник)",
   "about": "Знак, из которого рождаются герои грядки и в который они возвращаются. Вылетает из своей кнопки, на шкале раздваивается в колесо трактора и садовника, в конце собирается обратно, дёргает трос — по шкале идёт волна — и летит домой.",
   "states": [
    {
     "id": "дома",
     "text": "ромашка стоит знаком в кнопке героя, значок кнопки виден",
     "ref": "speakers-button.html · сцена «Готовая запись», начало",
     "code": "GardenHomeMotion.cs:17 At → Home (garden-wpf)"
    },
    {
     "id": "дома.ждёт",
     "text": "работа в очереди или остановлена: значок кнопки сложен в ромашку и ждёт",
     "ref": "нет",
     "code": "GardenHomeMotion.cs:24 waiting → Fold 1 (garden-wpf)"
    },
    {
     "id": "складывается",
     "text": "значок кнопки собирается в ромашку",
     "ref": "speakers-button.html · arrival, FOLD_T",
     "code": "GardenHomeMotion.cs:26 Leaving, Fold; PlayGlyph.cs:116 DrawFold (garden-wpf)"
    },
    {
     "id": "летит",
     "text": "ромашка летит дугой из кнопки к началу шкалы (подъём 16 px)",
     "ref": "speakers-button.html · arrival, FLY_T",
     "code": "GardenStrip.Home.cs:52 DrawHomeFlight (garden-wpf)"
    },
    {
     "id": "превращается.раздвоение",
     "text": "ромашка становится колесом трактора. Садовник прилетает отдельно, из своей кнопки",
     "ref": "plough.html · stage opening, drawSplit 1527, morphWheel 201",
     "code": "GardenStrip.Drawing.cs:261-292 (garden-wpf)"
    },
    {
     "id": "работает",
     "text": "ромашки нет: на шкале работают герои",
     "ref": "plough.html · stage working",
     "code": "GardenHomeMotion.cs:28 Scene (garden-wpf)"
    },
    {
     "id": "возвращается.полив",
     "text": "садовник садится в трактор, трактор поднимается на ленту собеседников, едет к началу и поливает, ящик сзади",
     "ref": "plough.html · stage returning 1818, drawWater 1723",
     "code": "GardenStrip.Drawing.cs:228-240 (garden-wpf)"
    },
    {
     "id": "превращается.слияние",
     "text": "трактор опускается и тает, колесо и садовник сливаются в одну ромашку у начала шкалы",
     "ref": "plough.html · returning, drawGardenerMorph 1513, drawSplit 1527",
     "code": "GardenStrip.Drawing.cs:233-244 (garden-wpf)"
    },
    {
     "id": "работает.трос",
     "text": "ромашка становится ручкой и дёргает трос",
     "ref": "plough.html · stage handle, handle 549",
     "code": "GardenStrip.Drawing.cs:246-258 (garden-wpf)"
    },
    {
     "id": "возвращается",
     "text": "ромашка летит с шкалы домой высокой дугой (подъём 80 px после полной сцены, 24 px — после «речи нет»)",
     "ref": "speakers-button.html · arrival обратно",
     "code": "GardenStrip.Drawing.cs:313-319 DrawHomeFlight (garden-wpf)"
    },
    {
     "id": "разворачивается",
     "text": "в кнопке ромашка снова раскрывается в значок",
     "ref": "speakers-button.html · arrival, fold обратно и встряска",
     "code": "GardenHomeMotion.cs:21 Returning, Fold (garden-wpf)"
    },
    {
     "id": "итог",
     "text": "ромашка дома, значок кнопки на месте, шкала готова",
     "ref": "plough.html · stage done",
     "code": "GardenHomeMotion.cs:20 (garden-wpf)"
    }
   ],
   "transitions": [
    {
     "id": "HM-1",
     "from": "дома",
     "to": "дома.ждёт",
     "cause": {
      "kind": "W",
      "event": "*.queued",
      "text": "работа над записью встала в очередь"
     },
     "time": "fold",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "HM-2",
     "from": "дома",
     "to": "складывается",
     "cause": {
      "kind": "W",
      "event": "loudness.working",
      "text": "работа началась (первое сообщение working)"
     },
     "time": "fold",
     "off": "итог",
     "status": "garden-wpf",
     "decision": "D-HM-3"
    },
    {
     "id": "HM-3",
     "from": "дома.ждёт",
     "to": "летит",
     "cause": {
      "kind": "W",
      "event": "loudness.working",
      "text": "очередь дошла, работа началась"
     },
     "time": "flight",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "HM-4",
     "from": "складывается",
     "to": "летит",
     "cause": {
      "kind": "H",
      "event": "fold done",
      "text": "значок сложился"
     },
     "time": "flight",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "HM-5",
     "from": "летит",
     "to": "превращается.раздвоение",
     "cause": {
      "kind": "H",
      "event": "landed",
      "text": "ромашка долетела до начала шкалы"
     },
     "time": "split",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "HM-6",
     "from": "превращается.раздвоение",
     "to": "работает",
     "cause": {
      "kind": "H",
      "event": "split done",
      "text": "трактор собран"
     },
     "time": "build",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "HM-7",
     "from": "работает",
     "to": "возвращается.полив",
     "cause": {
      "kind": "W",
      "event": "loudness.done + speakers.done",
      "text": "громкость дошла до конца и садовник посадил последний знак"
     },
     "time": "return_travel",
     "off": "итог",
     "status": "garden-wpf",
     "decision": "D-HM-1"
    },
    {
     "id": "HM-8",
     "from": "возвращается.полив",
     "to": "превращается.слияние",
     "cause": {
      "kind": "H",
      "event": "at start",
      "text": "трактор доехал до начала шкалы"
     },
     "time": "melt",
     "off": "итог",
     "status": "garden-wpf",
     "decision": "D-HM-1"
    },
    {
     "id": "HM-9",
     "from": "превращается.слияние",
     "to": "работает.трос",
     "cause": {
      "kind": "H",
      "event": "merged",
      "text": "колесо и садовник слились в ромашку"
     },
     "time": "handle",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "HM-10",
     "from": "работает.трос",
     "to": "возвращается",
     "cause": {
      "kind": "H",
      "event": "pulled",
      "text": "трос дёрнут, волна пошла"
     },
     "time": "flight",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "HM-11",
     "from": "работает",
     "to": "возвращается",
     "cause": {
      "kind": "W",
      "event": "no_speech",
      "text": "речи нет: трактор доехал с поднятым плугом и растаял"
     },
     "time": "flight",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "HM-12",
     "from": "работает",
     "to": "дома.ждёт",
     "cause": {
      "kind": "W",
      "event": "*.skipped busy",
      "text": "работа уступила звонку"
     },
     "time": "flight",
     "off": "итог",
     "status": "нет",
     "decision": "D-HM-4"
    },
    {
     "id": "HM-13",
     "from": "возвращается",
     "to": "разворачивается",
     "cause": {
      "kind": "H",
      "event": "home reached",
      "text": "ромашка долетела до кнопки"
     },
     "time": "fold",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "HM-14",
     "from": "разворачивается",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "unfold done",
      "text": "значок раскрылся"
     },
     "time": "shake",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "HM-15",
     "from": "итог",
     "to": "складывается",
     "cause": {
      "kind": "U",
      "event": "галочка «Собеседники»",
      "text": "на готовой записи: сняли — ромашка становится трактором с косилкой, поставили — садовником, который бегом сажает"
     },
     "time": "fold",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "HM-16",
     "from": "итог",
     "to": "складывается",
     "cause": {
      "kind": "U",
      "event": "«Разобрать, кто говорит» / кнопка «Кто говорит»",
      "text": "на готовой записи: садовник вылетает сеять"
     },
     "time": "fold",
     "off": "итог",
     "status": "garden-wpf",
     "decision": "D-HM-2"
    },
    {
     "id": "HM-17",
     "from": "работает",
     "to": "возвращается",
     "cause": {
      "kind": "H",
      "event": "проехал всю шкалу",
      "text": "косилка или бегущий садовник добрались до конца шкалы: герой тает, ромашка летит в кнопку оттуда. Новый щелчок по галочке в пути — сначала конец этого проезда, потом следующий"
     },
     "time": "flight",
     "off": "итог",
     "status": "есть"
    }
   ],
   "part": "homes"
  },
  {
   "id": "PG",
   "name": "Значок «Слушать» / «Пауза»",
   "group": "Плеер",
   "job": null,
   "home": "кнопка «Слушать» в плеере",
   "about": "Значок из лучей в кнопке воспроизведения и дом тракториста. Веер из 6 лучей превращается в две черты паузы. Когда ромашка грядки улетает, значок складывается в неё, кнопка пустеет.",
   "states": [
    {
     "id": "дома.слушать",
     "text": "веер из 6 лучей",
     "ref": "recording-window.html · плеер",
     "code": "PlayGlyph.cs:10 (master)"
    },
    {
     "id": "дома.пауза",
     "text": "две черты по три луча",
     "ref": "recording-window.html · плеер",
     "code": "PlayGlyph.cs:71 Tick (master)"
    },
    {
     "id": "складывается",
     "text": "значок собирается в ромашку грядки",
     "ref": "speakers-button.html · «Весь знак, кнопка пустеет (как «Слушать»)»",
     "code": "PlayGlyph.cs:116 DrawFold (garden-wpf)"
    },
    {
     "id": "пусто",
     "text": "ромашка на шкале. У нового файла в кнопке доля посчитанной громкости, после галочки кнопка пустая",
     "ref": "speakers-button.html",
     "code": "PlayGlyph.cs:95 (garden-wpf)"
    }
   ],
   "transitions": [
    {
     "id": "PG-1",
     "from": "дома.слушать",
     "to": "дома.пауза",
     "cause": {
      "kind": "U",
      "event": "щелчок «Слушать»",
      "text": "запись заиграла"
     },
     "time": "glyph",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "PG-2",
     "from": "дома.пауза",
     "to": "дома.слушать",
     "cause": {
      "kind": "U",
      "event": "щелчок «Пауза» / конец записи",
      "text": "запись остановилась"
     },
     "time": "glyph",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "PG-3",
     "from": "дома.слушать",
     "to": "складывается",
     "cause": {
      "kind": "H",
      "event": "HM-2",
      "text": "ромашка грядки вылетает"
     },
     "time": "fold",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "PG-4",
     "from": "складывается",
     "to": "пусто",
     "cause": {
      "kind": "H",
      "event": "HM-4",
      "text": "ромашка вылетела"
     },
     "time": "flight",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "PG-5",
     "from": "пусто",
     "to": "дома.слушать",
     "cause": {
      "kind": "H",
      "event": "HM-13",
      "text": "ромашка вернулась и раскрылась"
     },
     "time": "fold",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "PG-6",
     "from": "пусто",
     "to": "дома.пауза",
     "cause": {
      "kind": "U",
      "event": "щелчок по пустой кнопке",
      "text": "кнопка сразу снова значок «Пауза», запись играет, сцена идёт дальше"
     },
     "time": "glyph",
     "off": "итог",
     "status": "garden-wpf"
    }
   ],
   "part": "homes"
  },
  {
   "id": "KG",
   "name": "Значок «Кто говорит»",
   "group": "Плеер",
   "job": "speakers",
   "home": "кнопка «Кто говорит» в плеере готовой записи из файла",
   "about": "Два человечка, левый — сам садовник. Передают ромашку из рук в руки, ромашка не летит. Пока голоса разбирают, в кнопке ромашка с долей работы, рядом процент словами. В очереди двое стоят как были. Садовник улетает на шкалу, второй подпирает подбородок и становится ромашкой процента; потом они снова вдвоём.",
   "states": [
    {
     "id": "дома",
     "text": "двое стоят, ромашка у левого",
     "ref": "player-buttons.html · кнопка «Кто говорит»",
     "code": "WhoGlyph.cs"
    },
    {
     "id": "танец",
     "text": "подаются друг к другу корпусом, ромашка переходит из рук в руки и обратно",
     "ref": "player-buttons.html · кнопка «Кто говорит»",
     "code": "DanceShape.cs Frame"
    },
    {
     "id": "работает",
     "text": "ромашка из 24 лучей: сколько голосов разобрано, рядом «42 %»",
     "ref": "player-buttons.html · кнопка «Кто говорит»",
     "code": "WhoGlyph.cs DrawShare"
    }
   ],
   "transitions": [
    {
     "id": "KG-1",
     "from": "дома",
     "to": "танец",
     "cause": {
      "kind": "U",
      "event": "наведение / фокус клавиатуры",
      "text": "указатель на кнопке"
     },
     "time": "dance",
     "off": "стоят",
     "status": "есть"
    },
    {
     "id": "KG-2",
     "from": "танец",
     "to": "дома",
     "cause": {
      "kind": "U",
      "event": "указатель ушёл",
      "text": "ромашку дают обратно, круг доигрывается до конца"
     },
     "time": "dance",
     "off": "стоят",
     "status": "есть"
    },
    {
     "id": "KG-3",
     "from": "дома",
     "to": "работает",
     "cause": {
      "kind": "W",
      "event": "GD-4",
      "text": "садовник долетел; второй складывается в ромашку. Если садовник не выходит, складываются оба"
     },
     "time": "who-fold",
     "off": "сразу ромашка",
     "status": "есть"
    },
    {
     "id": "KG-4",
     "from": "танец",
     "to": "работает",
     "cause": {
      "kind": "W",
      "event": "GD-4",
      "text": "то же посреди танца: каждый складывается оттуда, где стоит"
     },
     "time": "who-fold",
     "off": "сразу ромашка",
     "status": "есть"
    },
    {
     "id": "KG-5",
     "from": "работает",
     "to": "дома",
     "cause": {
      "kind": "W",
      "event": "work.done / skipped / failed speakers",
      "text": "ромашка раскрывается в двоих"
     },
     "time": "who-fold",
     "off": "сразу двое",
     "status": "есть"
    }
   ],
   "part": "homes"
  },
  {
   "id": "KT",
   "name": "Значок «Текст»",
   "group": "Плеер",
   "job": "text",
   "home": "кнопка «Текст» в плеере",
   "about": "Фонендоскоп обнимает листок. Под мышью слушает и пишет: слова уходят в трубку, головка бьётся, строки снова ложатся на листок. Пока слова распознаются, лучи складываются в ромашку с долей, рядом процент. Щелчок открывает окошко «Текст», работу не запускает. Временно, до #164: агроном на шкалу не выходит, и при повторном распознавании непонятных мест тоже.",
   "states": [
    {
     "id": "дома",
     "text": "фонендоскоп обнимает листок",
     "ref": "player-buttons.html · кнопка «Текст»",
     "code": "TextGlyph.cs"
    },
    {
     "id": "работает",
     "text": "ромашка: сколько записи уже стало текстом",
     "ref": "player-buttons.html · кнопка «Текст»",
     "code": "TextGlyph.cs"
    },
    {
     "id": "пишет",
     "text": "слова уходят в трубку и строка за строкой возвращаются на листок",
     "ref": "player-buttons.html · drawWriting",
     "code": "TextGlyph.cs Write"
    }
   ],
   "transitions": [
    {
     "id": "KT-1",
     "from": "дома",
     "to": "работает",
     "cause": {
      "kind": "W",
      "event": "text.working",
      "text": "распознавание началось"
     },
     "time": "who-fold",
     "off": "сразу ромашка",
     "status": "есть"
    },
    {
     "id": "KT-2",
     "from": "работает",
     "to": "дома",
     "cause": {
      "kind": "W",
      "event": "text.done / skipped / failed",
      "text": "текст готов"
     },
     "time": "who-fold",
     "off": "сразу значок",
     "status": "есть"
    },
    {
     "id": "KT-3",
     "from": "дома",
     "to": "пишет",
     "cause": {
      "kind": "U",
      "event": "наведение / фокус клавиатуры",
      "text": "указатель на кнопке"
     },
     "time": "write",
     "off": "стоит",
     "status": "есть"
    },
    {
     "id": "KT-4",
     "from": "пишет",
     "to": "дома",
     "cause": {
      "kind": "U",
      "event": "указатель ушёл",
      "text": "строка дописывается до конца"
     },
     "time": "write",
     "off": "стоит",
     "status": "есть"
    },
    {
     "id": "KT-5",
     "from": "пишет",
     "to": "работает",
     "cause": {
      "kind": "W",
      "event": "text.working",
      "text": "распознавание началось под мышью"
     },
     "time": "who-fold",
     "off": "сразу ромашка",
     "status": "есть"
    }
   ],
   "part": "homes"
  },
  {
   "id": "AR",
   "name": "Кольцо записи прилетает в плеер",
   "group": "Плеер",
   "job": null,
   "home": "строка записи в списке",
   "about": "Запись открыли, а громкости ещё нет: кольцо строки не разворачивается в шкалу, а летит в место ожидания грядки, сжимается до радиуса 8 и становится ромашкой грядки.",
   "states": [
    {
     "id": "дома",
     "text": "кольцо в строке списка",
     "ref": "recording-window.html · список",
     "code": "RaySign.cs (master)"
    },
    {
     "id": "летит",
     "text": "кольцо летит к месту ожидания грядки, сжимается до радиуса 8 и переходит в цвет акцента",
     "ref": "нет",
     "code": "RayFlight.cs:100 (garden-wpf); MinutesWindow.xaml.cs:164 WaitingLanding"
    },
    {
     "id": "итог",
     "text": "ромашка грядки стоит в начале шкалы (дальше — HM)",
     "ref": "нет",
     "code": "GardenStrip.WaitingCenter (garden-wpf)"
    }
   ],
   "transitions": [
    {
     "id": "AR-1",
     "from": "дома",
     "to": "летит",
     "cause": {
      "kind": "U",
      "event": "открыть запись, громкость не готова",
      "text": "PlayerPlan.PlaysUnroll = false"
     },
     "time": "unroll",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "AR-2",
     "from": "летит",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "landed",
      "text": "кольцо долетело"
     },
     "time": "unroll",
     "off": "итог",
     "status": "garden-wpf"
    }
   ],
   "part": "homes"
  },
  {
   "id": "TR",
   "name": "Тракторист",
   "group": "Грядка",
   "job": "loudness",
   "home": "кнопка «Слушать»",
   "about": "Пашет громкость: ромашка становится задним колесом, плуг копает вниз от ровной линии, глубина — громкость. В кабине тракторист, по тишине под плугом он смотрит, курит и разводит руками.",
   "states": [
    {
     "id": "нет",
     "text": "Трактора нет. Ромашка дома, в кнопке «Слушать» (HM).",
     "ref": "нет",
     "code": "GardenStrip.Home.cs HomeAt (garden-wpf)"
    },
    {
     "id": "в очереди",
     "text": "Трактора нет, ромашка дома, рядом слова «В очереди вторая».",
     "ref": "нет",
     "code": "GardenStrip.cs:256 SetQueue (garden-wpf)"
    },
    {
     "id": "работает.пашет",
     "text": "Трактор едет по ровной линии, колесо из лучей крутится, плуг копает на глубину сглаженной громкости, из трубы дымок.",
     "ref": "plough.html · stage working",
     "code": "GardenStrip.Drawing.cs:417 Tractor (garden-wpf)"
    },
    {
     "id": "ждёт.данных",
     "text": "Трактор догнал последний готовый пик и стоит, плуг в земле, дымок реже.",
     "ref": "plough.html · stage working, Длительность работы 20 с",
     "code": "GardenModel.cs:20 Limit (garden-wpf)"
    },
    {
     "id": "работает.смотрит",
     "text": "Тракторист высовывается из окошка кабины и смотрит, почему нет звука. Трактор едет дальше.",
     "ref": "plough.html · stage working, Звук: Тишина",
     "code": "GardenStrip.Drawing.cs:440 driver pose 1 (garden-wpf)"
    },
    {
     "id": "работает.курит",
     "text": "Тракторист откинулся в кабине и курит: огонёк, тонкие колечки дыма. Трактор едет медленнее.",
     "ref": "plough.html · stage working, Звук: Тишина",
     "code": "GardenStrip.Drawing.cs:440 driver pose 2 (garden-wpf)"
    },
    {
     "id": "ждёт.звонка",
     "text": "Трактор стоит на месте, плуг поднят, дым стоит. Слова «Ждёт: идёт звонок».",
     "ref": "нет",
     "code": "GardenModel.cs:126 Stop busy (garden-wpf)"
    },
    {
     "id": "в конце",
     "text": "Трактор доехал до конца шкалы, плуг поднят. Ждёт, пока закончат герои за ним (агроном, садовник).",
     "ref": "plough.html · stage waiting",
     "code": "GardenStrip.Drawing.cs:228 (garden-wpf)"
    },
    {
     "id": "итог",
     "text": "Трактора нет: он растаял в ромашку, ромашка вернулась домой (HM). Если работа не удалась или не началась — слова причины.",
     "ref": "plough.html · stage done",
     "code": "GardenStrip.cs:351 ready (garden-wpf)"
    }
   ],
   "transitions": [
    {
     "id": "TR-1",
     "from": "нет",
     "to": "в очереди",
     "cause": {
      "kind": "W",
      "event": "loudness.queued",
      "text": "работа поставлена в очередь, queue > 0"
     },
     "time": null,
     "off": "то же",
     "status": "garden-wpf",
     "decision": "D-TR1"
    },
    {
     "id": "TR-2",
     "from": "в очереди",
     "to": "в очереди",
     "cause": {
      "kind": "W",
      "event": "loudness.queued",
      "text": "очередь сдвинулась, новое место"
     },
     "time": null,
     "off": "то же",
     "status": "garden-wpf"
    },
    {
     "id": "TR-3",
     "from": "нет",
     "to": "работает.пашет",
     "cause": {
      "kind": "H",
      "event": "HM: ромашка долетела из дома до начала шкалы",
      "text": "вылет ромашки запускает W loudness.working с первым куском (И-2)"
     },
     "time": "tr_build",
     "off": "итог готовой части: борозда до готового пика, трактора нет",
     "status": "garden-wpf",
     "decision": "D-TR8"
    },
    {
     "id": "TR-4",
     "from": "в очереди",
     "to": "работает.пашет",
     "cause": {
      "kind": "H",
      "event": "HM: ромашка долетела из дома до начала шкалы",
      "text": "после W loudness.working, queue = 0"
     },
     "time": "tr_build",
     "off": "итог готовой части",
     "status": "garden-wpf"
    },
    {
     "id": "TR-5",
     "from": "работает.пашет",
     "to": "ждёт.данных",
     "cause": {
      "kind": "W",
      "event": "loudness.add",
      "text": "под плугом кончились готовые пики, новых кусков ещё нет"
     },
     "time": null,
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "TR-6",
     "from": "ждёт.данных",
     "to": "работает.пашет",
     "cause": {
      "kind": "W",
      "event": "loudness.add",
      "text": "пришёл следующий кусок громкости"
     },
     "time": null,
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "TR-7",
     "from": "работает.пашет",
     "to": "работает.смотрит",
     "cause": {
      "kind": "T",
      "event": "тишина под плугом ≥ silence_look",
      "text": "5 с полной тишины подряд в записи, считая по месту плуга"
     },
     "time": "driver_lean",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "TR-8",
     "from": "работает.смотрит",
     "to": "работает.пашет",
     "cause": {
      "kind": "T",
      "event": "под плугом снова звук",
      "text": "не раньше чем через look_min после того, как высунулся"
     },
     "time": "driver_back",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "TR-9",
     "from": "работает.смотрит",
     "to": "работает.курит",
     "cause": {
      "kind": "T",
      "event": "тишина под плугом ≥ silence_smoke",
      "text": "больше 20 с тишины подряд"
     },
     "time": "smoke_in",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "TR-10",
     "from": "работает.курит",
     "to": "работает.пашет",
     "cause": {
      "kind": "T",
      "event": "под плугом снова звук",
      "text": "курит не меньше smoke_min, потом тушит и пашет дальше"
     },
     "time": "extinguish",
     "off": "итог",
     "status": "garden-wpf",
     "decision": "D-TR6"
    },
    {
     "id": "TR-11",
     "from": "работает.*",
     "to": "ждёт.звонка",
     "cause": {
      "kind": "W",
      "event": "loudness.skipped busy",
      "text": "работа уступила звонку"
     },
     "time": "lift",
     "off": "борозда до готового пика, слова",
     "status": "garden-wpf",
     "decision": "D-TR2"
    },
    {
     "id": "TR-12",
     "from": "ждёт.звонка",
     "to": "работает.пашет",
     "cause": {
      "kind": "W",
      "event": "loudness.working, queue = 0",
      "text": "звонок кончился, работа продолжается с того же места"
     },
     "time": "lift",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "TR-13",
     "from": "работает.пашет",
     "to": "в конце",
     "cause": {
      "kind": "W",
      "event": "loudness.done",
      "text": "все куски пришли и плуг дошёл до конца шкалы"
     },
     "time": "lift",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "TR-14",
     "from": "работает.*",
     "to": "в конце",
     "cause": {
      "kind": "W",
      "event": "loudness.done + no_speech silence",
      "text": "громкость дошла до конца и звука не нашла. Тракторист высовывается и разводит руками, рядом «Тихо — ничего не слышно». Текст и голоса не запускаются"
     },
     "time": "shrug",
     "off": "итог со словами",
     "status": "макет",
     "decision": "D-TR3"
    },
    {
     "id": "TR-15",
     "from": "в конце",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "за трактором нет работы",
      "text": "агроном и садовник закончили или их нет. Трактор тает в ромашку, она летит домой (HM)"
     },
     "time": "melt",
     "off": "итог",
     "status": "garden-wpf",
     "decision": "D-TR7"
    },
    {
     "id": "TR-16",
     "from": "работает.*",
     "to": "итог",
     "cause": {
      "kind": "W",
      "event": "loudness.failed",
      "text": "вскопанное остаётся, плуг поднимается, трактор сереет и тает, ромашка домой. «Громкость посчитать не удалось»"
     },
     "time": "failed_fade",
     "off": "итог со словами",
     "status": "garden-wpf",
     "decision": "D-TR5"
    },
    {
     "id": "TR-17",
     "from": "нет",
     "to": "итог",
     "cause": {
      "kind": "W",
      "event": "loudness.skipped offline",
      "text": "трактор не выходит, слова «Файл в облаке — откройте его, чтобы скачать»"
     },
     "time": null,
     "off": "то же",
     "status": "garden-wpf"
    },
    {
     "id": "TR-18",
     "from": "нет",
     "to": "итог",
     "cause": {
      "kind": "W",
      "event": "loudness.skipped missing",
      "text": "трактор не выходит, слова «Исходного файла нет»"
     },
     "time": null,
     "off": "то же",
     "status": "garden-wpf"
    },
    {
     "id": "TR-19",
     "from": "в очереди",
     "to": "итог",
     "cause": {
      "kind": "W",
      "event": "loudness.skipped offline|missing",
      "text": "то же из очереди"
     },
     "time": null,
     "off": "то же",
     "status": "garden-wpf"
    },
    {
     "id": "TR-20",
     "from": "нет",
     "to": "итог",
     "cause": {
      "kind": "S",
      "event": "открыта готовая запись",
      "text": "громкость уже есть: трактор не выходит, шкала сразу травинками"
     },
     "time": null,
     "off": "то же",
     "status": "garden-wpf"
    },
    {
     "id": "TR-21",
     "from": "работает.*",
     "to": "итог",
     "cause": {
      "kind": "S",
      "event": "анимация выключена (настройка или Windows)",
      "text": "сразу итоговый кадр готовых данных со словами (И-4)"
     },
     "time": null,
     "off": "это и есть",
     "status": "garden-wpf"
    }
   ],
   "part": "tractor"
  },
  {
   "id": "FU",
   "name": "Борозда и травинки",
   "group": "Грядка",
   "job": "loudness",
   "home": null,
   "about": "Шкала записи как грядка. Пока трактор пашет — мелкая борозда вниз от ровной линии. После волны — травинки, высота — громкость, по ним ищут место, как раньше.",
   "states": [
    {
     "id": "пусто",
     "text": "Ровная линия, громкости нет.",
     "ref": "plough.html · stage opening",
     "code": "GardenStrip.Drawing.cs:97 (garden-wpf)"
    },
    {
     "id": "копается",
     "text": "За плугом столбики висят вниз, глубина ограничена, борозда мелкая; комки земли плавные, без дрожи.",
     "ref": "plough.html · stage working",
     "code": "GardenStrip.Drawing.cs:97-143 (garden-wpf)"
    },
    {
     "id": "ждёт волны",
     "text": "Борозда вскопана до конца, ждёт волны.",
     "ref": "plough.html · stage waiting",
     "code": "GardenStrip.Drawing.cs:97 (garden-wpf)"
    },
    {
     "id": "итог",
     "text": "Травинки: одна на отрезок, высота — громкость, изгиб не больше 1 px, тихо — чёрточки, тишина — точки. Цвет собеседника, когда голоса разобраны. Ленты поперёк травы нет, стебли знаков стоят на земле. В лупе и «рыбьем глазе» те же травинки на своих местах, между ними новые, у сжатого края «рыбьего глаза» — реже. Правила — HandySteno.Motion/GrassPlan.cs.",
     "ref": "plough.html · stage done, Трава: Травинки",
     "code": "GardenStrip.Drawing.cs:127-142 (garden-wpf)"
    }
   ],
   "transitions": [
    {
     "id": "FU-1",
     "from": "пусто",
     "to": "копается",
     "cause": {
      "kind": "H",
      "event": "TR: плуг прошёл над куском",
      "text": "столбик опускается из точки плуга"
     },
     "time": "plant",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "FU-2",
     "from": "копается",
     "to": "ждёт волны",
     "cause": {
      "kind": "H",
      "event": "TR → в конце",
      "text": "плуг дошёл до конца"
     },
     "time": null,
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "FU-3",
     "from": "ждёт волны",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "HM: ромашка у начала шкалы дёрнула трос",
      "text": "по борозде бежит волна: под гребнем столбики вытягиваются в полную длину и отражаются вверх, шкала становится шкалой плеера по центру"
     },
     "time": "shake",
     "off": "итог",
     "status": "garden-wpf",
     "decision": "D-TR7"
    },
    {
     "id": "FU-4",
     "from": "итог",
     "to": "итог",
     "cause": {
      "kind": "U",
      "event": "галочка «Собеседники»",
      "text": "травка вздрагивает у знаков вслед за трактором с косилкой или бегущим садовником, 2–3 затухающих колебания до 6°"
     },
     "time": "grass_shake",
     "off": "без колыхания",
     "status": "garden-wpf"
    },
    {
     "id": "FU-5",
     "from": "копается",
     "to": "итог",
     "cause": {
      "kind": "W",
      "event": "loudness.failed",
      "text": "вскопанное остаётся как есть, без волны"
     },
     "time": null,
     "off": "то же",
     "status": "garden-wpf",
     "decision": "D-TR5"
    },
    {
     "id": "FU-6",
     "from": "пусто",
     "to": "итог",
     "cause": {
      "kind": "S",
      "event": "открыта готовая запись или анимация выключена",
      "text": "сразу травинки"
     },
     "time": null,
     "off": "это и есть",
     "status": "garden-wpf"
    },
    {
     "id": "FU-7",
     "from": "итог",
     "to": "итог",
     "cause": {
      "kind": "U",
      "event": "указатель у шкалы",
      "text": "ветерок: травинки гнутся вслед за рукой и качаются, ближе и быстрее — сильнее; то же в лупе и «рыбьем глазе». Остановилась рука — затихает (#163)"
     },
     "time": "breeze",
     "off": "без качания",
     "status": "есть"
    },
    {
     "id": "FU-8",
     "from": "итог",
     "to": "итог",
     "cause": {
      "kind": "U",
      "event": "запись играет",
      "text": "лёгкий ветерок у бегунка: травинки рядом качаются, пока идёт воспроизведение; то же в лупе и «рыбьем глазе». Пауза — затихает (#163)"
     },
     "time": "breeze",
     "off": "без качания",
     "status": "есть"
    },
    {
     "id": "FU-9",
     "from": "итог",
     "to": "итог",
     "cause": {
      "kind": "U",
      "event": "место воспроизведения прошло травинку",
      "text": "бегунок косит траву: внизу ровная стерня 4 точки цвета голоса, верхушка над ней за 8 точек бледнеет до 30 %, громкость видна. Перемотка назад — трава снова полная, сразу. Кольцо разворачивается сразу в скошенную: верхушки бледнеют в последней пятой полёта. То же в лупе и «рыбьем глазе»"
     },
     "time": null,
     "off": "то же",
     "status": "есть"
    }
   ],
   "part": "tractor"
  },
  {
   "id": "AG",
   "name": "Агроном",
   "group": "Грядка",
   "job": "text",
   "home": "кнопка «Текст» (#164): фонендоскоп, трубка обнимает листок, на листок ложатся строчки",
   "about": "Ромашка из кнопки «Текст» становится агрономом, хвостик — фонендоскопом. Он идёт по борозде за трактором, наклоняется и слушает, где есть слова, и сажает ростки. Не обгоняет трактор; садовник не обгоняет его.",
   "states": [
    {
     "id": "дома",
     "text": "Ромашка стоит знаком в кнопке «Текст»",
     "ref": "agronomist.html · drawTextHome",
     "code": "нет"
    },
    {
     "id": "летит",
     "text": "Ромашка летит из кнопки к началу борозды за трактором",
     "ref": "agronomist.html · phase fly, drawFlyingDaisy",
     "code": "нет"
    },
    {
     "id": "превращается",
     "text": "Лучи ромашки собираются в человечка, хвостик становится фонендоскопом",
     "ref": "agronomist.html · phase morph, drawAgronomistMorph 2255",
     "code": "нет"
    },
    {
     "id": "работает.идёт",
     "text": "Идёт по борозде к следующей остановке (каждые 28 px), не дальше трактора",
     "ref": "agronomist.html · phase walk, drawAgronomist 2271",
     "code": "нет"
    },
    {
     "id": "работает.слушает",
     "text": "Наклоняется, прикладывает фонендоскоп к земле; где есть слова — из руки вылетают ростки",
     "ref": "agronomist.html · phase listen, drawAgronomistScope 2202",
     "code": "нет"
    },
    {
     "id": "работает.пожимает",
     "text": "Пожимает плечами: 5 с борозды без слов",
     "ref": "agronomist.html · phase shrug",
     "code": "нет"
    },
    {
     "id": "работает.идёт_прямо",
     "text": "После пожатия идёт не наклоняясь, пока впереди не появятся слова",
     "ref": "agronomist.html · walk с upright",
     "code": "нет"
    },
    {
     "id": "ждёт",
     "text": "Стоит у трактора: дальше нет готовой громкости или кусков текста",
     "ref": "agronomist.html · walk, capX у трактора",
     "code": "нет"
    },
    {
     "id": "работает.разводит",
     "text": "Разводит руками около 2 с; слова «речи нет» в строке состояния",
     "ref": "agronomist.html · сценарий sound / unknown, phase spread",
     "code": "нет"
    },
    {
     "id": "складывается",
     "text": "Человечек собирается обратно в ромашку",
     "ref": "agronomist.html · phase fold",
     "code": "нет"
    },
    {
     "id": "возвращается",
     "text": "Ромашка летит в кнопку «Текст»",
     "ref": "agronomist.html · phase flyhome",
     "code": "нет"
    },
    {
     "id": "итог",
     "text": "Ромашка в кнопке «Текст», ростки стоят над словами; при «речи нет» — слова в строке состояния",
     "ref": "agronomist.html · phase home",
     "code": "нет"
    }
   ],
   "transitions": [
    {
     "id": "AG-1",
     "from": "дома",
     "to": "летит",
     "cause": {
      "kind": "W",
      "event": "text.working",
      "text": "распознавание началось: ядро запускает его по первому звуку в громкости"
     },
     "time": "agro_flight",
     "off": "итог по уже присланным кускам",
     "status": "макет",
     "decision": "D-AG-1"
    },
    {
     "id": "AG-2",
     "from": "летит",
     "to": "превращается",
     "cause": {
      "kind": "H",
      "event": "полёт закончен",
      "text": "ромашка приземлилась на борозде за трактором"
     },
     "time": "agro_morph",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "AG-3",
     "from": "превращается",
     "to": "работает.идёт",
     "cause": {
      "kind": "H",
      "event": "превращение закончено",
      "text": "агроном собрался"
     },
     "time": "agro_morph",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "AG-4",
     "from": "работает.идёт",
     "to": "работает.слушает",
     "cause": {
      "kind": "H",
      "event": "дошёл до остановки",
      "text": "дошёл до следующей остановки (шаг 28 px)"
     },
     "time": "agro_listen",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "AG-5",
     "from": "работает.слушает",
     "to": "работает.идёт",
     "cause": {
      "kind": "W",
      "event": "text.add",
      "text": "на этом отрезке есть или нет кусков текста; где есть — ростки вылетают из руки"
     },
     "time": "agro_listen",
     "off": "итог",
     "status": "макет",
     "decision": "D-AG-2"
    },
    {
     "id": "AG-6",
     "from": "работает.слушает",
     "to": "работает.пожимает",
     "cause": {
      "kind": "T",
      "event": "5 с борозды без кусков текста",
      "text": "от последнего слова прошло больше 5 с записи, один раз до новых слов"
     },
     "time": "agro_shrug",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "AG-7",
     "from": "работает.пожимает",
     "to": "работает.идёт_прямо",
     "cause": {
      "kind": "H",
      "event": "пожатие закончено",
      "text": "пожал плечами"
     },
     "time": "agro_shrug",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "AG-8",
     "from": "работает.идёт_прямо",
     "to": "работает.слушает",
     "cause": {
      "kind": "W",
      "event": "text.add",
      "text": "впереди снова есть куски текста"
     },
     "time": "agro_listen",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "AG-9",
     "from": "работает.идёт",
     "to": "ждёт",
     "cause": {
      "kind": "H",
      "event": "трактор впереди",
      "text": "дошёл до трактора или до конца присланных кусков текста"
     },
     "time": "—",
     "off": "итог",
     "status": "макет",
     "decision": "D-AG-3"
    },
    {
     "id": "AG-10",
     "from": "ждёт",
     "to": "работает.идёт",
     "cause": {
      "kind": "H",
      "event": "трактор ушёл дальше",
      "text": "трактор вспахал дальше или пришли новые куски текста"
     },
     "time": "—",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "AG-11",
     "from": "работает.идёт",
     "to": "складывается",
     "cause": {
      "kind": "W",
      "event": "text.done",
      "text": "дошёл до конца записи, работа над текстом закончена"
     },
     "time": "agro_morph",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "AG-12",
     "from": "работает.идёт",
     "to": "работает.разводит",
     "cause": {
      "kind": "W",
      "event": "text.done + no_speech sound | unknown",
      "text": "дошёл до конца, слов не нашлось"
     },
     "time": "agro_spread",
     "off": "итог со словами",
     "status": "макет",
     "decision": "D-AG-4"
    },
    {
     "id": "AG-13",
     "from": "работает.разводит",
     "to": "складывается",
     "cause": {
      "kind": "H",
      "event": "развёл руками",
      "text": "около 2 с; слова остаются в строке состояния"
     },
     "time": "agro_spread",
     "off": "итог со словами",
     "status": "макет"
    },
    {
     "id": "AG-14",
     "from": "складывается",
     "to": "возвращается",
     "cause": {
      "kind": "H",
      "event": "собрался в ромашку",
      "text": "превращение назад закончено"
     },
     "time": "agro_morph",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "AG-15",
     "from": "возвращается",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "долетел",
      "text": "ромашка встала в кнопку «Текст»"
     },
     "time": "agro_flight",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "AG-16",
     "from": "дома",
     "to": "итог",
     "cause": {
      "kind": "S",
      "event": "открыта готовая запись (живой звонок, перенос из Video Descriptor)",
      "text": "текст уже есть: ростки стоят сразу, агроном не выходит"
     },
     "time": "—",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "AG-17",
     "from": "дома",
     "to": "итог",
     "cause": {
      "kind": "W",
      "event": "loudness.done + no_speech silence",
      "text": "громкость дошла до конца без звука: текст не запускается, тишину показывает тракторист"
     },
     "time": "—",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "AG-18",
     "from": "работает.идёт",
     "to": "ждёт",
     "cause": {
      "kind": "W",
      "event": "text.skipped busy",
      "text": "работа уступила звонку: стоит на месте, продолжит с того же места"
     },
     "time": "—",
     "off": "итог по присланным кускам",
     "status": "нет",
     "decision": "D-AG-5"
    },
    {
     "id": "AG-19",
     "from": "работает.идёт",
     "to": "складывается",
     "cause": {
      "kind": "W",
      "event": "text.failed",
      "text": "сбой: посаженные ростки остаются, агроном уходит домой, слова о сбое"
     },
     "time": "agro_morph",
     "off": "итог со словами",
     "status": "нет",
     "decision": "D-AG-5"
    },
    {
     "id": "AG-20",
     "from": "итог",
     "to": "летит",
     "cause": {
      "kind": "W",
      "event": "text.working, seq 1",
      "text": "новая работа над текстом той же записи (повтор после звонка)"
     },
     "time": "agro_flight",
     "off": "итог",
     "status": "нет"
    }
   ],
   "part": "agronomist"
  },
  {
   "id": "RS",
   "name": "Ростки",
   "group": "Грядка",
   "job": "text",
   "home": null,
   "about": "Куски текста без слов, только время начала и конца. Ростки стоят над бороздой по сетке 4 px там, где говорили. По ним идёт садовник: голоса сажаются только поверх ростков.",
   "states": [
    {
     "id": "нет",
     "text": "Над этим местом ростка нет",
     "ref": "agronomist.html",
     "code": "нет"
    },
    {
     "id": "летит",
     "text": "Семечко летит из руки агронома к своему месту",
     "ref": "agronomist.html · drawSprouts, SEED_FLIGHT",
     "code": "нет"
    },
    {
     "id": "растёт",
     "text": "Росток вырастает и раскрывается",
     "ref": "agronomist.html · drawSprouts, SPROUT_GROW",
     "code": "нет"
    },
    {
     "id": "итог",
     "text": "Росток стоит; после разбора голосов окрашен цветом собеседника",
     "ref": "agronomist.html · sproutColor 2138",
     "code": "нет"
    }
   ],
   "transitions": [
    {
     "id": "RS-1",
     "from": "нет",
     "to": "летит",
     "cause": {
      "kind": "H",
      "event": "агроном выслушал отрезок",
      "text": "на отрезке есть кусок текста; семечки вылетают по очереди через 0,025 с"
     },
     "time": "seed_flight",
     "off": "итог",
     "status": "макет",
     "decision": "D-AG-2"
    },
    {
     "id": "RS-2",
     "from": "летит",
     "to": "растёт",
     "cause": {
      "kind": "H",
      "event": "семечко долетело",
      "text": "семечко у земли"
     },
     "time": "sprout_grow",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "RS-3",
     "from": "растёт",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "вырос",
      "text": "росток раскрылся"
     },
     "time": "sprout_grow",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "RS-4",
     "from": "нет",
     "to": "итог",
     "cause": {
      "kind": "S",
      "event": "открыта готовая запись",
      "text": "текст уже есть: все ростки стоят сразу"
     },
     "time": "—",
     "off": "итог",
     "status": "макет"
    },
    {
     "id": "RS-5",
     "from": "итог",
     "to": "нет",
     "cause": {
      "kind": "W",
      "event": "text.done + revise",
      "text": "окончательный список кусков: лишний росток уходит"
     },
     "time": "sprout_grow",
     "off": "итог",
     "status": "нет",
     "decision": "D-AG-6"
    },
    {
     "id": "RS-6",
     "from": "нет",
     "to": "растёт",
     "cause": {
      "kind": "W",
      "event": "text.done + revise",
      "text": "окончательный список кусков: новый росток вырастает на месте"
     },
     "time": "sprout_grow",
     "off": "итог",
     "status": "нет",
     "decision": "D-AG-6"
    },
    {
     "id": "RS-7",
     "from": "итог",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "садовник прошёл",
      "text": "росток окрашивается цветом собеседника"
     },
     "time": "—",
     "off": "итог",
     "status": "макет"
    }
   ],
   "part": "agronomist"
  },
  {
   "id": "GD",
   "name": "Садовник",
   "group": "Грядка",
   "job": "speakers",
   "home": "кнопка «Кто говорит» (#162): левый из двух человечков на значке — это он",
   "about": "Разбирает, кто говорит: идёт за тем, кто перед ним, слушает по шкале и сажает знаки собеседников. Тянет ящик с ромашками цветов собеседников. Лицо показывает, уверен ли он. Останавливается только там, где над шкалой будет знак (#197); остальные реплики проходит, трава красится сама.",
   "states": [
    {
     "id": "дома",
     "text": "левый человечек в кнопке «Кто говорит»",
     "ref": "speakers-button.html · сцена «Готовая запись»",
     "code": "WhoGlyph.cs, GardenHomeMotion.cs Gardener"
    },
    {
     "id": "складывается",
     "text": "левый человечек значка складывается в ромашку, второй подпирает подбородок",
     "ref": "player-buttons.html · «Кто говорит»",
     "code": "WhoGlyph.cs"
    },
    {
     "id": "превращается",
     "text": "ромашка становится человечком, хвостик — ручкой ящика",
     "ref": "plough.html · stage opening, drawGardenerMorph 1513",
     "code": "GardenStrip.Drawing.cs:264 (garden-wpf)"
    },
    {
     "id": "летит",
     "text": "из своей кнопки к началу работы на шкале",
     "ref": "speakers-button.html · «садовник из своей кнопки»",
     "code": "GardenStrip.Drawing.cs DrawGardenerWay"
    },
    {
     "id": "работает.идёт",
     "text": "идёт по шкале, тянет ящик, лицо «слушает»",
     "ref": "plough.html · stepVoices 1111, drawWalker 1398",
     "code": "GardenStrip.Drawing.cs:513 Walker, GardenStrip.cs:335"
    },
    {
     "id": "работает.думает",
     "text": "стоит, рука у подбородка, голова к земле, три точки — между кусками от ядра",
     "ref": "plough.html · thinking pose 1166",
     "code": "GardenStrip.Drawing.cs:546 (поза Think)"
    },
    {
     "id": "работает.сажает",
     "text": "втыкает знак: узнал — ромашку цвета собеседника, не узнал или не уверен — радужный вопрос, над головой тоже вопросик",
     "ref": "plough.html · drawWalker 1411–1414 (эмоции)",
     "code": "GardenStrip.Drawing.cs:511 Dig, :546–557"
    },
    {
     "id": "ждёт",
     "text": "стоит у последнего посаженного знака: впереди нет готового куска или работа уступила звонку",
     "ref": "нет",
     "code": "GardenStrip.Drawing.cs:276–282"
    },
    {
     "id": "работает.пересаживает",
     "text": "после окончательного списка обходит изменившиеся знаки: думает, выкапывает, сажает новый",
     "ref": "plough.html · stepGarden 1979",
     "code": "GardenStrip.cs:184 PlanReplants, GardenStrip.Drawing.cs:491"
    },
    {
     "id": "работает.меняет",
     "text": "сценка ручной смены: прибегает с ближнего края, выкапывает старый знак, сажает из ящика новый",
     "ref": "plough.html · stepGarden 1979, applySpeaker 1969",
     "code": "GardenStrip.Drawing.cs:320, GardenStrip.cs:426"
    },
    {
     "id": "возвращается",
     "text": "новая запись: садится в трактор, едут по ленте собеседников к началу, поливая; готовая запись: летит в свою кнопку",
     "ref": "plough.html · stage returning 1818",
     "code": "GardenStrip.Drawing.cs:228–260"
    },
    {
     "id": "едет",
     "text": "новая запись: в тележке трактора к началу шкалы",
     "ref": "player-buttons.html · «Конец новой записи»",
     "code": "GardenStrip.Drawing.cs"
    },
    {
     "id": "улетает",
     "text": "ромашка летит с того места, где он закончил, в кнопку «Кто говорит»",
     "ref": "player-buttons.html · «Кто говорит»",
     "code": "GardenStrip.Drawing.cs DrawGardenerWay"
    },
    {
     "id": "раскрывается",
     "text": "ромашка в кнопке снова становится левым человечком",
     "ref": "player-buttons.html · «Кто говорит»",
     "code": "WhoGlyph.cs"
    },
    {
     "id": "итог",
     "text": "садовника нет, знаки стоят на ленте собеседников",
     "ref": "plough.html · stage done",
     "code": "GardenStrip.Drawing.cs:83 final"
    }
   ],
   "transitions": [
    {
     "id": "GD-2",
     "from": "дома",
     "to": "складывается",
     "cause": {
      "kind": "W",
      "event": "speakers.working",
      "text": "разбор голосов начался, и на готовой записи, и на новой"
     },
     "time": "fold",
     "off": "итог",
     "status": "есть",
     "decision": "D-GD-1"
    },
    {
     "id": "GD-3",
     "from": "превращается",
     "to": "работает.идёт",
     "cause": {
      "kind": "H",
      "event": "превращение закончено",
      "text": "человечек собран"
     },
     "time": "gardener_morph",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "GD-4",
     "from": "летит",
     "to": "превращается",
     "cause": {
      "kind": "H",
      "event": "прилетел",
      "text": "долетел до начала шкалы, ромашка становится человечком"
     },
     "time": "gardener_morph",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "GD-5",
     "from": "работает.идёт",
     "to": "работает.сажает",
     "cause": {
      "kind": "W",
      "event": "speakers.add",
      "text": "дошёл до начала нового куска, где сменился собеседник"
     },
     "time": "plant",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "GD-6",
     "from": "работает.сажает",
     "to": "работает.идёт",
     "cause": {
      "kind": "H",
      "event": "посадил",
      "text": "знак воткнут, лицо держится"
     },
     "time": "emotion",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "GD-7",
     "from": "работает.идёт",
     "to": "работает.думает",
     "cause": {
      "kind": "W",
      "event": "speakers.add пусто",
      "text": "дошёл до конца готовых кусков, следующих ещё нет"
     },
     "time": "tile_settle",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "GD-8",
     "from": "работает.думает",
     "to": "работает.идёт",
     "cause": {
      "kind": "W",
      "event": "speakers.add",
      "text": "пришли новые куски"
     },
     "time": "tile_settle",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "GD-9",
     "from": "работает.идёт",
     "to": "ждёт",
     "cause": {
      "kind": "H",
      "event": "впереди тот, кто перед ним",
      "text": "дошёл до агронома (сейчас — до трактора) и не обгоняет его"
     },
     "time": "tile_settle",
     "off": "итог",
     "status": "garden-wpf",
     "decision": "D-GD-2"
    },
    {
     "id": "GD-10",
     "from": "ждёт",
     "to": "работает.идёт",
     "cause": {
      "kind": "H",
      "event": "впереди ушли дальше",
      "text": "агроном (трактор) ушёл дальше этого куска"
     },
     "time": "tile_settle",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "GD-11",
     "from": "работает.идёт",
     "to": "ждёт",
     "cause": {
      "kind": "W",
      "event": "speakers.skipped busy",
      "text": "работа уступила звонку"
     },
     "time": null,
     "off": "итог со словами «Ждёт: идёт звонок»",
     "status": "garden-wpf"
    },
    {
     "id": "GD-12",
     "from": "ждёт",
     "to": "работает.идёт",
     "cause": {
      "kind": "W",
      "event": "speakers.working",
      "text": "после звонка работа продолжилась с того же места"
     },
     "time": null,
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "GD-13",
     "from": "работает.идёт",
     "to": "работает.пересаживает",
     "cause": {
      "kind": "W",
      "event": "speakers.done+revise",
      "text": "окончательный список, и у каких-то знаков изменился вид"
     },
     "time": "replant_think",
     "off": "знаки сразу окончательные",
     "status": "garden-wpf"
    },
    {
     "id": "GD-14",
     "from": "работает.идёт",
     "to": "возвращается",
     "cause": {
      "kind": "W",
      "event": "speakers.done+revise",
      "text": "окончательный список, вид знаков не изменился"
     },
     "time": "board",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "GD-15",
     "from": "работает.пересаживает",
     "to": "возвращается",
     "cause": {
      "kind": "H",
      "event": "обошёл все",
      "text": "пересажен последний изменившийся знак"
     },
     "time": "board",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "GD-16",
     "from": "работает.идёт",
     "to": "возвращается",
     "cause": {
      "kind": "W",
      "event": "speakers.skipped",
      "text": "готовая запись: разбор остановлен кнопкой «Стоп» или не нужен. Раньше уходил через 4 с без новых кусков"
     },
     "time": "board",
     "off": "итог",
     "status": "есть",
     "decision": "D-GD-5"
    },
    {
     "id": "GD-17",
     "from": "работает.идёт",
     "to": "итог",
     "cause": {
      "kind": "W",
      "event": "speakers.failed",
      "text": "сбой: посаженное остаётся, остальное серое, «Голоса разобрать не удалось»"
     },
     "time": "fade",
     "off": "итог со словами",
     "status": "garden-wpf",
     "decision": "D-GD-4"
    },
    {
     "id": "GD-18",
     "from": "возвращается",
     "to": "едет",
     "cause": {
      "kind": "H",
      "event": "сел в тележку",
      "text": "новая запись: вместе с трактором к началу шкалы"
     },
     "time": "return_travel",
     "off": "итог",
     "status": "есть",
     "decision": "D-GD-1"
    },
    {
     "id": "GD-19",
     "from": "итог",
     "to": "работает.меняет",
     "cause": {
      "kind": "U",
      "event": "меню знака → собеседник",
      "text": "изменение собеседника в общем меню ленты сохранено; в демо выбор через SpeakerPicked"
     },
     "time": "edit_scene",
     "off": "знак сразу новый",
     "status": "garden-wpf",
     "decision": "D-GD-3"
    },
    {
     "id": "GD-20",
     "from": "работает.меняет",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "посадил",
      "text": "новый знак вырос, садовник ушёл"
     },
     "time": "edit_scene",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "GD-21",
     "from": "дома",
     "to": "итог",
     "cause": {
      "kind": "S",
      "event": "анимация выключена",
      "text": "все знаки по готовым данным сразу, садовника нет"
     },
     "time": null,
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "GD-22",
     "from": "складывается",
     "to": "летит",
     "cause": {
      "kind": "H",
      "event": "fold done",
      "text": "ромашка вылетает из кнопки «Кто говорит»"
     },
     "time": "flight",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "GD-23",
     "from": "возвращается",
     "to": "улетает",
     "cause": {
      "kind": "H",
      "event": "снова ромашка",
      "text": "готовая запись: летит домой с того места, где стоял"
     },
     "time": "flight",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "GD-24",
     "from": "улетает",
     "to": "раскрывается",
     "cause": {
      "kind": "H",
      "event": "home reached",
      "text": "прилетел в кнопку «Кто говорит»"
     },
     "time": "fold",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "GD-25",
     "from": "раскрывается",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "unfold done",
      "text": "двое снова вместе; если разбор попросили ещё раз, он сразу уходит снова"
     },
     "time": null,
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "GD-26",
     "from": "едет",
     "to": "улетает",
     "cause": {
      "kind": "H",
      "event": "доехал до начала",
      "text": "новая запись: дальше в свою кнопку"
     },
     "time": "flight",
     "off": "итог",
     "status": "есть"
    }
   ],
   "part": "gardener"
  },
  {
   "id": "ZN",
   "name": "Знаки собеседников",
   "group": "Грядка",
   "job": "speakers",
   "home": null,
   "about": "Знаки над шкалой, их два (#197): ромашка цвета собеседника — известно, кто говорит; радужный вопрос из лучей — не известно или не уверены. Ромашка стоит там, где человек проговорил не меньше её ширины (12 точек шкалы, около 1 % записи), вопрос — где неясный голос звучал от 2 с. Остальное — только цвет травы. Знак, который после правки не нужен, садовник убирает и новый не сажает.",
   "states": [
    {
     "id": "нет",
     "text": "куска ещё нет или садовник до него не дошёл",
     "ref": "plough.html · stage working",
     "code": "GardenStrip.cs:403"
    },
    {
     "id": "растёт",
     "text": "знак выскакивает из земли после посадки",
     "ref": "plough.html · PLANT",
     "code": "GardenStrip.Drawing.cs:169"
    },
    {
     "id": "стоит.у_борозды",
     "text": "низкий знак над ровной линией, тесно — лесенкой до 4 ступеней, дальше куски добавляются к первому знаку нижней ступени без смены его вида",
     "ref": "plough.html · layoutSigns 1058, signRowY 1052",
     "code": "GardenLayout.cs:44 Place"
    },
    {
     "id": "растёт.до_ленты",
     "text": "при поливе на обратном пути вытягивается на высокий стебель до ленты собеседников",
     "ref": "plough.html · stage returning, GROW",
     "code": "GardenStrip.Drawing.cs:171"
    },
    {
     "id": "стоит.на_ленте",
     "text": "знак на вертикальном стебле на ленте собеседников над травкой; тесно — стебли разной высоты",
     "ref": "plough.html · drawFinalSign 1330",
     "code": "GardenStrip.Drawing.cs:378 DrawMark"
    },
    {
     "id": "уходит",
     "text": "старый знак уменьшается, его выкапывают",
     "ref": "plough.html · SIGN_CUT",
     "code": "GardenStrip.Drawing.cs:177"
    },
    {
     "id": "скрыт",
     "text": "галочка «Собеседники» снята: остаётся цвет травки",
     "ref": "plough.html · toggleSigns 964",
     "code": "GardenStrip.cs:117 ShowSpeakers"
    },
    {
     "id": "итог.серый",
     "text": "сбой: непосаженные куски серые",
     "ref": "нет",
     "code": "нет (сейчас просто не ставятся)"
    },
    {
     "id": "итог",
     "text": "окончательные знаки над травой: лента стала землёй, стебель растёт от неё вместе с травой; в лупе и «рыбьем глазе» те же знаки высоко, новые — низко (LP)",
     "ref": "plough.html · stage done",
     "code": "GardenStrip.Drawing.cs:83"
    }
   ],
   "transitions": [
    {
     "id": "ZN-1",
     "from": "нет",
     "to": "растёт",
     "cause": {
      "kind": "H",
      "event": "GD-5",
      "text": "садовник воткнул знак"
     },
     "time": "plant",
     "off": "стоит.на_ленте",
     "status": "garden-wpf"
    },
    {
     "id": "ZN-2",
     "from": "растёт",
     "to": "стоит.у_борозды",
     "cause": {
      "kind": "H",
      "event": "вырос",
      "text": "выскочил полностью"
     },
     "time": "plant",
     "off": "стоит.на_ленте",
     "status": "garden-wpf"
    },
    {
     "id": "ZN-3",
     "from": "стоит.у_борозды",
     "to": "растёт.до_ленты",
     "cause": {
      "kind": "H",
      "event": "полили",
      "text": "трактор с садовником на обратном пути полил это место"
     },
     "time": "grow",
     "off": "стоит.на_ленте",
     "status": "garden-wpf"
    },
    {
     "id": "ZN-4",
     "from": "растёт.до_ленты",
     "to": "стоит.на_ленте",
     "cause": {
      "kind": "H",
      "event": "вырос",
      "text": "дорос до ленты"
     },
     "time": "grow",
     "off": "стоит.на_ленте",
     "status": "garden-wpf"
    },
    {
     "id": "ZN-5",
     "from": "стоит.на_ленте",
     "to": "уходит",
     "cause": {
      "kind": "H",
      "event": "GD пересаживает или меняет",
      "text": "садовник выкапывает знак, вид которого изменился (revise или ручная смена)"
     },
     "time": "sign_cut",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "ZN-6",
     "from": "уходит",
     "to": "растёт",
     "cause": {
      "kind": "H",
      "event": "посадил новый",
      "text": "на том же месте новый знак"
     },
     "time": "sign_grow",
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "ZN-7",
     "from": "стоит.на_ленте",
     "to": "итог",
     "cause": {
      "kind": "W",
      "event": "speakers.done+revise",
      "text": "вид знака не изменился — меняется тихо, без садовника"
     },
     "time": null,
     "off": "итог",
     "status": "garden-wpf"
    },
    {
     "id": "ZN-8",
     "from": "итог",
     "to": "скрыт",
     "cause": {
      "kind": "U",
      "event": "галочка «Собеседники» снята",
      "text": "трактор с косилкой и тележкой едет по земле от начала шкалы (сначала ромашка прилетает из кнопки, HM-15) и срезает знаки, когда до них доходят ножи; головки летят в тележку, травка вздрагивает вслед за ним. Герои заняты — знаки просто гаснут слева направо"
     },
     "time": "sweep",
     "off": "скрыт сразу",
     "status": "garden-wpf"
    },
    {
     "id": "ZN-9",
     "from": "скрыт",
     "to": "итог",
     "cause": {
      "kind": "U",
      "event": "галочка «Собеседники» поставлена",
      "text": "садовник с тележкой бежит по шкале от начала до конца, не останавливаясь и не думая, и на ходу втыкает знаки, где они стоят: ромашки, а где неясно — «?»; травка вздрагивает вслед. Трактора нет"
     },
     "time": "sweep",
     "off": "итог сразу",
     "status": "garden-wpf"
    },
    {
     "id": "ZN-10",
     "from": "нет",
     "to": "итог.серый",
     "cause": {
      "kind": "W",
      "event": "speakers.failed",
      "text": "сбой: куски, до которых садовник не дошёл"
     },
     "time": "fade",
     "off": "итог.серый",
     "status": "нет",
     "decision": "D-GD-4"
    },
    {
     "id": "ZN-11",
     "from": "итог",
     "to": "итог",
     "cause": {
      "kind": "U",
      "event": "указатель у шкалы",
      "text": "ветерок: головка знака качается на стебле вместе с травой; щёлкать по-прежнему там, где знак стоит (#163)"
     },
     "time": "breeze",
     "off": "без качания",
     "status": "есть"
    },
    {
     "id": "ZN-12",
     "from": "итог",
     "to": "итог",
     "cause": {
      "kind": "U",
      "event": "запись играет",
      "text": "лёгкий ветерок у бегунка: головка знака рядом качается вместе с травой, пока идёт воспроизведение (#163)"
     },
     "time": "breeze",
     "off": "без качания",
     "status": "есть"
    }
   ],
   "part": "gardener"
  },
  {
   "id": "LP",
   "name": "Лупа шкалы",
   "group": "Плеер",
   "job": null,
   "home": null,
   "about": "Ctrl + наведение на шкалу плеера: над шкалой лупа (или шкала раздвигается — «рыбий глаз», выбор в меню шкалы). Знаков три ряда: ромашки шкалы высоко, вопросы шкалы на ряд ниже, появившиеся только в увеличении — над верхушками травы. Полного размера, знак, начавшийся до окна лупы, в неё не затягивается. В «рыбьем глазе» нерастянутая часть — как на шкале, у сжатого края знаки прорежены, чтобы не налезали. Наведение на знак — подсказка «кто говорит», правый щелчок — меню собеседника из ленты.",
   "states": [
    {
     "id": "дома",
     "text": "лупы нет, обычная шкала",
     "ref": "нет",
     "code": "GardenStrip.Zoom.cs ResetZoom"
    },
    {
     "id": "появляется",
     "text": "лупа вырастает над шкалой у курсора",
     "ref": "нет",
     "code": "GardenStrip.Zoom.cs BeginZoomMotion"
    },
    {
     "id": "следует",
     "text": "лупа идёт за мышью по шкале; знаки шкалы полного размера стоят высоко, появившиеся только в лупе — низко, над верхушками травы; знак, начавшийся до окна лупы, не затягивается",
     "ref": "нет",
     "code": "GardenStrip.Zoom.cs DrawZoomScale, GardenLayout.Zoomed"
    },
    {
     "id": "замерла",
     "text": "картинка замерла: щелчок — перемотка, правый щелчок по знаку — меню собеседника",
     "ref": "нет",
     "code": "GardenStrip.Zoom.cs zoomFrozen"
    },
    {
     "id": "меню",
     "text": "открыто меню собеседника из ленты (FeedView) для реплик знака",
     "ref": "нет",
     "code": "GardenStrip.cs OpenMenu, FeedView.OpenSpeakerMenu"
    }
   ],
   "transitions": [
    {
     "id": "LP-1",
     "from": "дома",
     "to": "появляется",
     "cause": {
      "kind": "U",
      "event": "ctrl+hover",
      "text": "зажат Ctrl, мышь над шкалой"
     },
     "time": "zoom-in",
     "off": "сразу следует",
     "status": "есть"
    },
    {
     "id": "LP-2",
     "from": "появляется",
     "to": "следует",
     "cause": {
      "kind": "T",
      "event": "zoom-in",
      "text": "лупа выросла"
     },
     "time": "zoom-in",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "LP-3",
     "from": "следует",
     "to": "замерла",
     "cause": {
      "kind": "U",
      "event": "ctrl.hold",
      "text": "мышь ушла с шкалы в лупу с зажатым Ctrl"
     },
     "time": "none",
     "off": "то же",
     "status": "есть"
    },
    {
     "id": "LP-4",
     "from": "замерла",
     "to": "меню",
     "cause": {
      "kind": "U",
      "event": "right-click.sign",
      "text": "правый щелчок по знаку в лупе"
     },
     "time": "none",
     "off": "то же",
     "status": "есть"
    },
    {
     "id": "LP-5",
     "from": "меню",
     "to": "замерла",
     "cause": {
      "kind": "U",
      "event": "menu.closed",
      "text": "меню закрыто, Ctrl ещё зажат"
     },
     "time": "none",
     "off": "то же",
     "status": "есть"
    },
    {
     "id": "LP-6",
     "from": "меню",
     "to": "дома",
     "cause": {
      "kind": "U",
      "event": "menu.closed",
      "text": "меню закрыто, Ctrl отпущен"
     },
     "time": "none",
     "off": "то же",
     "status": "есть"
    },
    {
     "id": "LP-7",
     "from": "следует",
     "to": "дома",
     "cause": {
      "kind": "U",
      "event": "ctrl.up|leave",
      "text": "Ctrl отпущен или мышь ушла"
     },
     "time": "none",
     "off": "то же",
     "status": "есть"
    },
    {
     "id": "LP-8",
     "from": "замерла",
     "to": "дома",
     "cause": {
      "kind": "U",
      "event": "ctrl.up|escape",
      "text": "Ctrl отпущен или Esc"
     },
     "time": "none",
     "off": "то же",
     "status": "есть"
    }
   ],
   "part": "gardener"
  },
  {
   "id": "SG",
   "name": "Знак записи (RaySign)",
   "group": "Знак и значки",
   "job": null,
   "home": "строка записи, шапка «Записей», страница файла",
   "about": "Ромашка из лучей показывает состояние записи: работу, собеседников, готовность. Тот же знак живёт в шапке «Записей».",
   "states": [
    {
     "id": "дома",
     "text": "ромашка записи в покое",
     "ref": "recording-window.html",
     "code": "RaySign.cs:13"
    },
    {
     "id": "превращается",
     "text": "лучи перестраиваются в новую форму, по очереди с задержкой",
     "ref": "guide.md «Рисунок из лучей»",
     "code": "RaySignMotion.cs:106 Morph"
    },
    {
     "id": "работает.доля",
     "text": "край работы растёт с долей и пульсирует",
     "ref": "recording-window.html",
     "code": "RaySignMotion.cs:106"
    },
    {
     "id": "работает.собеседники",
     "text": "лучи окрашиваются в цвета собеседников, лишние собираются",
     "ref": "recording-window.html",
     "code": "RaySignMotion.cs:106"
    },
    {
     "id": "работает.протокол",
     "text": "протокол готовой записи собирается: та же работающая ромашка над словами «Собираем протокол»",
     "ref": "two-windows-plan.md §6 №80",
     "code": "MinutesView.xaml.cs Draw, WorkingSign"
    },
    {
     "id": "итог",
     "text": "конечная форма знака",
     "ref": "recording-window.html",
     "code": "RaySign.cs:148 Finish"
    }
   ],
   "transitions": [
    {
     "id": "SG-1",
     "from": "дома",
     "to": "превращается",
     "cause": {
      "kind": "S",
      "event": "State",
      "text": "сменилось состояние записи (работа, файл, знак строки)"
     },
     "time": "morph",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "SG-2",
     "from": "превращается",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "morph.end",
      "text": "лучи дошли до новой формы"
     },
     "time": "morph",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "SG-3",
     "from": "дома",
     "to": "работает.доля",
     "cause": {
      "kind": "S",
      "event": "progress",
      "text": "пришла новая доля работы"
     },
     "time": "progress",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "SG-4",
     "from": "работает.доля",
     "to": "работает.собеседники",
     "cause": {
      "kind": "S",
      "event": "speakers",
      "text": "у записи появились собеседники"
     },
     "time": "sign-colours",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "SG-5",
     "from": "работает.собеседники",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "colours.end",
      "text": "цвета легли, лишние лучи собрались"
     },
     "time": "sign-gather",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "SG-6",
     "from": "дома",
     "to": "работает.протокол",
     "cause": {
      "kind": "S",
      "event": "minutes.state",
      "text": "начали составлять протокол готовой записи"
     },
     "time": "none",
     "off": "ромашка стоит, работу называют слова",
     "status": "есть"
    },
    {
     "id": "SG-7",
     "from": "работает.протокол",
     "to": "дома",
     "cause": {
      "kind": "S",
      "event": "minutes.done",
      "text": "протокол готов, остановлен или не получился: ромашка убрана"
     },
     "time": "none",
     "off": "ромашка стоит, работу называют слова",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "FL",
   "name": "Цветок у реплики",
   "group": "Знак и значки",
   "job": null,
   "home": "реплика в разговоре",
   "about": "Маленький знак из 18 лучей у реплики, лепестки растут с местом воспроизведения.",
   "states": [
    {
     "id": "дома",
     "text": "бутон у реплики",
     "ref": "нет",
     "code": "FeedView.xaml.cs:123"
    },
    {
     "id": "работает.играет",
     "text": "лепестки растут с долей прослушанного",
     "ref": "нет",
     "code": "FeedView.xaml.cs:123"
    }
   ],
   "transitions": [
    {
     "id": "FL-1",
     "from": "дома",
     "to": "работает.играет",
     "cause": {
      "kind": "U",
      "event": "play",
      "text": "воспроизведение дошло до реплики"
     },
     "time": "progress",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "FL-2",
     "from": "работает.играет",
     "to": "дома",
     "cause": {
      "kind": "U",
      "event": "play.leave",
      "text": "воспроизведение ушло с реплики"
     },
     "time": "progress",
     "off": "итог",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "HB",
   "name": "Ромашка в шапке",
   "group": "Знак и значки",
   "job": null,
   "home": "шапка «Записей» и окна звонка, верх меню у часов, «О программе»",
   "about": "Под мышью ромашка по очереди играет четыре сцены: цветок, бутон, хвост по кругу, ветер. Рисует FlowerSign Делового сада, 48 лучей.",
   "states": [
    {
     "id": "дома",
     "text": "ромашка",
     "ref": "header-sign.html",
     "code": "busy-garden: FlowerSign.cs, DaisyLife.cs"
    },
    {
     "id": "работает.цветок",
     "text": "лепестки опадают, до падения двух",
     "ref": "header-sign.html · Цветок",
     "code": "busy-garden: FlowerSign.cs, DaisyLife.cs"
    },
    {
     "id": "работает.бутон",
     "text": "бутон, около двух кругов",
     "ref": "header-sign.html · Бутон",
     "code": "busy-garden: FlowerSign.cs, DaisyLife.cs"
    },
    {
     "id": "работает.хвост",
     "text": "хвост обходит круг",
     "ref": "header-sign.html · Хвост по кругу",
     "code": "busy-garden: FlowerSign.cs, DaisyLife.cs"
    },
    {
     "id": "работает.ветер",
     "text": "лучи гнёт ветер",
     "ref": "header-sign.html · Ветер",
     "code": "busy-garden: FlowerSign.cs, DaisyLife.cs"
    },
    {
     "id": "возвращается",
     "text": "сцена перетекает обратно в ромашку",
     "ref": "guide.md «Значки из лучей при наведении»",
     "code": "busy-garden: FlowerSign.cs, DaisyLife.cs"
    }
   ],
   "transitions": [
    {
     "id": "HB-1",
     "from": "дома",
     "to": "работает.цветок",
     "cause": {
      "kind": "U",
      "event": "hover",
      "text": "мышь на знаке; каждое наведение начинает со следующей сцены"
     },
     "time": "hover",
     "off": "дома",
     "status": "есть",
     "decision": "D-W2"
    },
    {
     "id": "HB-2",
     "from": "работает.цветок",
     "to": "работает.бутон",
     "cause": {
      "kind": "H",
      "event": "scene.end",
      "text": "упали два лепестка"
     },
     "time": "hover",
     "off": "дома",
     "status": "есть",
     "decision": "D-W2"
    },
    {
     "id": "HB-3",
     "from": "работает.бутон",
     "to": "работает.хвост",
     "cause": {
      "kind": "H",
      "event": "scene.end",
      "text": "прошли два круга"
     },
     "time": "bloom-scene",
     "off": "дома",
     "status": "есть",
     "decision": "D-W2"
    },
    {
     "id": "HB-4",
     "from": "работает.хвост",
     "to": "работает.ветер",
     "cause": {
      "kind": "H",
      "event": "scene.end",
      "text": "прошли два круга"
     },
     "time": "bloom-scene",
     "off": "дома",
     "status": "есть",
     "decision": "D-W2"
    },
    {
     "id": "HB-5",
     "from": "работает.ветер",
     "to": "работает.цветок",
     "cause": {
      "kind": "H",
      "event": "scene.end",
      "text": "прошли два круга, мышь ещё на знаке"
     },
     "time": "bloom-scene",
     "off": "дома",
     "status": "есть",
     "decision": "D-W2"
    },
    {
     "id": "HB-6",
     "from": "работает.цветок",
     "to": "возвращается",
     "cause": {
      "kind": "U",
      "event": "hover.leave",
      "text": "мышь ушла (из любой сцены)"
     },
     "time": "hover",
     "off": "дома",
     "status": "есть"
    },
    {
     "id": "HB-7",
     "from": "возвращается",
     "to": "дома",
     "cause": {
      "kind": "H",
      "event": "morph.end",
      "text": "ромашка собралась"
     },
     "time": "hover",
     "off": "дома",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "SH",
   "name": "Шапка настроек",
   "group": "Знак и значки",
   "job": null,
   "home": "шапка окна настроек",
   "about": "В покое шестерёнка. Под мышью собирается в ромашку, хвост обходит круг, шестерёнка возвращается и встряхивается, как у значков меню. Письмо провожает конверт на самой странице, знак в шапке не прыгает (24 декабря 2026 года).",
   "states": [
    {
     "id": "дома",
     "text": "шестерёнка",
     "ref": "guide.md «Значки из лучей при наведении»",
     "code": "busy-garden: MenuIconMorph.cs"
    },
    {
     "id": "превращается",
     "text": "шестерёнка → ромашка и обратно",
     "ref": "guide.md",
     "code": "busy-garden: MenuIconMorph.cs"
    },
    {
     "id": "работает.встряска",
     "text": "шестерёнка встряхивается, ждёт",
     "ref": "guide.md",
     "code": "busy-garden: MenuIconMorph.cs"
    },
    {
     "id": "работает.хвост",
     "text": "ромашка, хвост обходит круг",
     "ref": "guide.md",
     "code": "busy-garden: MenuIconMorph.cs"
    },
    {
     "id": "возвращается",
     "text": "плавно в шестерёнку из текущего кадра",
     "ref": "guide.md",
     "code": "busy-garden: MenuIconMorph.cs"
    }
   ],
   "transitions": [
    {
     "id": "SH-1",
     "from": "дома",
     "to": "превращается",
     "cause": {
      "kind": "U",
      "event": "hover",
      "text": "мышь на знаке"
     },
     "time": "hover",
     "off": "дома",
     "status": "есть"
    },
    {
     "id": "SH-2",
     "from": "превращается",
     "to": "работает.хвост",
     "cause": {
      "kind": "H",
      "event": "morph.end",
      "text": "ромашка собралась"
     },
     "time": "lap",
     "off": "дома",
     "status": "есть"
    },
    {
     "id": "SH-3",
     "from": "работает.хвост",
     "to": "работает.встряска",
     "cause": {
      "kind": "H",
      "event": "lap.end",
      "text": "круг хвоста прошёл, шестерёнка вернулась за 0,6 с"
     },
     "time": "shake",
     "off": "дома",
     "status": "есть",
     "decision": "D-W3"
    },
    {
     "id": "SH-4",
     "from": "работает.встряска",
     "to": "превращается",
     "cause": {
      "kind": "H",
      "event": "shake.end",
      "text": "встряска и пауза кончились, мышь ещё на знаке"
     },
     "time": "hover",
     "off": "дома",
     "status": "есть"
    },
    {
     "id": "SH-5",
     "from": "работает.хвост",
     "to": "возвращается",
     "cause": {
      "kind": "U",
      "event": "hover.leave",
      "text": "мышь ушла (из любого состояния цикла)"
     },
     "time": "hover",
     "off": "дома",
     "status": "есть"
    },
    {
     "id": "SH-6",
     "from": "возвращается",
     "to": "дома",
     "cause": {
      "kind": "H",
      "event": "morph.end",
      "text": "шестерёнка собралась"
     },
     "time": "hover",
     "off": "дома",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "MI",
   "name": "Значки меню",
   "group": "Знак и значки",
   "job": null,
   "home": "кнопка или пункт меню",
   "about": "Значок из 48 лучей с хвостом. Под мышью или фокусом собирается в ромашку, хвост обходит круг, значок встряхивается, цикл повторяется.",
   "states": [
    {
     "id": "дома",
     "text": "исходный значок",
     "ref": "ray-icons-chosen.js",
     "code": "busy-garden: MenuIconMorph.cs"
    },
    {
     "id": "превращается",
     "text": "значок ↔ ромашка, цвет переходит в цвета знака",
     "ref": "icon-variants.html",
     "code": "busy-garden: MenuIconMorph.cs"
    },
    {
     "id": "работает.хвост",
     "text": "хвост обходит круг с мягкой волной",
     "ref": "guide.md «Значки из лучей при наведении»",
     "code": "busy-garden: MenuIconMorph.cs"
    },
    {
     "id": "работает.встряска",
     "text": "значок встряхивается, ждёт",
     "ref": "guide.md",
     "code": "busy-garden: MenuIconMorph.cs"
    },
    {
     "id": "возвращается",
     "text": "плавно в значок из текущего кадра",
     "ref": "guide.md",
     "code": "busy-garden: MenuIconMorph.cs"
    },
    {
     "id": "летит",
     "text": "значок становится знаком и летит в заголовок окна",
     "ref": "two-windows-plan.md §6 №5–8, 33",
     "code": "busy-garden: FlightPicture.cs"
    }
   ],
   "transitions": [
    {
     "id": "MI-1",
     "from": "дома",
     "to": "превращается",
     "cause": {
      "kind": "U",
      "event": "hover|focus",
      "text": "мышь или фокус клавиатуры на кнопке"
     },
     "time": "hover",
     "off": "дома",
     "status": "есть"
    },
    {
     "id": "MI-2",
     "from": "превращается",
     "to": "работает.хвост",
     "cause": {
      "kind": "H",
      "event": "morph.end",
      "text": "ромашка собралась"
     },
     "time": "lap",
     "off": "дома",
     "status": "есть"
    },
    {
     "id": "MI-3",
     "from": "работает.хвост",
     "to": "работает.встряска",
     "cause": {
      "kind": "H",
      "event": "lap.end",
      "text": "круг прошёл, ромашка вернулась в значок"
     },
     "time": "shake",
     "off": "дома",
     "status": "есть",
     "decision": "D-W3"
    },
    {
     "id": "MI-4",
     "from": "работает.встряска",
     "to": "превращается",
     "cause": {
      "kind": "H",
      "event": "shake.end",
      "text": "встряска и пауза кончились, мышь ещё здесь"
     },
     "time": "hover",
     "off": "дома",
     "status": "есть"
    },
    {
     "id": "MI-5",
     "from": "работает.хвост",
     "to": "возвращается",
     "cause": {
      "kind": "U",
      "event": "hover.leave|press",
      "text": "мышь и фокус ушли или кнопку нажали (из любого состояния цикла)"
     },
     "time": "hover",
     "off": "дома",
     "status": "есть"
    },
    {
     "id": "MI-6",
     "from": "возвращается",
     "to": "дома",
     "cause": {
      "kind": "H",
      "event": "morph.end",
      "text": "значок собрался"
     },
     "time": "hover",
     "off": "дома",
     "status": "есть"
    },
    {
     "id": "MI-7",
     "from": "дома",
     "to": "летит",
     "cause": {
      "kind": "U",
      "event": "click",
      "text": "пункт открывает окно; перед полётом значок сразу в исходной форме"
     },
     "time": "flight",
     "off": "дома",
     "status": "есть"
    },
    {
     "id": "MI-8",
     "from": "летит",
     "to": "дома",
     "cause": {
      "kind": "H",
      "event": "WN.arrive",
      "text": "окно открылось, значок на месте"
     },
     "time": "none",
     "off": "дома",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "RG",
   "name": "Кольца звука «Я» и «Собеседники»",
   "group": "Кольца",
   "job": null,
   "home": "окно звонка",
   "about": "Два кольца по 48 лучей (в полосе по 24) с хвостиками в разные стороны. Лучи вытягивает голос, цвет переливается, пока есть звук.",
   "states": [
    {
     "id": "работает.тишина",
     "text": "бледные точки, перелив стоит",
     "ref": "window.html · Два кольца",
     "code": "SoundRing.cs:11"
    },
    {
     "id": "работает.звук",
     "text": "гребни вытягиваются, от них волна; перелив круга за 8 с",
     "ref": "window.html · Два кольца",
     "code": "SoundRing.cs:11 Meter"
    },
    {
     "id": "превращается.микрофон",
     "text": "лучи «Я» собираются в перечёркнутый микрофон",
     "ref": "mic.html · вариант 1",
     "code": "SoundRing.cs:64, MicShape.cs"
    },
    {
     "id": "ждёт.микрофон",
     "text": "перечёркнутый микрофон, яркая красная черта",
     "ref": "mic.html",
     "code": "MicShape.cs, MicCutGlow.cs"
    },
    {
     "id": "превращается.точки",
     "text": "лучи сжимаются в точки: устройство пропало",
     "ref": "two-windows-plan.md §6 №52",
     "code": "SoundRing.cs:81, SilenceDots.cs"
    },
    {
     "id": "ждёт.нет устройства",
     "text": "точки тишины, рядом слова",
     "ref": "two-windows-plan.md §6 №52",
     "code": "SilenceDots.cs"
    },
    {
     "id": "летит.сохранение",
     "text": "кольца собираются в кольцо сохранения",
     "ref": "two-windows-plan.md §6 №16, 47, 48",
     "code": "DesktopFlight.cs Gather"
    },
    {
     "id": "итог",
     "text": "кольцо сохранения на месте, дальше кольцо загрузки (VR)",
     "ref": "two-windows-plan.md §6 №16",
     "code": "VoiceRing.cs:12"
    }
   ],
   "transitions": [
    {
     "id": "RG-1",
     "from": "работает.тишина",
     "to": "работает.звук",
     "cause": {
      "kind": "S",
      "event": "client.Metered",
      "text": "пришёл уровень звука выше тишины"
     },
     "time": "meter",
     "off": "уровень сразу, без перелива",
     "status": "есть"
    },
    {
     "id": "RG-2",
     "from": "работает.звук",
     "to": "работает.тишина",
     "cause": {
      "kind": "S",
      "event": "client.Metered",
      "text": "уровень упал до тишины"
     },
     "time": "meter",
     "off": "уровень сразу",
     "status": "есть"
    },
    {
     "id": "RG-3",
     "from": "работает.звук",
     "to": "превращается.микрофон",
     "cause": {
      "kind": "S",
      "event": "Microphone.Muted",
      "text": "микрофон выключили: кнопка на гарнитуре или в окне (№14)"
     },
     "time": "mic",
     "off": "сразу микрофон",
     "status": "есть"
    },
    {
     "id": "RG-4",
     "from": "превращается.микрофон",
     "to": "ждёт.микрофон",
     "cause": {
      "kind": "H",
      "event": "morph.end",
      "text": "лучи легли в микрофон"
     },
     "time": "mic",
     "off": "сразу микрофон",
     "status": "есть"
    },
    {
     "id": "RG-5",
     "from": "ждёт.микрофон",
     "to": "работает.звук",
     "cause": {
      "kind": "S",
      "event": "Microphone.Unmuted",
      "text": "микрофон включили, лучи разлетаются обратно (№15)"
     },
     "time": "mic",
     "off": "сразу кольцо",
     "status": "есть"
    },
    {
     "id": "RG-6",
     "from": "работает.звук",
     "to": "превращается.точки",
     "cause": {
      "kind": "S",
      "event": "device.lost",
      "text": "устройство или источник пропали, перерыв в звуке (№52)"
     },
     "time": "dots",
     "off": "сразу точки",
     "status": "есть"
    },
    {
     "id": "RG-7",
     "from": "превращается.точки",
     "to": "ждёт.нет устройства",
     "cause": {
      "kind": "H",
      "event": "dots.end",
      "text": "лучи сжались"
     },
     "time": "dots",
     "off": "сразу точки",
     "status": "есть"
    },
    {
     "id": "RG-8",
     "from": "ждёт.нет устройства",
     "to": "работает.звук",
     "cause": {
      "kind": "S",
      "event": "device.back",
      "text": "устройство вернулось или выбрано другое (№53)"
     },
     "time": "dots",
     "off": "сразу кольцо",
     "status": "есть"
    },
    {
     "id": "RG-9",
     "from": "работает.звук",
     "to": "летит.сохранение",
     "cause": {
      "kind": "S",
      "event": "phase.Saving",
      "text": "звонок остановили (№16, 47, 48)"
     },
     "time": "gather",
     "off": "сразу кольцо сохранения",
     "status": "есть"
    },
    {
     "id": "RG-10",
     "from": "летит.сохранение",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "VR.saving",
      "text": "кольцо сохранения на месте, дальше VoiceRing"
     },
     "time": "gather",
     "off": "итог",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "VR",
   "name": "Кольцо загрузки (VoiceRing)",
   "group": "Кольца",
   "job": null,
   "home": "окно звонка, подготовка, сохранение, файл на загрузке моделей",
   "about": "Кольцо из 72 лучей волнуется как вода, пока идёт загрузка, сохранение или подготовка. В конце пружиной собирается в знак.",
   "states": [
    {
     "id": "работает.волны",
     "text": "волны по лучам, доля растёт",
     "ref": "loading.html",
     "code": "VoiceRing.cs:12"
    },
    {
     "id": "работает.бесконечно",
     "text": "хвост обходит круг за 4 с, доли нет",
     "ref": "loading.html",
     "code": "VoiceRing.cs:12 Endless"
    },
    {
     "id": "превращается",
     "text": "доля 1: пружина собирает кольцо в знак, лишние лучи гаснут",
     "ref": "нет",
     "code": "VoiceRing.cs:12"
    },
    {
     "id": "ждёт.100%",
     "text": "кольцо стоит на 100%",
     "ref": "нет",
     "code": "OverlayWindow.xaml.cs:422"
    },
    {
     "id": "итог",
     "text": "кольцо погасло, видна лента",
     "ref": "нет",
     "code": "OverlayWindow.xaml.cs:422"
    }
   ],
   "transitions": [
    {
     "id": "VR-1",
     "from": "работает.волны",
     "to": "превращается",
     "cause": {
      "kind": "S",
      "event": "Share=1",
      "text": "загрузка или сохранение дошли до конца"
     },
     "time": "spring",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "VR-2",
     "from": "работает.бесконечно",
     "to": "превращается",
     "cause": {
      "kind": "S",
      "event": "Share=1",
      "text": "подготовка закончилась"
     },
     "time": "spring",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "VR-3",
     "from": "превращается",
     "to": "ждёт.100%",
     "cause": {
      "kind": "H",
      "event": "spring.end",
      "text": "знак собрался, лента ещё пустая"
     },
     "time": "load-hold",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "VR-4",
     "from": "ждёт.100%",
     "to": "итог",
     "cause": {
      "kind": "T",
      "event": "feed.empty+1.6s",
      "text": "лента пуста 1,6 с после конца загрузки — кольцо гаснет"
     },
     "time": "load-fade",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "VR-5",
     "from": "итог",
     "to": "работает.бесконечно",
     "cause": {
      "kind": "W",
      "event": "file_job.stage=loading",
      "text": "этап файла loading: в окне записи та же панель загрузки, что при старте звонка (кольцо, строки моделей), появляется в середине сразу при открытии, если моделей нет в памяти (ядро шлёт stages); модели в памяти — кольца нет (решение автора 21.12)"
     },
     "time": "load-fade",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "VR-6",
     "from": "работает.бесконечно",
     "to": "превращается",
     "cause": {
      "kind": "W",
      "event": "file_job.stage!=loading",
      "text": "модели загружены: кольцо собирается в знак и уступает место знаку и тексту файла"
     },
     "time": "spring",
     "off": "итог",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "GR",
   "name": "Кольца подготовки → кольца звонка",
   "group": "Кольца",
   "job": null,
   "home": "окно подготовки",
   "about": "Малые кольца уровня у микрофона и звука перелетают в большие кольца «Я» и «Собеседники».",
   "states": [
    {
     "id": "дома",
     "text": "малые кольца у выбора устройств",
     "ref": "two-windows-plan.md §6 №9",
     "code": "OverlayWindow.xaml.cs:1028 GrowRing"
    },
    {
     "id": "летит",
     "text": "кольца растут и перелетают, линейно",
     "ref": "two-windows-plan.md §6 №9",
     "code": "OverlayWindow.xaml.cs:1028"
    },
    {
     "id": "итог",
     "text": "большие кольца звонка",
     "ref": "window.html",
     "code": "SoundRing.cs:11"
    }
   ],
   "transitions": [
    {
     "id": "GR-1",
     "from": "дома",
     "to": "летит",
     "cause": {
      "kind": "U",
      "event": "click.start",
      "text": "«Начать запись», звонок начался"
     },
     "time": "grow-ring",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "GR-2",
     "from": "летит",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "move.end",
      "text": "кольца на месте"
     },
     "time": "grow-ring",
     "off": "итог",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "MC",
   "name": "Знак сверки микрофона",
   "group": "Микрофон",
   "job": null,
   "home": "уведомление MicNotice",
   "about": "Значок разошёлся с микрофоном: черта падает или расходится от середины, нажатия заполняют кольцо четвертями, итог собирает знак.",
   "states": [
    {
     "id": "работает.заметили",
     "text": "черта падает или расходится (вариант на уведомление)",
     "ref": "mic-check.html · Заметили",
     "code": "MicMarkMotion.cs:21"
    },
    {
     "id": "работает.сверили",
     "text": "знак успокаивается, делится",
     "ref": "mic-check.html · Сверили",
     "code": "MicMarkMotion.cs:21"
    },
    {
     "id": "работает.нажатие",
     "text": "нажатие пускает волну",
     "ref": "mic-check.html · Нажатие",
     "code": "MicMarkMotion.cs:21"
    },
    {
     "id": "работает.ответ",
     "text": "ответ гарнитуры заполняет четверть",
     "ref": "mic-check.html",
     "code": "MicMarkMotion.cs:21"
    },
    {
     "id": "итог",
     "text": "знак собран: микрофон выключен или включён",
     "ref": "mic-check.html · Итог",
     "code": "MicMark.cs Finish"
    }
   ],
   "transitions": [
    {
     "id": "MC-1",
     "from": "работает.заметили",
     "to": "работает.сверили",
     "cause": {
      "kind": "S",
      "event": "Microphone.synced",
      "text": "ядро сверило состояние (№44)"
     },
     "time": "mic-settle",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "MC-2",
     "from": "работает.сверили",
     "to": "работает.нажатие",
     "cause": {
      "kind": "U",
      "event": "headset.press",
      "text": "нажали кнопку гарнитуры"
     },
     "time": "mic-press",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "MC-3",
     "from": "работает.нажатие",
     "to": "работает.ответ",
     "cause": {
      "kind": "S",
      "event": "Microphone.answer",
      "text": "гарнитура ответила"
     },
     "time": "mic-answer",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "MC-4",
     "from": "работает.ответ",
     "to": "итог",
     "cause": {
      "kind": "S",
      "event": "Microphone.result",
      "text": "сверка закончилась (№45, 76)"
     },
     "time": "mic-finish",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "MC-5",
     "from": "работает.сверили",
     "to": "итог",
     "cause": {
      "kind": "T",
      "event": "synced+1.6s",
      "text": "показ «сверили» длится 1,6 с без нажатий"
     },
     "time": "mic-finish",
     "off": "итог",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "DL",
   "name": "Кольцо скачивания",
   "group": "Скачивание",
   "job": null,
   "home": "окно подготовки, раздел «Обновление»",
   "about": "Знак становится стрелкой, капли заполняют кольцо, в конце штрихи собираются в знак и встряхиваются.",
   "states": [
    {
     "id": "превращается",
     "text": "вступление: знак → стрелка (вид и начало выбираются один раз)",
     "ref": "download.html",
     "code": "DownloadShape.cs:13"
    },
    {
     "id": "работает.заполняет",
     "text": "капли заполняют кольцо по доле",
     "ref": "download.html",
     "code": "DownloadRing.cs:8 Set"
    },
    {
     "id": "ждёт",
     "text": "пауза или обрыв: выбор вида сохраняется",
     "ref": "download.html · Пауза/Обрыв",
     "code": "DownloadRing.cs:8"
    },
    {
     "id": "итог",
     "text": "штрихи собрались в знак и встряхнулись",
     "ref": "download.html",
     "code": "DownloadShape.cs:84 JumpTo"
    }
   ],
   "transitions": [
    {
     "id": "DL-1",
     "from": "превращается",
     "to": "работает.заполняет",
     "cause": {
      "kind": "H",
      "event": "intro.end",
      "text": "стрелка собралась"
     },
     "time": "dl-intro",
     "off": "текущая доля сразу",
     "status": "есть"
    },
    {
     "id": "DL-2",
     "from": "работает.заполняет",
     "to": "ждёт",
     "cause": {
      "kind": "S",
      "event": "state.paused|failed",
      "text": "пауза или обрыв сети (№60)"
     },
     "time": "none",
     "off": "текущая доля сразу",
     "status": "есть"
    },
    {
     "id": "DL-3",
     "from": "ждёт",
     "to": "работает.заполняет",
     "cause": {
      "kind": "U",
      "event": "retry",
      "text": "«Повторить» (№61)"
     },
     "time": "none",
     "off": "текущая доля сразу",
     "status": "есть"
    },
    {
     "id": "DL-4",
     "from": "работает.заполняет",
     "to": "итог",
     "cause": {
      "kind": "S",
      "event": "state.done",
      "text": "скачано (№2, 62)"
     },
     "time": "dl-settle",
     "off": "итог",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "IN",
   "name": "Ромашка на грядке, установка",
   "group": "Скачивание",
   "job": null,
   "home": null,
   "about": "Программа закрыта, файлы заменяются. Хвостик ромашки становится стебельком, цветок растёт вслед за установщиком, потом качается на ветру, пока программа не откроется. Кадры рисует Ромашка, показывает окошко Делового сада.",
   "states": [
    {
     "id": "работает.растёт",
     "text": "0 % – наклонный хвостик на грядке; к 20 % вокруг трава; к 50 % стебель, листья и бутон; к 100 % бутон раскрыт в кольцо знака",
     "ref": "нет",
     "code": "InstallPicture.cs Plant"
    },
    {
     "id": "ждёт",
     "text": "цветок качается, один взмах за круг",
     "ref": "нет",
     "code": "InstallPicture.cs Ready"
    },
    {
     "id": "итог",
     "text": "цветок раскрыт и стоит, проценты идут",
     "ref": "нет",
     "code": "InstallPicture.cs, доля 1"
    }
   ],
   "transitions": [
    {
     "id": "IN-1",
     "from": "работает.растёт",
     "to": "ждёт",
     "cause": {
      "kind": "W",
      "event": "setup.files",
      "text": "установщик поставил все файлы"
     },
     "time": "progress",
     "off": "цветок раскрыт с самого начала, идут только проценты",
     "status": "есть"
    },
    {
     "id": "IN-2",
     "from": "ждёт",
     "to": "итог",
     "cause": {
      "kind": "S",
      "event": "app.opened",
      "text": "новая версия открылась, окошко закрылось"
     },
     "time": "none",
     "off": "итог",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "LS",
   "name": "Строки списка «Записи»",
   "group": "Список",
   "job": null,
   "home": "список записей",
   "about": "Удаление и возврат строки, стрелка проекта, кольцо файла из строки, готовый файл, подсветки в протоколе и разговоре.",
   "states": [
    {
     "id": "дома",
     "text": "строка в списке",
     "ref": "queue-rows.html",
     "code": "CallsView.xaml.cs"
    },
    {
     "id": "превращается.удаление",
     "text": "кольцо в точки, текст гаснет и сдвигается",
     "ref": "two-windows-plan.md §6 №23",
     "code": "CallsView.xaml.cs:1027 Transition, RaySign.cs:204"
    },
    {
     "id": "складывается",
     "text": "высота строки сжимается",
     "ref": "two-windows-plan.md §6 №23",
     "code": "CallsView.xaml.cs:1067 Animate"
    },
    {
     "id": "ждёт.удалена",
     "text": "удалённая строка с «Отменить»",
     "ref": "two-windows-plan.md §6 №23",
     "code": "CallsView.xaml.cs:506"
    },
    {
     "id": "проект.раскрыт",
     "text": "стрелка повёрнута на 90°",
     "ref": "recording-window.html, §6 №28",
     "code": "CallsView.xaml.cs:886"
    },
    {
     "id": "летит.файл",
     "text": "кольцо файла летит из строки на страницу файла",
     "ref": "two-windows-plan.md §6 №26",
     "code": "FilePage.cs:131 FlyFrom"
    },
    {
     "id": "работает.файл",
     "text": "страница файла, знак показывает работу",
     "ref": "recording-window.html",
     "code": "FilePage.cs"
    },
    {
     "id": "превращается.файл готов",
     "text": "цвета собеседников и сбор, через 0,8 с кольцо разворачивается в плеер",
     "ref": "two-windows-plan.md §6 №27",
     "code": "FilePage.cs:118, MinutesWindow.xaml.cs:569"
    },
    {
     "id": "подсветка.пункт",
     "text": "новый пункт протокола подсвечен, подсветка гаснет",
     "ref": "нет",
     "code": "MinutesView.xaml.cs:90"
    },
    {
     "id": "подсветка.слова",
     "text": "слова реплики подсвечены акцентом, держится и гаснет",
     "ref": "нет",
     "code": "FeedView.xaml.cs:198 ShowWords"
    },
    {
     "id": "итог",
     "text": "запись открыта в плеере",
     "ref": "two-windows-plan.md §6 №27",
     "code": "MinutesWindow.xaml.cs:569"
    }
   ],
   "transitions": [
    {
     "id": "LS-1",
     "from": "дома",
     "to": "превращается.удаление",
     "cause": {
      "kind": "U",
      "event": "delete",
      "text": "«Удалить» (№23, 25, 74); несколько выбранных строк гаснут разом (№83)"
     },
     "time": "delete-silence",
     "off": "сразу удалена",
     "status": "есть"
    },
    {
     "id": "LS-2",
     "from": "превращается.удаление",
     "to": "складывается",
     "cause": {
      "kind": "H",
      "event": "silence.end",
      "text": "кольцо стало точками"
     },
     "time": "delete-collapse",
     "off": "сразу удалена",
     "status": "есть"
    },
    {
     "id": "LS-3",
     "from": "складывается",
     "to": "ждёт.удалена",
     "cause": {
      "kind": "H",
      "event": "collapse.end",
      "text": "строка сжалась"
     },
     "time": "none",
     "off": "сразу удалена",
     "status": "есть"
    },
    {
     "id": "LS-4",
     "from": "ждёт.удалена",
     "to": "дома",
     "cause": {
      "kind": "U",
      "event": "undo",
      "text": "«Отменить», тот же путь обратно (№24, 83)"
     },
     "time": "delete-silence",
     "off": "сразу строка",
     "status": "есть"
    },
    {
     "id": "LS-5",
     "from": "дома",
     "to": "проект.раскрыт",
     "cause": {
      "kind": "U",
      "event": "expand",
      "text": "раскрыть проект (№28)"
     },
     "time": "chevron",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "LS-6",
     "from": "проект.раскрыт",
     "to": "дома",
     "cause": {
      "kind": "U",
      "event": "collapse",
      "text": "свернуть проект (№71)"
     },
     "time": "chevron",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "LS-7",
     "from": "дома",
     "to": "летит.файл",
     "cause": {
      "kind": "U",
      "event": "open.file",
      "text": "открыли файл, который ещё распознаётся (№26)"
     },
     "time": "file-fly",
     "off": "сразу страница",
     "status": "есть"
    },
    {
     "id": "LS-8",
     "from": "летит.файл",
     "to": "работает.файл",
     "cause": {
      "kind": "H",
      "event": "fly.end",
      "text": "кольцо на месте"
     },
     "time": "file-fly",
     "off": "сразу страница",
     "status": "есть"
    },
    {
     "id": "LS-9",
     "from": "работает.файл",
     "to": "превращается.файл готов",
     "cause": {
      "kind": "S",
      "event": "file.ready",
      "text": "файл готов, пока открыт (№27)"
     },
     "time": "file-ready-wait",
     "off": "сразу плеер",
     "status": "есть"
    },
    {
     "id": "LS-10",
     "from": "превращается.файл готов",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "PL.unroll",
      "text": "дальше разворот в плеер (PL-1)"
     },
     "time": "unroll",
     "off": "сразу плеер",
     "status": "есть"
    },
    {
     "id": "LS-11",
     "from": "дома",
     "to": "подсветка.пункт",
     "cause": {
      "kind": "S",
      "event": "minutes.new",
      "text": "в протоколе встречи появился новый пункт"
     },
     "time": "protocol-new",
     "off": "без подсветки",
     "status": "есть"
    },
    {
     "id": "LS-12",
     "from": "подсветка.пункт",
     "to": "дома",
     "cause": {
      "kind": "H",
      "event": "fade.end",
      "text": "подсветка погасла"
     },
     "time": "protocol-new",
     "off": "без подсветки",
     "status": "есть"
    },
    {
     "id": "LS-13",
     "from": "дома",
     "to": "подсветка.слова",
     "cause": {
      "kind": "U",
      "event": "minutes.item.click",
      "text": "щелчок по пункту протокола показывает слова"
     },
     "time": "words-hold",
     "off": "нет проверки (задача 0.1)",
     "status": "есть"
    },
    {
     "id": "LS-14",
     "from": "подсветка.слова",
     "to": "дома",
     "cause": {
      "kind": "H",
      "event": "hold.end",
      "text": "подсветка подержалась и погасла"
     },
     "time": "words-fade",
     "off": "нет проверки (задача 0.1)",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "PL",
   "name": "Плеер: разворот и «Слушать»",
   "group": "Плеер",
   "job": null,
   "home": "строка записи → шкала плеера",
   "about": "Кольцо строки разворачивается в траву плеера: каждый луч садится на своё место и становится травинкой той же высоты и цвета, хвост становится ползунком. Запись открыта не с начала — сыгранная часть садится уже скошенной (FU-9): верхушки бледнеют в последней пятой пути, при сворачивании — обратно. Кнопка «Слушать» — веер из 6 лучей, «Пауза» — две черты.",
   "states": [
    {
     "id": "дома",
     "text": "кольцо в строке",
     "ref": "recording-window.html",
     "code": "RayFlight.cs:38"
    },
    {
     "id": "превращается.разворот",
     "text": "кольцо разворачивается одним из трёх способов: раскрыть, прокатить, волна",
     "ref": "recording-window.html · Анимация открытия; player-rays.html",
     "code": "RayFlight.cs:38, GrassUnroll.cs"
    },
    {
     "id": "работает.шкала",
     "text": "трава плеера, хвост — ползунок; черты сыгранного нет, треугольник стоит на границе покоса",
     "ref": "recording-window.html",
     "code": "PlayerBar.xaml.cs"
    },
    {
     "id": "превращается.сворачивание",
     "text": "шкала сворачивается в кольцо строки",
     "ref": "two-windows-plan.md §6 №19",
     "code": "RayFlight.cs:38"
    },
    {
     "id": "кнопка.слушать",
     "text": "веер из 6 лучей",
     "ref": "recording-window.html",
     "code": "PlayGlyph.cs:10"
    },
    {
     "id": "кнопка.пауза",
     "text": "две черты по три луча",
     "ref": "recording-window.html",
     "code": "PlayGlyph.cs:10"
    }
   ],
   "transitions": [
    {
     "id": "PL-1",
     "from": "дома",
     "to": "превращается.разворот",
     "cause": {
      "kind": "U",
      "event": "row.click",
      "text": "открыли запись из строки (№18); способ случайный, не тот же, что прошлый"
     },
     "time": "unroll",
     "off": "сразу плеер",
     "status": "есть",
     "decision": "D-W1"
    },
    {
     "id": "PL-2",
     "from": "превращается.разворот",
     "to": "работает.шкала",
     "cause": {
      "kind": "H",
      "event": "unroll.end",
      "text": "плеер проявился в последние 10% пути"
     },
     "time": "unroll",
     "off": "сразу плеер",
     "status": "есть"
    },
    {
     "id": "PL-3",
     "from": "работает.шкала",
     "to": "превращается.сворачивание",
     "cause": {
      "kind": "U",
      "event": "back",
      "text": "«Все записи», Esc, крестик (№19)"
     },
     "time": "unroll",
     "off": "сразу список",
     "status": "есть"
    },
    {
     "id": "PL-4",
     "from": "превращается.сворачивание",
     "to": "дома",
     "cause": {
      "kind": "H",
      "event": "roll.end",
      "text": "кольцо в строке"
     },
     "time": "unroll",
     "off": "сразу список",
     "status": "есть"
    },
    {
     "id": "PL-5",
     "from": "кнопка.слушать",
     "to": "кнопка.пауза",
     "cause": {
      "kind": "U",
      "event": "play",
      "text": "нажали «Слушать»"
     },
     "time": "glyph",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "PL-6",
     "from": "кнопка.пауза",
     "to": "кнопка.слушать",
     "cause": {
      "kind": "U",
      "event": "pause",
      "text": "пауза или конец записи"
     },
     "time": "glyph",
     "off": "сразу",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "WN",
   "name": "Окна и меню",
   "group": "Окна",
   "job": null,
   "home": null,
   "about": "Полёты окон описаны в разделе 6 design/two-windows-plan.md, здесь только ссылки на номера и код. Правила — guide.md «Как открываются окна и меню».",
   "states": [
    {
     "id": "кнопка",
     "text": "окно свёрнуто в кнопку, пункт меню или значок у часов",
     "ref": "two-windows-plan.md §6",
     "code": "DesktopFlight.cs"
    },
    {
     "id": "окно",
     "text": "окно открыто на своём месте",
     "ref": "two-windows-plan.md §6",
     "code": "DesktopFlight.cs"
    },
    {
     "id": "полоса",
     "text": "звонок свёрнут в полосу",
     "ref": "two-windows-plan.md §6 №10",
     "code": "OverlayWindow.xaml.cs:1199"
    },
    {
     "id": "строка",
     "text": "сохранённый звонок в своей строке «Записей»",
     "ref": "two-windows-plan.md §6 №17",
     "code": "MinutesWindow.xaml.cs:219"
    },
    {
     "id": "вкладка",
     "text": "протокол во вкладке открытой записи",
     "ref": "two-windows-plan.md §6 №42",
     "code": "MinutesWindow.xaml.cs:249"
    },
    {
     "id": "меню у часов",
     "text": "меню у часов открыто",
     "ref": "two-windows-plan.md §6 №4",
     "code": "busy-garden: TrayMenu.xaml.cs"
    }
   ],
   "transitions": [
    {
     "id": "WN-1",
     "from": "кнопка",
     "to": "окно",
     "cause": {
      "kind": "U",
      "event": "menu.click",
      "text": "окно вырастает из кнопки, знак летит дугой — two-windows-plan.md §6 №5–8, 33, 72"
     },
     "time": "flight",
     "off": "окно сразу",
     "status": "есть"
    },
    {
     "id": "WN-2",
     "from": "окно",
     "to": "кнопка",
     "cause": {
      "kind": "U",
      "event": "close",
      "text": "окно уходит в кнопку или к часам — two-windows-plan.md §6 №37, 38, 46, 63, 65, 68"
     },
     "time": "flight",
     "off": "Hide() сразу",
     "status": "есть"
    },
    {
     "id": "WN-3",
     "from": "кнопка",
     "to": "окно",
     "cause": {
      "kind": "S",
      "event": "launch",
      "text": "проявление 0,92 → 1 при запуске — two-windows-plan.md §6 №3"
     },
     "time": "appear",
     "off": "окно сразу",
     "status": "есть"
    },
    {
     "id": "WN-4",
     "from": "окно",
     "to": "полоса",
     "cause": {
      "kind": "U",
      "event": "fold",
      "text": "свернуть в полосу или открыть «Записи» — two-windows-plan.md §6 №10, 12"
     },
     "time": "bar",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "WN-5",
     "from": "полоса",
     "to": "окно",
     "cause": {
      "kind": "U",
      "event": "unfold",
      "text": "развернуть; пропало устройство или замолчала модель (#301) — two-windows-plan.md §6 №11, 52"
     },
     "time": "bar",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "WN-6",
     "from": "окно",
     "to": "строка",
     "cause": {
      "kind": "S",
      "event": "CallSaved",
      "text": "кольцо сохранения летит в строку записи — two-windows-plan.md §6 №17"
     },
     "time": "flight",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "WN-7",
     "from": "окно",
     "to": "вкладка",
     "cause": {
      "kind": "S",
      "event": "CallSaved",
      "text": "окно протокола влетает во вкладку «Протокол» — two-windows-plan.md §6 №42"
     },
     "time": "flight",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "WN-8",
     "from": "окно",
     "to": "кнопка",
     "cause": {
      "kind": "S",
      "event": "CallSaved.other",
      "text": "открыта другая запись: окно звонка гаснет — two-windows-plan.md §6 №56"
     },
     "time": "saved-fade",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "WN-9",
     "from": "кнопка",
     "to": "окно",
     "cause": {
      "kind": "U",
      "event": "show.call",
      "text": "окно поднимается, точка записи вспыхивает — two-windows-plan.md §6 №13, 49"
     },
     "time": "record-flash",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "WN-10",
     "from": "кнопка",
     "to": "окно",
     "cause": {
      "kind": "U",
      "event": "protocol.button",
      "text": "протокол встречи вырастает из кнопки (CardMorph) — two-windows-plan.md §6 №43"
     },
     "time": "card",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "WN-11",
     "from": "окно",
     "to": "кнопка",
     "cause": {
      "kind": "U",
      "event": "protocol.close",
      "text": "протокол встречи уходит в кнопку — two-windows-plan.md §6 №40"
     },
     "time": "card",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "WN-12",
     "from": "кнопка",
     "to": "окно",
     "cause": {
      "kind": "U",
      "event": "open.new",
      "text": "отдельное окно записи: полёт и разворот — two-windows-plan.md §6 №20, 21"
     },
     "time": "flight",
     "off": "по частям сразу",
     "status": "есть"
    },
    {
     "id": "WN-18",
     "from": "кнопка",
     "to": "окно",
     "cause": {
      "kind": "S",
      "event": "protocol.side.open",
      "text": "запись началась с протоколом: окно вырастает из бока окна звонка — two-windows-plan.md §6 №32"
     },
     "time": "side-open",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "WN-19",
     "from": "окно",
     "to": "кнопка",
     "cause": {
      "kind": "U",
      "event": "protocol.side.close",
      "text": "кнопки не видно: окно уходит в бок окна звонка"
     },
     "time": "side-close",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "WN-13",
     "from": "кнопка",
     "to": "меню у часов",
     "cause": {
      "kind": "U",
      "event": "tray.click",
      "text": "меню выезжает от значка у часов — two-windows-plan.md §6 №4"
     },
     "time": "tray-open",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "WN-14",
     "from": "меню у часов",
     "to": "кнопка",
     "cause": {
      "kind": "U",
      "event": "tray.close",
      "text": "меню закрылось"
     },
     "time": "tray-close",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "WN-15",
     "from": "меню у часов",
     "to": "окно",
     "cause": {
      "kind": "U",
      "event": "tray.item",
      "text": "пункт меню: снимок окна готовится при наведении — two-windows-plan.md §6 №7, 8, 33"
     },
     "time": "flight",
     "off": "окно сразу",
     "status": "есть"
    },
    {
     "id": "WN-16",
     "from": "строка",
     "to": "окно",
     "cause": {
      "kind": "H",
      "event": "PL.unroll",
      "text": "дальше обычный разворот записи в том же окне — two-windows-plan.md §6 №17"
     },
     "time": "unroll",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "WN-17",
     "from": "вкладка",
     "to": "окно",
     "cause": {
      "kind": "U",
      "event": "protocol.detach",
      "text": "протокол в своё окно — two-windows-plan.md §6 №31"
     },
     "time": "flight",
     "off": "сразу",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "CL",
   "name": "Цвета темы",
   "group": "Деловой сад",
   "job": null,
   "home": "все окна",
   "about": "Общая тема Делового сада: цвета всех окон перетекают в новые.",
   "states": [
    {
     "id": "дома",
     "text": "цвета стоят",
     "ref": "busy-garden/data/motion.json",
     "code": "busy-garden/src/BusyGarden.Wpf/Theme.cs Flow"
    },
    {
     "id": "превращается",
     "text": "старые цвета перетекают в новые",
     "ref": "busy-garden/data/motion.json",
     "code": "busy-garden/src/BusyGarden.Wpf/Theme.cs Flow"
    }
   ],
   "transitions": [
    {
     "id": "CL-1",
     "from": "дома",
     "to": "превращается",
     "cause": {
      "kind": "W",
      "event": "colors.changed",
      "text": "сменилась тема, палитра или тема Windows"
     },
     "time": "sign-colours",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "CL-2",
     "from": "превращается",
     "to": "дома",
     "cause": {
      "kind": "S",
      "event": "motion.end",
      "text": "движение закончилось"
     },
     "time": "sign-colours",
     "off": "сразу",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "CK",
   "name": "Галочка",
   "group": "Деловой сад",
   "job": null,
   "home": "флажок или строка выбора",
   "about": "Общий флажок: заливка и галочка прорисовываются.",
   "states": [
    {
     "id": "дома",
     "text": "галочка стоит",
     "ref": "busy-garden/data/motion.json",
     "code": "busy-garden/src/BusyGarden.Wpf/Moves.cs"
    },
    {
     "id": "превращается",
     "text": "галочка прорисовывается или уходит",
     "ref": "busy-garden/data/motion.json",
     "code": "busy-garden/src/BusyGarden.Wpf/Moves.cs"
    }
   ],
   "transitions": [
    {
     "id": "CK-1",
     "from": "дома",
     "to": "превращается",
     "cause": {
      "kind": "U",
      "event": "check.clicked",
      "text": "щелчок по флажку"
     },
     "time": "chevron",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "CK-2",
     "from": "превращается",
     "to": "дома",
     "cause": {
      "kind": "S",
      "event": "motion.end",
      "text": "движение закончилось"
     },
     "time": "chevron",
     "off": "сразу",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "CH",
   "name": "Рамка выбора",
   "group": "Деловой сад",
   "job": null,
   "home": "плашка выбора",
   "about": "Общий выбор из нескольких: рамка переезжает к выбранному.",
   "states": [
    {
     "id": "дома",
     "text": "рамка на выбранном",
     "ref": "busy-garden/data/motion.json",
     "code": "busy-garden/src/BusyGarden.Wpf/Moves.cs"
    },
    {
     "id": "превращается",
     "text": "рамка переезжает",
     "ref": "busy-garden/data/motion.json",
     "code": "busy-garden/src/BusyGarden.Wpf/Moves.cs"
    }
   ],
   "transitions": [
    {
     "id": "CH-1",
     "from": "дома",
     "to": "превращается",
     "cause": {
      "kind": "U",
      "event": "choice.clicked",
      "text": "выбран другой вариант"
     },
     "time": "bar",
     "off": "сразу",
     "status": "есть"
    },
    {
     "id": "CH-2",
     "from": "превращается",
     "to": "дома",
     "cause": {
      "kind": "S",
      "event": "motion.end",
      "text": "движение закончилось"
     },
     "time": "bar",
     "off": "сразу",
     "status": "есть"
    }
   ],
   "part": "window"
  },
  {
   "id": "PB",
   "name": "Грядка реплики",
   "group": "Грядка",
   "job": null,
   "home": null,
   "about": "Маленькая грядка рядом с именем у реплики от шести слов (#275). Длина – по числу слов. Травка растёт, пока говорят, садовник с косилкой подстригает её, когда вторая модель проверила фразу, на стерне остаются ромашки спорных слов. Садовник тот же, что GD, только меньше и с косилкой вместо ящика. Ромашки одного цвета (Accent): здесь они значат «проверьте слово», а не «кто говорит».",
   "states": [
    {
     "id": "растёт",
     "text": "под черновиком низкая трава, новые травинки приходят с новыми словами",
     "ref": "second-listener.html",
     "code": "PhraseBed.cs, BedView.cs"
    },
    {
     "id": "ждёт",
     "text": "фраза закончена, трава в полный рост, буквы серые, вторая модель слушает",
     "ref": "second-listener.html",
     "code": "PhraseBed.cs, BedView.cs"
    },
    {
     "id": "работает.косит",
     "text": "садовник бежит слева направо и подстригает, слова темнеют вслед за ним",
     "ref": "second-listener.html",
     "code": "BedView.cs Gardener, FeedBeds.cs"
    },
    {
     "id": "работает.цветёт",
     "text": "на стерне вырастают ромашки, по одной на спорное слово",
     "ref": "second-listener.html",
     "code": "BedView.cs Daisy"
    },
    {
     "id": "срывается",
     "text": "человек выбрал слово: его ромашка улетает вверх и гаснет",
     "ref": "second-listener.html",
     "code": "BedView.cs Daisy"
    },
    {
     "id": "уходит",
     "text": "спорных слов не осталось: стерня гаснет",
     "ref": "second-listener.html",
     "code": "BedView.cs"
    },
    {
     "id": "итог",
     "text": "все буквы обычные; есть спорные слова – стоят стерня и ромашки, нет – грядки нет",
     "ref": "second-listener.html",
     "code": "BedView.cs"
    }
   ],
   "transitions": [
    {
     "id": "PB-1",
     "from": "растёт",
     "to": "ждёт",
     "cause": {
      "kind": "W",
      "event": "utterance, checking = true",
      "text": "фраза закончена, её слушает вторая модель"
     },
     "time": "phrase-grow",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "PB-2",
     "from": "ждёт",
     "to": "работает.косит",
     "cause": {
      "kind": "W",
      "event": "utterance, checking = false",
      "text": "вторая модель закончила; на короткой грядке пробежка короче, до 0,35 с"
     },
     "time": "phrase-run",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "PB-11",
     "from": "ждёт",
     "to": "итог",
     "cause": {
      "kind": "W",
      "event": "utterance, unchecked = true",
      "text": "вторая модель не прослушала фразу (#15): грядка исчезает сразу, без садовника, буквы обычные, у имени «не проверено»"
     },
     "time": "none",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "PB-3",
     "from": "работает.косит",
     "to": "работает.цветёт",
     "cause": {
      "kind": "H",
      "event": "садовник добежал",
      "text": "есть спорные слова"
     },
     "time": "phrase-daisy",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "PB-4",
     "from": "работает.косит",
     "to": "уходит",
     "cause": {
      "kind": "H",
      "event": "садовник добежал",
      "text": "спорных слов нет"
     },
     "time": "phrase-fade",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "PB-5",
     "from": "работает.цветёт",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "ромашки выросли",
      "text": "ромашки стоят, пока слово не выбрано"
     },
     "time": "none",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "PB-6",
     "from": "итог",
     "to": "срывается",
     "cause": {
      "kind": "U",
      "event": "выбран вариант",
      "text": "щелчок по ромашке или подчёркнутому слову, потом выбор в меню"
     },
     "time": "phrase-pick",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "PB-7",
     "from": "срывается",
     "to": "уходит",
     "cause": {
      "kind": "H",
      "event": "ромашка улетела",
      "text": "сорвана последняя"
     },
     "time": "phrase-fade",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "PB-8",
     "from": "срывается",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "ромашка улетела",
      "text": "остались другие спорные слова"
     },
     "time": "none",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "PB-9",
     "from": "уходит",
     "to": "итог",
     "cause": {
      "kind": "H",
      "event": "стерня погасла",
      "text": "грядки больше нет"
     },
     "time": "none",
     "off": "итог",
     "status": "есть"
    },
    {
     "id": "PB-10",
     "from": "работает.косит",
     "to": "итог",
     "cause": {
      "kind": "S",
      "event": "началась пробежка у другой реплики",
      "text": "садовник отстал от разговора: эта реплика сразу становится готовой"
     },
     "time": "none",
     "off": "итог",
     "status": "есть"
    }
   ],
   "part": "phrase"
  }
 ],
 "invariants": [
  {
   "id": "И-HM-1",
   "text": "Ромашка грядки одна: пока она на шкале, её кнопка пуста. Герой выходит из своей кнопки и туда возвращается.",
   "heroes": [
    "HM",
    "PG"
   ],
   "part": "homes"
  },
  {
   "id": "И-HM-2",
   "text": "Щелчок по пустой кнопке «Слушать» не ждёт конца сцены: значок сразу возвращается, сцена идёт дальше без дома.",
   "heroes": [
    "PG",
    "HM"
   ],
   "part": "homes"
  },
  {
   "id": "И-HM-3",
   "text": "Волна по шкале идёт только после того, как ромашка дёрнула трос.",
   "heroes": [
    "HM"
   ],
   "part": "homes"
  },
  {
   "id": "И-7",
   "text": "Трактор не уезжает дальше готовых пиков громкости.",
   "heroes": [
    "TR"
   ],
   "part": "tractor"
  },
  {
   "id": "И-8",
   "text": "Плуг идёт по сглаженной громкости, без дрожи. Пока трактор пашет, борозда мелкая и глубина ограничена.",
   "heroes": [
    "TR",
    "FU"
   ],
   "part": "tractor"
  },
  {
   "id": "И-9",
   "text": "Таймеры тракториста считают тишину в записи под плугом, а не время на экране.",
   "heroes": [
    "TR"
   ],
   "part": "tractor"
  },
  {
   "id": "И-10",
   "text": "Отставший трактор догоняет не быстрее tr_catchup обычной скорости.",
   "heroes": [
    "TR"
   ],
   "part": "tractor"
  },
  {
   "id": "И-11",
   "text": "Волна по борозде идёт один раз, после того как все герои грядки вернулись.",
   "heroes": [
    "FU",
    "TR",
    "HM"
   ],
   "part": "tractor"
  },
  {
   "id": "И-AG-1",
   "text": "Агроном не обгоняет трактор: не уходит дальше вспаханного и дальше последнего готового пика громкости (в макете — на 10 px позади борозды и на 30 px позади колеса).",
   "heroes": [
    "AG",
    "TR"
   ],
   "part": "agronomist"
  },
  {
   "id": "И-AG-2",
   "text": "Садовник не обгоняет агронома: идёт только по уже выслушанному, отставая на 16 px.",
   "heroes": [
    "GD",
    "AG"
   ],
   "part": "agronomist"
  },
  {
   "id": "И-AG-3",
   "text": "Росток стоит только там, где ядро прислало кусок текста. Слов в ростках нет.",
   "heroes": [
    "RS"
   ],
   "part": "agronomist"
  },
  {
   "id": "И-AG-4",
   "text": "Агроном выходит, только когда идёт работа `text`. На готовой записи и при тишине во всей записи он не выходит.",
   "heroes": [
    "AG"
   ],
   "part": "agronomist"
  },
  {
   "id": "И-GD-1",
   "text": "Садовник не обгоняет того, кто перед ним: агронома, а пока агронома нет — трактор, и не уходит дальше последнего готового куска голосов.",
   "heroes": [
    "GD",
    "AG",
    "TR"
   ],
   "part": "gardener"
  },
  {
   "id": "И-GD-2",
   "text": "Между кусками от ядра садовник думает, а не дёргается: остановка — поза «думает», а не дрожь на месте.",
   "heroes": [
    "GD"
   ],
   "part": "gardener"
  },
  {
   "id": "И-GD-3",
   "text": "Пересаживаются только знаки, у которых изменился вид. Остальные после revise меняются тихо.",
   "heroes": [
    "GD",
    "ZN"
   ],
   "part": "gardener"
  },
  {
   "id": "И-ZN-1",
   "text": "Стебли всегда вертикальные: порядок слева направо — кто за кем говорит. Тесно — разная высота стеблей, знаки не налезают друг на друга.",
   "heroes": [
    "ZN"
   ],
   "part": "gardener"
  },
  {
   "id": "И-ZN-2",
   "text": "У сходства голоса нет процентов: только вид знака.",
   "heroes": [
    "ZN"
   ],
   "part": "gardener"
  },
  {
   "id": "И-ZN-3",
   "text": "Галочка «Собеседники» не меняет данные: только показывает или прячет знаки.",
   "heroes": [
    "ZN"
   ],
   "part": "gardener"
  },
  {
   "id": "И-LP",
   "text": "Лупа показывает те же знаки, что шкала, того же вида и полного размера; если тесно — знаки делят ступени лупы, а не сжимаются и не сливаются в «двое сразу» (замечания автора 21.12).",
   "heroes": [
    "LP",
    "ZN"
   ],
   "part": "gardener"
  },
  {
   "id": "И-W1",
   "text": "Окно, к которому летит ромашка, до конца полёта не видно на своём месте: раскладывается скрытым (Native.Cloak).",
   "heroes": [
    "WN",
    "MI"
   ],
   "part": "window"
  },
  {
   "id": "И-W2",
   "text": "Перед полётом значок мгновенно возвращается в исходную форму; знак шапки «Записей» во время полёта не оживает.",
   "heroes": [
    "MI",
    "HB"
   ],
   "part": "window"
  },
  {
   "id": "И-W3",
   "text": "Перелив цвета колец идёт только пока есть звук; в тишине стоит.",
   "heroes": [
    "RG"
   ],
   "part": "window"
  },
  {
   "id": "И-W4",
   "text": "Красная только черта, перечёркивающая микрофон; вокруг неё просвет.",
   "heroes": [
    "RG",
    "MC"
   ],
   "part": "window"
  },
  {
   "id": "И-W5",
   "text": "Скрытый значок при следующем появлении стоит в исходной форме.",
   "heroes": [
    "MI",
    "SH",
    "HB"
   ],
   "part": "window"
  },
  {
   "id": "И-PB1",
   "text": "Буквы реплики не становятся обычными раньше, чем вторая модель закончила. Без второй модели они обычные сразу.",
   "heroes": [
    "PB"
   ],
   "part": "phrase"
  },
  {
   "id": "И-PB2",
   "text": "Одновременно бежит один садовник: новая пробежка сразу заканчивает прежнюю.",
   "heroes": [
    "PB"
   ],
   "part": "phrase"
  },
  {
   "id": "И-PB3",
   "text": "Грядка не меняет размеров реплики: строки не прыгают.",
   "heroes": [
    "PB"
   ],
   "part": "phrase"
  }
 ],
 "timings": [
  {
   "id": "fold",
   "s": 0.3,
   "where": "GardenHomeMotion.cs:13 FoldSeconds (garden-wpf); speakers-button.html:718 FOLD_T 0.4",
   "question": "В макете кнопки 0,4, в коде 0,3",
   "part": "homes"
  },
  {
   "id": "flight",
   "s": 0.42,
   "where": "DesktopFlight.cs:16 PlaySeconds 0.42 (окна); GardenHomeMotion.cs:13 FlightSeconds 0.45 (дом грядки); speakers-button.html:718 FLY_T 0.8",
   "question": "Одно число на полёт ромашки: 0,42 как у окон или 0,45 как у грядки? В макете кнопки 0,8",
   "part": "homes"
  },
  {
   "id": "split",
   "s": 0.23,
   "where": "plough.html:100 SPLIT (после HOLD 0.12)",
   "question": null,
   "part": "homes"
  },
  {
   "id": "build",
   "s": 0.55,
   "where": "plough.html:100 BUILD; в коде intro 0.9, GardenStrip.Drawing.cs:223",
   "question": "Сборка трактора: 0,55 в макете, 0,9 в коде",
   "part": "homes"
  },
  {
   "id": "return_travel",
   "s": 2.1,
   "where": "plough.html:103 RETURN_TRAVEL; GardenStrip.Drawing.cs:230 (0.61–2.71)",
   "question": null,
   "part": "homes"
  },
  {
   "id": "melt",
   "s": 0.4,
   "where": "GardenStrip.Drawing.cs:233 fold 2.95–3.35; plough.html:100 MELT 0.3",
   "question": "Слияние: 0,4 в коде, 0,3 в макете tractor: 0.3 (plough.html:100 MELT)",
   "part": "homes"
  },
  {
   "id": "handle",
   "s": 0.18,
   "where": "GardenStrip.Drawing.cs:250 трос 3.35–3.53; plough.html:113 HANDLE_TIME 0.25",
   "question": "Трос: 0,18 в коде, 0,25 в макете",
   "part": "homes"
  },
  {
   "id": "glyph",
   "s": 0.35,
   "where": "PlayGlyph.cs:12 Seconds",
   "question": null,
   "part": "homes"
  },
  {
   "id": "dance",
   "s": 4.2,
   "where": "DanceShape.cs Seconds — круг: туда и обратно",
   "question": null,
   "part": "homes"
  },
  {
   "id": "write",
   "s": 3.6,
   "where": "TextGlyph.cs WriteSeconds — круг: слова в трубку и обратно на листок",
   "question": null,
   "part": "homes"
  },
  {
   "id": "who-fold",
   "s": 0.45,
   "where": "WhoGlyph.cs",
   "question": null,
   "part": "homes"
  },
  {
   "id": "unroll",
   "s": 0.84,
   "where": "GrassUnroll.cs Seconds, общее время сада unroll",
   "question": null,
   "part": "homes"
  },
  {
   "id": "shake",
   "s": 0.4,
   "where": "SignMorph.cs (значки); plough.html:111 GRASS_SHAKE 0.45",
   "question": "Одно число на встряску: 0,4 как у значков или 0,45 как у травки? tractor: 0.83 (plough.html:112 SHAKE .65 + SETTLE .18; в garden-wpf волна 0,52 (GardenStrip.Drawing.cs:81))",
   "part": "homes"
  },
  {
   "id": "tr_build",
   "s": 1.07,
   "where": "plough.html:100-101 FOLD = HOLD .12 + MORPH .4 + BUILD .55; в garden-wpf intro 0,9 (GardenStrip.Drawing.cs:221)",
   "question": "1,07 как в макете или 0,9 как в коде?",
   "part": "tractor"
  },
  {
   "id": "silence_look",
   "s": 5,
   "where": "plough.html:114 SILENCE_TIME; GardenModel.cs:73",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "silence_smoke",
   "s": 20,
   "where": "plough.html:115 SMOKING_TIME; GardenModel.cs:73",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "look_min",
   "s": 1.5,
   "where": "plough.html:114 LOOK_TIME (в garden-wpf нет)",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "look_cooldown",
   "s": 3,
   "where": "plough.html:114 LOOK_COOLDOWN (в garden-wpf нет)",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "driver_lean",
   "s": 0.4,
   "where": "plough.html:605",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "driver_back",
   "s": 0.3,
   "where": "plough.html:605",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "smoke_in",
   "s": 0.3,
   "where": "plough.html:602",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "smoke_min",
   "s": 2.4,
   "where": "plough.html:115 SMOKING_MIN",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "smoke_cooldown",
   "s": 4,
   "where": "plough.html:115 SMOKING_COOLDOWN",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "extinguish",
   "s": 0.2,
   "where": "plough.html:115 EXTINGUISH; в garden-wpf 0,45 (GardenStrip.cs:348)",
   "question": "0,2 как в макете или 0,45 как в коде?",
   "part": "tractor"
  },
  {
   "id": "lift",
   "s": 0.35,
   "where": "plough.html:692 stage lifting",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "shrug",
   "s": 0.5,
   "where": "plough.html:689 stage shrugging",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "failed_fade",
   "s": 0.45,
   "where": "GardenStrip.Drawing.cs:209 (garden-wpf)",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "plant",
   "s": 0.15,
   "where": "plough.html:113 PLANT",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "grass_shake",
   "s": 0.45,
   "where": "plough.html:111 GRASS_SHAKE; GardenStrip.Drawing.cs:116",
   "question": "одно число со встряской значков 0,4? (вопрос общей таблицы)",
   "part": "tractor"
  },
  {
   "id": "tr_catchup",
   "s": 1.65,
   "where": "plough.html:640 (множитель скорости, не секунды)",
   "question": null,
   "part": "tractor"
  },
  {
   "id": "agro_flight",
   "s": 0.7,
   "where": "agronomist.html:1944 FLIGHT",
   "question": "Полёт агронома 0,7 с против 0,42–0,45 у окон и дома грядки. Одно число?",
   "part": "agronomist"
  },
  {
   "id": "agro_morph",
   "s": 0.45,
   "where": "agronomist.html:109 GARDENER_MORPH",
   "question": null,
   "part": "agronomist"
  },
  {
   "id": "agro_listen",
   "s": 0.34,
   "where": "agronomist.html:1945 BEND_DOWN .08 + LISTEN .08 + SOW .1 + BEND_UP .08",
   "question": null,
   "part": "agronomist"
  },
  {
   "id": "agro_shrug",
   "s": 0.7,
   "where": "agronomist.html:1945 SHRUG_TIME",
   "question": null,
   "part": "agronomist"
  },
  {
   "id": "agro_spread",
   "s": 2.55,
   "where": "agronomist.html:1945, 2104 SPREAD_TIME 2 + вход 0,3 + выход 0,25",
   "question": null,
   "part": "agronomist"
  },
  {
   "id": "seed_flight",
   "s": 0.14,
   "where": "agronomist.html:1943 SEED_FLIGHT",
   "question": null,
   "part": "agronomist"
  },
  {
   "id": "sprout_grow",
   "s": 0.3,
   "where": "agronomist.html:1943 SPROUT_GROW",
   "question": null,
   "part": "agronomist"
  },
  {
   "id": "agro_silence",
   "s": 5,
   "where": "agronomist.html:121 SILENCE_TIME; docs/work-order.md «Паузы»",
   "question": null,
   "part": "agronomist"
  },
  {
   "id": "gardener_morph",
   "s": 0.45,
   "where": "plough.html:102 GARDENER_MORPH",
   "question": null,
   "part": "gardener"
  },
  {
   "id": "board",
   "s": 0.25,
   "where": "plough.html:102 BOARD; GardenStrip.Drawing.cs:228",
   "question": null,
   "part": "gardener"
  },
  {
   "id": "grow",
   "s": 0.4,
   "where": "plough.html:103 GROW",
   "question": null,
   "part": "gardener"
  },
  {
   "id": "emotion",
   "s": 0.8,
   "where": "plough.html:1118 (лицо держится 0,8 с)",
   "question": null,
   "part": "gardener"
  },
  {
   "id": "tile_settle",
   "s": 0.3,
   "where": "plough.html:1122 (поворот лицом 0,3 с)",
   "question": null,
   "part": "gardener"
  },
  {
   "id": "replant_think",
   "s": 0.6,
   "where": "GardenStrip.cs:213 (думает 0,6, копает до 0,9, сажает до 1,3 — умножить на темп)",
   "question": "темп clamp(12/(n·1,6), 0,25, 1) — оставить?",
   "part": "gardener"
  },
  {
   "id": "sign_cut",
   "s": 0.45,
   "where": "plough.html:110 SIGN_CUT; в коде 0,3 (GardenStrip.Drawing.cs:177)",
   "question": "0,45 из макета или 0,3 из кода?",
   "part": "gardener"
  },
  {
   "id": "sign_grow",
   "s": 0.45,
   "where": "plough.html:110 SIGN_GROW; в коде 0,4 (GardenStrip.Drawing.cs:184)",
   "question": "0,45 из макета или 0,4 из кода?",
   "part": "gardener"
  },
  {
   "id": "edit_scene",
   "s": 1.2,
   "where": "plough.html:1985 stepGarden; GardenStrip.cs:372",
   "question": null,
   "part": "gardener"
  },
  {
   "id": "sweep",
   "s": 2.95,
   "where": "GardenStrip.Drawing.cs Strip: проезд 2,5 с (просьба автора 22.12, в plough.html около 1,5) и 0,45 с последнему знаку",
   "question": null,
   "part": "gardener"
  },
  {
   "id": "breeze",
   "s": 1.0,
   "where": "Breeze.cs",
   "question": null,
   "part": "gardener"
  },
  {
   "id": "fade",
   "s": 0.45,
   "where": "GardenStrip.Drawing.cs:208 (сбой гаснет)",
   "question": null,
   "part": "gardener"
  },
  {
   "id": "zoom-in",
   "s": 0.12,
   "where": "GardenStrip.Zoom.cs ZoomFrame, MotionTimings.cs",
   "question": null,
   "part": "gardener"
  },
  {
   "id": "morph",
   "s": 0.9,
   "where": "guide.md «Рисунок из лучей»; RaySignMotion.cs:108",
   "question": null,
   "part": "window"
  },
  {
   "id": "progress",
   "s": null,
   "where": "RaySignMotion.cs: доля догоняет exp(−5·t)",
   "question": null,
   "part": "window"
  },
  {
   "id": "sign-colours",
   "s": 0.4,
   "where": "RaySignMotion.cs (цвета 0,4 + пауза 0,12)",
   "question": null,
   "part": "window"
  },
  {
   "id": "sign-gather",
   "s": 0.3,
   "where": "RaySignMotion.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "hover",
   "s": 0.6,
   "where": "guide.md; busy-garden MenuHoverMotion",
   "question": null,
   "part": "window"
  },
  {
   "id": "lap",
   "s": 2.4,
   "where": "SignLife.Lap",
   "question": null,
   "part": "window"
  },
  {
   "id": "bloom-scene",
   "s": 4.8,
   "where": "busy-garden DaisyLife.cs (два круга по 2,4)",
   "question": null,
   "part": "window"
  },
  {
   "id": "hop",
   "s": 0.5,
   "where": "SettingsWindow.xaml.cs:211 (вверх 0,22, вниз до 0,5)",
   "question": null,
   "part": "window"
  },
  {
   "id": "meter",
   "s": null,
   "where": "SoundRing.cs: подъём exp(−45), спад ×0,86; перелив круга за 8 с",
   "question": null,
   "part": "window"
  },
  {
   "id": "mic",
   "s": 0.9,
   "where": "MicShape.Seconds",
   "question": null,
   "part": "window"
  },
  {
   "id": "dots",
   "s": 0.6,
   "where": "SilenceDots.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "gather",
   "s": 0.45,
   "where": "DesktopFlight.GatherSeconds",
   "question": null,
   "part": "window"
  },
  {
   "id": "spring",
   "s": null,
   "where": "VoiceRing.cs: пружина k 74, затухание 10",
   "question": null,
   "part": "window"
  },
  {
   "id": "load-hold",
   "s": 1.6,
   "where": "busy-garden: timings.json; OverlayWindow.xaml.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "load-fade",
   "s": 0.35,
   "where": "busy-garden: timings.json; OverlayWindow.xaml.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "grow-ring",
   "s": 0.24,
   "where": "OverlayWindow.xaml.cs GrowRing",
   "question": null,
   "part": "window"
  },
  {
   "id": "mic-settle",
   "s": 0.48,
   "where": "mic-check.html SETTLE; MicMarkMotion.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "mic-press",
   "s": 0.68,
   "where": "MicMarkMotion.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "mic-answer",
   "s": 0.42,
   "where": "MicMarkMotion.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "mic-finish",
   "s": 0.98,
   "where": "MicMarkMotion.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "dl-intro",
   "s": 2.8,
   "where": "DownloadShape.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "dl-settle",
   "s": 1.04,
   "where": "DownloadShape.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "delete-silence",
   "s": 0.56,
   "where": "CallsView.xaml.cs:1027",
   "question": null,
   "part": "window"
  },
  {
   "id": "delete-collapse",
   "s": 0.24,
   "where": "CallsView.xaml.cs:1027",
   "question": null,
   "part": "window"
  },
  {
   "id": "chevron",
   "s": 0.15,
   "where": "busy-garden: timings.json; CallsView.xaml.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "file-fly",
   "s": 0.32,
   "where": "FilePage.cs FlyFrom",
   "question": null,
   "part": "window"
  },
  {
   "id": "file-ready-wait",
   "s": 0.8,
   "where": "MinutesWindow.xaml.cs:569",
   "question": null,
   "part": "window"
  },
  {
   "id": "protocol-new",
   "s": 1.2,
   "where": "MinutesView.xaml.cs Add",
   "question": null,
   "part": "window"
  },
  {
   "id": "words-hold",
   "s": 1.6,
   "where": "FeedView.xaml.cs ShowRow",
   "question": null,
   "part": "window"
  },
  {
   "id": "words-fade",
   "s": 0.6,
   "where": "FeedView.xaml.cs ShowRow",
   "question": null,
   "part": "window"
  },
  {
   "id": "appear",
   "s": 0.35,
   "where": "busy-garden: timings.json; WindowAppear.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "bar",
   "s": 0.24,
   "where": "busy-garden: timings.json; OverlayWindow.xaml.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "saved-fade",
   "s": 0.25,
   "where": "MinutesWindow.xaml.cs:262",
   "question": null,
   "part": "window"
  },
  {
   "id": "record-flash",
   "s": 0.45,
   "where": "RecordFlash.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "card",
   "s": 0.24,
   "where": "busy-garden: timings.json; MeetingMinutesWindow.xaml.cs Play",
   "question": null,
   "part": "window"
  },
  {
   "id": "side-open",
   "s": 0.22,
   "where": "MeetingMinutesWindow.xaml.cs Open, кнопки нет",
   "question": null,
   "part": "window"
  },
  {
   "id": "side-close",
   "s": 0.18,
   "where": "MeetingMinutesWindow.xaml.cs OnClosing, кнопки нет",
   "question": null,
   "part": "window"
  },
  {
   "id": "tray-open",
   "s": 0.2,
   "where": "busy-garden: TrayMenu.xaml.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "tray-close",
   "s": 0.12,
   "where": "busy-garden: TrayMenu.xaml.cs",
   "question": null,
   "part": "window"
  },
  {
   "id": "none",
   "s": 0,
   "where": "без движения",
   "question": null,
   "part": "window"
  },
  {
   "id": "phrase-grow",
   "s": 0.3,
   "where": "PhraseBed.cs",
   "question": null,
   "part": "phrase"
  },
  {
   "id": "phrase-run",
   "s": 1,
   "where": "PhraseBed.cs: самая длинная грядка",
   "question": null,
   "part": "phrase"
  },
  {
   "id": "phrase-run-short",
   "s": 0.35,
   "where": "PhraseBed.cs: самая короткая грядка",
   "question": null,
   "part": "phrase"
  },
  {
   "id": "phrase-daisy",
   "s": 0.45,
   "where": "BedView.cs",
   "question": null,
   "part": "phrase"
  },
  {
   "id": "phrase-pick",
   "s": 0.5,
   "where": "BedView.cs",
   "question": null,
   "part": "phrase"
  },
  {
   "id": "phrase-fade",
   "s": 0.6,
   "where": "BedView.cs",
   "question": null,
   "part": "phrase"
  }
 ],
 "decisions": [
  {
   "id": "D-HM-1",
   "question": "Конец новой записи: как герои возвращаются домой, когда домов три?",
   "options": [
    "Вместе: трактор с садовником (и агрономом) едет к началу с поливом, они сливаются в одну ромашку, она дёргает трос, волна; потом ромашка делится и каждая часть летит в свою кнопку",
    "Каждый сразу в свою кнопку: волну пускает тот, кто закончил последним",
    "Вместе к началу, там расходятся каждый в свою кнопку"
   ],
   "default": 2,
   "why": "Решение автора от 22 декабря 2026 года, макет player-buttons.html: трактор ждёт в конце, оба садятся в тележки, едут над шкалой, садовник поливает, трава и ромашки подрастают под водой; последняя струя идёт через трактор до самого начала шкалы, потом все трое летят в свои кнопки. В программе пока прежний возврат со слиянием и тросом, до #162 и #164.",
   "affects": [
    "HM-7",
    "HM-8",
    "HM-9",
    "HM-10",
    "HM-13"
   ],
   "part": "homes"
  },
  {
   "id": "D-HM-2",
   "question": "Значок кнопки «Кто говорит» (#162)",
   "options": [
    "Двое по плечи",
    "Головы в кепках",
    "Человечки, как садовник: подаются корпусом и передают ромашку из рук в руки",
    "Профили лицом к лицу"
   ],
   "default": 2,
   "why": "Решение автора от 22 декабря 2026 года, макет player-buttons.html. Ромашка не летит, её передают, как в танце. Левый человечек — сам садовник; пока он на шкале, второй задумывается и становится ромашкой с процентом.",
   "affects": [
    "HM-16"
   ],
   "part": "homes"
  },
  {
   "id": "D-HM-3",
   "question": "Новая запись: кто вылетает из дома в начале?",
   "options": [
    "Одна ромашка из «Слушать», на шкале раздваивается в колесо и садовника (как в plough и garden-wpf)",
    "Каждый герой из своей кнопки: трактор из «Слушать», садовник из «Кто говорит», когда у него появилась работа"
   ],
   "default": 1,
   "why": "Решение автора от 22 декабря 2026 года, макет player-buttons.html. Согласуется с docs/work-order.md: «Герой выходит, только когда ему есть работа».",
   "affects": [
    "HM-2",
    "HM-5",
    "HM-6"
   ],
   "part": "homes"
  },
  {
   "id": "D-HM-4",
   "question": "Работа уступила звонку (skipped busy): куда девается ромашка?",
   "options": [
    "Остаётся на шкале: трактор стоит с поднятым плугом, слова «Ждёт: идёт звонок»",
    "Улетает домой и ждёт сложенной в кнопке"
   ],
   "default": 0,
   "why": "Таблица концов в design/README.md: «Трактор останавливается на месте, плуг поднят... После звонка продолжает с того же места». В garden-wpf так и сделано, только без «дыма». Вариант с переходом HM-12 записан на случай, если автор выберет второй.",
   "affects": [
    "HM-12"
   ],
   "part": "homes"
  },
  {
   "id": "D-TR1",
   "question": "Где видно место в очереди?",
   "options": [
    "Ромашка дома, в кнопке «Слушать», рядом слова «В очереди вторая»",
    "Ромашка стоит знаком в начале шкалы, рядом слова (design/README.md, таблица элементов)"
   ],
   "default": 0,
   "why": "Дома героев в кнопках решены 21 декабря (docs/work-order.md), это новее таблицы в README от 20 декабря. Так же сделано в garden-wpf.",
   "affects": [
    "TR-1",
    "TR-2",
    "TR-4"
   ],
   "part": "tractor"
  },
  {
   "id": "D-TR2",
   "question": "Как выглядит «ждёт: идёт звонок»?",
   "options": [
    "Трактор стоит на месте, плуг поднят, дым стоит (README)",
    "Трактор тает, ромашка ждёт дома"
   ],
   "default": 0,
   "why": "Таблица концов в design/README.md; в garden-wpf трактор с поднятым плугом, без стоящего дыма.",
   "affects": [
    "TR-11",
    "TR-12"
   ],
   "part": "tractor"
  },
  {
   "id": "D-TR3",
   "question": "Запись без звука: когда трактор узнаёт и что говорит?",
   "options": [
    "Пашет как обычно (тишина — курит), в конце высовывается, разводит руками, «Тихо — ничего не слышно»",
    "С самого начала едет с поднятым плугом, в конце «Звука нет» (README, garden-wpf)"
   ],
   "default": 0,
   "why": "Тишина видна только когда громкость дошла до конца (docs/work-order.md, конвейер), окно не знает о ней заранее (И-3). Слова из work-order.md, он новее README. Так в plough.html (stage shrugging).",
   "affects": [
    "TR-14"
   ],
   "part": "tractor"
  },
  {
   "id": "D-TR5",
   "question": "Сбой громкости: куда уходит ромашка?",
   "options": [
    "Трактор сереет и тает, ромашка летит домой в «Слушать», слова остаются",
    "Ромашка садится ручкой в начале шкалы (README, до домов в кнопках)"
   ],
   "default": 0,
   "why": "Ручка в начале шкалы была до решения о домах в кнопках (21 декабря).",
   "affects": [
    "TR-16",
    "FU-5"
   ],
   "part": "tractor"
  },
  {
   "id": "D-TR6",
   "question": "Сколько тушит сигарету?",
   "options": [
    "0,2 с, как в plough.html",
    "0,45 с, как в garden-wpf"
   ],
   "default": 0,
   "why": "plough.html — эталон.",
   "affects": [
    "TR-10"
   ],
   "part": "tractor"
  },
  {
   "id": "D-TR7",
   "question": "Кто и когда пускает волну, если у каждого героя свой дом?",
   "options": [
    "Последний вернувшийся герой: ромашка у начала шкалы дёргает трос, потом летит домой",
    "Волна сразу после конца громкости, без троса",
    "Трактор и садовник едут вместе к началу и сливаются в ромашку (README, до домов)"
   ],
   "default": 0,
   "why": "Трос и волна — решение автора 20 декабря; дома в кнопках — 21 декабря. Вариант совмещает оба. Окончательно решается с HM (2.5).",
   "affects": [
    "TR-15",
    "FU-3"
   ],
   "part": "tractor"
  },
  {
   "id": "D-TR8",
   "question": "Сколько длится превращение ромашки в трактор?",
   "options": [
    "1,07 с, как в plough.html",
    "0,9 с, как в garden-wpf"
   ],
   "default": 0,
   "why": "plough.html — эталон, превращение должно быть заметно (README).",
   "affects": [
    "TR-3",
    "TR-4"
   ],
   "part": "tractor"
  },
  {
   "id": "D-AG-1",
   "question": "Когда агроном выходит из кнопки?",
   "options": [
    "По `text.working` от ядра (ядро стартует распознавание по первому звуку)",
    "Как в макете: окно само ждёт звука в громкости и 1,4 шага трактора"
   ],
   "default": 0,
   "why": "Контракт и docs/work-order.md: окно рисует только то, что прислало ядро. Макет agronomist.html — кандидат, не утверждён; он угадывает старт по громкости, потому что потока text ещё нет.",
   "affects": [
    "AG-1"
   ],
   "part": "agronomist"
  },
  {
   "id": "D-AG-2",
   "question": "Откуда ростки?",
   "options": [
    "Из кусков `text.add` (start_s, end_s), по сетке 4 px",
    "Как в макете: из громкости выше порога 0,035"
   ],
   "default": 0,
   "why": "Контракт: `text` шлёт куски времени. Макет берёт громкость, потому что потока ещё нет (кандидат).",
   "affects": [
    "AG-5",
    "RS-1"
   ],
   "part": "agronomist"
  },
  {
   "id": "D-AG-3",
   "question": "Где агроном ждёт, если текст отстаёт от громкости?",
   "options": [
    "Стоит на месте последнего готового куска текста, думает (как садовник)",
    "Идёт до трактора и стоит там"
   ],
   "default": 0,
   "why": "И-3: герой не уходит дальше готовых данных. В макете он упирается только в трактор: текст там считается мгновенно.",
   "affects": [
    "AG-9",
    "AG-10"
   ],
   "part": "agronomist"
  },
  {
   "id": "D-AG-4",
   "question": "Чем «речи нет» у агронома отличается от тишины?",
   "options": [
    "sound и unknown — агроном разводит руками, silence — тракторист, агроном не выходит",
    "Всё показывает тракторист"
   ],
   "default": 0,
   "why": "docs/work-order.md, «Речи нет» (21 декабря), новее design/README.md, где всё показывает тракторист.",
   "affects": [
    "AG-12",
    "AG-17"
   ],
   "part": "agronomist"
  },
  {
   "id": "D-AG-5",
   "question": "Как агроном ведёт себя при `busy` и `failed`?",
   "options": [
    "Как тракторист и садовник: busy — стоит, где был, продолжит; failed — ростки остаются, уходит домой, слова о сбое",
    "Не показывать отдельно"
   ],
   "default": 0,
   "why": "Макета нет. Предположение по таблице концов в design/README.md для трактора и садовника.",
   "affects": [
    "AG-18",
    "AG-19"
   ],
   "part": "agronomist"
  },
  {
   "id": "D-AG-6",
   "question": "Как показать `revise` у текста?",
   "options": [
    "Лишние ростки уходят, новые вырастают, без прохода агронома",
    "Агроном проходит заново по изменённым местам, как садовник при пересадке"
   ],
   "default": 0,
   "why": "В макете revise для текста нет. Ядро в конце может уточнить границы реплик (docs/architecture.md). Изменений обычно мало, поэтому достаточно тихой правки.",
   "affects": [
    "RS-5",
    "RS-6"
   ],
   "part": "agronomist"
  },
  {
   "id": "D-GD-1",
   "question": "Откуда выходит и куда уходит садовник?",
   "options": [
    "Всегда из своей кнопки «Кто говорит» и обратно в неё; в конце новой записи — сначала вместе с трактором к началу шкалы, с поливом",
    "Новая запись — раздвоение начальной ромашки; готовая — из своей кнопки"
   ],
   "default": 0,
   "why": "Решение автора от 22 декабря 2026 года, макет player-buttons.html. Сделано и на готовой, и на новой записи.",
   "affects": [
    "GD-2",
    "GD-18"
   ],
   "part": "gardener"
  },
  {
   "id": "D-GD-2",
   "question": "За кем идёт садовник, пока агронома нет в программе?",
   "options": [
    "За трактором, как сейчас; когда появится агроном — за агрономом",
    "Ждёт агронома: без текста голоса не показываются"
   ],
   "default": 0,
   "why": "docs/work-order.md: садовник идёт за агрономом; агроном (#164) ещё не в окне.",
   "affects": [
    "GD-9",
    "GD-10"
   ],
   "part": "gardener"
  },
  {
   "id": "D-GD-3",
   "question": "Как сохранять ручную смену собеседника по знаку?",
   "options": [
    "Сохранять выбор в ядре и показывать флажок «вручную»",
    "Пока убрать пункт меню, пока ядро не умеет"
   ],
   "default": 0,
   "why": "Решение автора 21.12: общее меню реплики, сохранение через команды клиента; SpeakerPicked для демо.",
   "affects": [
    "GD-19"
   ],
   "part": "gardener"
  },
  {
   "id": "D-GD-4",
   "question": "Сбой разбора голосов: что с непосаженными кусками?",
   "options": [
    "Серые, как в design/README.md: «посаженное остаётся, остальное серое»",
    "Не показывать вовсе, как сейчас в garden-wpf"
   ],
   "default": 0,
   "why": "Таблица концов в design/README.md; в коде не сделано.",
   "affects": [
    "GD-17",
    "ZN-10"
   ],
   "part": "gardener"
  },
  {
   "id": "D-GD-5",
   "question": "Готовая запись: если 4 с нет кусков голосов, садовник уходит домой, не дожидаясь конца работы. Оставить?",
   "options": [
    "Нет: уходит только по done или failed, а без кусков думает",
    "Да, как в garden-wpf"
   ],
   "default": 0,
   "why": "И-1 (переход по данным) и docs/work-order.md: герой работает, пока есть работа; 4 с — догадка кода без решения автора. Сделано 22 декабря 2026 года.",
   "affects": [
    "GD-16"
   ],
   "part": "gardener"
  },
  {
   "id": "D-GD-6",
   "question": "Слабое совпадение: какой знак?",
   "options": [
    "Ромашка цвета похожего собеседника с маленьким вопросиком",
    "Бутон"
   ],
   "default": 0,
   "why": "Бутон отклонён в design/README.md (решение 20 декабря, позже записи в docs/status.md); garden-wpf так и делает.",
   "affects": [
    "GD-5",
    "ZN-1"
   ],
   "part": "gardener"
  },
  {
   "id": "D-GD-7",
   "question": "Сменить знак — левым щелчком или только через меню?",
   "options": [
    "Левый щелчок по знаку открывает выбор",
    "Правая кнопка и клавиатура, как в garden-wpf"
   ],
   "default": 1,
   "why": "Решение автора 21.12: правый щелчок по шкале и лупе открывает общее меню ленты.",
   "affects": [
    "GD-19"
   ],
   "part": "gardener"
  },
  {
   "id": "D-W0",
   "question": "У этих анимаций нет макета-эталона, есть только код: цветок у реплики (FL), уход кольца загрузки и сбор пружиной (VR-1…VR-4), подсветка нового пункта протокола и подсветка слов (LS-11…LS-14). Что считать эталоном?",
   "options": [
    "оставить как есть, эталон — снимок из программы",
    "сделать макет и переделать"
   ],
   "default": 0,
   "why": "работает и проверено автором в выпусках; правок ради правок не делаем",
   "affects": [
    "FL-1",
    "FL-2",
    "VR-1",
    "VR-2",
    "VR-3",
    "VR-4",
    "LS-11",
    "LS-12",
    "LS-13",
    "LS-14"
   ],
   "part": "window"
  },
  {
   "id": "D-W1",
   "question": "Открытие записи: кольцо разворачивается случайным из трёх способов (раскрыть, прокатить, волна). Оставить случайный или выбрать один?",
   "options": [
    "оставить случайный из трёх, подряд не повторяется",
    "раскрыть",
    "прокатить",
    "волна"
   ],
   "default": 0,
   "why": "two-windows-plan.md §6 №18: «Случайный из трёх (как сейчас)», принято по умолчанию",
   "affects": [
    "PL-1"
   ],
   "part": "window"
  },
  {
   "id": "D-W2",
   "question": "Шапка «Записей»: под мышью по очереди играют четыре сцены (цветок, бутон, хвост по кругу, ветер). Оставить все четыре?",
   "options": [
    "оставить четыре по очереди",
    "оставить одну сцену"
   ],
   "default": 0,
   "why": "guide.md «Значки из лучей при наведении» описывает четыре по очереди; header-sign.html не говорит, какая главная",
   "affects": [
    "HB-1",
    "HB-2",
    "HB-3",
    "HB-4",
    "HB-5"
   ],
   "part": "window"
  },
  {
   "id": "D-W3",
   "question": "Встряска: у значков 0,4 с, у травки грядки и в plough.html 0,45 с. Одно число для всех?",
   "options": [
    "0,4 для всех",
    "0,45 для всех",
    "оставить разными"
   ],
   "default": 0,
   "why": "значки с 0,4 уже в выпуске и проверены автором; guide.md для травки допускает 0,4–0,5",
   "affects": [
    "SH-3",
    "MI-3"
   ],
   "part": "window"
  }
 ],
 "frames": {
  "plough.html · stage opening, drawSplit 1527, morphWheel 201": "frames/opening.png",
  "plough.html · stage working": "frames/working.png",
  "plough.html · stage returning 1818, drawWater 1723": "frames/returning.png",
  "plough.html · stage handle, handle 549": "frames/handle.png",
  "plough.html · stage done": "frames/done.png",
  "plough.html · stage working, Длительность работы 20 с": "frames/working.png",
  "plough.html · stage working, Звук: Тишина": "frames/working-silence.png",
  "plough.html · stage waiting": "frames/waiting.png",
  "plough.html · stage opening": "frames/opening.png",
  "plough.html · stage done, Трава: Травинки": "frames/done.png",
  "plough.html · stage opening, drawGardenerMorph 1513": "frames/opening.png",
  "plough.html · stage returning 1818": "frames/returning.png",
  "plough.html · stage returning, GROW": "frames/returning.png"
 },
 "problems": []
};
