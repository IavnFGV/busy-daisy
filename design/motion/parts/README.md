# Части модели

Каждый файл — один герой или группа героев в одном виде. Скрипт `design/motion/build.py` склеивает части в `design/motion/model.js` (`window.MOTION = {...}`), атлас `design/motion/atlas.html` его читает. Открывается двойным щелчком, без сервера.

```js
{
  "heroes": [{
    "id": "TR",                       // two letters, unique
    "name": "Тракторист",
    "group": "Грядка",                // Грядка | Знак и значки | Кольца | Микрофон | Скачивание | Список | Плеер | Окна
    "job": "loudness",                // work job or null
    "home": "кнопка «Слушать»",       // where it rests, or null
    "about": "одна-две фразы",
    "states": [{
      "id": "работает.пашет",          // common names from model.md first
      "text": "что видно",
      "ref": "plough.html · stage working",  // reference frame or "нет"
      "code": "GardenStrip.Drawing.cs:417 Tractor (garden-wpf)"  // or "нет"
    }],
    "transitions": [{
      "id": "TR-1",
      "from": "дома", "to": "складывается",
      "cause": {"kind": "W", "event": "loudness.working", "text": "первый кусок громкости"},  // kind: W U T H S
      "time": "fold",                 // name from timings
      "off": "итог",                  // what shows with animation off
      "status": "есть",               // есть | garden-wpf | макет | нет
      "decision": "D-3"               // optional, when it rests on an assumption
    }]
  }],
  "invariants": [{"id": "И-7", "text": "...", "heroes": ["AG", "TR"]}],
  "timings": [{"id": "fold", "s": 0.3, "where": "GardenHomeMotion.cs:13", "question": null}],
  "decisions": [{
    "id": "D-3", "question": "...", "options": ["...", "..."], "default": 0,
    "why": "откуда взято предположение", "affects": ["TR-1", "HM-2"]
  }]
}
```

Правила:
- Каждое состояние, кроме `итог`, имеет выход. Каждый переход имеет причину. Таймер `T` — только по данным.
- Время — имя из `timings`, число только там.
- Если в источниках расходятся, выбирай по свежести: решения автора в `design/README.md` и `docs/work-order.md` новее макетов и `docs/status.md`. Выбор записывай в `decisions` с вариантами и источником.
- Тексты русские, простые. Без настоящих имён и записей.
