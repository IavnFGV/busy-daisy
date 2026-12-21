---
name: window-change
description: Use when adding or changing a window, menu, or transition between windows (окно, меню, открытие, закрытие, переход между окнами, вспышка).
---

# Правка окна или меню

1. Сначала добавь или измени строку в разделе 6 [two-windows-plan.md](../../../design/two-windows-plan.md). Укажи номер, откуда → куда, когда и анимацию.
2. Прочитай раздел «Как открываются окна и меню» в [design/guide.md](../../../design/guide.md). При правке кода соблюдай правила `Native.Cloak`, `ContextMenus.Create` и `Native.ThemeFrame`.
3. Если есть движение, до правки кода пройди также [motion-change](../motion-change/SKILL.md). Если меняется внешний вид, пройди [look-change](../look-change/SKILL.md).
4. Проверь открытие и закрытие в `--demo` в тёмной теме, сделай снимок без белых пикселей и проверь отсутствие вспышек во время перехода.
5. Соблюдай порядок видимой правки из [AGENTS.md](../../../AGENTS.md), включая README, снимки и [docs/regression.md](../../../docs/regression.md).
